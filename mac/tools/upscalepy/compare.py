"""Compare upscalers on one picture crop: PyTorch (fp32) vs a Core ML package (e.g. the shipped model) -> PSNR and max error.
  pixi run python compare.py <picture> <model.mlpackage> [size]"""
import os, sys
import numpy as np
import torch
import coremltools as ct
from PIL import Image
from rrdbnet import load_x2plus

pic, pkg = sys.argv[1], os.path.expanduser(sys.argv[2])
size = int(sys.argv[3]) if len(sys.argv) > 3 else 512
img = Image.open(pic).convert("RGB")
w, h = img.size
crop = img.crop(((w - size) // 2, (h - size) // 2, (w - size) // 2 + size, (h - size) // 2 + size))

with torch.no_grad():
    x = torch.from_numpy(np.asarray(crop, dtype=np.float32) / 255).permute(2, 0, 1)[None]
    ref = (load_x2plus()(x).clamp(0, 1) * 255).round()[0].permute(1, 2, 0).numpy()

m = ct.models.MLModel(pkg, compute_units=ct.ComputeUnit.CPU_AND_NE)
out = np.asarray(m.predict({"image": crop})["upscaled"].convert("RGB"), dtype=np.float32)


def psnr(a, b):
    mse = np.mean((a - b) ** 2)
    return 99 if mse == 0 else 10 * np.log10(255 ** 2 / mse)


print(f"{pic} {size}px crop -> {out.shape[1]}x{out.shape[0]}")
print(f"PSNR coreml vs pytorch fp32: {psnr(out, ref):.2f} dB, max abs diff {np.abs(out - ref).max():.0f}, mean {np.abs(out - ref).mean():.3f}")
