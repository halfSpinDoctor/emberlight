# upscale-bench

Throwaway benchmark for **real-time AI upscaling on Windows** (the Windows counterpart of the Mac's Core ML upscaler).
Nothing here is part of the app. It answers one question before any app code is written: *which way of running a
Real-ESRGAN-class model is fast enough on which GPU/NPU, without breaking the project's "fully managed, no native code" rule
(or, if it must, at what price).* Written 2026-12-08.

## Goal
The Mac build upscales slides in the slideshow with Real-ESRGAN `x2plus` on the Neural Engine (W8A8 int8, four fixed tile shapes,
about 21 ms per 256x256 tile, 316-340 ms per input megapixel). Windows should get the same feature, working on "any computer with a
somewhat modern GPU"; machines with no GPU acceleration need not be supported. The Mac design (see `mac/Emberlight.Mac/Imaging/` and
`Slideshow/` on the `mac` branch, and `mac/tools/upscalepy/README.md`) is mostly platform neutral and would move to Core with tests, like
the beat tracker did: `UpscalePlan` (when to upscale, tile choice, look-ahead), `UpscaleCache`/`SizeBudgetLru`, a priority-queue service,
`ColourMatch` (back-projection colour fix), "fade" vs "wait" modes, a `Y` indicator, a Preferences > Upscaling tab. Only the model runner
is platform specific, so the plan is an `IImageUpscaler` seam in Core with a Windows backend behind it. The W8A8 quantization was tuned for the
Neural Engine and does not carry over; Windows needs its own (fp16 first).

## Project rules that constrain the choice (CLAUDE.md)
No NuGet unless there is a strong reason (the WASAPI beat capture was hand-written COM interop for this reason), no native code or C library wrappers,
decisions in Core and thin UI, CC BY-NC-SA licence (keep attribution; model licences must be compatible: Real-ESRGAN is BSD-3-Clause, PiperSR-2x is
Apache-2.0). `PublishSingleFile` builds are used for releases, and ONNX Runtime's native DLLs have not been tried with that.

## What is here
    pixi.toml, pixi.lock   Python 3.12 + torch (CPU) + onnx + onnxconverter-common + numpy, to export the model
    py/rrdbnet.py          RRDBNet written out (copied from mac/tools/upscalepy; no basicsr); loads the official checkpoint
    py/export.py           weights -> out/x2_<W>x<H>_fp32.onnx, _fp16.onnx (fp16 inside, fp32 input/output), ref_in/ref_out .npy
    bench/Bench.cs         the benchmark: loads a model, runs a tile N times, prints first-run and median ms, ms per input MP, PSNR vs PyTorch
    bench/DirectMl/        project using Microsoft.ML.OnnxRuntime.DirectML 1.24.4     (providers: cpu, dml)
    bench/OpenVino/        project using Intel.ML.OnnxRuntime.OpenVino 1.24.1          (providers: cpu, ov with device NPU/GPU/CPU)
    bench/Cuda/            project using Microsoft.ML.OnnxRuntime.Gpu 1.24.4           (providers: cpu, cuda, trt). NOT YET BUILT OR RUN.
Git-ignored (recreate them): `.pixi/`, `weights/`, `out/`, `bin/`, `obj/`.
The three projects share `bench/Bench.cs` and must stay separate because the packages each bring their own `onnxruntime.dll`.

## Setup
1. `pixi install` in this folder.
2. Put the official weights at `weights/RealESRGAN_x2plus.pth` (67,061,725 bytes, sha256 starts `49fafd45f8fd7aa8`, BSD-3-Clause):
   https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.1/RealESRGAN_x2plus.pth
