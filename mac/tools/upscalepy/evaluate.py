"""Score quantized models against the fp16 model on held-out pictures (photos/heldout_*.jpg, never used for calibration).
  pixi run python evaluate.py out/x2_256.mlpackage out/x2_256_w8a8_all.mlpackage out/x2_256_w8a8_edge.mlpackage
The first package is the reference. Prints mean / worst PSNR over 2 fixed crops per picture, mean absolute error, and the mean
colour shift (output minus reference per channel; clipped saturation shows up here) and the mean saturation ratio."""
import glob, os, random, sys
import numpy as np
import coremltools as ct
from PIL import Image

args = sys.argv[1:]
size_arg = None
if "--size" in args:
    v = args[args.index("--size") + 1]; size_arg = tuple(int(t) for t in v.split("x")) if "x" in v else (int(v), int(v))
    del args[args.index("--size"):args.index("--size") + 2]
pkgs = args
models = [ct.models.MLModel(p, compute_units=ct.ComputeUnit.CPU_AND_NE) for p in pkgs]
c = models[0].get_spec().description.input[0].type.imageType
w, h = size_arg or (c.width, c.height)
random.seed(3)
crops = []
for p in sorted(glob.glob(os.path.join(os.path.dirname(__file__), "photos", "heldout_*.jpg"))):
    im = Image.open(p).convert("RGB")
    for _ in range(2):
        x, y = random.randint(0, im.width - w), random.randint(0, im.height - h)
        crops.append(im.crop((x, y, x + w, y + h)))
print(f"{len(crops)} held-out crops of {w}x{h}")


def run(m):
    return [np.asarray(m.predict({"image": cr})["upscaled"].convert("RGB"), dtype=np.float32) for cr in crops]


def sat(a):
    mx, mn = a.max(-1), a.min(-1)
    return float(np.mean((mx - mn) / np.maximum(mx, 1)))


ref = run(models[0])
print(f"reference {os.path.basename(pkgs[0])}")
for p, m in zip(pkgs[1:], models[1:]):
    out = run(m)
    ps = [10 * np.log10(255 ** 2 / max(np.mean((a - b) ** 2), 1e-9)) for a, b in zip(out, ref)]
    mae = np.mean([np.abs(a - b).mean() for a, b in zip(out, ref)])
    shift = np.mean([(a - b).mean((0, 1)) for a, b in zip(out, ref)], axis=0)
    sr = np.mean([sat(a) for a in out]) / np.mean([sat(b) for b in ref])
    print(f"{os.path.basename(p)}: PSNR mean {np.mean(ps):.2f} dB, worst {np.min(ps):.2f}, MAE {mae:.2f}, colour shift RGB {np.round(shift, 2)}, saturation x{sr:.3f}")
