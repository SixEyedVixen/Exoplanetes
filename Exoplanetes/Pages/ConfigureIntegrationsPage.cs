using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed class IntegrationsFormPayload
{
    public string? ScanEmulators { get; set; }
    public string? EmulatorRomMappings { get; set; }
    public string? EnableAchievements { get; set; }
    public string? AchievementWatcherEnabled { get; set; }
    public string? LiveAlertsUseHttpFallback { get; set; }
    public string? LiveAlertsBridgePort { get; set; }
    public string? EnableRetroAchievements { get; set; }
    public string? RetroAchievementsUsername { get; set; }
    public string? RetroAchievementsApiKey { get; set; }
    public string? EnableIgdbArtwork { get; set; }
    public string? IgdbClientId { get; set; }
    public string? IgdbClientSecret { get; set; }
    public string? AlertRarityEnabled { get; set; }
    public string? RetroAchievementsLiveAlerts { get; set; }
    public string? SteamLaunchMode { get; set; }
    public string? SyncUninstalledOwnedGames { get; set; }
    public string? SteamWebApiKey { get; set; }
    public string? EpicLaunchMode { get; set; }
}

internal sealed class IntegrationsFormData
{
    public string ScanEmulators { get; set; } = "true";
    public string EmulatorRomMappings { get; set; } = string.Empty;
    public string EnableAchievements { get; set; } = "true";
    public string AchievementWatcherEnabled { get; set; } = "true";
    public string LiveAlertsUseHttpFallback { get; set; } = "true";
    public string LiveAlertsBridgePort { get; set; } = "6469";
    public string EnableRetroAchievements { get; set; } = "false";
    public string RetroAchievementsUsername { get; set; } = string.Empty;
    public string RetroAchievementsApiKey { get; set; } = string.Empty;
    public string EnableIgdbArtwork { get; set; } = "false";
    public string IgdbClientId { get; set; } = string.Empty;
    public string IgdbClientSecret { get; set; } = string.Empty;
    public string AlertRarityEnabled { get; set; } = "false";
    public string RetroAchievementsLiveAlerts { get; set; } = "true";
    public string SteamLaunchMode { get; set; } = "silent";
    public string SyncUninstalledOwnedGames { get; set; } = "false";
    public string SteamWebApiKey { get; set; } = string.Empty;
    public string EpicLaunchMode { get; set; } = "silent";
}

[JsonSerializable(typeof(IntegrationsFormPayload))]
[JsonSerializable(typeof(IntegrationsFormData))]
internal sealed partial class IntegrationsFormJsonContext : JsonSerializerContext;

/// <summary>
/// Dedicated configuration page for Emulator ROM scanning, Local + SteamEmu Achievements,
/// emulator-only RetroAchievements, and toggleable IGDB artwork enrichment.
/// Saving settings never triggers an automatic drive scan.
/// </summary>
internal sealed partial class ConfigureIntegrationsPage : ContentPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onSaved;
    private readonly Func<int>? _onScanNow;
    private readonly ConfigureIntegrationsForm _form;

    public ConfigureIntegrationsPage(SettingsManager settings, Action onSaved, Func<int>? onScanNow)
    {
        _settings = settings;
        _onSaved = onSaved;
        _onScanNow = onScanNow;
        _form = new ConfigureIntegrationsForm(settings, onSaved);

        Icon = new IconInfo("\uE7FC");
        Title = "Configure Emulators, Achievements, IGDB Artwork & Steam";
        Name = "Configure Emulators, Achievements & IGDB...";

        var commands = new List<IContextItem>();
        if (_onScanNow is not null)
        {
            commands.Add(new CommandContextItem(new ScanLibraryCommand(_onScanNow))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
            });
        }
        commands.Add(new CommandContextItem(new FetchMissingIgdbArtworkCommand(_settings, _onSaved)));
        commands.Add(new CommandContextItem(new OpenArtCacheFolderCommand()));
        Commands = [.. commands];
    }

    public override IContent[] GetContent()
    {
        _form.RefreshData();
        return [_form];
    }
}

