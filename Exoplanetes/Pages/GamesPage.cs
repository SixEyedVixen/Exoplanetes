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
    private readonly IconInfo _fallbackIcon;
    private IndexedGameItem[] _indexedGames = [];
    private IListItem[] _utilityItems = [];
    private string _currentSearch = string.Empty;
    private bool _hasScanned;

    public GamesPage(SettingsManager settings)
    {
        _settings = settings;
        _fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        Icon = _fallbackIcon;
        Title = "Exoplanetes";
        Name = "Open";
        PlaceholderText = "Search games or acronyms (e.g. bg3, cp77, steam:, gog:, xbox:, pinned:)...";
        ShowDetails = _settings.ShowDetailsPane;

        _settings.Changed += (_, _) =>
        {
            ShowDetails = _settings.ShowDetailsPane;
            Rescan();
        };

        EmptyContent = new CommandItem(new ManageFoldersPage(_settings, Rescan))
        {
            Title = "No games found",
            Subtitle = "Add game files, add a local folder, or enable Steam / Epic / GOG / Xbox scanning.",
            Icon = new IconInfo("\uE8B7"),
        };
    }

    public void Rescan()
    {
        var scanned = GameScanner.ScanAll(_settings, onThumbnailsUpdated: Rescan);
        var built = BuildIndexedItems(scanned);
        var utilities = BuildUtilityItems();

        lock (_scanLock)
        {
            _indexedGames = built;
            _utilityItems = utilities;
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
        IndexedGameItem[] snapshot;
        IListItem[] utilities;

        lock (_scanLock)
        {
            if (!_hasScanned)
            {
                var scanned = GameScanner.ScanAll(_settings, onThumbnailsUpdated: Rescan);
                _indexedGames = BuildIndexedItems(scanned);
                _utilityItems = BuildUtilityItems();
                _hasScanned = true;
            }

            snapshot = _indexedGames;
            utilities = _utilityItems;
        }

        var parsedQuery = FuzzySearch.ParseQuery(_currentSearch);
        var hasQuery = parsedQuery.StoreFilter.HasValue || parsedQuery.PinnedOnly || parsedQuery.Terms.Length > 0;

        if (!hasQuery)
        {
            if (snapshot.Length == 0 && GameOverridesStore.CountNonEmpty() == 0 && ManualGamesStore.Count() == 0)
            {
                return [];
            }

            var items = new IListItem[snapshot.Length + utilities.Length];
            for (int i = 0; i < snapshot.Length; i++)
            {
                items[i] = snapshot[i].ListItem;
            }
            Array.Copy(utilities, 0, items, snapshot.Length, utilities.Length);
            return items;
        }

        var scored = new List<(int Score, IndexedGameItem Item)>(snapshot.Length);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entry = snapshot[i];
            int score = FuzzySearch.Score(entry.Game, entry.SearchMeta, in parsedQuery);
            if (score > 0)
            {
                scored.Add((score, entry));
            }
        }

        scored.Sort(static (a, b) =>
        {
            int scoreCmp = b.Score.CompareTo(a.Score);
            if (scoreCmp != 0)
            {
                return scoreCmp;
            }

            int pinCmp = b.Item.Game.IsPinned.CompareTo(a.Item.Game.IsPinned);
            if (pinCmp != 0)
            {
                return pinCmp;
            }

            int playedCmp = (b.Item.Game.LastPlayedUnix ?? 0).CompareTo(a.Item.Game.LastPlayedUnix ?? 0);
            if (playedCmp != 0)
            {
                return playedCmp;
            }

            return string.Compare(a.Item.Game.Title, b.Item.Game.Title, StringComparison.OrdinalIgnoreCase);
        });

        var result = new IListItem[scored.Count + utilities.Length];
        for (int i = 0; i < scored.Count; i++)
        {
            result[i] = scored[i].Item.ListItem;
        }
        Array.Copy(utilities, 0, result, scored.Count, utilities.Length);
        return result;
    }

    private void OnGameLaunched(GameEntry game, long recordedUnix)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length == 0)
            {
                return;
            }

            var list = new List<IndexedGameItem>(_indexedGames);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Game.HistoryKey, game.HistoryKey, StringComparison.OrdinalIgnoreCase))
                {
                    var updated = list[i].Game with
                    {
                        LastPlayedUnix = Math.Max(list[i].Game.LastPlayedUnix ?? 0, recordedUnix),
                    };
                    list[i] = BuildSingleIndexedItem(updated, list[i].Icon);
                    break;
                }
            }

            SortIndexedList(list);
            _indexedGames = [.. list];
        }

        RaiseItemsChanged();
    }

    private void OnGamePinToggled(string historyKey, bool isPinned)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length == 0)
            {
                return;
            }

            var list = new List<IndexedGameItem>(_indexedGames);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Game.HistoryKey, historyKey, StringComparison.OrdinalIgnoreCase))
                {
                    var updated = list[i].Game with { IsPinned = isPinned };
                    list[i] = BuildSingleIndexedItem(updated, list[i].Icon);
                    break;
                }
            }

            SortIndexedList(list);
            _indexedGames = [.. list];
            _utilityItems = BuildUtilityItems();
        }

        RaiseItemsChanged();
    }

    private void OnGameHiddenInMemory(string historyKey)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length > 0)
            {
                _indexedGames = _indexedGames
                    .Where(item => !string.Equals(item.Game.HistoryKey, historyKey, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            _utilityItems = BuildUtilityItems();
        }

        RaiseItemsChanged();
    }

    private static void SortIndexedList(List<IndexedGameItem> list)
    {
        list.Sort(static (a, b) =>
        {
            int pinCmp = b.Game.IsPinned.CompareTo(a.Game.IsPinned);
            if (pinCmp != 0)
            {
                return pinCmp;
            }

            int playedCmp = (b.Game.LastPlayedUnix ?? 0).CompareTo(a.Game.LastPlayedUnix ?? 0);
            if (playedCmp != 0)
            {
                return playedCmp;
            }

            int titleCmp = string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
            return titleCmp != 0 ? titleCmp : a.Game.Store.CompareTo(b.Game.Store);
        });
    }

    private IndexedGameItem[] BuildIndexedItems(IReadOnlyList<GameEntry> games)
    {
        var result = new IndexedGameItem[games.Count];
        for (int i = 0; i < games.Count; i++)
        {
            var game = games[i];
            var icon = !string.IsNullOrEmpty(game.IconPath) && File.Exists(game.IconPath)
                ? new IconInfo(game.IconPath)
                : _fallbackIcon;
            result[i] = BuildSingleIndexedItem(game, icon);
        }
        return result;
    }

    private IndexedGameItem BuildSingleIndexedItem(GameEntry game, IconInfo icon)
    {
        var searchMeta = new SearchableGameMetadata(game);
        var listItem = BuildGameListItem(game, icon);
        return new IndexedGameItem(game, searchMeta, icon, listItem);
    }

    private IListItem[] BuildUtilityItems()
    {
        var manualCount = ManualGamesStore.Count();
        var manualSubtitle = manualCount == 0
            ? "Pick multiple .exe, .lnk, .url, or .bat game files at once (Ctrl+Shift+A)"
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0} manually added game(s) — pick more executables or shortcuts (Ctrl+Shift+A)",
                manualCount);

        return
        [
            new ListItem(new BulkManageGamesPage(_settings, Rescan))
            {
                Title = "Bulk Hide / Remove Games...",
                Subtitle = "Store-grouped multi-select with folder/store batch filters (Ctrl+Shift+H)",
                Icon = new IconInfo("\uE762"),
                Section = "Manage",
                Tags = [new Tag("Bulk")],
            },
            new ListItem(new MultiAddGamesCommand(Rescan))
            {
                Title = "Multi-Add Game Files...",
                Subtitle = manualSubtitle,
                Icon = new IconInfo("\uE710"),
                Section = "Manage",
                Tags = [new Tag("Add")],
            },
            new ListItem(new ManageFoldersPage(_settings, Rescan))
            {
                Title = "Configure Game Scan Folders & Sources...",
                Subtitle = BuildFoldersSummary(),
                Icon = new IconInfo("\uE8B7"),
                Section = "Manage",
                Tags = [new Tag("Settings")],
            },
            new ListItem(new ManageOverridesPage(_settings, Rescan))
            {
                Title = "Manage Hidden, Pinned & Customized Games",
                Subtitle = BuildOverridesSummary(),
                Icon = new IconInfo("\uE890"),
                Section = "Manage",
                Tags = [new Tag("Settings")],
            },
        ];
    }

    private string BuildFoldersSummary()
    {
        var folders = LocalFolderScanner.ParseFolders(_settings.LocalFolders);
        return folders.Count == 0
            ? "Steam, Epic, GOG, Xbox — no custom local folders configured yet"
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0} local folder(s): {1}",
                folders.Count,
                string.Join(", ", folders));
    }

    private static string BuildOverridesSummary()
    {
        var (hiddenCount, customizedCount, pinnedCount) = GameOverridesStore.GetSummaryCounts();
        if (hiddenCount == 0 && customizedCount == 0 && pinnedCount == 0)
        {
            return "No hidden, pinned, or customized games";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} hidden, {1} pinned, {2} customized",
            hiddenCount,
            pinnedCount,
            customizedCount);
    }

    private ListItem BuildGameListItem(GameEntry game, IconInfo icon)
    {
        var subtitleParts = new List<string>(4) { game.StoreLabel };
        if (game.PlaytimeMinutes is > 0)
        {
            var hours = game.PlaytimeMinutes.Value / 60.0;
            subtitleParts.Add(hours >= 1.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} hrs", hours)
                : string.Format(CultureInfo.InvariantCulture, "{0} min", game.PlaytimeMinutes.Value));
        }

        if (game.RunAsAdmin)
        {
            subtitleParts.Add("Admin");
        }

        if (game.Store is StoreKind.Local or StoreKind.Manual)
        {
            subtitleParts.Add(game.InstallDir);
        }

        var tags = new List<Tag>(3);
        if (game.IsPinned)
        {
            tags.Add(new Tag("Pinned"));
        }
        tags.Add(new Tag(game.StoreLabel));
        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            tags.Add(new Tag("Args"));
        }

        var details = _settings.ShowDetailsPane ? BuildDetails(game, icon) : null;

        var moreCommands = new List<IContextItem>(11)
        {
            new CommandContextItem(new TogglePinGameCommand(game, OnGamePinToggled))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.P),
            },
            new CommandContextItem(new EditGamePage(game, Rescan))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.E),
            },
            new CommandContextItem(new HideGameCommand(game, OnGameHiddenInMemory))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.H),
            },
            new CommandContextItem(new BulkManageGamesPage(_settings, Rescan))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.H),
            },
            new CommandContextItem(new MultiAddGamesCommand(Rescan))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
            },
            new CommandContextItem(new OpenInstallFolderCommand(game))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.O),
            },
        };

        if (game.Store == StoreKind.Manual)
        {
            moreCommands.Add(new CommandContextItem(new RemoveManualGameCommand(game, Rescan)));
        }

        moreCommands.Add(new CommandContextItem(new ManageFoldersPage(_settings, Rescan)));
        moreCommands.Add(new CommandContextItem(new ManageOverridesPage(_settings, Rescan)));
        moreCommands.Add(new CommandContextItem(new RescanGamesCommand(Rescan))
        {
            RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
        });
        moreCommands.Add(new CommandContextItem(_settings.Settings.SettingsPage));

        return new ListItem(new LaunchGameCommand(game, OnGameLaunched))
        {
            Title = game.Title,
            Subtitle = string.Join("  •  ", subtitleParts),
            Icon = icon,
            Section = game.IsPinned ? "Pinned" : "Games",
            Tags = [.. tags],
            Details = details,
            MoreCommands = [.. moreCommands],
        };
    }

    private static Details BuildDetails(GameEntry game, IconInfo fallbackIcon)
    {
        var body = new StringBuilder();
        body.Append("**Store:** ").AppendLine(game.StoreLabel);
        body.AppendLine();
        body.Append("**Install folder:** `").Append(game.InstallDir).AppendLine("`");

        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            body.AppendLine();
            body.Append("**Launch args:** `").Append(game.LaunchArguments).AppendLine("`");
        }

        if (game.RunAsAdmin)
        {
            body.AppendLine();
            body.AppendLine("**Elevation:** Run as Administrator (UAC)");
        }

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

    private sealed record IndexedGameItem(
        GameEntry Game,
        SearchableGameMetadata SearchMeta,
        IconInfo Icon,
        ListItem ListItem);
}

