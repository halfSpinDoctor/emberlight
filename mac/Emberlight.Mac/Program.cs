using System.Diagnostics;

namespace Emberlight.Mac;

internal static class Program
{
    private static void Main(string[] args)
    {
        // Developer check of the AI upscaler without the UI: Emberlight --upscale-test in.jpg out.png [runs]
        if (args.Length >= 3 && args[0] == "--upscale-test") { UpscaleTest(args); return; }
        // Memory soak of the upscaler, on a long-lived worker thread like UpscaleService's: Emberlight --upscale-soak in.jpg [runs]
        if (args.Length >= 2 && args[0] == "--upscale-soak") { UpscaleSoak(args); return; }
        if (args.Length >= 2 && args[0] == "--indicator-test") { IndicatorTest(args[1]); return; }
        if (args.Length >= 2 && args[0] == "--prefs-test") { NSApplication.Init(); PreferencesWindow.RenderUpscalingTab(args[1]); Console.WriteLine("wrote " + args[1]); return; }
        NSApplication.Init();
        NSApplication.SharedApplication.Delegate = new AppDelegate();
        NSApplication.Main(args);
    }

    /// <summary>Draws the lower-left upscale badge in several states (dim/lit, queue empty to full) as PNG files (output prefix + state number), to look at it without running a slideshow.</summary>
    private static void IndicatorTest(string prefix)
    {
        NSApplication.Init();
        var states = new (bool Lit, double Fill, bool Waiting)[] { (false, 0, false), (true, 0, false), (true, 0.25, false), (true, 0.5, false), (false, 0.75, false), (true, 1, false), (false, 0.5, true), (false, 1, true), (false, 0, true) };
        var view = new UpscaleIndicator { Hidden = false };
        for (int i = 0; i < states.Length; i++)
        {
            view.Set(states[i].Lit, states[i].Fill, states[i].Waiting);
            var tile = view.BitmapImageRepForCachingDisplayInRect(view.Bounds)!;
            view.CacheDisplay(view.Bounds, tile);
            File.WriteAllBytes($"{prefix}{i}.png", tile.RepresentationUsingTypeProperties(NSBitmapImageFileType.Png, new NSDictionary())!.ToArray());
        }
        Console.WriteLine("wrote " + prefix + "0.." + (states.Length - 1));
    }

    /// <summary>Decodes and upscales one picture over and over on a dedicated thread (the way <see cref="UpscaleService"/>'s worker does)
    /// and prints the process's memory every few runs, to check that long slideshows don't grow without limit.</summary>
    private static void UpscaleSoak(string[] args)
    {
        int runs = args.Length > 2 ? int.Parse(args[2]) : 200;
        var up = new ImageUpscaler();
        var cache = new UpscaleCache(256L * 1024 * 1024);
        var thread = new Thread(() =>
        {
            long tilesTotal = 0;
            for (int i = 1; i <= runs; i++)
            {
                using (var result = UpscaleService.RunJob(up, args[1], UpscaleModel.RealEsrgan, true, out int tiles))
                {
                    if (result == null) { Console.WriteLine("upscale failed: " + (up.LoadError ?? "cannot read " + args[1])); return; }
                    tilesTotal += tiles;
                    cache.Store(args[1], result, "soak" + i);   // a new variant (key) each run, so the PNG write happens every time
                }
                if (i == 1 || i % 10 == 0)
                    Console.WriteLine($"run {i}: tiles {tilesTotal}, footprint {MemoryProbe.FootprintMB():F0} MB, managed {GC.GetTotalMemory(false) / 1048576.0:F0} MB");
            }
        }) { IsBackground = true, Name = "upscale soak" };
        thread.Start();
        thread.Join();
        cache.Delete();
    }

    private static void UpscaleTest(string[] args)
    {
        var up = new ImageUpscaler();
        var model = UpscaleModel.RealEsrgan;
        Console.WriteLine($"model {model} available: {ImageUpscaler.IsInstalled(model)}");
        var loaded = SlideDecoder.Load(args[1], 0);
        if (loaded == null) { Console.WriteLine("cannot read " + args[1]); return; }
        Console.WriteLine($"source {loaded.Bitmap.Width}x{loaded.Bitmap.Height}");
        int runs = args.Length > 3 ? int.Parse(args[3]) : 3;
        CoreGraphics.CGImage? last = null;
        for (int i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            last = up.Upscale(loaded.Bitmap, model, !args.Contains("nocolour"), out int tiles);
            double total = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"run {i}: {total:F0} ms, {tiles} tiles, result {(last == null ? "null (" + up.LoadError + ")" : last.Width + "x" + last.Height)}; model load {up.LastLoadMs:F0} ms");
            var b = up.LastBreakdown;
            Console.WriteLine($"       read {b.Read:F0}, fill {b.Fill:F0}, model {b.Predict:F0}, copy {b.Copy:F0}, colour {b.Colour:F0}, make image {b.Make:F0}");
            if (last != null && i == runs - 1)
            {
                var tmp = Path.Combine(Path.GetTempPath(), "upscale-test-cache");
                sw.Restart();
                string? file = null;
                try { Directory.CreateDirectory(tmp); file = tmp + "/x.png"; using var d = ImageIO.CGImageDestination.Create(NSUrl.FromFilename(file), "public.png", 1)!; d.AddImage(last); d.Close(); } catch { }
                double enc = sw.Elapsed.TotalMilliseconds; sw.Restart();
                var back = file == null ? null : UpscaleCache.Read(file);
                Console.WriteLine($"       PNG write {enc:F0} ms ({(file == null ? 0 : new FileInfo(file).Length / 1048576.0):F1} MB), PNG read back {sw.Elapsed.TotalMilliseconds:F0} ms ({back?.Width}x{back?.Height})");
            }
        }
        if (last != null)
        {
            using var dest = ImageIO.CGImageDestination.Create(NSUrl.FromFilename(args[2]), "public.png", 1)!;
            dest.AddImage(last);
            dest.Close();
            Console.WriteLine("wrote " + args[2]);
        }
    }
}