internal sealed partial class ConfigureIntegrationsForm : FormContent
{
    private readonly SettingsManager _settings;
    private readonly Action _onSaved;

    public ConfigureIntegrationsForm(SettingsManager settings, Action onSaved)
    {
        _settings = settings;
        _onSaved = onSaved;

        TemplateJson = """
        {
            "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
            "type": "AdaptiveCard",
            "version": "1.6",
            "body": [
                {
                    "type": "TextBlock",
                    "text": "Emulators, Achievements & IGDB Artwork",
                    "weight": "Bolder",
                    "size": "Medium"
                },
                {
                    "type": "TextBlock",
                    "text": "Auto-detect ROMs across 13 emulators (RetroArch, Dolphin, PCSX2, RPCS3, PPSSPP, Ryujinx/Ryubing, Azahar, mGBA, DuckStation, Cemu, Xenia, melonDS, shadPS4), read local Steam/SteamEmu achievements, optionally enable RetroAchievements for emulators only, and toggle IGDB artwork downloads. Saving never scans drives automatically.",
                    "wrap": true,
                    "isSubtle": true
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanEmulators",
                    "title": "Scan Console & Handheld Emulators (RetroArch, Dolphin, PCSX2, RPCS3, PPSSPP, Ryujinx, Azahar, mGBA, DuckStation, Cemu, Xenia, melonDS, shadPS4)",
                    "value": "${ScanEmulators}"
                },
                {
                    "type": "Input.Text",
                    "id": "EmulatorRomMappings",
                    "label": "Custom Emulator ROM mappings (optional — one per line: Emulator | ExePath | RomFolder | CorePath)",
                    "placeholder": "Dolphin | C:\\Emulators\\Dolphin\\Dolphin.exe | D:\\ROMs\\GameCube",
                    "isMultiline": true,
                    "value": "${EmulatorRomMappings}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "EnableAchievements",
                    "title": "Enable Local Achievements (Steam appcache, Goldberg, GSE Fork, Nemirtingas, RUNE & Achievement Watcher)",
                    "value": "${EnableAchievements}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "AchievementWatcherEnabled",
                    "title": "Enable Live Achievement Watcher -> live-alerts (real-time unlocks & progress, 0 MB when OFF)",
                    "value": "${AchievementWatcherEnabled}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "LiveAlertsUseHttpFallback",
                    "title": "Use live-alerts HTTP Bridge Fallback (if WM_COPYDATA window is unavailable)",
                    "value": "${LiveAlertsUseHttpFallback}"
                },
                {
                    "type": "Input.Text",
                    "id": "LiveAlertsBridgePort",
                    "label": "live-alerts Bridge HTTP Port (default 6469)",
                    "placeholder": "6469",
                    "value": "${LiveAlertsBridgePort}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "AlertRarityEnabled",
                    "title": "Show Steam rarity in alerts (looks up global unlock % from Steam's public stats, no key, cached 7 days)",
                    "value": "${AlertRarityEnabled}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "EnableRetroAchievements",
                    "title": "Enable RetroAchievements (Emulators Only — never activates for PC store games)",
                    "value": "${EnableRetroAchievements}"
                },
                {
                    "type": "Input.Text",
                    "id": "RetroAchievementsUsername",
                    "label": "RetroAchievements Username (only used when RetroAchievements is ON)",
                    "placeholder": "Your RetroAchievements.org username",
                    "value": "${RetroAchievementsUsername}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "RetroAchievementsLiveAlerts",
                    "title": "Live RetroAchievements alerts while an emulator game is running (checks about once a minute, stops when the game closes)",
                    "value": "${RetroAchievementsLiveAlerts}"
                },
                {
                    "type": "Input.Text",
                    "id": "RetroAchievementsApiKey",
                    "label": "RetroAchievements Web API Key (RetroAchievements.org -> Settings -> Keys)",
                    "placeholder": "Paste your RetroAchievements Web API key (saved encrypted)",
                    "style": "password",
                    "value": "${RetroAchievementsApiKey}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "EnableIgdbArtwork",
                    "title": "Enable IGDB Artwork Enrichment (Toggleable — downloads covers, heroes & screenshots to local cache on demand)",
                    "value": "${EnableIgdbArtwork}"
                },
                {
                    "type": "Input.Text",
                    "id": "IgdbClientId",
                    "label": "IGDB / Twitch Client ID (only used when IGDB Artwork is toggled ON)",
                    "placeholder": "Free Twitch Developer Client ID",
                    "value": "${IgdbClientId}"
                },
                {
                    "type": "Input.Text",
                    "id": "IgdbClientSecret",
                    "label": "IGDB / Twitch Client Secret (only used when IGDB Artwork is toggled ON)",
                    "placeholder": "Free Twitch Developer Client Secret (saved encrypted)",
                    "style": "password",
                    "value": "${IgdbClientSecret}"
                },
                {
                    "type": "TextBlock",
                    "text": "Steam",
                    "weight": "Bolder",
                    "separator": true
                },
                {
                    "type": "Input.ChoiceSet",
                    "id": "SteamLaunchMode",
                    "label": "Steam launch mode",
                    "value": "${SteamLaunchMode}",
                    "choices": [
                        { "title": "Silent: no Steam window, Steam stays in the tray", "value": "silent" },
                        { "title": "Silent, and close Steam after playing (only when Exoplanetes started Steam)", "value": "silent-close" },
                        { "title": "Normal: steam:// link", "value": "normal" }
                    ]
                },
                {
                    "type": "Input.Toggle",
                    "id": "SyncUninstalledOwnedGames",
                    "title": "Show owned Steam games that are not installed (asks the Steam Web API during Scan Library; needs the key below)",
                    "value": "${SyncUninstalledOwnedGames}"
                },
                {
                    "type": "Input.Text",
                    "id": "SteamWebApiKey",
                    "label": "Steam Web API key (steamcommunity.com/dev/apikey, used only during Scan Library: owned-games list, and Steam achievements for games with nothing unlocked locally)",
                    "placeholder": "Paste your Steam Web API key (saved encrypted)",
                    "style": "password",
                    "value": "${SteamWebApiKey}"
                },
                {
                    "type": "TextBlock",
                    "text": "Epic Games",
                    "weight": "Bolder",
                    "separator": true
                },
                {
                    "type": "Input.ChoiceSet",
                    "id": "EpicLaunchMode",
                    "label": "Epic Games launch mode (games always start through the Epic Games Launcher)",
                    "value": "${EpicLaunchMode}",
                    "choices": [
                        { "title": "Silent: Epic stays in the tray", "value": "silent" },
                        { "title": "Normal: may show the Epic window", "value": "normal" }
                    ]
                }
            ],
            "actions": [
                {
                    "type": "Action.Submit",
                    "title": "Save Settings"
                }
            ]
        }
        """;

        RefreshData();
    }

