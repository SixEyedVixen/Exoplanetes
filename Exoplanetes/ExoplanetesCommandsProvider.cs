using Exoplanetes.Helpers;
using Exoplanetes.Pages;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes;

public sealed partial class ExoplanetesCommandsProvider : CommandProvider
{
    private readonly SettingsManager _settingsManager = new();
    private readonly GamesPage _gamesPage;
    private readonly ICommandItem[] _commands;

    public ExoplanetesCommandsProvider()
    {
        DisplayName = "Exoplanetes";
        Icon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");
        Settings = _settingsManager.Settings;

        _gamesPage = new GamesPage(_settingsManager);

        _commands = [
            new CommandItem(_gamesPage)
            {
                Title = "Exoplanetes",
                Subtitle = "Search and launch Steam, Epic, GOG, Xbox, and local games",
                MoreCommands = [
                    new CommandContextItem(new MultiAddGamesCommand(_gamesPage.Rescan))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
                    },
                    new CommandContextItem(new BulkManageGamesPage(_settingsManager, _gamesPage.Rescan))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.H),
                    },
                    new CommandContextItem(new ManageFoldersPage(_settingsManager, _gamesPage.Rescan)),
                    new CommandContextItem(new RescanGamesCommand(_gamesPage.Rescan)),
                    new CommandContextItem(_settingsManager.Settings.SettingsPage),
                ],
            },
        ];
    }

    public override ICommandItem[] TopLevelCommands() => _commands;
}
