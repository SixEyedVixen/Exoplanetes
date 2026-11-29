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

    private readonly ToggleSetting _scanEmulators = new(
        Namespaced(nameof(ScanEmulators)),
        "Scan Console & Handheld Emulators",
        "Discover ROMs and direct-launch targets from RetroArch, Dolphin, PCSX2, RPCS3, PPSSPP, Ryujinx, Azahar, and mGBA.",
        true);

    private readonly TextSetting _emulatorRomMappings = new(
        Namespaced(nameof(EmulatorRomMappings)),
        "Custom Emulator ROM mappings (optional)",
        "One per line: Emulator | ExePath (optional) | RomFolder | CorePath (optional), e.g. Dolphin | C:\\Emulators\\Dolphin\\Dolphin.exe | D:\\ROMs\\GC",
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

    private readonly ToggleSetting _enableAchievements = new(
        Namespaced(nameof(EnableAchievements)),
        "Enable local achievements (Steam, Steam emulators & Achievement Watcher)",
        "Read local Steam appcache stats and Goldberg/GSE/Nemirtingas/RUNE/AW achievement files with zero API keys.",
        true);

    private readonly ToggleSetting _achievementWatcherEnabled = new(
        Namespaced(nameof(AchievementWatcherEnabled)),
        "Enable live Achievement Watcher alerts (live-alerts)",
        "Watch Steam and emulator achievement files for real-time unlocks/progress and send alerts to live-alerts (0 MB when OFF).",
        true);

    private readonly ToggleSetting _liveAlertsUseHttpFallback = new(
        Namespaced(nameof(LiveAlertsUseHttpFallback)),
        "Use live-alerts HTTP Bridge fallback",
        "If live-alerts is not reachable via WM_COPYDATA, post achievement JSON to http://127.0.0.1:<port>/event.",
        true);

    private readonly TextSetting _liveAlertsBridgePort = new(
        Namespaced(nameof(LiveAlertsBridgePort)),
        "live-alerts Bridge HTTP port",
        "Localhost port used by live-alerts Bridge fallback (default 6469).",
        "6469");

    private readonly ToggleSetting _enableRetroAchievements = new(
        Namespaced(nameof(EnableRetroAchievements)),
        "Enable RetroAchievements (Emulators Only)",
        "Query RetroAchievements progress strictly for emulated console/handheld ROMs (never PC store games).",
        false);

    private readonly TextSetting _retroAchievementsUsername = new(
        Namespaced(nameof(RetroAchievementsUsername)),
        "RetroAchievements username",
        "Your RetroAchievements.org username (used only for emulator games when RetroAchievements is enabled).",
        string.Empty);

    private readonly TextSetting _retroAchievementsApiKey = new(
        Namespaced(nameof(RetroAchievementsApiKey)),
        "RetroAchievements Web API key",
        "Found in RetroAchievements.org Settings -> Keys. Saved encrypted for your Windows account (this box clears after saving).",
        string.Empty);

    private readonly ToggleSetting _enableIgdbArtwork = new(
        Namespaced(nameof(EnableIgdbArtwork)),
        "Enable IGDB artwork enrichment (toggleable)",
        "Allow on-demand downloading of covers, heroes, and screenshots from IGDB into local disk cache.",
        false);

    private readonly TextSetting _igdbClientId = new(
        Namespaced(nameof(IgdbClientId)),
        "IGDB / Twitch Client ID",
        "Free Twitch Developer Client ID used only when IGDB artwork enrichment is toggled on.",
        string.Empty);

    private readonly TextSetting _igdbClientSecret = new(
        Namespaced(nameof(IgdbClientSecret)),
        "IGDB / Twitch Client Secret",
        "Free Twitch Developer Client Secret, used only for IGDB artwork. Saved encrypted for your Windows account (this box clears after saving).",
        string.Empty);

    private readonly ToggleSetting _launchDirectly = new(
        Namespaced(nameof(LaunchDirectly)),
        "Launch games directly (skip launcher windows)",
        "Steam games start with 'steam -silent -applaunch' so the Steam library window never pops up; Steam still runs quietly in the tray for DRM, overlay and cloud saves. Off = normal steam:// launch.",
        false);

    private readonly ToggleSetting _alertRarityEnabled = new(
        Namespaced(nameof(AlertRarityEnabled)),
        "Show Steam rarity in achievement alerts",
        "Look up how many players have each achievement (Steam's public stats, no key needed) so live-alerts can show rarity and bronze/silver/gold/platinum styling. Cached for 7 days per game.",
        false);

    private readonly ToggleSetting _retroAchievementsLiveAlerts = new(
        Namespaced(nameof(RetroAchievementsLiveAlerts)),
        "Live RetroAchievements alerts while playing",
        "While an emulator game launched from Exoplanetes is running, check RetroAchievements about once a minute and send new unlocks to live-alerts. Stops when the game closes.",
        true);

    private readonly ToggleSetting _autoBackupOnExit = new(
        Namespaced(nameof(AutoBackupOnExit)),
        "Back up saves automatically when a game closes",
        "After a tracked play session ends, back up that game's save folder (or use Ludusavi when no folder is set and Ludusavi is installed).",
        false);

    private readonly ToggleSetting _showDetailsPane = new(
        Namespaced(nameof(ShowDetailsPane)),
        "Show game preview pane",
        "Display cover art, install path, playtime, achievements, status, notes, and last played details beside results.",
        true);

    public bool ScanSteam => _scanSteam.Value;
    public bool ScanEpic => _scanEpic.Value;
    public bool ScanGog => _scanGog.Value;
    public bool ScanXbox => _scanXbox.Value;
    public bool ScanQuiver => _scanQuiver.Value;
    public string QuiverFolder => _quiverFolder.Value ?? string.Empty;
    public bool ScanEmulators => _scanEmulators.Value;
    public string EmulatorRomMappings => _emulatorRomMappings.Value ?? string.Empty;
    public bool ScanLocalFolders => _scanLocalFolders.Value;
    public string LocalFolders => _localFolders.Value ?? string.Empty;
    public int ScanDepth => int.TryParse(_scanDepth.Value, out var depth) ? depth : 2;
    public bool IncludeShortcuts => _includeShortcuts.Value;
    public bool TrackPlaytimeSessions => _trackPlaytimeSessions.Value;
    public string SaveBackupFolder => _saveBackupFolder.Value ?? string.Empty;
    public string LudusaviPath => _ludusaviPath.Value ?? string.Empty;
    public bool EnableAchievements => _enableAchievements.Value;
    public bool AchievementWatcherEnabled => _achievementWatcherEnabled.Value;
    public bool LiveAlertsUseHttpFallback => _liveAlertsUseHttpFallback.Value;
    public int LiveAlertsBridgePort => int.TryParse(_liveAlertsBridgePort.Value, out var port) && port is >= 1024 and <= 65535 ? port : 6469;
    public bool EnableRetroAchievements => _enableRetroAchievements.Value;
    public string RetroAchievementsUsername => _retroAchievementsUsername.Value ?? string.Empty;
    public string RetroAchievementsApiKey => SecretStore.Get(nameof(RetroAchievementsApiKey));
    public bool EnableIgdbArtwork => _enableIgdbArtwork.Value;
    public string IgdbClientId => _igdbClientId.Value ?? string.Empty;
    public string IgdbClientSecret => SecretStore.Get(nameof(IgdbClientSecret));
    public bool LaunchDirectly => _launchDirectly.Value;
    public bool ShowDetailsPane => _showDetailsPane.Value;
    public bool AlertRarityEnabled => _alertRarityEnabled.Value;
    public bool RetroAchievementsLiveAlerts => _retroAchievementsLiveAlerts.Value;
    public bool AutoBackupOnExit => _autoBackupOnExit.Value;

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
        Settings.Add(_scanEmulators);
        Settings.Add(_emulatorRomMappings);
        Settings.Add(_scanLocalFolders);
        Settings.Add(_localFolders);
        Settings.Add(_scanDepth);
        Settings.Add(_includeShortcuts);
        Settings.Add(_trackPlaytimeSessions);
        Settings.Add(_saveBackupFolder);
        Settings.Add(_ludusaviPath);
        Settings.Add(_enableAchievements);
        Settings.Add(_achievementWatcherEnabled);
        Settings.Add(_liveAlertsUseHttpFallback);
        Settings.Add(_liveAlertsBridgePort);
        Settings.Add(_enableRetroAchievements);
        Settings.Add(_retroAchievementsUsername);
        Settings.Add(_retroAchievementsApiKey);
        Settings.Add(_enableIgdbArtwork);
        Settings.Add(_igdbClientId);
        Settings.Add(_igdbClientSecret);
        Settings.Add(_launchDirectly);
        Settings.Add(_alertRarityEnabled);
        Settings.Add(_retroAchievementsLiveAlerts);
        Settings.Add(_autoBackupOnExit);
        Settings.Add(_showDetailsPane);

        LoadSettings();

        if (MoveSecretsOutOfSettings())
        {
            SaveSettings();
        }

        if (string.IsNullOrWhiteSpace(_scanDepth.Value))
        {
            _scanDepth.Value = "2";
            SaveSettings();
        }

        Settings.SettingsChanged += (_, _) =>
        {
            // A key typed into the PowerToys settings page lands in the plain TextSetting first;
            // move it into the encrypted store before settings.json is written.
            MoveSecretsOutOfSettings();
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

    /// <summary>
    /// Moves any plain-text API key / client secret (from older versions or the PowerToys settings page)
    /// into <see cref="SecretStore"/> and blanks the plain copy. Returns true when something moved.
    /// </summary>
    private bool MoveSecretsOutOfSettings()
    {
        bool moved = false;
        foreach (var (setting, name) in new[]
        {
            (_retroAchievementsApiKey, nameof(RetroAchievementsApiKey)),
            (_igdbClientSecret, nameof(IgdbClientSecret)),
        })
        {
            var plain = setting.Value?.Trim();
            if (string.IsNullOrEmpty(plain))
            {
                continue;
            }

            try
            {
                SecretStore.Set(name, plain);
                setting.Value = string.Empty;
                moved = true;
            }
            catch
            {
                // Keep the plain value rather than lose the key if encryption is unavailable.
            }
        }

        return moved;
    }

    public void UpdateLiveAlertExtras(bool alertRarityEnabled, bool retroAchievementsLiveAlerts)
    {
        _alertRarityEnabled.Value = alertRarityEnabled;
        _retroAchievementsLiveAlerts.Value = retroAchievementsLiveAlerts;
        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetAutoBackupOnExit(bool enabled)
    {
        _autoBackupOnExit.Value = enabled;
        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateIntegrationsConfiguration(
        bool scanEmulators,
        string emulatorRomMappings,
        bool enableAchievements,
        bool achievementWatcherEnabled,
        bool liveAlertsUseHttpFallback,
        string liveAlertsBridgePort,
        bool enableRetroAchievements,
        string retroAchievementsUsername,
        string retroAchievementsApiKey,
        bool enableIgdbArtwork,
        string igdbClientId,
        string igdbClientSecret)
    {
        _scanEmulators.Value = scanEmulators;
        _emulatorRomMappings.Value = emulatorRomMappings;
        _enableAchievements.Value = enableAchievements;
        _achievementWatcherEnabled.Value = achievementWatcherEnabled;
        _liveAlertsUseHttpFallback.Value = liveAlertsUseHttpFallback;
        _liveAlertsBridgePort.Value = int.TryParse(liveAlertsBridgePort, out var port) && port is >= 1024 and <= 65535
            ? port.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "6469";
        _enableRetroAchievements.Value = enableRetroAchievements;
        _retroAchievementsUsername.Value = retroAchievementsUsername;
        SecretStore.Set(nameof(RetroAchievementsApiKey), retroAchievementsApiKey);
        _retroAchievementsApiKey.Value = string.Empty;
        _enableIgdbArtwork.Value = enableIgdbArtwork;
        _igdbClientId.Value = igdbClientId;
        SecretStore.Set(nameof(IgdbClientSecret), igdbClientSecret);
        _igdbClientSecret.Value = string.Empty;

        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetAchievementWatcherEnabled(bool enabled)
    {
        _achievementWatcherEnabled.Value = enabled;
        SaveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetLaunchDirectly(bool enabled)
    {
        _launchDirectly.Value = enabled;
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
