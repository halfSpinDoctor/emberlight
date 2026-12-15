using Emberlight.Core;



namespace Emberlight.Tests;

internal static class UpscaleTests
{
    public static void RunAll()
    {
        T.Group("ColourMatch");
        // original: w x h pixels from f(x, y, channel); the result starts as its nearest-neighbour 2x enlargement
        byte[] Pic(int w, int h, Func<int, int, int, int> f)
        {
            var a = new byte[w * h * 4];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            { int o = (y * w + x) * 4; for (int c = 0; c < 3; c++) a[o + c] = (byte)f(x, y, c); a[o + 3] = 255; }
            return a;
        }
        byte[] Double(byte[] src, int w, int h, Func<int, int, int, int> add)
        {
            var r = new byte[w * 2 * h * 2 * 4];
            for (int y = 0; y < h * 2; y++) for (int x = 0; x < w * 2; x++)
            { int o = (y * w * 2 + x) * 4, s0 = ((y / 2) * w + x / 2) * 4; for (int c = 0; c < 3; c++) r[o + c] = (byte)Math.Clamp(src[s0 + c] + add(x, y, c), 0, 255); r[o + 3] = 255; }
            return r;
        }
        int MaxDiff(byte[] a, byte[] b) { int m = 0; for (int i = 0; i < a.Length; i++) m = Math.Max(m, Math.Abs(a[i] - b[i])); return m; }
        int[] offset = { 12, -7, 5 };
        Func<int, int, int, int> pic = (x, y, c) => 60 + (x * 7 + y * 5 + c * 40) % 120;   // varied middle values, so nothing clamps

        T.Run("a result that already averages to the original is left as it is", () =>
        {
            var o = Pic(9, 7, pic);
            var r = Double(o, 9, 7, (x, y, c) => 0);
            var before = (byte[])r.Clone();
            ColourMatch.Apply(r, o, 9, 7);
            T.Eq(0, MaxDiff(before, r));
        });
        T.Run("fine detail that averages out within each 2x2 block is kept", () =>
        {
            var o = Pic(9, 7, pic);
            var r = Double(o, 9, 7, (x, y, c) => ((x ^ y) & 1) == 0 ? 20 : -20);
            var before = (byte[])r.Clone();
            ColourMatch.Apply(r, o, 9, 7);
            T.Eq(0, MaxDiff(before, r));
        });
        T.Run("a colour offset is removed, edges included", () =>
        {
            var o = Pic(16, 12, (x, y, c) => 100 + c * 20);   // flat picture: the broad correction is exactly the offset
            var r = Double(o, 16, 12, (x, y, c) => offset[c]);
            ColourMatch.Apply(r, o, 16, 12);
            T.True(MaxDiff(Double(o, 16, 12, (x, y, c) => 0), r) <= 1, "offset not removed");
        });
        T.Run("an offset on top of fine detail: the offset goes, the detail stays", () =>
        {
            var o = Pic(16, 12, (x, y, c) => 100 + c * 20);
            Func<int, int, int, int> detail = (x, y, c) => ((x ^ y) & 1) == 0 ? 20 : -20;
            var r = Double(o, 16, 12, (x, y, c) => offset[c] + detail(x, y, c));
            ColourMatch.Apply(r, o, 16, 12);
            T.True(MaxDiff(Double(o, 16, 12, detail), r) <= 1, "offset not removed, or detail changed");
        });
        T.Run("the result is clamped, not wrapped", () =>
        {
            var o = Pic(4, 4, (x, y, c) => 255);
            var r = Double(o, 4, 4, (x, y, c) => -15);   // too dark by 15: correcting pushes past 255
            ColourMatch.Apply(r, o, 4, 4);
            T.True(r.Where((v, i) => i % 4 != 3).All(v => v >= 254), "values must stay at the top, not wrap round to low numbers");
            var o2 = Pic(4, 4, (x, y, c) => 3);
            var r2 = Double(o2, 4, 4, (x, y, c) => 40);
            ColourMatch.Apply(r2, o2, 4, 4);
            T.True(r2.Where((v, i) => i % 4 != 3).All(v => v <= 4), "values must stay at the bottom, not wrap round to high numbers");
        });
        T.Run("tiny pictures work (1x1, 1x5, 3x1) and the alpha channel is untouched", () =>
        {
            foreach (var (w, h) in new[] { (1, 1), (1, 5), (3, 1), (2, 2) })
            {
                var o = Pic(w, h, (x, y, c) => 100 + c * 20);
                var r = Double(o, w, h, (x, y, c) => offset[c]);
                ColourMatch.Apply(r, o, w, h);
                T.True(MaxDiff(Double(o, w, h, (x, y, c) => 0), r) <= 1, $"{w}x{h} not corrected");
                T.True(Enumerable.Range(0, r.Length / 4).All(i => r[i * 4 + 3] == 255), "alpha changed");
            }
        });

        T.Group("UpscalePlan.Evaluate");
        // A 1512x982 point view on a Retina screen (backing scale 2) is 3024x1964 display pixels.
        UpscaleVerdict V(int w, int h, bool scaleUp = true, bool actual = false, bool animated = false, double maxPixels = 4_000_000, double minGain = 1.4)
            => UpscalePlan.Evaluate(w, h, 1512, 982, 2, scaleUp, actual, animated, maxPixels, minGain);
        T.Run("a picture well below the display in pixels is upscaled", () => T.Eq(UpscaleVerdict.Yes, V(1280, 720)));
        T.Run("Retina counts display pixels, not points: 1600x1000 fits in 1512x982 points but needs 1.89x in pixels", () =>
            T.Eq(UpscaleVerdict.Yes, V(1600, 1000)));
        T.Run("pictures as big as, or bigger than, the display are left alone", () =>
        {
            T.Eq(UpscaleVerdict.TooLittleGain, V(3024, 1964, maxPixels: 1e9));
            T.Eq(UpscaleVerdict.TooLittleGain, V(4000, 3000, maxPixels: 1e9));
        });
        T.Run("the minimum gain decides (1.4 in these tests; the shipped default is UpscalePlan.DefaultMinGain)", () =>
        {
            T.Eq(UpscaleVerdict.TooLittleGain, V(2300, 1500, maxPixels: 1e9));                  // 1.31x
            T.Eq(UpscaleVerdict.Yes, V(2100, 1400, maxPixels: 1e9));                            // 1.40x (1964/1400 = 1.403)
            T.Eq(UpscaleVerdict.Yes, V(2300, 1500, maxPixels: 1e9, minGain: 1.3));              // lowering the setting lets it through
            T.Eq(UpscaleVerdict.TooLittleGain, V(1280, 720, minGain: 4));                       // 2.73x < 4
        });
        T.Run("the limiting side decides: a tall picture on a wide screen", () =>
        {
            T.Eq(UpscaleVerdict.TooLittleGain, V(800, 1800, maxPixels: 1e9));   // height 1964/1800 = 1.09x
            T.Eq(UpscaleVerdict.Yes, V(800, 1000));
        });
        T.Run("not when small pictures aren't scaled up, at actual size, or for animated pictures (animated first)", () =>
        {
            T.Eq(UpscaleVerdict.SmallImagesNotScaledUp, V(1280, 720, scaleUp: false));
            T.Eq(UpscaleVerdict.ActualSize, V(1280, 720, actual: true));
            T.Eq(UpscaleVerdict.Animated, V(1280, 720, animated: true));
            T.Eq(UpscaleVerdict.Animated, V(1280, 720, scaleUp: false, actual: true, animated: true));
        });
        T.Run("not when the source is over the megapixel limit (exactly at the limit is fine)", () =>
        {
            T.Eq(UpscaleVerdict.Yes, V(2000, 1000, maxPixels: 2_000_000));
            T.Eq(UpscaleVerdict.TooManyPixels, V(2000, 1000, maxPixels: 1_999_999));
        });
        T.Run("a 1080p picture on a Retina display is upscaled with the default limit of 2.5 megapixels", () =>
            T.Eq(UpscaleVerdict.Yes, V(1920, 1080, maxPixels: 2.5 * 1_000_000)));
        T.Run("empty or negative sizes are never upscaled", () =>
        {
            T.True(V(0, 720) != UpscaleVerdict.Yes);
            T.True(V(1280, -1) != UpscaleVerdict.Yes);
        });
        T.Run("ShouldUpscale is just Evaluate == Yes", () =>
        {
            T.True(UpscalePlan.ShouldUpscale(1280, 720, 1512, 982, 2, true, false, false, 4e6, 1.4));
            T.True(!UpscalePlan.ShouldUpscale(1280, 720, 1512, 982, 2, false, false, false, 4e6, 1.4));
        });
        T.Run("every refusal has an explanation for the info overlay, and Yes has none", () =>
        {
            foreach (UpscaleVerdict v in Enum.GetValues<UpscaleVerdict>())
                T.Eq(v != UpscaleVerdict.Yes, UpscalePlan.Explain(v, 1.4, 2.5).Length > 0, v.ToString());
            T.Eq("N/A (< 1.4x)", UpscalePlan.Explain(UpscaleVerdict.TooLittleGain, 1.4, 2.5));
            T.Eq("N/A (< 2x)", UpscalePlan.Explain(UpscaleVerdict.TooLittleGain, 2, 2.5));
            T.Eq("N/A (> 2.5 MP)", UpscalePlan.Explain(UpscaleVerdict.TooManyPixels, 1.4, 2.5));
            T.Eq("N/A (actual size)", UpscalePlan.Explain(UpscaleVerdict.ActualSize, 1.4, 2.5));
            T.Eq("N/A (animated)", UpscalePlan.Explain(UpscaleVerdict.Animated, 1.4, 2.5));
            T.Eq("N/A (no scale-up)", UpscalePlan.Explain(UpscaleVerdict.SmallImagesNotScaledUp, 1.4, 2.5));
        });

        T.Group("UpscalePlan.Tiles");
        T.Run("a picture no bigger than one window is a single, padded window", () =>
        {
            T.SeqEq(new[] { new UpscalePlan.Tile(0, 0, 0, 0, 100, 80) }, UpscalePlan.Tiles(100, 80, 512, 8));
            T.SeqEq(new[] { new UpscalePlan.Span(0, 0, 512) }, UpscalePlan.Axis(512, 512, 8));
        });
        T.Run("window counts: as few as keep the margin", () =>
        {
            T.Eq(6, UpscalePlan.Tiles(1280, 720, 512, 8).Count);     // 3 x 2
            T.Eq(12, UpscalePlan.Tiles(1920, 1080, 512, 8).Count);   // 4 x 3 (the old fixed-stride layout needed 15)
            T.Eq(12, UpscalePlan.Tiles(2000, 1500, 512, 8).Count);   // 4 x 3 (it needed 20)
            T.Eq(2, UpscalePlan.Axis(1000, 512, 8).Count);
            T.Eq(2, UpscalePlan.Axis(1008, 512, 8).Count);   // two windows overlapping by exactly 2 x margin
            T.Eq(3, UpscalePlan.Axis(1009, 512, 8).Count);   // one pixel more needs a third
        });
        T.Run("windows stay inside a picture that is at least one window big; first at the start, last at the end", () =>
        {
            foreach (int len in new[] { 512, 513, 700, 1000, 1280, 1920, 2000, 3000, 4000 })
            {
                var a = UpscalePlan.Axis(len, 512, 8);
                T.Eq(0, a[0].Window);
                T.Eq(len - 512, a[^1].Window);
                T.True(a.All(s => s.Window >= 0 && s.Window + 512 <= len), $"{len}: window outside");
            }
        });
        T.Run("kept parts cover every pixel exactly once and each kept pixel has the margin inside its window (except at the picture edge)", () =>
        {
            foreach (int len in new[] { 1, 100, 511, 512, 513, 700, 1000, 1001, 1280, 1920, 2000, 2047, 2048, 4000 })
            {
                var a = UpscalePlan.Axis(len, 512, 8);
                int next = 0;
                foreach (var s in a)
                {
                    T.Eq(next, s.Keep, $"{len}: gap or overlap in what is kept");
                    T.True(s.KeepLength > 0, $"{len}: empty keep");
                    next = s.Keep + s.KeepLength;
                    if (len > 512)
                    {
                        T.True(s.Keep == 0 || s.Keep - s.Window >= 8, $"{len}: kept part starts {s.Keep - s.Window} px into its window");
                        T.True(s.Keep + s.KeepLength == len || s.Window + 512 - (s.Keep + s.KeepLength) >= 8, $"{len}: kept part ends too near its window's end");
                    }
                }
                T.Eq(len, next, $"{len}: not covered to the end");
            }
        });
        T.Run("2D: every pixel kept exactly once", () =>
        {
            foreach (var (w, h) in new[] { (1, 1), (448, 448), (700, 1000), (1280, 720), (600, 1000), (2000, 17), (1920, 1080) })
            {
                var seen = new int[w * h];
                foreach (var t in UpscalePlan.Tiles(w, h, 512, 8))
                    for (int y = t.KeepY; y < t.KeepY + t.KeepHeight; y++) for (int x = t.KeepX; x < t.KeepX + t.KeepWidth; x++) seen[y * w + x]++;
                T.True(seen.All(n => n == 1), $"{w}x{h}: some pixel kept 0 or 2+ times");
            }
        });
        T.Run("a margin that leaves no room is refused", () => T.Throws<ArgumentException>(() => UpscalePlan.Axis(100, 64, 32)));

        T.Group("UpscalePlan.Choose");
        var shapes = new[] { (256, 256), (384, 384), (384, 256), (256, 384) };
        T.Run("a picture that fits a shape exactly gets that shape and one run", () =>
        {
            foreach (var (sw, sh) in shapes)
            {
                var l = UpscalePlan.Choose(sw, sh, shapes, 8);
                T.Eq((sw, sh), (l.TileWidth, l.TileHeight)); T.Eq(1, l.Tiles.Count);
            }
        });
        T.Run("a small picture gets a small window, not a padded big one", () =>
        {
            var a = UpscalePlan.Choose(100, 80, shapes, 8); T.Eq((256, 256), (a.TileWidth, a.TileHeight));
            var b = UpscalePlan.Choose(300, 300, shapes, 8); T.Eq((384, 384), (b.TileWidth, b.TileHeight));
        });
        T.Run("landscape and portrait pictures get windows of their own orientation", () =>
        {
            var l = UpscalePlan.Choose(380, 250, shapes, 8); T.Eq((384, 256), (l.TileWidth, l.TileHeight));
            var p = UpscalePlan.Choose(250, 380, shapes, 8); T.Eq((256, 384), (p.TileWidth, p.TileHeight));
        });
        T.Run("never costs more than any single shape, and every pixel is still kept once", () =>
        {
            var rng = new Random(5);
            for (int i = 0; i < 200; i++)
            {
                int w = rng.Next(1, 2200), h = rng.Next(1, 1600);
                var l = UpscalePlan.Choose(w, h, shapes, 8);
                long cost = (long)l.Tiles.Count * l.TileWidth * l.TileHeight;
                foreach (var (sw, sh) in shapes)
                    T.True(cost <= (long)UpscalePlan.Tiles(w, h, sw, sh, 8).Count * sw * sh, $"{w}x{h}: {l.TileWidth}x{l.TileHeight} costs more than {sw}x{sh}");
                if (i % 20 == 0)
                {
                    var seen = new int[w * h];
                    foreach (var t in l.Tiles)
                        for (int y = t.KeepY; y < t.KeepY + t.KeepHeight; y++) for (int x = t.KeepX; x < t.KeepX + t.KeepWidth; x++) seen[y * w + x]++;
                    T.True(seen.All(n => n == 1), $"{w}x{h}: some pixel kept 0 or 2+ times");
                }
            }
        });
        T.Run("rectangular windows keep every kept pixel at least the margin inside its window", () =>
        {
            foreach (var (w, h) in new[] { (1280, 853), (853, 1280), (1600, 1200), (1000, 667) })
            {
                var l = UpscalePlan.Choose(w, h, shapes, 8);
                foreach (var t in l.Tiles)
                {
                    T.True(t.KeepX == 0 || t.KeepX - t.WindowX >= 8, $"{w}x{h}: left margin");
                    T.True(t.KeepX + t.KeepWidth == w || t.WindowX + l.TileWidth - (t.KeepX + t.KeepWidth) >= 8, $"{w}x{h}: right margin");
                    T.True(t.KeepY == 0 || t.KeepY - t.WindowY >= 8, $"{w}x{h}: top margin");
                    T.True(t.KeepY + t.KeepHeight == h || t.WindowY + l.TileHeight - (t.KeepY + t.KeepHeight) >= 8, $"{w}x{h}: bottom margin");
                }
            }
        });
        T.Run("on a tie the layout with fewer runs wins", () =>
        {
            // 1280x720: 8 windows of 384x384 (cost 1,179,648) is beaten or matched by the rectangles; whichever wins costs no more and runs no more times
            var l = UpscalePlan.Choose(1280, 720, shapes, 8);
            T.True(l.Tiles.Count <= 8, "more runs than the 384 squares need");
        });
        T.Run("no shapes is refused", () => T.Throws<ArgumentException>(() => UpscalePlan.Choose(10, 10, Array.Empty<(int, int)>(), 8)));

        T.Group("UpscalePlan.LookAhead");
        // slides "a".."j"; the predicate says which ones qualify
        var slides = "abcdefghij".Select(c => c.ToString()).ToList();
        T.Run("takes the next qualifying slides, nearest first, not counting the current one", () =>
            T.SeqEq(new[] { "b", "c", "d" }, UpscalePlan.LookAhead(slides, 0, 3, 100, _ => true)));
        T.Run("slides that don't qualify are skipped and don't count towards the number", () =>
        {
            var small = new HashSet<string> { "c", "f", "g", "j" };
            T.SeqEq(new[] { "c", "f", "g" }, UpscalePlan.LookAhead(slides, 0, 3, 100, small.Contains));
            T.SeqEq(new[] { "f" }, UpscalePlan.LookAhead(slides, 2, 1, 100, small.Contains));   // after "c": the next is "f"
        });
        T.Run("fewer qualifying slides than asked for: gives what there is, without wrapping around", () =>
        {
            var small = new HashSet<string> { "a", "i" };   // "a" is behind the current slide
            T.SeqEq(new[] { "i" }, UpscalePlan.LookAhead(slides, 5, 4, 100, small.Contains));
        });
        T.Run("the scan limit caps how many slides are looked at", () =>
        {
            int looked = 0;
            var found = UpscalePlan.LookAhead(slides, 0, 3, 4, s => { looked++; return false; });
            T.Eq(0, found.Count);
            T.Eq(4, looked);
            T.SeqEq(new[] { "e" }, UpscalePlan.LookAhead(slides, 0, 3, 4, s => s == "e"));   // 4th one looked at: still found
            T.Eq(0, UpscalePlan.LookAhead(slides, 0, 3, 3, s => s == "e").Count);            // 5th: out of reach
        });
        T.Run("stops looking as soon as it has enough", () =>
        {
            int looked = 0;
            UpscalePlan.LookAhead(slides, 0, 2, 100, s => { looked++; return true; });
            T.Eq(2, looked);
        });
        T.Run("zero look-ahead, the last slide and an empty list give nothing", () =>
        {
            T.Eq(0, UpscalePlan.LookAhead(slides, 0, 0, 100, _ => true).Count);
            T.Eq(0, UpscalePlan.LookAhead(slides, 9, 3, 100, _ => true).Count);
            T.Eq(0, UpscalePlan.LookAhead(new List<string>(), 0, 3, 100, _ => true).Count);
        });

        T.Group("SizeBudgetLru");
        T.Run("nothing is evicted while under the limit", () =>
        {
            var l = new SizeBudgetLru(100);
            T.Eq(0, l.Add("a", 40).Count);
            T.Eq(0, l.Add("b", 60).Count);
            T.Eq(100L, l.TotalBytes);
        });
        T.Run("the least recently used go first", () =>
        {
            var l = new SizeBudgetLru(100);
            l.Add("a", 40); l.Add("b", 40); l.Touch("a");        // order: b, a
            T.SeqEq(new[] { "b" }, l.Add("c", 40));
            T.True(l.Contains("a") && l.Contains("c") && !l.Contains("b"));
            T.Eq(80L, l.TotalBytes);
        });
        T.Run("several are evicted when one big entry arrives, oldest first", () =>
        {
            var l = new SizeBudgetLru(100);
            l.Add("a", 30); l.Add("b", 30); l.Add("c", 30);
            T.SeqEq(new[] { "a", "b", "c" }, l.Add("big", 100));
            T.Eq(100L, l.TotalBytes);
        });
        T.Run("an entry bigger than the whole limit is still kept", () =>
        {
            var l = new SizeBudgetLru(10);
            T.Eq(0, l.Add("huge", 50).Count);
            T.True(l.Contains("huge"));
        });
        T.Run("re-adding a key replaces its size", () =>
        {
            var l = new SizeBudgetLru(100);
            l.Add("a", 40); l.Add("a", 70);
            T.Eq(70L, l.TotalBytes);
            T.Eq(1, l.Count);
        });
        T.Run("remove and touch of unknown keys are harmless", () =>
        {
            var l = new SizeBudgetLru(100);
            l.Touch("nope");
            T.True(!l.Remove("nope"));
            l.Add("a", 10);
            T.True(l.Remove("a"));
            T.Eq(0L, l.TotalBytes);
        });

        T.Group("AppSettings upscale defaults");
        T.Run("defaults: on, fade, 2x minimum gain, 2.5 megapixel cap, 3 ahead", () =>
        {
            var d = new AppSettings();
            T.True(d.UpscaleEnabled); T.True(d.UpscaleIndicator);
            T.Eq(UpscaleMode.FadeIn, d.UpscaleMode);
            T.Eq(UpscalePlan.DefaultMinGain, d.UpscaleMinGain);
            T.Eq(2.5, d.UpscaleMaxMegapixels);
            T.Eq(3, d.UpscaleAhead);
        });
        T.Run("nonsense values from a hand-edited file are replaced by the defaults", () =>
        {
            var s = new AppSettings { UpscaleMode = (UpscaleMode)9, UpscaleMinGain = 0.5, UpscaleAhead = -3, UpscaleCacheMegabytes = 1,
                UpscaleFadeMs = -1, UpscaleWaitMs = 999999, UpscaleMaxMegapixels = 0 };
            s.Sanitize();
            T.Eq(UpscaleMode.FadeIn, s.UpscaleMode); T.Eq(UpscalePlan.DefaultMinGain, s.UpscaleMinGain); T.Eq(3, s.UpscaleAhead);
            T.Eq(1024, s.UpscaleCacheMegabytes); T.Eq(400, s.UpscaleFadeMs); T.Eq(2000, s.UpscaleWaitMs); T.Eq(2.5, s.UpscaleMaxMegapixels);
        });
        T.Run("the upscale settings survive saving and loading", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), "emberlight-upscale-settings-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                T.True(SettingsStore.Save(new AppSettings { UpscaleEnabled = false, UpscaleMode = UpscaleMode.WaitForIt, UpscaleMinGain = 1.75,
                    UpscaleMaxMegapixels = 3.5, UpscaleAhead = 7, UpscaleCacheMegabytes = 512 }, path));
                var r = SettingsStore.Load(path);
                T.True(!r.UpscaleEnabled); T.Eq(UpscaleMode.WaitForIt, r.UpscaleMode); T.Eq(1.75, r.UpscaleMinGain);
                T.Eq(3.5, r.UpscaleMaxMegapixels); T.Eq(7, r.UpscaleAhead); T.Eq(512, r.UpscaleCacheMegabytes);
            }
            finally { File.Delete(path); }
        });
        T.Group("TileUpscaler");
        // A fake model that enlarges each window by repeating pixels, so a correctly stitched result is the whole picture repeated 2x.
        var fake = new FakeTileModel(new[] { (32, 32), (40, 40), (40, 32), (32, 40) });
        byte[] Photo(int w, int h) { var a = new byte[w * h * 4]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int o = (y * w + x) * 4; a[o] = (byte)(x * 3 + y); a[o + 1] = (byte)(y * 5 + x * 2); a[o + 2] = (byte)(x * y); a[o + 3] = 255; } return a; }
        T.Run("windows put back together give the picture repeated 2x, for pictures smaller than, equal to and bigger than a window", () =>
        {
            foreach (var (w, h) in new[] { (5, 7), (32, 32), (40, 32), (70, 50), (100, 33), (33, 100), (90, 90) })
            {
                var src = Photo(w, h);
                var up = new TileUpscaler(fake).Upscale(src, w, h, false, out int tiles)!;
                T.True(tiles >= 1);
                bool same = true;
                for (int y = 0; y < h * 2 && same; y++) for (int x = 0; x < w * 2 && same; x++)
                    for (int c = 0; c < 4; c++) if (up[(y * w * 2 + x) * 4 + c] != src[((y / 2) * w + x / 2) * 4 + c]) same = false;
                T.True(same, $"{w}x{h} result differs");
            }
        });
        T.Run("the model is run once per window of the chosen layout, with that window's shape", () =>
        {
            var m = new FakeTileModel(new[] { (32, 32) });
            new TileUpscaler(m).Upscale(Photo(70, 50), 70, 50, false, out int tiles);
            T.Eq(tiles, m.Runs); T.True(m.Runs > 1);
            T.True(m.ShapesRun.All(s => s == (32, 32)));
        });
        T.Run("colour matching leaves an already faithful result unchanged", () =>
        {
            var src = Photo(70, 50);
            var plain = new TileUpscaler(fake).Upscale(src, 70, 50, false, out _)!;
            var matched = new TileUpscaler(fake).Upscale(src, 70, 50, true, out _)!;
            T.SeqEq(plain, matched);
        });
        T.Run("a cancelled upscale gives null", () =>
        {
            using var cts = new CancellationTokenSource(); cts.Cancel();
            T.True(new TileUpscaler(fake).Upscale(Photo(70, 50), 70, 50, false, out _, cts.Token) == null);
        });
        T.Run("an empty picture or a short buffer is refused", () =>
        {
            T.Throws<ArgumentException>(() => new TileUpscaler(fake).Upscale(new byte[4], 0, 1, false, out _));
            T.Throws<ArgumentException>(() => new TileUpscaler(fake).Upscale(new byte[4], 2, 2, false, out _));
        });
        T.Group("UpscaleText");
        T.Run("nothing is said while upscaling is off", () => T.Eq("", UpscaleText.Lines(false, true, "x", default)));
        T.Run("without a model only the slide's own line is shown", () => T.Eq("\n\nUpscale: N/A (model not installed)", UpscaleText.Lines(true, false, "N/A (model not installed)", default)));
        T.Run("the upscaler line says none yet, then average and last times", () =>
        {
            T.True(UpscaleText.Lines(true, true, "pending...", default).Contains("none yet"));
            var s = new UpscaleStats(2, 300, 30, 200, 4, 2, 1, 3, 5, 10 * 1048576);
            string t = UpscaleText.Lines(true, true, "shown (cached)", s);
            T.True(t.Contains("average 300 ms (30 ms/tile) | last 200 ms (50 ms/tile, 4 tiles)") && t.Contains("done 2, failed 1, queued 3") && t.Contains("cache 5 files, 10 MB"), t);
        });
        T.Run("the pie is full with nothing queued, empty when the whole look-ahead waits, and stays within 0..1", () =>
        {
            T.Eq(1.0, UpscaleText.QueueFill(0, 3)); T.Eq(0.0, UpscaleText.QueueFill(4, 3)); T.Eq(0.5, UpscaleText.QueueFill(2, 3));
            T.Eq(0.0, UpscaleText.QueueFill(9, 3)); T.Eq(0.0, UpscaleText.QueueFill(1, 0));
        });    }
}

/// <summary>Stands in for the network: enlarges a window 2x by repeating each pixel.</summary>
internal sealed class FakeTileModel : ITileModel
{
    public FakeTileModel(IReadOnlyList<(int, int)> shapes) => Shapes = shapes;
    public IReadOnlyList<(int Width, int Height)> Shapes { get; }
    public int Runs { get; private set; }
    public List<(int, int)> ShapesRun { get; } = new();
    public void Run(int width, int height, float[] input, float[] output)
    {
        Runs++; ShapesRun.Add((width, height));
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < height * 2; y++)
                for (int x = 0; x < width * 2; x++)
                    output[c * width * 2 * height * 2 + y * width * 2 + x] = input[c * width * height + (y / 2) * width + x / 2];
    }
}