3. `pixi run export` (256x256), or `pixi run python py/export.py 384 256` for another tile shape. Prints the ONNX operators used.
4. Build and run, for example:

        dotnet build bench/DirectMl -c Release
        bench/DirectMl/bin/Release/net10.0/BenchDirectMl.exe out/x2_256x256_fp16.onnx dml 0 10 out/ref_in_256x256.npy out/ref_out_256x256.npy

   Arguments: model, provider, device (GPU index for dml/cuda/trt; NPU/GPU/CPU for ov), iterations, then the two reference files for the PSNR line.
   On a machine with an iGPU and a discrete GPU, DirectML device 0 may be either: try 0 and 1 and check Task Manager's GPU graphs.
   Session creation is slow the first time (DirectML 9-10 s, OpenVINO NPU 28 s; OpenVINO's `cache_dir` option would fix the NPU one).

## Results so far (Intel Core Ultra 7 165U laptop, Windows 11, 256x256 tile, Real-ESRGAN x2plus)
| Backend | Precision | ms per tile (median) | Output vs PyTorch fp32 |
|---|---|---|---|
| ONNX Runtime CPU | fp32 | 3,221 | identical |
| DirectML (iGPU) | fp32 | 663 | 78.5 dB |
| DirectML (iGPU) | fp16 | 433 (a later run: 530) | 57.7 dB, worst pixel 2.3/255 |
| OpenVINO CPU | fp16 | 2,734 | 72.6 dB |
| OpenVINO iGPU | fp16 | 233 | 49.6 dB, worst pixel 4.4/255 |
| OpenVINO NPU | fp16 | 215 (a later run: 161) | 71.4 dB, worst pixel 0.3/255 |
Run-to-run variation is large (the NPU went from 215 to 161 ms between two runs), so treat these as rough. For comparison the Mac's W8A8 model takes
about 21 ms per tile. A 1600x1200 photo needs roughly 35 overlapping 256 px tiles: 6-8 s on the NPU, 15 s on the iGPU with DirectML. That is usable only with look-ahead
and a "wait" mode, not for fast slideshows. The user's judgement after seeing this: the Intel iGPU/NPU is probably not powerful enough to be worth pursuing, so the next test is a
discrete GPU. **Next: run all of the above on the RTX 3080 machine** (Windows 10 22H2, driver 621.24): DirectML (`dml`, try device 0 and 1), then `bench/Cuda` (`cuda`, then `trt`; needs
CUDA/cuDNN runtime libraries, which the `.Gpu` package does not include, so expect some setup), at 256x256 and 384x384, fp32 and fp16. The 3080 supports Windows ML's TensorRT-for-RTX provider too (needs
Windows 11 24H2+, so not this Windows 10 machine).

The graph is small: it only uses Add, Concat, Conv, LeakyRelu, Mul, Reshape, Resize and Transpose (opset 17). That matters for any hand-written DirectML route and for converting
smaller models.

## Results on the RTX 3080 (Windows 10 22H2, driver 621.24, 2026-12-08; Real-ESRGAN x2plus, median ms per tile)
| Backend | Precision | 256x256 | 384x384 | Output vs PyTorch fp32 |
|---|---|---|---|---|
| DirectML (device 0) | fp32 | 33.1 | 74.3 | identical |
| DirectML (device 0) | fp16 | **22.5** (343 ms/MP) | **46.7** (317 ms/MP) | 61.5 dB, worst pixel 1.1/255 |
| CUDA EP | fp32 | 60.7 | 125.8 | 85 dB |
| CUDA EP | fp16 | 46.0 | 80.7 | 67.9 dB, worst pixel 0.4/255 |
| TensorRT EP (TRT 10) | fp32 | 35.5 | | identical |
| TensorRT EP (TRT 10) | fp16 | **19.6** (299 ms/MP) | **39.4** (267 ms/MP) | 62.9 dB, worst pixel 1.0/255 |
DirectML fp16 on the 3080 matches the Mac's 21 ms per tile and is about 10x the Intel iGPU. The CUDA EP with default options is slower than DirectML (probably cuDNN algorithm search
and layout; not tuned). TensorRT fp16 is about 13-16% faster than DirectML fp16, but building the engine takes 27-54 s per model/shape (cache it with the trt_engine_cache options), it is NVIDIA only and needs ~1 GB of TensorRT DLLs: not worth it over DirectML. A 1600x1200 photo (~35 tiles at 256) takes roughly 0.8 s with DirectML fp16. Session creation 1.5 s (DirectML), 0.5 s (CUDA, first run ~1 s).
Setup notes: this machine had only the .NET 8 SDK (installed 10.0.405 with winget). **On Windows 10 ONNX Runtime's DirectML EP failed (887A0004) because it loaded the old System32 `DirectML.dll`
(1.0.200713); copying `DirectML.dll` 1.15.4 (x64, from the `microsoft.ai.directml` NuGet package) next to the exe fixed it, so an app build must ship that DLL.** The CUDA runs need CUDA 12 + cuDNN 9 DLLs,
which `cuda-libs/pixi.toml` installs (it also installs TensorRT 10 from the `tensorrt-cu12-libs` PyPI wheel, pinned ==10.*: ORT 1.24 needs `nvinfer_10.dll`, and conda-forge only has TensorRT built for CUDA 13; put `.pixi/envs/default/Lib/site-packages/tensorrt_libs` on PATH too) (`cd cuda-libs; pixi install`, ~1.7 GB, then put `cuda-libs/.pixi/envs/default/Library/bin` on PATH). Only one adapter exists here, so the iGPU+dGPU question is still open.
## Research findings (online, 2026-12-08)
- **Windows ML** (Windows App SDK) is Microsoft's recommended ONNX path now; DirectML is in sustained engineering (supported, no new features). Windows ML's vendor execution providers
  (OpenVINO, TensorRT-for-RTX on RTX 30+, AMD, Qualcomm) need Windows 11 24H2+ and download at runtime; about 41 MB added when self-contained; works for unpackaged apps. Not verified: whether its OpenVINO
  provider covers Core Ultra Series 1; whether it needs internet.
