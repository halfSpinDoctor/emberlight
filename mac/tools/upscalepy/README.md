# upscalepy

Python environment (pixi) for re-converting the upscaling model to Core ML with **other input sizes** and for trying
**W8A8 quantization** (int8 weights and activations, which M4's Neural Engine runs faster than fp16, per Apple's coremltools
guide). The shipped model, `RealESRGANx2.mlpackage` (Real-ESRGAN `RealESRGAN_x2plus`, converted by hujaber), only accepts a
512 x 512 image, so every picture is cut into 512 px windows and the model processes 1.3-2.2x more pixels than the picture has.
Nothing here is part of the app; it makes the model files the app loads from `~/Library/Application Support/Emberlight/Models/`.

    cd mac/tools/upscalepy
    pixi install          # first time: ~600 MB (PyTorch, coremltools)
    pixi run check        # converts a tiny net, runs it, quantizes it (int8 weights and activations); expect "environment OK"

- **python 3.12, torch 2.7.0, coremltools 9.0** (from PyPI; the conda-forge PyTorch is much newer than coremltools 9.0 was tested with).
- `scipy` and `pillow` are for comparing outputs; `check_env.py` is the smoke test, `inspect_weights.py` lists what is in the checkpoint.
- numpy, scipy and pillow are PyPI wheels on purpose: the conda-forge ones pull in a second OpenMP runtime that crashes PyTorch ("OMP: Error #15").
- coremltools skips weights under 2048 elements when quantizing unless `weight_threshold=0` is set (the smoke test shows it).
- Git-ignored: `.pixi/`, `weights/` (the official `RealESRGAN_x2plus.pth`, 64 MB, downloaded 2026-12-07 from github.com/xinntao/Real-ESRGAN/releases/tag/v0.2.1, BSD-3-Clause; sha256 `49fafd45...66abb`),
  `out/` and any `.mlpackage`.

Plan: (1) write the RRDBNet architecture here (no basicsr dependency) and load the official weights; check it against the
shipped model; (2) convert at other sizes (fixed 256/384/640/768..., and a flexible range) and time them per pixel with
`../coremllab`; (3) quantize each to W8A8 with calibration images and compare speed and quality (PSNR against the fp16 output).

What the checkpoint says (`pixi run python inspect_weights.py`): 16.7 M parameters, 23 RRDB blocks, 64 features; `conv_first` takes 12
channels, i.e. the network `pixel_unshuffle`s the picture by 2 first, so the whole body runs at half resolution and the two `conv_up`
layers bring it back up (which is why this x2 model is about 4x cheaper per pixel than the x4 one).

## Results so far (M4, `CPUAndNeuralEngine`, fp16 unless noted; `../coremllab/bench`)
- `rrdbnet.py` reproduces the shipped model: 59.5 dB vs the shipped Core ML output, max difference 1/255.
- Cost per input megapixel is flat across fixed sizes (256: 658 ms, 384: 636, 512: 634, 768: 648). A bigger input size only helps by
  wasting fewer pixels in the tiling, not by being faster per pixel.
- int8 weights only (`_w8`): no speed gain (43.7 vs 43.6 ms at 256).
- W8A8 (`_w8a8`, 30 calibration crops, ~22 min to calibrate): 20.7 ms at 256 = 316 ms/MP, **2.0x faster**, on the ANE (CPU-only run is 1.6 s, so it
  is not a fallback). Quality: 34 dB (madison-downtown) and 22.6 dB (cat.jpg) vs fp32; the cat crop shows washed-out saturated colours
  (`out/cat_compare.png`: bicubic | fp16 | w8 | w8a8). Needs better calibration or fp16 for the sensitive layers before use.

