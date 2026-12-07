# coremllab

Throwaway test for Core ML Real-ESRGAN upscaling of still images (runs on macOS 15; no macOS 26 needed).
Tiles the image through the model (overlapping tiles, centres kept), times each compute unit and writes PNGs
next to CoreGraphics `.high` interpolation.

    ./build.sh   # or: swiftc -O -o coremllab main.swift
    ./coremllab --model RealESRGANx2.mlpackage --scale 2 --fit 1280x720 --out /tmp/out ~/Pictures/a.jpg

Models (not in the repo; downloaded to the scratchpad on 2026-12-07):
- `RealESRGAN-x4plus.mlpackage` from huggingface.co/VincentGOURBIN/RealESRGAN-CoreML (BSD-3-Clause), 256 px tile in, 4x.
- `RealESRGANx2.mlpackage` from huggingface.co/hujaber/mixme-photoedit-models (Apache-2.0), 512 px tile in, 2x.

First results (M4, macOS 15.8, 1280x720 -> 2560x1440): x2 on the Neural Engine ~950 ms (157 ms per 512 tile),
x4plus ~5.5 s; GPU 3.7 s / 16.7 s; CPU far slower. First-ever Neural Engine load ~2 s.
