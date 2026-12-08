"""Lists what is in the Real-ESRGAN checkpoint: the shapes that fix the architecture (channels, blocks, scale)."""
import re
import sys

import torch

path = sys.argv[1] if len(sys.argv) > 1 else "weights/RealESRGAN_x2plus.pth"
ckpt = torch.load(path, map_location="cpu", weights_only=True)   # weights_only: a plain tensor file, never unpickle code
print("top-level keys:", list(ckpt.keys()))
state = ckpt.get("params_ema") or ckpt.get("params") or ckpt
print(f"{len(state)} tensors, {sum(t.numel() for t in state.values()) / 1e6:.2f} M parameters")
blocks = sorted({int(m.group(1)) for k in state if (m := re.match(r"body\.(\d+)\.", k))})
print("RRDB blocks:", len(blocks))
for key in ("conv_first.weight", "body.0.rdb1.conv1.weight", "body.0.rdb1.conv5.weight", "conv_body.weight",
            "conv_up1.weight", "conv_up2.weight", "conv_hr.weight", "conv_last.weight"):
    if key in state:
        print(f"  {key:28s} {tuple(state[key].shape)}")
print("other top-level modules:", sorted({k.split('.')[0] for k in state}))
