using CoreGraphics;
using CoreML;
using CoreVideo;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Emberlight.Mac;

/// <summary>
/// AI upscaling of a still picture by 2x with a Core ML Real-ESRGAN x2plus model (a BGRA image in, twice the size out;
/// 8-bit weights and activations, converted by mac/tools/upscalepy), run on the Neural Engine (<c>CPUAndNeuralEngine</c>; about
/// 4x faster than the GPU and 7x faster than the CPU on an M4). There is a model per window shape (256x256, 384x384, 384x256, 256x384), so the picture is cut
/// into the cheapest layout of tiles that overlap by a margin (<see cref="UpscalePlan.Choose"/>), each tile is run, and the middles are put back together.
///
/// The model file isn't in the repository: put them in <see cref="AppPaths.UpscaleModelsFolder"/>, one per window shape (<see cref="AppPaths.UpscaleModelPath"/>); a shape whose model is missing is not used. Each is compiled
/// (Core ML's own compiler) the first time and the compiled copy kept beside it. One call at a time (the Neural
/// Engine is one device): callers serialise through <see cref="UpscaleService"/>.
/// </summary>
internal sealed class ImageUpscaler
{
    /// <summary>The window shapes (width, height) there are models for. 512 was dropped: these four cover pictures about as
    /// efficiently (measured: 1.31 times the picture's pixels in model work, the same as with 512) and a 512 model could not be
    /// quantized on a 16 GB Mac.</summary>
    private static readonly (int Width, int Height)[] RealEsrganShapes = { (256, 256), (384, 384), (384, 256), (256, 384) };

    /// <summary>The window shapes a model has been converted for.</summary>
    public static (int Width, int Height)[] TileShapes(UpscaleModel model) => model switch
    {
        UpscaleModel.RealEsrgan => RealEsrganShapes,
        _ => Array.Empty<(int Width, int Height)>(),
    };

    /// <summary>Names of the model's image input and output (each network is converted its own way).</summary>
    private static (string Input, string Output) FeatureNames(UpscaleModel model) => model switch
    {
        UpscaleModel.RealEsrgan => ("image", "upscaled"),
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };
    public const int Factor = 2;
    /// <summary>Picture around every kept pixel inside its tile, in source pixels (Real-ESRGAN's own tiling uses 10); the
    /// layout adds more when the picture's size leaves room (<see cref="UpscalePlan.Axis"/>).</summary>
    public const int MinMargin = 8;

    private readonly Dictionary<(UpscaleModel, int, int), MLModel> _models = new();
    private readonly object _loadLock = new();
    private readonly Dictionary<(int, int), CVPixelBuffer> _inputs = new();

    /// <summary>The window shapes whose model is installed (package or compiled copy).</summary>
    public static (int Width, int Height)[] AvailableShapes(UpscaleModel model) => TileShapes(model)
        .Where(t => Directory.Exists(AppPaths.UpscaleModelPath(model, t.Width, t.Height)) || Directory.Exists(AppPaths.UpscaleCompiledModelPath(model, t.Width, t.Height))).ToArray();
    public static bool IsInstalled(UpscaleModel model) => AvailableShapes(model).Length > 0;
    public string? LoadError { get; private set; }
    /// <summary>Milliseconds the last model load (including compiling it the first time) took.</summary>
    public double LastLoadMs { get; private set; }
    /// <summary>Where the last <see cref="Upscale"/> spent its time (ms): reading the pixels, filling the model's inputs,
    /// the model itself, copying its outputs, matching the colour, and making the result picture.</summary>
    public (double Read, double Fill, double Predict, double Copy, double Colour, double Make) LastBreakdown { get; private set; }
    /// <summary>Window shape (pixels) the last <see cref="Upscale"/> used.</summary>
    public (int Width, int Height) LastTileShape { get; private set; }

