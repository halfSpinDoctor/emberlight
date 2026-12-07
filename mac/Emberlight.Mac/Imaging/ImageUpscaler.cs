using CoreGraphics;
using CoreML;
using CoreVideo;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Emberlight.Mac;

/// <summary>
/// AI upscaling of a still picture by 2x with a Core ML Real-ESRGAN model (RealESRGANx2: a 512 x 512 BGRA image in,
/// 1024 x 1024 out), run on the Neural Engine (<c>CPUAndNeuralEngine</c>; measured about 4x faster than the GPU and 7x
/// faster than the CPU on an M4: ~160 ms per tile). The model only takes one fixed size, so the picture is cut into
/// tiles that overlap by a margin (<see cref="UpscalePlan.Tiles"/>), each tile is run, and the middles are put back together.
///
/// The model file isn't in the repository: put it at <see cref="AppPaths.UpscaleModelPath"/>. It is compiled
/// (Core ML's own compiler) the first time and the compiled copy kept beside it. One call at a time (the Neural
/// Engine is one device): callers serialise through <see cref="UpscaleService"/>.
/// </summary>
internal sealed class ImageUpscaler
{
    public const int Tile = 512, Factor = 2;
    /// <summary>Picture around every kept pixel inside its tile, in source pixels (Real-ESRGAN's own tiling uses 10); the
    /// layout adds more when the picture's size leaves room (<see cref="UpscalePlan.Axis"/>).</summary>
    public const int MinMargin = 8;

    private MLModel? _model;
    private readonly object _loadLock = new();
    private CVPixelBuffer? _input;

    public bool ModelAvailable => Directory.Exists(AppPaths.UpscaleModelPath) || Directory.Exists(AppPaths.UpscaleCompiledModelPath);
    public string? LoadError { get; private set; }
    /// <summary>Milliseconds the last model load (including compiling it the first time) took.</summary>
    public double LastLoadMs { get; private set; }
    /// <summary>Where the last <see cref="Upscale"/> spent its time (ms): reading the pixels, filling the model's inputs,
    /// the model itself, copying its outputs, and making the result picture.</summary>
    public (double Read, double Fill, double Predict, double Copy, double Make) LastBreakdown { get; private set; }

    private MLModel? GetModel()
    {
        lock (_loadLock)
        {
            if (_model != null) return _model;
            try
            {
                var sw = Stopwatch.StartNew();
                string compiled = AppPaths.UpscaleCompiledModelPath;
                bool stale = !Directory.Exists(compiled) ||
                             (Directory.Exists(AppPaths.UpscaleModelPath) &&
                              Directory.GetLastWriteTimeUtc(AppPaths.UpscaleModelPath) > Directory.GetLastWriteTimeUtc(compiled));
                if (stale)
                {
                    var tmp = MLModel.CompileModel(NSUrl.FromFilename(AppPaths.UpscaleModelPath), out NSError? cerr);
                    if (tmp == null) { LoadError = "compile failed: " + cerr?.LocalizedDescription; return null; }
                    if (Directory.Exists(compiled)) Directory.Delete(compiled, true);
                    Directory.Move(tmp.Path!, compiled);
                }
                var config = new MLModelConfiguration { ComputeUnits = MLComputeUnits.CPUAndNeuralEngine };
                _model = MLModel.Create(NSUrl.FromFilename(compiled), config, out NSError? err);
                if (_model == null) LoadError = "load failed: " + err?.LocalizedDescription;
                LastLoadMs = sw.Elapsed.TotalMilliseconds;
                return _model;
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                return null;
            }
        }
    }

    private readonly object _runLock = new();

    /// <summary>Loads the model and runs one throwaway tile, so the first real picture doesn't pay for loading it and for the
    /// Neural Engine setting itself up (seconds). Safe to call from any thread, once or repeatedly.</summary>
    public void WarmUp()
    {
        var rgba = new byte[64 * 64 * 4];
        using var tiny = MakeImage(rgba, 64, 64);
        using var result = Upscale(tiny, out int unused);
    }

    /// <summary>Upscales <paramref name="source"/> by <see cref="Factor"/>; null if the model can't be used (see <see cref="LoadError"/>).
    /// One at a time (a second caller waits).</summary>
    public unsafe CGImage? Upscale(CGImage source, out int tileCount, CancellationToken cancel = default)
    {
        lock (_runLock) return UpscaleLocked(source, out tileCount, cancel);
    }

