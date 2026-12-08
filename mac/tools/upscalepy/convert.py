"""Convert RealESRGAN_x2plus to Core ML like the shipped model (image in, image out, fp16 ML program, macOS 15).
  pixi run python convert.py 512            fixed 512x512 input (-> out/x2_512.mlpackage)
  pixi run python convert.py 384x640        fixed width x height
  pixi run python convert.py 256-1024       flexible range (runs ~15x slower: falls off the Neural Engine; kept for the record)
  pixi run python convert.py enum:256x256,384x256,...   a set of allowed WxH shapes (first is the default)
Input pixels are scaled by 1/255 inside the model, the output is clamped and scaled back to 0..255."""
import sys
from pathlib import Path

import coremltools as ct
import torch

from rrdbnet import load_x2plus


class Wrapped(torch.nn.Module):
    def __init__(self, net):
        super().__init__()
        self.net = net

    def forward(self, x):
        return (self.net(x).clamp(0, 1) * 255.0)


def convert(spec: str, out_dir=Path(__file__).parent / "out"):
    net = Wrapped(load_x2plus()).eval()
    if spec.startswith("enum:"):
        shapes = [tuple(int(v) for v in t.split("x")) for t in spec[5:].split(",")]
        w, h = shapes[0]
        shape = ct.EnumeratedShapes(shapes=[(1, 3, sh, sw) for sw, sh in shapes], default=(1, 3, h, w))
        name = "x2_enum" + str(len(shapes)) + ("sq" if all(a == b for a, b in shapes) else "")
    elif "-" in spec:
        lo, hi = (int(v) for v in spec.split("-"))
        mid = 512 if lo <= 512 <= hi else lo
        shape = ct.EnumeratedShapes if False else ct.Shape(shape=(1, 3, ct.RangeDim(lo, hi, default=mid), ct.RangeDim(lo, hi, default=mid)))
        h = w = mid
        name = f"x2_{lo}-{hi}"
    else:
        w, h = (int(v) for v in spec.split("x")) if "x" in spec else (int(spec), int(spec))
        shape = ct.Shape(shape=(1, 3, h, w))
        name = f"x2_{w}" if w == h else f"x2_{w}x{h}"
    traced = torch.jit.trace(net, torch.rand(1, 3, h, w))
    model = ct.convert(traced, inputs=[ct.ImageType(name="image", shape=shape, scale=1 / 255.0, color_layout=ct.colorlayout.RGB)],
                       outputs=[ct.ImageType(name="upscaled", color_layout=ct.colorlayout.RGB)],
                       convert_to="mlprogram", compute_precision=ct.precision.FLOAT16, minimum_deployment_target=ct.target.macOS15)
    path = out_dir / f"{name}.mlpackage"
    model.save(str(path))
    print("saved", path)
    return path


if __name__ == "__main__":
    for s in sys.argv[1:] or ["512"]:
        convert(s)
