using Exoplanetes.Helpers;
using Exoplanetes.Pages;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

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
                Title = "Games",
                Subtitle = "Search and launch Steam, Epic Games, and local games",
                MoreCommands = [
                    new CommandContextItem(new ManageFoldersPage(_settingsManager, _gamesPage.Rescan)),
                    new CommandContextItem(new RescanGamesCommand(_gamesPage.Rescan)),
                    new CommandContextItem(_settingsManager.Settings.SettingsPage),
                ],
            },
            new CommandItem(new ManageFoldersPage(_settingsManager, _gamesPage.Rescan))
            {
                Title = "Configure Game Scan Folders",
                Subtitle = "Choose local folders, Steam, and Epic sources to scan",
            },
        ];
    }

    public override ICommandItem[] TopLevelCommands() => _commands;
}