internal sealed partial class LaunchGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<GameEntry, long> _onLaunched;

    public override string Name => _game.RunAsAdmin ? "Launch (Admin)" : "Launch";
    public override IconInfo Icon => new("\uE768");

    public LaunchGameCommand(GameEntry game, Action<GameEntry, long> onLaunched)
    {
        _game = game;
        _onLaunched = onLaunched;
    }

    public override CommandResult Invoke()
    {
        var (ok, error, recordedUnix) = GameScanner.Launch(_game);
        if (!ok)
        {
            new ToastStatusMessage($"Could not launch {_game.Title}: {error}").Show();
            return CommandResult.KeepOpen();
        }

        _onLaunched(_game, recordedUnix);
        return CommandResult.Dismiss();
    }
}

internal sealed partial class TogglePinGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<string, bool> _onPinToggled;

    public override string Name => _game.IsPinned ? "Unpin Favorite" : "Pin to Top (Favorite)";
    public override IconInfo Icon => new(_game.IsPinned ? "\uE77A" : "\uE718");

    public TogglePinGameCommand(GameEntry game, Action<string, bool> onPinToggled)
    {
        _game = game;
        _onPinToggled = onPinToggled;
    }

    public override CommandResult Invoke()
    {
        var nextPinned = GameOverridesStore.TogglePinned(_game);
        _onPinToggled(_game.HistoryKey, nextPinned);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            nextPinned ? "Pinned \"{0}\" to top." : "Unpinned \"{0}\".",
            _game.Title)).Show();
        return CommandResult.KeepOpen();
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

internal sealed partial class HideGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<string> _onHidden;

    public override string Name => "Hide / Remove from Exoplanetes";
    public override IconInfo Icon => new("\uED1A");

    public HideGameCommand(GameEntry game, Action<string> onHidden)
    {
        _game = game;
        _onHidden = onHidden;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetHidden(_game, true);
        _onHidden(_game.HistoryKey);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Hid \"{0}\" from Exoplanetes. Restore anytime via Manage Hidden & Customized Games.",
            _game.Title)).Show();
        return CommandResult.KeepOpen();
    }
}
