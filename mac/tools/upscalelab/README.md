# upscalelab

Throwaway test for AI upscaling of still images with Apple's VideoToolbox `VTFrameProcessor`:
`VTSuperResolutionScaler` (image input) and `VTLowLatencySuperResolutionScaler`, next to CoreGraphics `.high`
interpolation. Reports model-load time, first-frame time and steady-state time, and writes PNGs to compare.

    ./build.sh
    ./upscalelab --fit 960x540 --scale 2 ~/Pictures/photo.jpg    # shrink first, then upscale 2x
    ./upscalelab --runs 10 --out /tmp/up a.jpg b.png

Both scalers need **macOS 26.0+** (compiles with the 26 SDK; on older systems it only says so).
Limits from the headers: standard scaler image input at most 1920 wide x 1920 high; low-latency limits and scale
factors are queried at run time. Untested on macOS 26 so far (written on macOS 15.8).