    public void RefreshData()
    {
        var data = new IntegrationsFormData
        {
            ScanEmulators = _settings.ScanEmulators ? "true" : "false",
            EmulatorRomMappings = _settings.EmulatorRomMappings,
            EnableAchievements = _settings.EnableAchievements ? "true" : "false",
            AchievementWatcherEnabled = _settings.AchievementWatcherEnabled ? "true" : "false",
            LiveAlertsUseHttpFallback = _settings.LiveAlertsUseHttpFallback ? "true" : "false",
            LiveAlertsBridgePort = _settings.LiveAlertsBridgePort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            EnableRetroAchievements = _settings.EnableRetroAchievements ? "true" : "false",
            RetroAchievementsUsername = _settings.RetroAchievementsUsername,
            RetroAchievementsApiKey = _settings.RetroAchievementsApiKey,
            EnableIgdbArtwork = _settings.EnableIgdbArtwork ? "true" : "false",
            IgdbClientId = _settings.IgdbClientId,
            IgdbClientSecret = _settings.IgdbClientSecret,
            AlertRarityEnabled = _settings.AlertRarityEnabled ? "true" : "false",
            RetroAchievementsLiveAlerts = _settings.RetroAchievementsLiveAlerts ? "true" : "false",
            SteamLaunchMode = _settings.SteamLaunchMode.ToStorageValue(),
            SyncUninstalledOwnedGames = _settings.SyncUninstalledOwnedGames ? "true" : "false",
            SteamWebApiKey = _settings.SteamWebApiKey,
            EpicLaunchMode = _settings.EpicLaunchMode.ToStorageValue(),
        };

        DataJson = JsonSerializer.Serialize(data, IntegrationsFormJsonContext.Default.IntegrationsFormData);
    }