- **Intel NPU** needs fixed input shapes (as the Mac's Neural Engine models do). Intel's own BSRGAN example reaches about 5 fps on the NPU (no resolution given).
- **Not suitable:** Microsoft's video super resolution API (experimental, video oriented, face-biased default, warns against use where fidelity matters); NVIDIA RTX Video SDK (native C++, no C# binding);
  XeSS / FSR / DirectSR (game upscalers needing motion vectors); Anime4K-style shaders (anime-trained, weak on photos).
- **Options still untested** that fit "no NuGet": the in-box legacy `Windows.AI.MachineLearning` WinRT API (loads ONNX through DirectML with no package; need to check it still works and which opsets it supports),
  and hand-written DirectML via COM interop, as with WASAPI (the graph above is small enough to build by hand, weights from our own file; real but bounded work).
  Other: ncnn-vulkan / Real-ESRGAN-ncnn-vulkan as an external exe (portable, but native code and file in/file out).
- **Other models** (untested; check licences): SPAN x2 (small and fast), PiperSR-2x (Apache-2.0, 453K parameters, fastest in the Mac tests but sharpens JPEG artefacts; needs ONNX conversion),
  SRVGGNetCompact (~2 MB; no faster per pixel than x2plus in the Mac tests). A much smaller model is the other way to close the speed gap on weak hardware.

## Open questions
- 3080 numbers (DirectML vs CUDA vs TensorRT; fp16; tile sizes; two tiles in flight at once).
- Whether the iGPU and NPU together (two sessions, alternating tiles) roughly doubles Intel throughput.
- ~~Does ONNX Runtime's native DLL set survive `PublishSingleFile`?~~ Yes (checked 2026-12-08 in the App: framework-dependent single file is 37.7 MB and upscaled a picture). Still open: does ONNX Runtime pick the right GPU on laptops with iGPU + dGPU?
- Quality at fp16 on real photos (so far only random-noise input vs PyTorch); an int8 model for GPUs would need calibration like the Mac's.
- Decided 2026-12-08: ONNX Runtime + DirectML fp16, now implemented in the App (see CLAUDE.md "AI upscaling"). Old question: NuGet package behind `IImageUpscaler` (ONNX Runtime + DirectML is the simplest broad option) vs one of the no-NuGet routes. Needs a decision from the user (the CLAUDE.md rule says only for a strong reason).

## Status of the repo
Nothing in `src/`, `tests/` or the packaging has changed for upscaling; v0.3.0 (version bump in the App `.csproj` and the `.iss`, `CHANGELOG.md` section) is waiting for this feature.
