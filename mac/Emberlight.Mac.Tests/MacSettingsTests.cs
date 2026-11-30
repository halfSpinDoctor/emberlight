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
            T.Run("corrupt file gives defaults", () =>
            {
                File.WriteAllText(path, "not json");
                T.True(!MacSettings.Load(path).SlideshowInOwnSpace);
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
