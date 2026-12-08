"""How bad is the colour error of the W8A8 Real-ESRGAN, and where does it come from? (measurement only, no fixes)
  pixi run python colour_audit.py [--jpeg Q] [--dump DIR]
Uses the 32 held-out 512x512 crops, shrunk to 256x256 (optionally JPEG-compressed) and upscaled. Compares, in CIE Lab:
  fp16 vs original      the network's own drift (what quantization can't be blamed for)
  W8A8 vs fp16          drift added by 8-bit quantization
  W8A8 vs original      what the user sees
  bicubic vs original   noise floor (no colour drift, only lost detail)
Colour is separated from detail by also scoring blurred (sigma 4) copies: dE_lf. dE of 1 is barely visible, 2-3 is visible side by side.
--dump DIR writes the 256x256 inputs as PNG (to run them through the app and compare with Python)."""
import glob, io, os, random, sys
import numpy as np
import coremltools as ct
from PIL import Image
from scipy.ndimage import gaussian_filter

here = os.path.dirname(os.path.abspath(__file__))
args = sys.argv[1:]
JPEG_Q = int(args[args.index("--jpeg") + 1]) if "--jpeg" in args else 0
DUMP = args[args.index("--dump") + 1] if "--dump" in args else None


def load(p): return ct.models.MLModel(os.path.join(here, p), compute_units=ct.ComputeUnit.CPU_AND_NE)


fp16, w8 = load("out/x2_256.mlpackage"), load("out/x2_256_w8a8_br.mlpackage")
piper = load("piper/PiperSR_2x_256.mlpackage")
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
if DUMP:
    os.makedirs(DUMP, exist_ok=True)
    for i, s in enumerate(smalls): s.save(os.path.join(DUMP, f"small_{i:02d}.png"))


def arr(im): return np.asarray(im.convert("RGB"), dtype=np.float32)
def pred(m, i, o): return [arr(m.predict({i: s})[o]) for s in smalls]


def to_lab(a):
    c = a / 255.0
    lin = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    M = np.array([[0.4124564, 0.3575761, 0.1804375], [0.2126729, 0.7151522, 0.0721750], [0.0193339, 0.1191920, 0.9503041]])
    xyz = (lin @ M.T) / np.array([0.95047, 1.0, 1.08883])
    f = np.where(xyz > 216 / 24389, np.cbrt(xyz), (24389 / 27 * xyz + 16) / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], -1)


refs = [arr(o) for o in origs]
outs = {
    "bicubic": [arr(s.resize((512, 512), Image.BICUBIC)) for s in smalls],
    "fp16": pred(fp16, "image", "upscaled"),
    "W8A8": pred(w8, "image", "upscaled"),
    "PiperSR": pred(piper, "input_image", "output_image"),
}


def compare(a_list, b_list):
    """a = output, b = reference. Returns per-crop arrays."""
    rows = []
    for a, b in zip(a_list, b_list):
        la, lb = to_lab(a), to_lab(b)
        de = np.sqrt(((la - lb) ** 2).sum(-1))
        la4, lb4 = to_lab(gaussian_filter(a, (4, 4, 0))), to_lab(gaussian_filter(b, (4, 4, 0)))
        de_lf = np.sqrt(((la4 - lb4) ** 2).sum(-1))
        ca, cb = np.hypot(la[..., 1], la[..., 2]), np.hypot(lb[..., 1], lb[..., 2])
        sat = cb > 25   # clearly coloured pixels of the reference
        rows.append(dict(
            shift=(a - b).mean((0, 1)), dL=(la[..., 0] - lb[..., 0]).mean(),
            de=de.mean(), de_lf=de_lf.mean(), de_lf95=np.percentile(de_lf, 95),
            chroma=ca.mean() / max(cb.mean(), 1e-6),
            da=(la[..., 1] - lb[..., 1])[sat].mean() if sat.sum() > 200 else np.nan,
            db=(la[..., 2] - lb[..., 2])[sat].mean() if sat.sum() > 200 else np.nan,
            sat_frac=sat.mean()))
    return rows


def report(title, rows):
    g = lambda k: np.array([r[k] for r in rows])
    sh = np.array([r["shift"] for r in rows])
    print(f"\n{title}")
    print(f"  mean RGB shift {np.round(sh.mean(0), 2)}   per-crop spread (std) {np.round(sh.std(0), 2)}   worst crop |shift| {np.round(np.abs(sh).max(0), 2)}")
    print(f"  dL {g('dL').mean():+.2f} (std {g('dL').std():.2f})   chroma ratio mean {g('chroma').mean():.3f} (min {g('chroma').min():.3f}, max {g('chroma').max():.3f})")
    print(f"  on coloured pixels: da {np.nanmean(g('da')):+.2f}, db {np.nanmean(g('db')):+.2f}   (worst crop da {np.nanmax(np.abs(g('da'))):.2f}, db {np.nanmax(np.abs(g('db'))):.2f})")
    print(f"  dE all {g('de').mean():.2f}   dE colour-only (blurred) mean {g('de_lf').mean():.2f}, median {np.median(g('de_lf')):.2f}, worst crop {g('de_lf').max():.2f}, 95th-pct pixel avg {g('de_lf95').mean():.2f}")


print(f"{len(origs)} crops, 512 -> 256{f' -> JPEG q{JPEG_Q}' if JPEG_Q else ''} -> 2x")
report("bicubic vs original (noise floor)", compare(outs["bicubic"], refs))
report("fp16 Real-ESRGAN vs original   (the network's own drift)", compare(outs["fp16"], refs))
report("W8A8 vs fp16                    (added by quantization)", compare(outs["W8A8"], outs["fp16"]))
rows_w8 = compare(outs["W8A8"], refs)
report("W8A8 vs original                (what you see)", rows_w8)
report("PiperSR vs original             (for reference)", compare(outs["PiperSR"], refs))

print("\nworst 6 crops for W8A8 vs original, by colour-only dE:")
order = np.argsort([-r["de_lf"] for r in rows_w8])[:6]
fp_rows = compare(outs["fp16"], refs)
for k in order:
    r, f = rows_w8[k], fp_rows[k]
    print(f"  crop {k:2d}: W8A8 dE_lf {r['de_lf']:.2f} (fp16 {f['de_lf']:.2f})  RGB shift {np.round(r['shift'], 1)}  chroma x{r['chroma']:.3f} (fp16 x{f['chroma']:.3f})  da {r['da']:+.1f} db {r['db']:+.1f}")
