using System.Globalization;
using System.Text;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed partial class GamesPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Lock _scanLock = new();
    private IReadOnlyList<GameEntry> _allGames = [];
    private string _currentSearch = string.Empty;
    private bool _hasScanned;

    public GamesPage(SettingsManager settings)
    {
        _settings = settings;
        Icon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");
        Title = "Exoplanetes";
        Name = "Open";
        PlaceholderText = "Search Steam, Epic, and local games...";
        ShowDetails = _settings.ShowDetailsPane;

        _settings.Changed += (_, _) =>
        {
            ShowDetails = _settings.ShowDetailsPane;
            Rescan();
        };

        EmptyContent = new CommandItem(new ManageFoldersPage(_settings, Rescan))
        {
            Title = "No games found",
            Subtitle = "Add a local games folder or enable Steam / Epic scanning.",
            Icon = new IconInfo("\uE8B7"),
        };
    }

    public void Rescan()
    {
        lock (_scanLock)
        {
            _allGames = GameScanner.ScanAll(_settings);
            _hasScanned = true;
        }
        RaiseItemsChanged();
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        IReadOnlyList<GameEntry> snapshot;
        lock (_scanLock)
        {
            if (!_hasScanned)
            {
                _allGames = GameScanner.ScanAll(_settings);
                _hasScanned = true;
            }
            snapshot = _allGames;
        }

        var query = _currentSearch.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? snapshot
            : snapshot.Where(g => MatchesQuery(g, query)).ToList();

        if (filtered.Count == 0 && string.IsNullOrEmpty(query))
        {
            return [];
        }

        var items = new IListItem[filtered.Count + 1];
        for (int i = 0; i < filtered.Count; i++)
        {
            items[i] = BuildGameListItem(filtered[i]);
        }

        items[filtered.Count] = new ListItem(new ManageFoldersPage(_settings, Rescan))
        {
            Title = "Configure Game Scan Folders...",
            Subtitle = BuildFoldersSummary(),
            Icon = new IconInfo("\uE8B7"),
            Tags = [new Tag("Settings")],
        };

        return items;
    }

    private string BuildFoldersSummary()
    {
        var folders = LocalFolderScanner.ParseFolders(_settings.LocalFolders);
        return folders.Count == 0
            ? "No custom local folders configured yet"
            : $"{folders.Count} local folder(s): {string.Join(", ", folders)}";
    }

    private static bool MatchesQuery(GameEntry game, string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var term in terms)
        {
            if (!game.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !game.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private ListItem BuildGameListItem(GameEntry game)
    {
        var icon = !string.IsNullOrEmpty(game.IconPath) && File.Exists(game.IconPath)
            ? new IconInfo(game.IconPath)
            : IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        var subtitleParts = new List<string> { game.StoreLabel };
        if (game.PlaytimeMinutes is > 0)
        {
            var hours = game.PlaytimeMinutes.Value / 60.0;
            subtitleParts.Add(hours >= 1.0 ? $"{hours:0.0} hrs" : $"{game.PlaytimeMinutes.Value} min");
        }
        if (game.Store == StoreKind.Local)
        {
            subtitleParts.Add(game.InstallDir);
        }

        var details = _settings.ShowDetailsPane ? BuildDetails(game, icon) : null;

        return new ListItem(new LaunchGameCommand(game, Rescan))
        {
            Title = game.Title,
            Subtitle = string.Join("  •  ", subtitleParts),
            Icon = icon,
            Tags = [new Tag(game.StoreLabel)],
            Details = details,
            MoreCommands = [
                new CommandContextItem(new OpenInstallFolderCommand(game))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.O),
                },
                new CommandContextItem(new ManageFoldersPage(_settings, Rescan)),
                new CommandContextItem(new RescanGamesCommand(Rescan))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                },
                new CommandContextItem(_settings.Settings.SettingsPage),
            ],
        };
    }

    private static Details BuildDetails(GameEntry game, IconInfo fallbackIcon)
    {
        var body = new StringBuilder();
        body.Append("**Store:** ").AppendLine(game.StoreLabel);
        body.AppendLine();
        body.Append("**Install folder:** `").Append(game.InstallDir).AppendLine("`");

        if (game.PlaytimeMinutes is > 0)
        {
            var hours = game.PlaytimeMinutes.Value / 60.0;
            var formatted = hours >= 1.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.1} hours", hours)
                : string.Format(CultureInfo.InvariantCulture, "{0} minutes", game.PlaytimeMinutes.Value);
            body.AppendLine();
            body.Append("**Playtime:** ").AppendLine(formatted);
        }

        if (game.LastPlayedUnix is > 0)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(game.LastPlayedUnix.Value).ToLocalTime();
            body.AppendLine();
            body.Append("**Last played:** ").AppendLine(dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        IconInfo? hero = null;
        if (!string.IsNullOrEmpty(game.HeroPath) && File.Exists(game.HeroPath))
        {
            hero = new IconInfo(game.HeroPath);
        }
        else if (!string.IsNullOrEmpty(game.HeroUrl))
        {
            hero = new IconInfo(game.HeroUrl);
        }

        return new Details
        {
            Title = game.Title,
            HeroImage = hero ?? fallbackIcon,
            Body = body.ToString(),
        };
    }
}

internal sealed partial class LaunchGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action _onLaunched;

    public override string Name => "Launch";
    public override IconInfo Icon => new("\uE768");

    public LaunchGameCommand(GameEntry game, Action onLaunched)
    {
        _game = game;
        _onLaunched = onLaunched;
    }

    public override CommandResult Invoke()
    {
        var (ok, error) = GameScanner.Launch(_game);
        if (!ok)
        {
            new ToastStatusMessage($"Could not launch {_game.Title}: {error}").Show();
            return CommandResult.KeepOpen();
        }

        _onLaunched();
        return CommandResult.Dismiss();
    }
}

internal sealed partial class OpenInstallFolderCommand : InvokableCommand
{
    private readonly GameEntry _game;

    public override string Name => "Open Install Folder";
    public override IconInfo Icon => new("\uE838");

    public OpenInstallFolderCommand(GameEntry game)
    {
        _game = game;
    }

    public override CommandResult Invoke()
    {
        GameScanner.OpenInstallFolder(_game);
        return CommandResult.Dismiss();
    }
}

internal sealed partial class RescanGamesCommand : InvokableCommand
{
    private readonly Action _rescan;

    public override string Name => "Rescan Games";
    public override IconInfo Icon => new("\uE72C");

    public RescanGamesCommand(Action rescan)
    {
        _rescan = rescan;
    }

    public override CommandResult Invoke()
    {
        _rescan();
        new ToastStatusMessage("Game library rescanned.").Show();
        return CommandResult.KeepOpen();
    }
}
