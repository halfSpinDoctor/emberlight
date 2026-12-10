namespace Emberlight.Mac;

/// <summary>Which network does the upscaling (<see cref="MacSettings.UpscaleModel"/>).</summary>
public enum UpscaleModel
{
    /// <summary>Real-ESRGAN x2plus, 8-bit quantized, in four window shapes: crisper, more "enhanced" look; about 316 ms per input megapixel.</summary>
    RealEsrgan = 0,
    // To add a model: a member here, then its entries in ImageUpscaler.TileShapes/FeatureNames, AppPaths.UpscaleModelName
    // and the Preferences > Upscaling > Model list (the popup index is the enum value). PiperSR-2x was tried and dropped (2026-12-10).
}

/// <summary>How a slide that gets an AI upscale is shown (the global on/off is <see cref="MacSettings.UpscaleEnabled"/>).</summary>
public enum UpscaleMode
{
    /// <summary>Show the ordinarily scaled picture at once and cross-fade to the upscaled one when it is ready (if it
    /// is already in the cache the upscaled picture is simply shown from the start).</summary>
    FadeIn = 1,
    /// <summary>Hold the slide back until the upscale is ready (up to <see cref="MacSettings.UpscaleWaitMs"/>, after which
    /// it is shown as in <see cref="FadeIn"/>). The previous slide stays on screen meanwhile.</summary>
    WaitForIt = 2,
}

/// <summary>Why a picture does or doesn't get an AI upscale (see <see cref="UpscalePlan.Evaluate"/>).</summary>
public enum UpscaleVerdict
{
    Yes,
    /// <summary>"Scale Small Images Up" is off, so small pictures are shown at their own size.</summary>
    SmallImagesNotScaledUp,
    /// <summary>The slideshow shows pictures at actual size.</summary>
    ActualSize,
    Animated,
    /// <summary>More megapixels than the limit: it would take too long.</summary>
    TooManyPixels,
    /// <summary>The picture is as big as the display, or needs less enlargement than the minimum gain.</summary>
    TooLittleGain,
}

/// <summary>The pure decisions behind AI upscaling of slides: whether a picture should be upscaled, and how it is cut
/// into the model's fixed-size tiles. No AppKit or Core ML here, so it is unit tested.</summary>
public static class UpscalePlan
{
    /// <summary>The default for <see cref="MacSettings.UpscaleMinGain"/>: the picture must need at least this much enlargement
    /// (display pixels per picture pixel) to be worth upscaling. Below that the plain scaling looks fine and the (expensive)
    /// upscale gains little; the biggest pictures, which take longest, are the ones this skips.</summary>
    public const double DefaultMinGain = 2.0;

    /// <summary>Screen pixels per picture pixel when the (already rotated) picture is fitted into the view, as the slideshow
    /// would show it with "Scale Small Images Up" on. <paramref name="backingScale"/> converts the view's points to display pixels.</summary>
    public static double FitScale(int orientedWidth, int orientedHeight, double viewWidth, double viewHeight, double backingScale)
    {
        if (orientedWidth <= 0 || orientedHeight <= 0) return 0;
        return Math.Min(viewWidth * backingScale / orientedWidth, viewHeight * backingScale / orientedHeight);
    }

    /// <summary>Whether a slide should get an AI upscale, and if not why not: only still pictures that the slideshow would enlarge by
    /// at least <paramref name="minGain"/> (so smaller than the display, in display pixels), not when it shows actual size or
    /// doesn't scale small pictures up, and not when the source has more than <paramref name="maxSourcePixels"/> pixels
    /// (the upscale would take too long).</summary>
    public static UpscaleVerdict Evaluate(int orientedWidth, int orientedHeight, double viewWidth, double viewHeight, double backingScale,
        bool scaleUpEnabled, bool actualSize, bool isAnimated, double maxSourcePixels, double minGain)
    {
        if (isAnimated) return UpscaleVerdict.Animated;
        if (actualSize) return UpscaleVerdict.ActualSize;
        if (!scaleUpEnabled) return UpscaleVerdict.SmallImagesNotScaledUp;
        if (orientedWidth <= 0 || orientedHeight <= 0) return UpscaleVerdict.TooLittleGain;
        if ((double)orientedWidth * orientedHeight > maxSourcePixels) return UpscaleVerdict.TooManyPixels;
        return FitScale(orientedWidth, orientedHeight, viewWidth, viewHeight, backingScale) >= minGain
            ? UpscaleVerdict.Yes : UpscaleVerdict.TooLittleGain;
    }

    public static bool ShouldUpscale(int orientedWidth, int orientedHeight, double viewWidth, double viewHeight, double backingScale,
        bool scaleUpEnabled, bool actualSize, bool isAnimated, double maxSourcePixels, double minGain)
        => Evaluate(orientedWidth, orientedHeight, viewWidth, viewHeight, backingScale, scaleUpEnabled, actualSize, isAnimated, maxSourcePixels, minGain)
           == UpscaleVerdict.Yes;

    /// <summary>What the info overlay's "Upscale:" line says for a picture that isn't upscaled: "N/A" and a short reason
    /// (the enlargement or size limit that excluded it); empty for a picture that is.</summary>
    public static string Explain(UpscaleVerdict verdict, double minGain, double maxMegapixels) => verdict switch
    {
        UpscaleVerdict.SmallImagesNotScaledUp => "N/A (no scale-up)",
        UpscaleVerdict.ActualSize => "N/A (actual size)",
        UpscaleVerdict.Animated => "N/A (animated)",
        UpscaleVerdict.TooManyPixels => $"N/A (> {maxMegapixels:0.##} MP)",
        UpscaleVerdict.TooLittleGain => $"N/A (< {minGain:0.##}x)",
        _ => "",
    };

