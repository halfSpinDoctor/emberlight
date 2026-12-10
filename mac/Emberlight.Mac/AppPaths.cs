namespace Emberlight.Mac;

/// <summary>Mac-only file locations; .NET's <see cref="Environment.SpecialFolder.ApplicationData"/> maps to
/// ~/.config on macOS, not ~/Library/Application Support, so the settings path is built by hand here. The home
/// folder is <see cref="Environment.SpecialFolder.UserProfile"/>: <c>Personal</c> is the home folder on
/// net8.0-macos but ~/Documents on net10.0-macos, which silently moved the settings file (found 2026-11-25).</summary>
internal static class AppPaths
{
    public static string SettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Emberlight", "settings.json");

    public static string MacSettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Emberlight", "mac-settings.json");

    /// <summary>Folder for the Core ML upscaling models (not part of the repository; see Imaging/ImageUpscaler.cs).</summary>
    public static string UpscaleModelsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Emberlight", "Models");

    /// <summary>The upscaling model for <paramref name="width"/> x <paramref name="height"/> tiles (RealESRGANx2-W8A8-256x384.mlpackage ...).</summary>
    public static string UpscaleModelPath(UpscaleModel model, int width, int height) => Path.Combine(UpscaleModelsFolder, UpscaleModelName(model, width, height) + ".mlpackage");

    private static string UpscaleModelName(UpscaleModel model, int width, int height)
        => $"{model switch { UpscaleModel.RealEsrgan => "RealESRGANx2-W8A8", _ => throw new ArgumentOutOfRangeException(nameof(model)) }}-{width}x{height}";

    /// <summary>Where the compiled form of that model is kept, so it is compiled only once (and again if the package changes).</summary>
    public static string UpscaleCompiledModelPath(UpscaleModel model, int width, int height) => Path.Combine(UpscaleModelsFolder, UpscaleModelName(model, width, height) + ".mlmodelc");
}