## Round 2: family-photo calibration, edge layers, and tile shapes
Calibration: 32 crops (one per picture) from `photos/calib_*.jpg`; scoring: 32 crops from 16 other pictures (`photos/heldout_*.jpg`), both made by
`sample_photos.py` from a personal photo library, shrunk to a 900-1600 px long edge (what the slideshow would upscale). `photos/` is git-ignored.
| 256 model | ms / MP | PSNR vs fp16 (mean / worst) |
|---|---|---|
| fp16 | 640 | reference |
| W8A8, all activations int8 | 318 | 33.7 / 28.0 dB |
| W8A8, first conv + last four convs kept fp16 (`--keep-edges`) | 348 | 34.1 / 28.7 dB |
The old Pictures-folder calibration scored 33.7 / 26.3 on the same held-out crops, so the family photos were never the problem: the painting (`cat.jpg`) is the hard case
(23.8 dB all-int8, 25.9 with edges kept). Keeping the edge layers costs 10% speed for +0.4 dB: not worth it.
Tile shapes: a flexible `RangeDim` model falls off the ANE (~9,000 ms/MP, 15x slower). `EnumeratedShapes` (`convert.py enum:...`) stays on it:
`x2_enum7` runs every shape at 655-660 ms/MP, first call 48-184 ms. `plan_waste.py`: mean model work per picture pixel is 1.64 with 512 tiles only,
1.31 with 256/384/512 squares, 1.28 with `enum7`, 1.18 with all 256..512 shapes in steps of 64.

## Round 3: the four shapes that ship (2026-12-08)
Fixed models for 256x256, 384x384, 384x256, 256x384 (`convert.py WxH`), each quantized with `quantize.py ... --calib 32 --bright --tag _br`
(calibration: 32 crops from 32 family photos, every other one the brightest of 8 random crops). An enumerated-shape W8A8 model never finished loading and a 512 one
doesn't fit a 16 GB Mac's memory for calibration, so there is one package per shape, installed as `RealESRGANx2-W8A8-<W>x<H>.mlpackage`.
| shape | ms / MP | PSNR vs fp16, held out: mean / worst (plain random calibration in brackets) |
|---|---|---|
| 256x256 | 327 | 34.5 / 27.9 (33.7 / 28.0) |
| 384x384 | 338 | 33.0 / 28.9 (31.6 / 25.3) |
| 384x256 | 312 | 32.7 / 27.7 (27.1 / 18.4) |
| 256x384 | 316 | 32.4 / 18.6 (27.3 / 18.3) |
Work per picture pixel with these four shapes: 1.31 (512 only: 1.64; `plan_waste.py`). 256x384 still has one bad held-out crop (18.6 dB).

## Round 4: PiperSR-2x (ModelPiper, Apache 2.0, 453K parameters) vs our W8A8 Real-ESRGAN

Packages from huggingface.co/ModelPiper/PiperSR-2x go in `piper/` (gitignored with the rest of `*.mlpackage`); `piper_compare.py` runs the test.

Speed (`coremllab/bench`, steady state, Neural Engine): PiperSR 256x256 5.6 ms (85 ms per input megapixel); our W8A8 256x256 20.7 ms (316);
fp16 Real-ESRGAN 40.6 ms (620). PiperSR is about 3.7x faster than W8A8, and its input is fixed at 256x256 (or 128x128), the same tiling story.

Quality, 32 held-out 512x512 crops shrunk to 256x256 and scaled back up, scored against the original (a task PiperSR is trained for;
Real-ESRGAN was trained on degraded input and adds detail, so PSNR/SSIM favour PiperSR):

| model | PSNR mean / worst | SSIM | sharpness vs original |
|---|---|---|---|
| bicubic | 32.4 / 21.4 | 0.923 | 0.63 |
| PiperSR-2x | 34.6 / 21.9 | 0.947 | 0.83 |
| Real-ESRGAN fp16 | 28.7 / 19.7 | 0.870 | 0.83 |
| Real-ESRGAN W8A8 (ours) | 27.7 / 19.6 | 0.837 | 0.89 |

PiperSR beats our W8A8 on PSNR on all 32 crops. By eye (`out/piper_*.png`): PiperSR looks like a clean, slightly sharper bicubic with
some ringing on fine texture; Real-ESRGAN gives crisper, higher-contrast edges on objects and cloth but smooths natural texture (sand, grass)
into a painterly look and shifts colour slightly (W8A8: R -1.6, B +1.0 levels on average).

