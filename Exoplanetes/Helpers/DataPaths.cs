namespace Exoplanetes.Helpers;

/// <summary>
/// The one place Exoplanetes keeps its data, shared by the Command Palette extension (packaged) and the
/// standalone launcher (unpackaged):
/// <list type="bullet">
/// <item>%APPDATA%\Exoplanetes: play history, overrides, manual games, library cache, achievement and art caches.</item>
/// <item>%LOCALAPPDATA%\Exoplanetes: settings.json, secrets.json, icon cache, logs, launcher.json.</item>
/// </list>
/// The extension's manifest turns off MSIX file-system write virtualization, so its writes land in these real
/// folders instead of the package's private LocalCache. Older extension builds wrote there; SharedDataMigration
/// merges that data in once.
/// </summary>
internal static class DataPaths
{
    public const string FolderName = "Exoplanetes";

    /// <summary>%APPDATA%\Exoplanetes (JSON stores and caches).</summary>
    public static string RoamingDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        FolderName);

    /// <summary>%LOCALAPPDATA%\Exoplanetes (settings, secrets, icon cache, logs).</summary>
    public static string LocalDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        FolderName);

    public static string Roaming(params string[] parts) => Path.Combine([RoamingDir, .. parts]);

    public static string Local(params string[] parts) => Path.Combine([LocalDir, .. parts]);
}
