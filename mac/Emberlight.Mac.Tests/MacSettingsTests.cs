using Emberlight.Mac;

namespace Emberlight.Mac.Tests;

internal static class MacSettingsTests
{
    public static void Run()
    {
        T.Group("MacSettings");
        string dir = Path.Combine(Path.GetTempPath(), "emberlight-macsettings-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "mac-settings.json");
        try
        {
            T.Run("missing file gives defaults", () =>
            {
                var d = MacSettings.Load(path);
                T.Eq(SlideshowStacking.AboveEverything, d.SlideshowStacking);
                T.True(!d.SlideshowInOwnSpace);
            });
            T.Run("save then load round trips", () =>
            {
                T.True(MacSettings.Save(new MacSettings { SlideshowStacking = SlideshowStacking.Normal, SlideshowInOwnSpace = true }, path));
                var r = MacSettings.Load(path);
                T.Eq(SlideshowStacking.Normal, r.SlideshowStacking);
                T.True(r.SlideshowInOwnSpace);
            });
            T.Run("unknown stacking value falls back to the default", () =>
            {
                File.WriteAllText(path, "{ \"SlideshowStacking\": 42 }");
                T.Eq(SlideshowStacking.AboveEverything, MacSettings.Load(path).SlideshowStacking);
            });
            T.Run("beat settings default, round trip, and clamp out-of-range values", () =>
            {
                var d = new MacSettings();
                T.Eq(120.0, d.BeatHalveAboveBpm);
                T.Eq(15.0, d.BeatWindowSeconds);
                T.Eq(0.5, d.BeatFallbackSeconds);
                T.True(d.BeatShowDebug);
                T.Eq(100.0, d.BeatLeadMs);
                T.Eq(0.10, d.BeatLockConfidence);
                T.Eq(0.05, d.BeatReleaseConfidence);
                T.True(MacSettings.Save(new MacSettings { BeatLockConfidence = 0.3, BeatReleaseConfidence = 0.2 }, path));
                var conf = MacSettings.Load(path);
                T.Eq(0.3, conf.BeatLockConfidence);
                T.Eq(0.2, conf.BeatReleaseConfidence);
                File.WriteAllText(path, "{ \"BeatLockConfidence\": 0.2, \"BeatReleaseConfidence\": 0.5 }");
                T.Eq(0.05, MacSettings.Load(path).BeatReleaseConfidence);   // release above lock: back to the default
                File.WriteAllText(path, "{ \"BeatLockConfidence\": 7 }");
                T.Eq(0.10, MacSettings.Load(path).BeatLockConfidence);
                T.True(MacSettings.Save(new MacSettings { BeatLeadMs = -80 }, path));
                T.Eq(-80.0, MacSettings.Load(path).BeatLeadMs);
                File.WriteAllText(path, "{ \"BeatLeadMs\": 9000 }");
                T.Eq(100.0, MacSettings.Load(path).BeatLeadMs);
                T.True(MacSettings.Save(new MacSettings { BeatHalveAboveBpm = 140, BeatWindowSeconds = 20, BeatFallbackSeconds = 1, BeatShowDebug = false }, path));
                var r = MacSettings.Load(path);
                T.True(!r.BeatShowDebug);
                T.Eq(140.0, r.BeatHalveAboveBpm);
                T.Eq(20.0, r.BeatWindowSeconds);
                T.Eq(1.0, r.BeatFallbackSeconds);
                File.WriteAllText(path, "{ \"BeatHalveAboveBpm\": 5, \"BeatWindowSeconds\": 999, \"BeatFallbackSeconds\": 0 }");
                var bad = MacSettings.Load(path);
                T.Eq(120.0, bad.BeatHalveAboveBpm);
                T.Eq(15.0, bad.BeatWindowSeconds);
                T.Eq(0.5, bad.BeatFallbackSeconds);
            });
            T.Run("corrupt file gives defaults", () =>
            {
                File.WriteAllText(path, "not json");
                T.True(!MacSettings.Load(path).SlideshowInOwnSpace);
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