    private unsafe CGImage? UpscaleLocked(CGImage source, out int tileCount, CancellationToken cancel)
    {
        tileCount = 0;
        var model = GetModel();
        if (model == null) return null;
        int w = (int)source.Width, h = (int)source.Height;
        var sw = Stopwatch.StartNew();
        double fill = 0, predict = 0, copy = 0;
        byte[]? src = ReadRgba(source);
        double read = sw.Elapsed.TotalMilliseconds;
        if (src == null) return null;

        _input ??= new CVPixelBuffer(Tile, Tile, CVPixelFormatType.CV32BGRA,
            new CVPixelBufferAttributes { AllocateWithIOSurface = true });
        int ow = w * Factor, oh = h * Factor;
        var dst = new byte[ow * oh * 4];
        var tiles = UpscalePlan.Tiles(w, h, Tile, MinMargin);
        tileCount = tiles.Count;

        foreach (var t in tiles)
        {
            if (cancel.IsCancellationRequested) return null;
            sw.Restart();
            FillInput(_input, src, w, h, t.WindowX, t.WindowY);
            fill += sw.Elapsed.TotalMilliseconds; sw.Restart();
            using var inputValue = MLFeatureValue.Create(_input);
            using var provider = new MLDictionaryFeatureProvider(new NSDictionary<NSString, NSObject>(new NSString("image"), inputValue), out NSError? derr);
            using var result = model.GetPrediction(provider, out NSError? perr);
            if (result == null) { LoadError = "prediction failed: " + (perr ?? derr)?.LocalizedDescription; return null; }
            using var output = result.GetFeatureValue("upscaled");
            var ob = output?.ImageBufferValue;
            if (ob == null) { LoadError = "model gave no image"; return null; }
            predict += sw.Elapsed.TotalMilliseconds; sw.Restart();
            CopyOutput(ob, dst, ow, t, w, h);
            copy += sw.Elapsed.TotalMilliseconds;
        }
        sw.Restart();
        var image = MakeImage(dst, ow, oh);
        LastBreakdown = (read, fill, predict, copy, sw.Elapsed.TotalMilliseconds);
        return image;
    }

    private static readonly CGColorSpace Srgb = CGColorSpace.CreateSrgb();

    private static unsafe byte[]? ReadRgba(CGImage image)
    {
        int w = (int)image.Width, h = (int)image.Height;
        var buf = new byte[w * h * 4];
        fixed (byte* p = buf)
        {
            using var ctx = new CGBitmapContext((IntPtr)p, w, h, 8, w * 4, Srgb, CGImageAlphaInfo.NoneSkipLast);
            ctx.DrawImage(new CGRect(0, 0, w, h), image);
        }
        return buf;
    }

    /// <summary>Fills the model's BGRA input with the Tile x Tile window at (x0, y0); pixels outside the picture (only when it is smaller than the window) repeat the edge.</summary>
    private static unsafe void FillInput(CVPixelBuffer pb, byte[] src, int w, int h, int x0, int y0)
    {
        pb.Lock(CVPixelBufferLock.None);
        try
        {
            byte* baseAddr = (byte*)pb.BaseAddress;
            int bpr = (int)pb.BytesPerRow;
            for (int y = 0; y < Tile; y++)
            {
                int sy = Math.Clamp(y0 + y, 0, h - 1);
                byte* row = baseAddr + y * bpr;
                for (int x = 0; x < Tile; x++)
                {
                    int si = (sy * w + Math.Clamp(x0 + x, 0, w - 1)) * 4;
                    row[x * 4] = src[si + 2]; row[x * 4 + 1] = src[si + 1]; row[x * 4 + 2] = src[si]; row[x * 4 + 3] = 255;
                }
            }
        }
        finally { pb.Unlock(CVPixelBufferLock.None); }
    }

    /// <summary>Copies the middle of the model's output tile (the part for region <paramref name="t"/>) into the RGBA result.</summary>
    private static unsafe void CopyOutput(CVPixelBuffer ob, byte[] dst, int ow, UpscalePlan.Tile t, int w, int h)
    {
        ob.Lock(CVPixelBufferLock.ReadOnly);
        try
        {
            byte* baseAddr = (byte*)ob.BaseAddress;
            int bpr = (int)ob.BytesPerRow;
            int cw = t.KeepWidth * Factor, ch = t.KeepHeight * Factor;
            int offX = (t.KeepX - t.WindowX) * Factor, offY = (t.KeepY - t.WindowY) * Factor;   // the kept part inside the output tile
            for (int y = 0; y < ch; y++)
            {
                byte* row = baseAddr + (offY + y) * bpr + offX * 4;
                int di = ((t.KeepY * Factor + y) * ow + t.KeepX * Factor) * 4;
                for (int x = 0; x < cw; x++, di += 4)
                {
                    dst[di] = row[x * 4 + 2]; dst[di + 1] = row[x * 4 + 1]; dst[di + 2] = row[x * 4]; dst[di + 3] = 255;
                }
            }
        }
        finally { ob.Unlock(CVPixelBufferLock.ReadOnly); }
    }

    private static CGImage MakeImage(byte[] rgba, int w, int h)
    {
        using var provider = new CGDataProvider(rgba, 0, rgba.Length);
        return new CGImage(w, h, 8, 32, w * 4, Srgb, CGBitmapFlags.NoneSkipLast, provider, null, false, CGColorRenderingIntent.Default);
    }
}
