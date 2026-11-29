using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Helpers;

internal sealed partial class SettingsManager : JsonSettingsManager
{
    private const string Namespace = "Exoplanetes";

    private static string Namespaced(string propertyName) => $"{Namespace}.{propertyName}";

    private readonly ToggleSetting _scanSteam = new(
        Namespaced(nameof(ScanSteam)),
        "Scan Steam library",
        "Discover installed games from Steam libraries when you run a library scan.",
        true);

    private readonly ToggleSetting _scanEpic = new(
        Namespaced(nameof(ScanEpic)),
        "Scan Epic Games library",
        "Discover installed games from Epic Games Launcher manifests when you run a library scan.",
        true);

    private readonly ToggleSetting _scanGog = new(
        Namespaced(nameof(ScanGog)),
        "Scan GOG Galaxy library",
        "Discover installed GOG games from the local Windows Registry when you run a library scan.",
        true);

    private readonly ToggleSetting _scanXbox = new(
        Namespaced(nameof(ScanXbox)),
        "Scan Xbox / PC Game Pass library",
        "Discover installed Xbox and Microsoft Store PC games when you run a library scan.",
        true);

    private readonly ToggleSetting _scanQuiver = new(
        Namespaced(nameof(ScanQuiver)),
        "Scan Quiver / RecompLauncher library",
        "Discover native PC ports and static recompilations from Quiver Launcher and RecompLauncher.",
        true);

    private readonly TextSetting _quiverFolder = new(
        Namespaced(nameof(QuiverFolder)),
        "Custom Quiver / RecompLauncher folder (optional)",
        "Leave blank to auto-detect %APPDATA%\\com.quiverlauncher.app and legacy RecompLauncher paths.",
        string.Empty);

    private readonly ToggleSetting _scanLocalFolders = new(
        Namespaced(nameof(ScanLocalFolders)),
        "Scan custom local folders",
        "Discover standalone games, .exe files, and shortcuts from the folders listed below when you run a scan.",
        true);

    private readonly TextSetting _localFolders = new(
        Namespaced(nameof(LocalFolders)),
        "Local game folders",
        "Semicolon-separated (or newline-separated) folder paths to scan, e.g. C:\\Games; D:\\Games",
        string.Empty);

    private readonly ChoiceSetSetting _scanDepth = new(
        Namespaced(nameof(ScanDepth)),
        "Local folder scan depth",
        "How deep to search inside each local game folder.",
        [
            new ChoiceSetSetting.Choice("Top folder only (1 level)", "1"),
            new ChoiceSetSetting.Choice("Game subfolders (2 levels - Recommended)", "2"),
            new ChoiceSetSetting.Choice("Deep subfolders (3 levels)", "3"),
        ]);

    private readonly ToggleSetting _includeShortcuts = new(
        Namespaced(nameof(IncludeShortcuts)),
        "Include .lnk and .url shortcuts",
        "Discover Windows shortcut (.lnk) and web/launcher shortcut (.url) files in local folders.",
        true);

    private readonly ToggleSetting _trackPlaytimeSessions = new(
        Namespaced(nameof(TrackPlaytimeSessions)),
        "Track playtime sessions on launch",
        "Record play session duration for games launched through Exoplanetes with 0% idle CPU.",
        true);

    private readonly TextSetting _saveBackupFolder = new(
        Namespaced(nameof(SaveBackupFolder)),
        "Save backup destination folder",
        "Where ZIP and Ludusavi save backups are stored (defaults to Documents\\Exoplanetes Backups).",
        string.Empty);

    private readonly TextSetting _ludusaviPath = new(
        Namespaced(nameof(LudusaviPath)),
        "Ludusavi CLI executable path (optional)",
        "Leave blank to auto-detect ludusavi.exe from PATH for automatic save discovery.",
        string.Empty);

    private readonly ToggleSetting _showDetailsPane = new(
        Namespaced(nameof(ShowDetailsPane)),
        "Show game preview pane",
        "Display cover art, install path, playtime, status, and last played details beside results.",
        true);

    public bool ScanSteam => _scanSteam.Value;
    public bool ScanEpic => _scanEpic.Value;
    public bool ScanGog => _scanGog.Value;
    public bool ScanXbox => _scanXbox.Value;
    public bool ScanQuiver => _scanQuiver.Value;
    public string QuiverFolder => _quiverFolder.Value ?? string.Empty;
    public bool ScanLocalFolders => _scanLocalFolders.Value;
    public string LocalFolders => _localFolders.Value ?? string.Empty;
    public int ScanDepth => int.TryParse(_scanDepth.Value, out var depth) ? depth : 2;
    public bool IncludeShortcuts => _includeShortcuts.Value;
    public bool TrackPlaytimeSessions => _trackPlaytimeSessions.Value;
    public string SaveBackupFolder => _saveBackupFolder.Value ?? string.Empty;
    public string LudusaviPath => _ludusaviPath.Value ?? string.Empty;
    public bool ShowDetailsPane => _showDetailsPane.Value;

    public event EventHandler? Changed;

    public SettingsManager()
    {
        FilePath = SettingsJsonPath();

        Settings.Add(_scanSteam);
        Settings.Add(_scanEpic);
        Settings.Add(_scanGog);
        Settings.Add(_scanXbox);
        Settings.Add(_scanQuiver);
        Settings.Add(_quiverFolder);
        Settings.Add(_scanLocalFolders);
        Settings.Add(_localFolders);
        Settings.Add(_scanDepth);
        Settings.Add(_includeShortcuts);
        Settings.Add(_trackPlaytimeSessions);
        Settings.Add(_saveBackupFolder);
        Settings.Add(_ludusaviPath);
        Settings.Add(_showDetailsPane);

        LoadSettings();

        if (string.IsNullOrWhiteSpace(_scanDepth.Value))
        {
            _scanDepth.Value = "2";
            SaveSettings();
        }

        Settings.SettingsChanged += (_, _) =>
        {
            SaveSettings();
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public void UpdateScanConfiguration(
        bool scanSteam,
        bool scanEpic,
        bool scanGog,
        bool scanXbox,
        bool scanQuiver,
        string quiverFolder,
        bool scanLocalFolders,
        string localFolders,
        string scanDepth,
        bool includeShortcuts,
        bool trackPlaytimeSessions,
        string saveBackupFolder,
        string ludusaviPath)
    {
        _scanSteam.Value = scanSteam;
        _scanEpic.Value = scanEpic;
        _scanGog.Value = scanGog;
        _scanXbox.Value = scanXbox;
        _scanQuiver.Value = scanQuiver;
        _quiverFolder.Value = quiverFolder;
        _scanLocalFolders.Value = scanLocalFolders;
        _localFolders.Value = localFolders;
        _scanDepth.Value = scanDepth;
        _includeShortcuts.Value = includeShortcuts;
        _trackPlaytimeSessions.Value = trackPlaytimeSessions;
        _saveBackupFolder.Value = saveBackupFolder;
        _ludusaviPath.Value = ludusaviPath;

        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool AddLocalFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        var normalized = Path.GetFullPath(folderPath.Trim().Trim('"'));
        var existing = LocalFolderScanner.ParseFolders(LocalFolders).ToList();
        if (existing.Any(f => f.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        existing.Add(normalized);
        _scanLocalFolders.Value = true;
        _localFolders.Value = string.Join("; ", existing);
        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal static string SettingsJsonPath()
    {
        var directory = Utilities.BaseSettingsPath("Exoplanetes");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "settings.json");
    }
}