    public override CommandResult SubmitForm(string payload)
    {
        var parsed = JsonSerializer.Deserialize(payload, IntegrationsFormJsonContext.Default.IntegrationsFormPayload);
        if (parsed is null)
        {
            return CommandResult.KeepOpen();
        }

        static bool ParseBool(string? value, bool fallback) =>
            bool.TryParse(value, out var b) ? b : fallback;

        _settings.UpdateLiveAlertExtras(
            alertRarityEnabled: ParseBool(parsed.AlertRarityEnabled, _settings.AlertRarityEnabled),
            retroAchievementsLiveAlerts: ParseBool(parsed.RetroAchievementsLiveAlerts, _settings.RetroAchievementsLiveAlerts));

        _settings.UpdateIntegrationsConfiguration(
            scanEmulators: ParseBool(parsed.ScanEmulators, _settings.ScanEmulators),
            emulatorRomMappings: (parsed.EmulatorRomMappings ?? string.Empty).Trim(),
            enableAchievements: ParseBool(parsed.EnableAchievements, _settings.EnableAchievements),
            achievementWatcherEnabled: ParseBool(parsed.AchievementWatcherEnabled, _settings.AchievementWatcherEnabled),
            liveAlertsUseHttpFallback: ParseBool(parsed.LiveAlertsUseHttpFallback, _settings.LiveAlertsUseHttpFallback),
            liveAlertsBridgePort: (parsed.LiveAlertsBridgePort ?? "6469").Trim(),
            enableRetroAchievements: ParseBool(parsed.EnableRetroAchievements, _settings.EnableRetroAchievements),
            retroAchievementsUsername: (parsed.RetroAchievementsUsername ?? string.Empty).Trim(),
            retroAchievementsApiKey: (parsed.RetroAchievementsApiKey ?? string.Empty).Trim(),
            enableIgdbArtwork: ParseBool(parsed.EnableIgdbArtwork, _settings.EnableIgdbArtwork),
            igdbClientId: (parsed.IgdbClientId ?? string.Empty).Trim(),
            igdbClientSecret: (parsed.IgdbClientSecret ?? string.Empty).Trim());

        _settings.UpdateSteamConfiguration(
            launchMode: SteamLaunchModeExtensions.Parse(parsed.SteamLaunchMode ?? _settings.SteamLaunchMode.ToStorageValue()),
            syncUninstalledOwnedGames: ParseBool(parsed.SyncUninstalledOwnedGames, _settings.SyncUninstalledOwnedGames),
            steamWebApiKey: (parsed.SteamWebApiKey ?? string.Empty).Trim());

        _settings.SetEpicLaunchMode(
            EpicLaunchModeExtensions.Parse(parsed.EpicLaunchMode ?? _settings.EpicLaunchMode.ToStorageValue()));

        _onSaved();

        new ToastStatusMessage("Saved emulator, achievement, IGDB artwork, Steam & Epic settings. Run Scan Library (Ctrl+R) to scan newly added emulators.").Show();
        return CommandResult.GoBack();
    }
}