    /// <summary>
    /// The next <paramref name="count"/> slides after <paramref name="current"/> that <paramref name="wants"/> an upscale, nearest
    /// first: slides that don't qualify (too big, animated, nearly display size...) are skipped, not counted, so the look-ahead
    /// reaches as far as it takes to find <paramref name="count"/> real candidates. At most <paramref name="scanLimit"/> slides
    /// are looked at, so a long run of pictures that don't qualify can't make this scan a whole folder. Doesn't wrap around.
    /// </summary>
    public static List<T> LookAhead<T>(IReadOnlyList<T> slides, int current, int count, int scanLimit, Func<T, bool> wants)
    {
        var found = new List<T>(Math.Max(count, 0));
        for (int i = current + 1, scanned = 0; found.Count < count && scanned < scanLimit && i < slides.Count; i++, scanned++)
        {
            if (i < 0) continue;
            if (wants(slides[i])) found.Add(slides[i]);
        }
        return found;
    }

    /// <summary>One model run: the <c>tileSize</c> square window fed to the model (top-left at <see cref="WindowX"/>,
    /// <see cref="WindowY"/>; pixels beyond the picture repeat its edge, which only happens when the picture is smaller than
    /// the window) and the part of the result this run is responsible for, in source pixels.</summary>
    public readonly record struct Tile(int WindowX, int WindowY, int KeepX, int KeepY, int KeepWidth, int KeepHeight);

    /// <summary>One axis of the layout: where each window starts and which stretch of the picture it keeps.</summary>
    public readonly record struct Span(int Window, int Keep, int KeepLength);

    /// <summary>
    /// Cuts one axis of <paramref name="length"/> pixels into windows of <paramref name="tileSize"/>. As few windows as can
    /// cover it while every kept pixel still has at least <paramref name="minMargin"/> pixels of picture around it inside its
    /// window (the model needs context; the seams between windows would show without it). The windows are spread evenly over
    /// the picture - the first at the very start, the last at the very end, so none is wasted on padding - and the spare
    /// overlap becomes extra margin. Each window keeps up to the middle of what it shares with the next.
    /// A picture no longer than one window gets one window (padded by the model input's edge repeat).
    /// </summary>
    public static List<Span> Axis(int length, int tileSize, int minMargin)
    {
        if (tileSize - 2 * minMargin <= 0) throw new ArgumentException("margin too large for the tile size");
        if (length <= tileSize) return new() { new Span(0, 0, length) };
        // n windows reach length when n*tile - 2*(n-1)*margin >= length.
        int n = Math.Max(2, (int)Math.Ceiling((double)(length - 2 * minMargin) / (tileSize - 2 * minMargin)));
        var starts = new int[n];
        for (int i = 0; i < n; i++) starts[i] = (int)Math.Round((double)i * (length - tileSize) / (n - 1));
        var spans = new List<Span>(n);
        int keepFrom = 0;
        for (int i = 0; i < n; i++)
        {
            int keepTo = i == n - 1 ? length : (starts[i + 1] + starts[i] + tileSize) / 2;   // middle of the shared stretch
            spans.Add(new Span(starts[i], keepFrom, keepTo - keepFrom));
            keepFrom = keepTo;
        }
        return spans;
    }

    /// <summary>The model runs for a whole picture, row by row (see <see cref="Axis"/>), with square windows.</summary>
    public static List<Tile> Tiles(int width, int height, int tileSize, int minMargin) => Tiles(width, height, tileSize, tileSize, minMargin);

    /// <summary>The model runs for a whole picture, row by row, with <paramref name="tileWidth"/> x <paramref name="tileHeight"/> windows.</summary>
    public static List<Tile> Tiles(int width, int height, int tileWidth, int tileHeight, int minMargin)
    {
        var xs = Axis(width, tileWidth, minMargin);
        var tiles = new List<Tile>(xs.Count * 2);
        foreach (var y in Axis(height, tileHeight, minMargin))
            foreach (var x in xs)
                tiles.Add(new Tile(x.Window, y.Window, x.Keep, y.Keep, x.KeepLength, y.KeepLength));
        return tiles;
    }

    /// <summary>The window size chosen for a picture and the model runs that cover it.</summary>
    public readonly record struct Layout(int TileWidth, int TileHeight, List<Tile> Tiles);

    /// <summary>
    /// Picks the window shape (among the model's allowed <paramref name="shapes"/>, width x height) that needs the least model
    /// work for a picture: the number of windows times the window's area, since the model's time is proportional to the pixels
    /// it is given. On a tie the one with fewer runs wins, then the larger. A small picture gets a small window instead of a
    /// mostly padded big one, and a 3:2 or 4:3 picture a window of about its own shape.
    /// </summary>
    public static Layout Choose(int width, int height, IReadOnlyList<(int Width, int Height)> shapes, int minMargin)
    {
        if (shapes.Count == 0) throw new ArgumentException("no window shapes");
        Layout? best = null;
        long bestCost = long.MaxValue;
        foreach (var (tw, th) in shapes.OrderByDescending(v => (long)v.Width * v.Height))
        {
            var tiles = Tiles(width, height, tw, th, minMargin);
            long cost = (long)tiles.Count * tw * th;
            if (cost < bestCost || (cost == bestCost && tiles.Count < best!.Value.Tiles.Count))
            { bestCost = cost; best = new Layout(tw, th, tiles); }
        }
        return best!.Value;
    }
}
