namespace Emberlight.Core;

/// <summary>A 2x super-resolution network that works on fixed-size windows (what the DirectML Real-ESRGAN backend implements; tests use
/// a fake). The only platform-specific part of AI upscaling: everything around it (tiling, stitching, colour) is <see cref="TileUpscaler"/>.</summary>
public interface ITileModel
{
    /// <summary>The window shapes (width, height) this model can run, in pixels.</summary>
    IReadOnlyList<(int Width, int Height)> Shapes { get; }

    /// <summary>Runs one window. <paramref name="input"/> is planar RGB (all red, then green, then blue), <c>3 * width * height</c> floats
    /// in 0..1; <paramref name="output"/> receives <c>3 * 2width * 2height</c> floats in the same layout (values may stray a little outside 0..1).
    /// Called by one thread at a time. Throws if the model cannot run.</summary>
    void Run(int width, int height, float[] input, float[] output);
}

/// <summary>
/// Upscales a picture 2x with an <see cref="ITileModel"/>: cuts it into the cheapest layout of overlapping windows
/// (<see cref="UpscalePlan.Choose"/>), runs each, puts the middles of the results back together and, if asked, restores the
/// original's broad colours (<see cref="ColourMatch"/>). RGBA bytes in, RGBA bytes out; the result is opaque (the alpha channel is not
/// upscaled, so callers should not send pictures with transparency).
/// </summary>
public sealed class TileUpscaler
{
    public const int Factor = 2;
    /// <summary>Picture around every kept pixel inside its window, in source pixels (Real-ESRGAN's own tiling uses 10).</summary>
    public const int MinMargin = 8;

    private readonly ITileModel _model;
    private readonly Dictionary<(int, int), (float[] Input, float[] Output)> _buffers = new();

    public TileUpscaler(ITileModel model) => _model = model;

    /// <summary>The window shape used by the last <see cref="Upscale"/>.</summary>
    public (int Width, int Height) LastTileShape { get; private set; }

    /// <summary>Upscales <paramref name="rgba"/> (<paramref name="width"/> x <paramref name="height"/>, 4 bytes a pixel). Returns the
    /// <c>2w x 2h</c> RGBA result, or null if <paramref name="cancel"/> was signalled. Not thread-safe (one picture at a time).</summary>
    public byte[]? Upscale(byte[] rgba, int width, int height, bool matchColour, out int tileCount, CancellationToken cancel = default)
    {
        tileCount = 0;
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) throw new ArgumentException("bad picture size");
        var layout = UpscalePlan.Choose(width, height, _model.Shapes, MinMargin);
        int tw = layout.TileWidth, th = layout.TileHeight;
        LastTileShape = (tw, th);
        if (!_buffers.TryGetValue((tw, th), out var buf))
            _buffers[(tw, th)] = buf = (new float[3 * tw * th], new float[3 * tw * Factor * th * Factor]);
        int ow = width * Factor, oh = height * Factor;
        var dst = new byte[ow * oh * 4];
        tileCount = layout.Tiles.Count;
        foreach (var t in layout.Tiles)
        {
            if (cancel.IsCancellationRequested) return null;
            FillInput(buf.Input, rgba, width, height, tw, th, t.WindowX, t.WindowY);
            _model.Run(tw, th, buf.Input, buf.Output);
            CopyOutput(buf.Output, dst, ow, tw, th, t);
        }
        if (matchColour) ColourMatch.Apply(dst, rgba, width, height);
        return dst;
    }

    /// <summary>Fills the planar input with the window at (x0, y0); pixels outside the picture (only when it is smaller than the window) repeat the edge.</summary>
    private static void FillInput(float[] input, byte[] src, int w, int h, int tw, int th, int x0, int y0)
    {
        int plane = tw * th;
        for (int y = 0; y < th; y++)
        {
            int sy = Math.Clamp(y0 + y, 0, h - 1);
            for (int x = 0; x < tw; x++)
            {
                int si = (sy * w + Math.Clamp(x0 + x, 0, w - 1)) * 4, di = y * tw + x;
                input[di] = src[si] * (1f / 255f);
                input[plane + di] = src[si + 1] * (1f / 255f);
                input[2 * plane + di] = src[si + 2] * (1f / 255f);
            }
        }
    }

    /// <summary>Copies the middle of the model's output window (the part for region <paramref name="t"/>) into the RGBA result.</summary>
    private static void CopyOutput(float[] output, byte[] dst, int ow, int tw, int th, UpscalePlan.Tile t)
    {
        int otw = tw * Factor, plane = otw * th * Factor;
        int cw = t.KeepWidth * Factor, ch = t.KeepHeight * Factor;
        int offX = (t.KeepX - t.WindowX) * Factor, offY = (t.KeepY - t.WindowY) * Factor;   // the kept part inside the output window
        for (int y = 0; y < ch; y++)
        {
            int si = (offY + y) * otw + offX;
            int di = ((t.KeepY * Factor + y) * ow + t.KeepX * Factor) * 4;
            for (int x = 0; x < cw; x++, si++, di += 4)
            {
                dst[di] = ToByte(output[si]);
                dst[di + 1] = ToByte(output[plane + si]);
                dst[di + 2] = ToByte(output[2 * plane + si]);
                dst[di + 3] = 255;
            }
        }
    }

    private static byte ToByte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);
}
