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

    /// <summary>The Core ML upscaling model (not part of the repository; see Imaging/ImageUpscaler.cs).</summary>
    public static string UpscaleModelPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Emberlight", "Models", "RealESRGANx2.mlpackage");

    /// <summary>Where the compiled form of that model is kept, so it is compiled only once (and again if the package changes).</summary>
    public static string UpscaleCompiledModelPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "Emberlight", "Models", "RealESRGANx2.mlmodelc");
}
