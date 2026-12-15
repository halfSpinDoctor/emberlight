"""Export Real-ESRGAN x2plus as fixed-shape ONNX models for the benchmark.

    pixi run export            # 256x256
    pixi run python py/export.py 384 256

Writes to out/ (git-ignored): x2_<W>x<H>_fp32.onnx, x2_<W>x<H>_fp16.onnx (fp16 weights and maths, fp32 input and
output), and ref_in/ref_out_<W>x<H>.npy (a random picture and PyTorch's fp32 result, so the benchmark can report PSNR).
Needs weights/RealESRGAN_x2plus.pth (see README.md)."""
import sys
import warnings
from pathlib import Path

import numpy as np
import onnx
import torch
from onnxconverter_common import float16

from rrdbnet import load_x2plus

warnings.filterwarnings("ignore")  # onnxconverter_common warns about every tiny constant it rounds
W, H = (int(sys.argv[1]), int(sys.argv[2])) if len(sys.argv) >= 3 else (256, 256)
out = Path(__file__).parent.parent / "out"
out.mkdir(exist_ok=True)

net = load_x2plus()
x = torch.rand(1, 3, H, W)
with torch.no_grad():
    y = net(x)
np.save(out / f"ref_in_{W}x{H}.npy", x.numpy())
np.save(out / f"ref_out_{W}x{H}.npy", y.numpy())

p32 = out / f"x2_{W}x{H}_fp32.onnx"
# The legacy exporter: the new torch.export one needs onnxscript and is not needed here.
torch.onnx.export(net, x, str(p32), input_names=["input"], output_names=["output"], opset_version=17, dynamo=False)
m = onnx.load(str(p32))
print("operators used:", sorted({n.op_type for n in m.graph.node}))
onnx.save(float16.convert_float_to_float16(m, keep_io_types=True), str(out / f"x2_{W}x{H}_fp16.onnx"))
print("wrote", p32.name, "and the fp16 version in", out)
