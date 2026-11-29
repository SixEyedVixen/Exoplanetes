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
        "Discover installed games from Steam libraries automatically.",
        true);

    private readonly ToggleSetting _scanEpic = new(
        Namespaced(nameof(ScanEpic)),
        "Scan Epic Games library",
        "Discover installed games from Epic Games Launcher manifests automatically.",
        true);

    private readonly ToggleSetting _scanGog = new(
        Namespaced(nameof(ScanGog)),
        "Scan GOG Galaxy library",
        "Discover installed GOG games from the local Windows Registry automatically.",
        true);

    private readonly ToggleSetting _scanXbox = new(
        Namespaced(nameof(ScanXbox)),
        "Scan Xbox / PC Game Pass library",
        "Discover installed Xbox and Microsoft Store PC games from local manifests automatically.",
        true);

    private readonly ToggleSetting _scanLocalFolders = new(
        Namespaced(nameof(ScanLocalFolders)),
        "Scan custom local folders",
        "Discover standalone games, .exe files, and shortcuts from the folders listed below.",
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

    private readonly ToggleSetting _showDetailsPane = new(
        Namespaced(nameof(ShowDetailsPane)),
        "Show game preview pane",
        "Display cover art, install path, playtime, and last played details beside results.",
        true);

    public bool ScanSteam => _scanSteam.Value;
    public bool ScanEpic => _scanEpic.Value;
    public bool ScanGog => _scanGog.Value;
    public bool ScanXbox => _scanXbox.Value;
    public bool ScanLocalFolders => _scanLocalFolders.Value;
    public string LocalFolders => _localFolders.Value ?? string.Empty;
    public int ScanDepth => int.TryParse(_scanDepth.Value, out var depth) ? depth : 2;
    public bool IncludeShortcuts => _includeShortcuts.Value;
    public bool ShowDetailsPane => _showDetailsPane.Value;

    public event EventHandler? Changed;

    public SettingsManager()
    {
        FilePath = SettingsJsonPath();

        Settings.Add(_scanSteam);
        Settings.Add(_scanEpic);
        Settings.Add(_scanGog);
        Settings.Add(_scanXbox);
        Settings.Add(_scanLocalFolders);
        Settings.Add(_localFolders);
        Settings.Add(_scanDepth);
        Settings.Add(_includeShortcuts);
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
        bool scanLocalFolders,
        string localFolders,
        string scanDepth,
        bool includeShortcuts)
    {
        _scanSteam.Value = scanSteam;
        _scanEpic.Value = scanEpic;
        _scanGog.Value = scanGog;
        _scanXbox.Value = scanXbox;
        _scanLocalFolders.Value = scanLocalFolders;
        _localFolders.Value = localFolders;
        _scanDepth.Value = scanDepth;
        _includeShortcuts.Value = includeShortcuts;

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
