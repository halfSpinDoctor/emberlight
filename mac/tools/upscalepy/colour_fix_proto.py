"""Prototype post-fixes for the colour error of the upscaled output (Python only; nothing here is in the app).
  pixi run python colour_fix_proto.py [--jpeg Q]
Same 32 held-out crops as colour_audit.py. Variants applied to the W8A8 (and fp16) output:
  none          as the model made it
  bias          one per-channel offset fitted on these crops (an upper bound for any fixed correction)
  bp s          back-projection: add (input - 2x2 average of the output), Gaussian-blurred by s input pixels, enlarged 2x, to the output;
                s=0 matches the input exactly; larger s corrects only broad colour and leaves detail to the model."""
import glob, io, os, random, sys
import numpy as np
import coremltools as ct
from PIL import Image
from scipy.ndimage import gaussian_filter, zoom
from colour_lib import to_lab, compare

here = os.path.dirname(os.path.abspath(__file__))
args = sys.argv[1:]
JPEG_Q = int(args[args.index("--jpeg") + 1]) if "--jpeg" in args else 0
load = lambda p: ct.models.MLModel(os.path.join(here, p), compute_units=ct.ComputeUnit.CPU_AND_NE)
models = {"W8A8": load("out/x2_256_w8a8_br.mlpackage"), "fp16": load("out/x2_256.mlpackage")}
random.seed(3)
origs = []
for p in sorted(glob.glob(os.path.join(here, "photos", "heldout_*.jpg"))):
    im = Image.open(p).convert("RGB")
    for _ in range(2):
        x, y = random.randint(0, im.width - 512), random.randint(0, im.height - 512)
        origs.append(im.crop((x, y, x + 512, y + 512)))
smalls = [o.resize((256, 256), Image.LANCZOS) for o in origs]
if JPEG_Q:
    def jpeg(im):
        b = io.BytesIO(); im.save(b, "JPEG", quality=JPEG_Q); b.seek(0); return Image.open(b).convert("RGB")
    smalls = [jpeg(s) for s in smalls]
refs = [np.asarray(o, dtype=np.float32) for o in origs]
ins = [np.asarray(s, dtype=np.float32) for s in smalls]


def up2(a):
    """2x bilinear enlargement with pixel centres aligned (output pixel X samples input coordinate (X + 0.5) / 2 - 0.5, clamped to the
    picture, so edges repeat); this is what the app's C# version does."""
    h, w, _ = a.shape
    def axis(n):
        x = np.clip((np.arange(2 * n) + 0.5) / 2 - 0.5, 0, n - 1)
        i0 = np.floor(x).astype(int)
        return i0, np.minimum(i0 + 1, n - 1), (x - i0)
    y0, y1, fy = axis(h); x0, x1, fx = axis(w)
    fy = fy[:, None, None]; fx = fx[None, :, None]
    top = a[y0][:, x0] * (1 - fx) + a[y0][:, x1] * fx
    bot = a[y1][:, x0] * (1 - fx) + a[y1][:, x1] * fx
    return top * (1 - fy) + bot * fy


def up4(a, n_out_h, n_out_w):
    """Bilinear enlargement of a field to (n_out_h, n_out_w) output pixels, centre aligned: output pixel X reads field coordinate (X + 0.5) / 4 - 0.5."""
    h, w, _ = a.shape
    def axis(n_out, n):
        x = np.clip((np.arange(n_out) + 0.5) / 4 - 0.5, 0, n - 1)
        i0 = np.floor(x).astype(int)
        return i0, np.minimum(i0 + 1, n - 1), x - i0
    y0, y1, fy = axis(n_out_h, h); x0, x1, fx = axis(n_out_w, w)
    fy = fy[:, None, None]; fx = fx[None, :, None]
    top = a[y0][:, x0] * (1 - fx) + a[y0][:, x1] * fx
    bot = a[y1][:, x0] * (1 - fx) + a[y1][:, x1] * fx
    return top * (1 - fy) + bot * fy


def backproject_fast(out, inp, s=1.0):
    """The cheap version: average the correction over 2x2 source pixels, blur that half-size field (s field pixels), enlarge 4x straight into the output."""
    h2, w2 = inp.shape[0], inp.shape[1]
    diff = inp - out.reshape(h2, 2, w2, 2, 3).mean((1, 3))
    e = diff.reshape(h2 // 2, 2, w2 // 2, 2, 3).mean((1, 3))
    e = gaussian_filter(e, (s, s, 0))
    return np.clip(out + up4(e, 2 * h2, 2 * w2), 0, 255)


def backproject(out, inp, s):
    diff = inp - out.reshape(256, 2, 256, 2, 3).mean((1, 3))
    if s > 0: diff = gaussian_filter(diff, (s, s, 0))
    return np.clip(out + up2(diff), 0, 255)


def grad(a):
    g = a @ np.array([0.299, 0.587, 0.114], dtype=np.float32)
    return float(np.mean(np.hypot(np.diff(g, axis=1)[:-1], np.diff(g, axis=0)[:, :-1])))


rg = np.mean([grad(r) for r in refs])
print(f"{len(refs)} crops, 512 -> 256{f' -> JPEG q{JPEG_Q}' if JPEG_Q else ''} -> 2x; scored against the original 512 crop")
print(f"{'model + fix':16} {'mean RGB shift':>20} {'chroma ratio mean/min':>22} {'dE_lf mean/worst':>17} {'PSNR':>6} {'sharp':>6}")
for name, m in models.items():
    outs = [np.asarray(m.predict({"image": s})["upscaled"].convert("RGB"), dtype=np.float32) for s in smalls]
    bias = np.mean([(r - o).mean((0, 1)) for r, o in zip(refs, outs)], axis=0)
    variants = {"none": outs, "bias": [np.clip(o + bias, 0, 255) for o in outs]}
    for s in (2, 4): variants[f"bp s={s}"] = [backproject(o, i, s) for o, i in zip(outs, ins)]
    for s in (0.75, 1.0, 1.5): variants[f"fast s={s}"] = [backproject_fast(o, i, s) for o, i in zip(outs, ins)]
    for vn, lst in variants.items():
        rows = compare(lst, refs)
        sh = np.mean([r["shift"] for r in rows], axis=0)
        ch = [r["chroma"] for r in rows]; de = [r["de_lf"] for r in rows]
        ps = np.mean([10 * np.log10(255 ** 2 / max(np.mean((a - r) ** 2), 1e-9)) for a, r in zip(lst, refs)])
        sp = np.mean([grad(a) for a in lst]) / rg
        print(f"{name + ' ' + vn:16} {str(np.round(sh, 2)):>20} {np.mean(ch):>14.3f} /{np.min(ch):.3f} {np.mean(de):>8.2f} /{np.max(de):.2f} {ps:6.2f} {sp:6.3f}")
    print()