    private MLModel? GetModel(UpscaleModel kind, (int Width, int Height) shape)
    {
        lock (_loadLock)
        {
            var key = (kind, shape.Width, shape.Height);
            if (_models.TryGetValue(key, out var cached)) return cached;
            try
            {
                var sw = Stopwatch.StartNew();
                string compiled = AppPaths.UpscaleCompiledModelPath(kind, shape.Width, shape.Height), package = AppPaths.UpscaleModelPath(kind, shape.Width, shape.Height);
                bool stale = !Directory.Exists(compiled) ||
                             (Directory.Exists(package) && Directory.GetLastWriteTimeUtc(package) > Directory.GetLastWriteTimeUtc(compiled));
                if (stale)
                {
                    // The synchronous CompileModel is obsolete (macOS 13); this runs on a worker thread, so waiting for the async one is fine.
                    // A failure throws, and is reported as LoadError below.
                    var tmp = MLModel.CompileModelAsync(NSUrl.FromFilename(package)).GetAwaiter().GetResult();
                    if (Directory.Exists(compiled)) Directory.Delete(compiled, true);
                    Directory.Move(tmp.Path!, compiled);
                }
                var config = new MLModelConfiguration { ComputeUnits = MLComputeUnits.CPUAndNeuralEngine };
                var model = MLModel.Create(NSUrl.FromFilename(compiled), config, out NSError? err);
                if (model == null) LoadError = "load failed: " + err?.LocalizedDescription;
                else _models[key] = model;
                LastLoadMs = sw.Elapsed.TotalMilliseconds;
                return model;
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
    public void WarmUp(UpscaleModel model)
    {
        // one run per window shape: each has its own model, and the Neural Engine sets itself up for each separately
        foreach (var (tw, th) in AvailableShapes(model))
        {
            var rgba = new byte[tw * th * 4];
            using var blank = MakeImage(rgba, tw, th);
            using var result = Upscale(blank, model, false, out int unused);
        }
    }

    /// <summary>Upscales <paramref name="source"/> by <see cref="Factor"/>; null if the model can't be used (see <see cref="LoadError"/>).
    /// One at a time (a second caller waits).</summary>
    public unsafe CGImage? Upscale(CGImage source, UpscaleModel kind, bool matchColour, out int tileCount, CancellationToken cancel = default)
    {
        lock (_runLock) return UpscaleLocked(source, kind, matchColour, out tileCount, cancel);
    }

    private unsafe CGImage? UpscaleLocked(CGImage source, UpscaleModel kind, bool matchColour, out int tileCount, CancellationToken cancel)
    {
        tileCount = 0;
        var shapes = AvailableShapes(kind);
        var (inputName, outputName) = FeatureNames(kind);
        if (shapes.Length == 0) return null;
        int w = (int)source.Width, h = (int)source.Height;
        var sw = Stopwatch.StartNew();
        double fill = 0, predict = 0, copy = 0, colour = 0;
        byte[]? src = ReadRgba(source);
        double read = sw.Elapsed.TotalMilliseconds;
        if (src == null) return null;

        var layout = UpscalePlan.Choose(w, h, shapes, MinMargin);
        var shape = (layout.TileWidth, layout.TileHeight);
        var model = GetModel(kind, shape);
        if (model == null) return null;
        if (!_inputs.TryGetValue(shape, out var input))
            _inputs[shape] = input = new CVPixelBuffer(layout.TileWidth, layout.TileHeight, CVPixelFormatType.CV32BGRA,
                new CVPixelBufferAttributes { AllocateWithIOSurface = true });
        int ow = w * Factor, oh = h * Factor;
        var dst = new byte[ow * oh * 4];
        var tiles = layout.Tiles;
        tileCount = tiles.Count;
        LastTileShape = shape;

        foreach (var t in tiles)
        {
            if (cancel.IsCancellationRequested) return null;
            // Core ML hands its results back autoreleased (the prediction, its output pixel buffer, ~2 MB a tile). The
            // upscale worker is a long-lived thread with no run loop, so nothing ever drained them: a night of slideshow
            // grew the app past 50 GB (found 2026-12-21). Drain a pool per tile, and release the output buffer at once
            // rather than when the garbage collector gets to its wrapper.
            using var pool = new NSAutoreleasePool();
            sw.Restart();
            FillInput(input, src, w, h, layout.TileWidth, layout.TileHeight, t.WindowX, t.WindowY);
            fill += sw.Elapsed.TotalMilliseconds; sw.Restart();
            using var inputKey = new NSString(inputName);
            using var inputValue = MLFeatureValue.Create(input);
            using var inputs = new NSDictionary<NSString, NSObject>(inputKey, inputValue);
            using var provider = new MLDictionaryFeatureProvider(inputs, out NSError? derr);
            using var result = model.GetPrediction(provider, out NSError? perr);
            if (result == null) { LoadError = "prediction failed: " + (perr ?? derr)?.LocalizedDescription; return null; }
            using var output = result.GetFeatureValue(outputName);
            using var ob = output?.ImageBufferValue;
            if (ob == null) { LoadError = "model gave no image"; return null; }
            predict += sw.Elapsed.TotalMilliseconds; sw.Restart();
            CopyOutput(ob, dst, ow, t, w, h);
            copy += sw.Elapsed.TotalMilliseconds;
        }
        sw.Restart();
        if (kind == UpscaleModel.RealEsrgan && matchColour) ColourMatch.Apply(dst, src, w, h);
        colour = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var image = MakeImage(dst, ow, oh);
        LastBreakdown = (read, fill, predict, copy, colour, sw.Elapsed.TotalMilliseconds);
        return image;
    }

    private static readonly CGColorSpace Srgb = CGColorSpace.CreateSrgb()!;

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

    /// <summary>Fills the model's BGRA input with the tileW x tileH window at (x0, y0); pixels outside the picture (only when it is smaller than the window) repeat the edge.</summary>
    private static unsafe void FillInput(CVPixelBuffer pb, byte[] src, int w, int h, int tileW, int tileH, int x0, int y0)
    {
        pb.Lock(CVPixelBufferLock.None);
        try
        {
            byte* baseAddr = (byte*)pb.BaseAddress;
            int bpr = (int)pb.BytesPerRow;
            for (int y = 0; y < tileH; y++)
            {
                int sy = Math.Clamp(y0 + y, 0, h - 1);
                byte* row = baseAddr + y * bpr;
                for (int x = 0; x < tileW; x++)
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
