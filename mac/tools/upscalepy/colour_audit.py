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
from colour_lib import to_lab, compare, report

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


refs = [arr(o) for o in origs]
outs = {
    "bicubic": [arr(s.resize((512, 512), Image.BICUBIC)) for s in smalls],
    "fp16": pred(fp16, "image", "upscaled"),
    "W8A8": pred(w8, "image", "upscaled"),
    "PiperSR": pred(piper, "input_image", "output_image"),
}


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
