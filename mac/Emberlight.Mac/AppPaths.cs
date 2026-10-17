namespace Emberlight.Mac;

/// <summary>Mac-only file locations; .NET's <see cref="Environment.SpecialFolder.ApplicationData"/> maps to
/// ~/.config on macOS, not ~/Library/Application Support, so the settings path is built by hand here.</summary>
internal static class AppPaths
{
    public static string SettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Personal),
        "Library", "Application Support", "Emberlight", "settings.json");
}
