"""Ground-truth comparison of 2x upscalers on held-out family photos (photos/heldout_*.jpg).
  pixi run python piper_compare.py
Takes 512x512 crops, shrinks each to 256x256 (Lanczos), upscales with each model and scores against the original crop:
PSNR, a gradient-sharpness ratio (mean gradient magnitude of the output / of the original; 1 = as sharp as the original) and
SSIM (simple 8x8 box-filter version, grey). Add --jpeg Q to JPEG-compress the small inputs first. Writes the worst/typical crops side by side to out/piper_*.png."""
import glob, os, random
import numpy as np
import coremltools as ct
from PIL import Image
from scipy.ndimage import uniform_filter

here = os.path.dirname(os.path.abspath(__file__))
MODELS = {
    "PiperSR-2x (256)": ("piper/PiperSR_2x_256.mlpackage", "input_image", "output_image"),
    "Real-ESRGAN fp16": ("out/x2_256.mlpackage", "image", "upscaled"),
    "Real-ESRGAN W8A8 (ours)": ("out/x2_256_w8a8_br.mlpackage", "image", "upscaled"),
}
loaded = {n: (ct.models.MLModel(os.path.join(here, p), compute_units=ct.ComputeUnit.CPU_AND_NE), i, o) for n, (p, i, o) in MODELS.items()}
random.seed(3)
origs = []
for p in sorted(glob.glob(os.path.join(here, "photos", "heldout_*.jpg"))):
    im = Image.open(p).convert("RGB")
    for _ in range(2):
        x, y = random.randint(0, im.width - 512), random.randint(0, im.height - 512)
        origs.append(im.crop((x, y, x + 512, y + 512)))
import io, sys
JPEG_Q = int(sys.argv[sys.argv.index("--jpeg") + 1]) if "--jpeg" in sys.argv else 0   # re-compress the small input, like a web/phone JPEG


def jpeg(im):
    b = io.BytesIO(); im.save(b, "JPEG", quality=JPEG_Q); b.seek(0); return Image.open(b).convert("RGB")


smalls = [o.resize((256, 256), Image.LANCZOS) for o in origs]
if JPEG_Q: smalls = [jpeg(s) for s in smalls]; print(f"inputs re-compressed as JPEG quality {JPEG_Q}")
print(f"{len(origs)} crops: 512x512 original -> 256x256 -> upscaled")


def grey(a): return a @ np.array([0.299, 0.587, 0.114], dtype=np.float32)
def grad(a):
    g = grey(a); return float(np.mean(np.hypot(np.diff(g, axis=1)[:-1], np.diff(g, axis=0)[:, :-1])))
def ssim(a, b):
    x, y = grey(a), grey(b); c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    mx, my = uniform_filter(x, 8), uniform_filter(y, 8)
    vx, vy = uniform_filter(x * x, 8) - mx * mx, uniform_filter(y * y, 8) - my * my
    cxy = uniform_filter(x * y, 8) - mx * my
    return float(np.mean(((2 * mx * my + c1) * (2 * cxy + c2)) / ((mx * mx + my * my + c1) * (vx + vy + c2))))


outs = {"Bicubic": [np.asarray(s.resize((512, 512), Image.BICUBIC), dtype=np.float32) for s in smalls]}
for n, (m, i, o) in loaded.items():
    outs[n] = [np.asarray(m.predict({i: s})[o].convert("RGB"), dtype=np.float32) for s in smalls]
refs = [np.asarray(o, dtype=np.float32) for o in origs]
rg = np.mean([grad(r) for r in refs])
stats = {}
print(f"{'model':26} {'PSNR mean':>9} {'worst':>6} {'SSIM':>6} {'sharpness':>9} {'colour shift RGB'}")
for n, lst in outs.items():
    ps = [10 * np.log10(255 ** 2 / max(np.mean((a - r) ** 2), 1e-9)) for a, r in zip(lst, refs)]
    ss = np.mean([ssim(a, r) for a, r in zip(lst, refs)])
    sh = np.mean([grad(a) for a in lst]) / rg
    cs = np.round(np.mean([(a - r).mean((0, 1)) for a, r in zip(lst, refs)], axis=0), 2)
    stats[n] = ps
    print(f"{n:26} {np.mean(ps):9.2f} {np.min(ps):6.2f} {ss:6.3f} {sh:9.3f} {cs}")
pw = [np.mean([stats[n][k] for n in ("PiperSR-2x (256)",)]) - stats["Real-ESRGAN W8A8 (ours)"][k] for k in range(len(refs))]
print(f"PiperSR beats our W8A8 (PSNR) on {sum(d > 0 for d in pw)} of {len(pw)} crops")

# side by side: original | bicubic | Piper | ours, a 256x256 detail from the middle; worst-for-ours, median and best crops
order = np.argsort(stats["Real-ESRGAN W8A8 (ours)"])
for tag, k in (("worst", order[0]), ("median", order[len(order) // 2]), ("best", order[-1])):
    panels = [refs[k]] + [outs[n][k] for n in ("Bicubic", "PiperSR-2x (256)", "Real-ESRGAN W8A8 (ours)")]
    strip = np.concatenate([p[128:384, 128:384] for p in panels], axis=1)
    Image.fromarray(np.clip(strip, 0, 255).astype(np.uint8)).save(os.path.join(here, "out", f"piper_{tag}{'_q' + str(JPEG_Q) if JPEG_Q else ''}.png"))
    print(f"out/piper_{tag}{'_q' + str(JPEG_Q) if JPEG_Q else ''}.png: crop {k} (original | bicubic | PiperSR | Real-ESRGAN W8A8)")