Round 4b, JPEG inputs (`piper_compare.py --jpeg Q`; the small input is re-compressed before upscaling; images `out/piper_*_q50.png`): PSNR
against the original, bicubic / PiperSR / Real-ESRGAN W8A8 = 29.8 / 29.6 / 27.4 at quality 75 and 28.6 / 28.1 / 27.0 at quality 50. PiperSR drops
from 2.2 dB above bicubic (clean input) to below it, and by eye it sharpens blocking and mosquito noise around edges; Real-ESRGAN (trained with JPEG
degradation) smooths them. The user saw the same in the slideshow (2026-12-07). PSNR hides this: Real-ESRGAN loses points for its colour shift
and invented detail, not for artifacts.

## Colour audit (2026-12-07, `colour_audit.py`; measurement only)

32 held-out crops, 512 -> 256 -> 2x, CIE Lab. "dE colour-only" is dE between Gaussian-blurred (sigma 4) copies, so it ignores detail.
(Clean input; JPEG q75 gives almost the same numbers.)

| comparison | mean RGB shift | chroma ratio (mean / min) | dE colour-only mean / worst crop |
|---|---|---|---|
| bicubic vs original (floor) | 0, 0, 0 | 0.999 / 0.996 | 0.06 / 0.07 |
| fp16 vs original (network's own drift) | -0.5, +0.1, +0.5 | 0.967 / 0.880 | 1.33 / 2.42 |
| W8A8 vs fp16 (quantization) | -1.1, -0.3, +0.5 | 0.980 / 0.886 | 1.08 / 4.12 |
| W8A8 vs original (what you see) | -1.6, -0.2, +1.0 | 0.948 / 0.866 | 1.87 / 4.57 |
| PiperSR vs original | 0.05, 0.18, 0.06 | 0.999 / 0.996 | 0.19 / 0.27 |

Findings: the error is mostly **desaturation plus a shift away from yellow** (on coloured pixels da -0.5, db -1.3; chroma 5% low on average, 13% in the worst
crops), not a global tint. It varies a lot per crop (RGB shift std 1.6-2.0; worst crop 5.8 / 3.5 / 6.6 levels). Roughly half comes from the network itself (fp16)
and half from quantization; quantization hurts the worst crops most (crop 15: fp16 dE 0.93 -> W8A8 4.57). The app's pipeline adds nothing: the app's output
for the same 256x256 tiles is bit-identical to Python's. Not checked: Display P3 sources (the sampled test photos lost their profiles).

## Colour fix: back-projection (2026-12-07, `colour_fix_proto.py`; in the app as `Imaging/ColourMatch.cs`)

The correction is not a constant (one fitted per-channel offset changes almost nothing: dE 1.87 -> 1.72), so it has to follow the picture.
Back-projection adds (original - 2x2 average of the result), blurred and enlarged, to the result. W8A8, 32 held-out crops, clean input, scored against the
original (mean RGB shift, chroma ratio, colour-only dE mean / worst crop, PSNR, sharpness):

| fix | RGB shift | chroma | dE mean / worst | PSNR | sharp |
|---|---|---|---|---|---|
| none | -1.62 -0.23 +1.01 | 0.948 | 1.87 / 4.57 | 27.74 | 0.891 |
| constant offset | 0 0 0 | 0.988 | 1.72 / 4.29 | 27.79 | 0.890 |
| exact (no blur) | 0 0 0 | 1.003 | 0.09 / 0.12 | 31.02 | 0.915 |
| blur 2 source px | 0 0 0 | 1.006 | 0.31 / 0.41 | 28.70 | 0.892 |
| **half-size field, blur 1 (shipped)** | 0 0 0 | 1.006 | 0.35 / 0.46 | 28.67 | 0.892 |

"Exact" scores best but looks soft and ghosted by eye (it also pulls the input's JPEG noise back); 2-4 source pixels of blur all look clean and correct the
pacifier crop's pink and the yellow toy's dullness. With JPEG inputs the floor is the input's own colour error (bicubic scores 1.1): q75 W8A8 2.03 / 4.65 -> 1.01 / 1.27.
The shipped version averages the correction over 2x2 blocks, blurs that half-size field (sigma 1 block) and enlarges it 4x directly into the output: a quarter of the work,
the same accuracy, and the C# result equals the Python one to byte rounding. Cost in a Release build is within timing noise (about 2%, 15-20 ms on 1080p / 2000x1500 pictures).
Applied to Real-ESRGAN only (PiperSR has no colour drift: dE 0.19); setting `UpscaleMatchColour`, Preferences > Upscaling > Model.
