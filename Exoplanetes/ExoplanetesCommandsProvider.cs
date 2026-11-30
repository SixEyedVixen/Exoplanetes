using Exoplanetes.Helpers;
using Exoplanetes.Pages;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes;

public sealed partial class ExoplanetesCommandsProvider : CommandProvider
{
    // Before anything reads settings or the JSON stores: bring older extension data into the shared folders.
    private readonly SettingsManager _settingsManager = CreateSettings();
    private readonly GamesPage _gamesPage;
    private readonly ICommandItem[] _commands;

    public ExoplanetesCommandsProvider()
    {
        DisplayName = "Exoplanetes";
        Icon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");
        Settings = _settingsManager.Settings;

        AchievementWatcherService.SyncWithSettings(_settingsManager);
        _settingsManager.Changed += (_, _) => AchievementWatcherService.SyncWithSettings(_settingsManager);

        _gamesPage = new GamesPage(_settingsManager);

        // "Once when opened" update check (the standalone launcher does its own, so it can offer Update now).
        UpdateChecker.UpdateFound += _ => _gamesPage.ReloadFromCache();
        if (!UpdateChecker.HostedByLauncher)
        {
            UpdateChecker.CheckOnceWhenOpened("extension", _settingsManager.UpdateCheckMode);
        }

        _commands = [
            new CommandItem(_gamesPage)
            {
                Title = "Exoplanetes",
                Subtitle = "Search and launch Steam, Epic, GOG, Xbox, Quiver, Emulator ROMs, and local games",
                MoreCommands = [
                    new CommandContextItem(new ScanLibraryCommand(_gamesPage.ScanLibrary))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                    },
                    new CommandContextItem(new BacklogRoulettePage(_settingsManager, _gamesPage.ReloadFromCache)),
                    new CommandContextItem(new PlayHistoryPage(_settingsManager, _gamesPage.ReloadFromCache))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.L),
                    },
                    new CommandContextItem(new ToggleAchievementWatcherCommand(_settingsManager)),
                    new CommandContextItem(new ConfigureIntegrationsPage(_settingsManager, _gamesPage.ReloadFromCache, _gamesPage.ScanLibrary)),
                    new CommandContextItem(new MultiAddGamesCommand(_gamesPage.ReloadFromCache))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
                    },
                    new CommandContextItem(new BulkManageGamesPage(_gamesPage.ReloadFromCache))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.H),
                    },
                    new CommandContextItem(new ManageFoldersPage(_settingsManager, _gamesPage.ReloadFromCache, _gamesPage.ScanLibrary)),
                    new CommandContextItem(new BackupAllSavesCommand(_settingsManager)),
                    new CommandContextItem(new OpenBackupsFolderCommand(_settingsManager)),
                    new CommandContextItem(_settingsManager.Settings.SettingsPage),
                ],
            },
        ];
    }

    public override ICommandItem[] TopLevelCommands() => _commands;

    /// <summary>For the standalone launcher's settings window (same settings.json).</summary>
    internal SettingsManager SettingsManager => _settingsManager;

    private static SettingsManager CreateSettings()
    {
        SharedDataMigration.RunOnce();
        return new SettingsManager();
    }
}
