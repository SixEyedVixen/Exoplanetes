using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed class BulkSelectionPayload
{
    public string? SelectedIndices { get; set; }
}

internal sealed class BulkChecklistData
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ActionTitle { get; set; } = string.Empty;
    public List<BulkChoiceItem> Choices { get; set; } = [];
}

internal sealed class BulkChoiceItem
{
    public string title { get; set; } = string.Empty;
    public string value { get; set; } = string.Empty;
}

[JsonSerializable(typeof(BulkSelectionPayload))]
[JsonSerializable(typeof(BulkChecklistData))]
internal sealed partial class BulkChecklistJsonContext : JsonSerializerContext;

/// <summary>
/// Searchable, store-grouped multi-select page for hiding or removing multiple games/exes
/// in one batch, with store/folder batch selection, invert selection, and checkbox card view.
/// </summary>
internal sealed partial class BulkManageGamesPage : DynamicListPage
{
    private readonly Action _onChanged;
    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _scanLock = new();
    private IReadOnlyList<IndexedBulkEntry> _visibleGames = [];
    private string _currentSearch = string.Empty;
    private bool _hasLoaded;

    public BulkManageGamesPage(Action onChanged)
    {
        _onChanged = onChanged;

        Icon = new IconInfo("\uE762");
        Title = "Bulk Hide / Remove Games";
        Name = "Bulk Hide / Remove Games...";
        PlaceholderText = "Filter by title, acronym, store (e.g. local:, emu:, dolphin:, steam:), or folder — Enter toggles [✓]...";

        EmptyContent = new CommandItem(new GoBackFromBulkCommand())
        {
            Title = "No visible games to hide",
            Subtitle = "All detected games are already hidden, or no games matched.",
            Icon = new IconInfo("\uE762"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var snapshot = GetVisibleGames();
        var parsedQuery = FuzzySearch.ParseQuery(_currentSearch);
        var hasQuery = FuzzySearch.HasActiveFilters(in parsedQuery);

        List<IndexedBulkEntry> filtered;
        if (!hasQuery)
        {
            filtered = [.. snapshot];
        }
        else
        {
            filtered = new List<IndexedBulkEntry>(snapshot.Count);
            foreach (var entry in snapshot)
            {
                if (FuzzySearch.Score(entry.Game, entry.SearchMeta, in parsedQuery, includeInstallDir: true) > 0)
                {
                    filtered.Add(entry);
                }
            }
        }

        // Group cleanly by store so noisy local/manual executables are effortless to spot and batch-select.
        filtered.Sort(static (a, b) =>
        {
            int storeCmp = GetStoreGroupOrder(a.Game.Store).CompareTo(GetStoreGroupOrder(b.Game.Store));
            if (storeCmp != 0)
            {
                return storeCmp;
            }

            return string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
        });

        var filteredGames = filtered.Select(e => e.Game).ToList();
        var selectedManualCount = snapshot.Count(e =>
            e.Game.Store == StoreKind.Manual && _selectedKeys.Contains(e.Game.HistoryKey));

        var items = new List<IListItem>(filtered.Count + 4);

        if (_selectedKeys.Count > 0)
        {
            items.Add(new ListItem(new ApplyBulkHideCommand(this))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Hide {0} Selected Game(s)", _selectedKeys.Count),
                Subtitle = "Apply and hide all checked items from Exoplanetes",
                Icon = new IconInfo("\uED1A"),
                Section = "Batch Actions",
                Tags = [new Tag("Apply")],
            });

            if (selectedManualCount > 0)
            {
                items.Add(new ListItem(new ApplyBulkRemoveManualCommand(this))
                {
                    Title = string.Format(CultureInfo.InvariantCulture, "Permanently Remove {0} Selected Manual Game(s)", selectedManualCount),
                    Subtitle = "Delete checked manually added executables/shortcuts from Exoplanetes",
                    Icon = new IconInfo("\uE74D"),
                    Section = "Batch Actions",
                    Tags = [new Tag("Remove")],
                });
            }
        }

        if (filteredGames.Count > 0)
        {
            items.Add(new ListItem(new BulkHideChecklistPage(filteredGames, ApplyChecklistHide))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Open Checkbox Multi-Select ({0} matching)...", filteredGames.Count),
                Subtitle = "Tick checkboxes for all unwanted games/.exes and hide them in one click",
                Icon = new IconInfo("\uE73A"),
                Section = "Batch Actions",
                Tags = [new Tag("Checkboxes")],
            });
        }

        foreach (var entry in filtered)
        {
            var game = entry.Game;
            var isSelected = _selectedKeys.Contains(game.HistoryKey);

            var subtitle = game.Store is StoreKind.Local or StoreKind.Manual
                ? string.Format(CultureInfo.InvariantCulture, "{0}  •  {1}", game.StoreLabel, game.InstallDir)
                : game.StoreLabel;

            var contextItems = new List<IContextItem>();
            if (_selectedKeys.Count > 0)
            {
                contextItems.Add(new CommandContextItem(new ApplyBulkHideCommand(this)));
                if (selectedManualCount > 0)
                {
                    contextItems.Add(new CommandContextItem(new ApplyBulkRemoveManualCommand(this)));
                }
            }

            contextItems.Add(new CommandContextItem(new SelectAllFilteredCommand(this, filteredGames))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.A),
            });

            contextItems.Add(new CommandContextItem(new SelectStoreBatchCommand(this, filteredGames, game.Store, game.StoreLabel)));

            if (!string.IsNullOrWhiteSpace(game.InstallDir))
            {
                contextItems.Add(new CommandContextItem(new SelectFolderBatchCommand(this, filteredGames, game.InstallDir)));
            }

            contextItems.Add(new CommandContextItem(new InvertSelectionCommand(this, filteredGames))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.I),
            });

            if (_selectedKeys.Count > 0)
            {
                contextItems.Add(new CommandContextItem(new ClearSelectionCommand(this)));
            }

            contextItems.Add(new CommandContextItem(new BulkHideChecklistPage(filteredGames, ApplyChecklistHide)));

            items.Add(new ListItem(new ToggleGameSelectionCommand(this, game.HistoryKey))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "{0} {1}", isSelected ? "[✓]" : "[ ]", game.Title),
                Subtitle = subtitle,
                Icon = entry.Icon,
                Section = game.StoreLabel,
                Tags = isSelected ? [new Tag("Selected"), new Tag(game.StoreLabel)] : [new Tag(game.StoreLabel)],
                MoreCommands = [.. contextItems],
            });
        }

        return [.. items];
    }

    internal void ToggleSelection(string historyKey)
    {
        if (!_selectedKeys.Add(historyKey))
        {
            _selectedKeys.Remove(historyKey);
        }
        RaiseItemsChanged();
    }

    internal void SelectAll(IReadOnlyList<GameEntry> games)
    {
        foreach (var game in games)
        {
            _selectedKeys.Add(game.HistoryKey);
        }
        RaiseItemsChanged();
    }

    internal int SelectByStore(IReadOnlyList<GameEntry> games, StoreKind store)
    {
        int count = 0;
        foreach (var game in games)
        {
            if (game.Store == store)
            {
                _selectedKeys.Add(game.HistoryKey);
                count++;
            }
        }
        RaiseItemsChanged();
        return count;
    }

    internal int SelectByFolder(IReadOnlyList<GameEntry> games, string installDir)
    {
        int count = 0;
        foreach (var game in games)
        {
            if (string.Equals(game.InstallDir, installDir, StringComparison.OrdinalIgnoreCase))
            {
                _selectedKeys.Add(game.HistoryKey);
                count++;
            }
        }
        RaiseItemsChanged();
        return count;
    }

    internal void InvertSelection(IReadOnlyList<GameEntry> games)
    {
        foreach (var game in games)
        {
            if (!_selectedKeys.Add(game.HistoryKey))
            {
                _selectedKeys.Remove(game.HistoryKey);
            }
        }
        RaiseItemsChanged();
    }

    internal void ClearSelection()
    {
        _selectedKeys.Clear();
        RaiseItemsChanged();
    }

    internal int ApplySelectedHide()
    {
        var all = GetVisibleGames();
        var toHide = all
            .Where(e => _selectedKeys.Contains(e.Game.HistoryKey))
            .Select(e => e.Game)
            .ToList();
        if (toHide.Count == 0)
        {
            return 0;
        }

        GameOverridesStore.SetHiddenBulk(toHide, true);
        _selectedKeys.Clear();
        RefreshSnapshot();
        _onChanged();
        RaiseItemsChanged();
        return toHide.Count;
    }

    internal int ApplySelectedRemoveManual()
    {
        var all = GetVisibleGames();
        var toRemove = all
            .Where(e => e.Game.Store == StoreKind.Manual && _selectedKeys.Contains(e.Game.HistoryKey))
            .Select(e => e.Game)
            .ToList();
        if (toRemove.Count == 0)
        {
            return 0;
        }

        var removed = ManualGamesStore.RemoveBulk(toRemove.Select(g => g.LaunchTarget));
        GameOverridesStore.RemoveBulk(toRemove.Select(g => g.HistoryKey));

        foreach (var game in toRemove)
        {
            _selectedKeys.Remove(game.HistoryKey);
        }

        RefreshSnapshot();
        _onChanged();
        RaiseItemsChanged();
        return removed;
    }

    private void ApplyChecklistHide(IReadOnlyList<GameEntry> toHide)
    {
        if (toHide.Count == 0)
        {
            return;
        }

        GameOverridesStore.SetHiddenBulk(toHide, true);
        foreach (var game in toHide)
        {
            _selectedKeys.Remove(game.HistoryKey);
        }
        RefreshSnapshot();
        _onChanged();
        RaiseItemsChanged();
    }

    private IReadOnlyList<IndexedBulkEntry> GetVisibleGames()
    {
        lock (_scanLock)
        {
            if (!_hasLoaded)
            {
                _visibleGames = BuildIndexedEntries(GameScanner.LoadCached());
                _hasLoaded = true;
            }
            return _visibleGames;
        }
    }

    private void RefreshSnapshot()
    {
        lock (_scanLock)
        {
            _visibleGames = BuildIndexedEntries(GameScanner.LoadCached());
            _hasLoaded = true;
        }
    }

    private static List<IndexedBulkEntry> BuildIndexedEntries(IReadOnlyList<GameEntry> games)
    {
        var fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");
        var list = new List<IndexedBulkEntry>(games.Count);
        foreach (var game in games)
        {
            var icon = GameIcons.Get(game.IconPath, fallbackIcon);

            list.Add(new IndexedBulkEntry(game, new SearchableGameMetadata(game), icon));
        }
        return list;
    }

    internal static int GetStoreGroupOrder(StoreKind store) => store switch
    {
        StoreKind.Manual => 0,
        StoreKind.Local => 1,
        StoreKind.Quiver => 2,
        StoreKind.RetroArch => 3,
        StoreKind.Dolphin => 4,
        StoreKind.Pcsx2 => 5,
        StoreKind.Rpcs3 => 6,
        StoreKind.Ppsspp => 7,
        StoreKind.Ryujinx => 8,
        StoreKind.Azahar => 9,
        StoreKind.Mgba => 10,
        StoreKind.DuckStation => 11,
        StoreKind.Cemu => 12,
        StoreKind.Xenia => 13,
        StoreKind.MelonDs => 14,
        StoreKind.ShadPs4 => 15,
        StoreKind.Steam => 16,
        StoreKind.Epic => 17,
        StoreKind.Gog => 18,
        StoreKind.Xbox => 19,
        _ => 20,
    };

    private sealed record IndexedBulkEntry(
        GameEntry Game,
        SearchableGameMetadata SearchMeta,
        IconInfo Icon);
}

/// <summary>
/// Searchable, store-grouped multi-select page for restoring hidden games or resetting overrides in batch.
/// </summary>
internal sealed partial class BulkRestoreManagePage : DynamicListPage
{
    private readonly IReadOnlyList<(string HistoryKey, string DisplayTitle, string StoreLabel, bool IsHidden)> _items;
    private readonly Action _onChanged;
    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private string _currentSearch = string.Empty;

    public BulkRestoreManagePage(
        IReadOnlyList<(string HistoryKey, string DisplayTitle, string StoreLabel, bool IsHidden)> items,
        Action onChanged)
    {
        _items = items;
        _onChanged = onChanged;

        Icon = new IconInfo("\uE890");
        Title = "Bulk Restore / Reset Overrides";
        Name = "Bulk Restore / Reset Selected...";
        PlaceholderText = "Filter hidden or customized games (Enter toggles [✓])...";

        EmptyContent = new CommandItem(new GoBackFromBulkCommand())
        {
            Title = "No overrides to manage",
            Subtitle = "All hidden or customized entries have been restored or reset.",
            Icon = new IconInfo("\uE890"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var query = _currentSearch.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _items.ToList()
            : _items.Where(item => MatchesQuery(item, query)).ToList();

        filtered.Sort((a, b) =>
        {
            int storeCmp = string.Compare(a.StoreLabel, b.StoreLabel, StringComparison.OrdinalIgnoreCase);
            return storeCmp != 0
                ? storeCmp
                : string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
        });

        var result = new List<IListItem>(filtered.Count + 3);
        var selectedHiddenCount = _items.Count(i => i.IsHidden && _selectedKeys.Contains(i.HistoryKey));

        if (_selectedKeys.Count > 0)
        {
            if (selectedHiddenCount > 0)
            {
                result.Add(new ListItem(new ApplyBulkRestoreCommand(this))
                {
                    Title = string.Format(CultureInfo.InvariantCulture, "Restore {0} Selected Hidden Game(s)", selectedHiddenCount),
                    Subtitle = "Unhide all checked hidden games back into Exoplanetes",
                    Icon = new IconInfo("\uE890"),
                    Section = "Batch Actions",
                    Tags = [new Tag("Restore")],
                });
            }

            result.Add(new ListItem(new ApplyBulkResetOverridesCommand(this))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Reset {0} Selected Override(s) to Default", _selectedKeys.Count),
                Subtitle = "Clear hidden status, custom titles, icons, launch args, and pins on checked items",
                Icon = new IconInfo("\uE7A7"),
                Section = "Batch Actions",
                Tags = [new Tag("Reset")],
            });
        }

        foreach (var item in filtered)
        {
            var isSelected = _selectedKeys.Contains(item.HistoryKey);
            var tags = new List<Tag>();
            if (isSelected)
            {
                tags.Add(new Tag("Selected"));
            }
            if (item.IsHidden)
            {
                tags.Add(new Tag("Hidden"));
            }
            tags.Add(new Tag(item.StoreLabel));

            var more = new List<IContextItem>
            {
                new CommandContextItem(new SelectAllRestoreCommand(this, filtered.Select(f => f.HistoryKey).ToList()))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.A),
                },
                new CommandContextItem(new InvertRestoreSelectionCommand(this, filtered.Select(f => f.HistoryKey).ToList()))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.I),
                },
            };

            if (_selectedKeys.Count > 0)
            {
                more.Add(new CommandContextItem(new ClearRestoreSelectionCommand(this)));
            }

            result.Add(new ListItem(new ToggleRestoreSelectionCommand(this, item.HistoryKey))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "{0} {1}", isSelected ? "[✓]" : "[ ]", item.DisplayTitle),
                Subtitle = item.IsHidden
                    ? string.Format(CultureInfo.InvariantCulture, "Hidden  •  {0}", item.StoreLabel)
                    : string.Format(CultureInfo.InvariantCulture, "Customized  •  {0}", item.StoreLabel),
                Icon = new IconInfo(item.IsHidden ? "\uED1A" : "\uE70F"),
                Section = item.StoreLabel,
                Tags = [.. tags],
                MoreCommands = [.. more],
            });
        }

        return [.. result];
    }

    internal void ToggleSelection(string historyKey)
    {
        if (!_selectedKeys.Add(historyKey))
        {
            _selectedKeys.Remove(historyKey);
        }
        RaiseItemsChanged();
    }

    internal void SelectAll(IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            _selectedKeys.Add(key);
        }
        RaiseItemsChanged();
    }

    internal void InvertSelection(IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            if (!_selectedKeys.Add(key))
            {
                _selectedKeys.Remove(key);
            }
        }
        RaiseItemsChanged();
    }

    internal void ClearSelection()
    {
        _selectedKeys.Clear();
        RaiseItemsChanged();
    }

    internal int ApplyRestore()
    {
        var keys = _items
            .Where(i => i.IsHidden && _selectedKeys.Contains(i.HistoryKey))
            .Select(i => i.HistoryKey)
            .ToList();
        if (keys.Count == 0)
        {
            return 0;
        }

        GameOverridesStore.SetHiddenByKeysBulk(keys, false);
        _selectedKeys.Clear();
        _onChanged();
        return keys.Count;
    }

    internal int ApplyReset()
    {
        if (_selectedKeys.Count == 0)
        {
            return 0;
        }

        var count = GameOverridesStore.RemoveBulk(_selectedKeys);
        _selectedKeys.Clear();
        _onChanged();
        return count;
    }

    private static bool MatchesQuery(
        (string HistoryKey, string DisplayTitle, string StoreLabel, bool IsHidden) item,
        string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bool matched = item.DisplayTitle.Contains(term, StringComparison.OrdinalIgnoreCase)
                || item.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (item.IsHidden && "hidden".Contains(term, StringComparison.OrdinalIgnoreCase));
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Adaptive Card multi-select checkbox page for hiding multiple games in one click.
/// </summary>
internal sealed partial class BulkHideChecklistPage : ContentPage
{
    private readonly BulkHideChecklistForm _form;

    public BulkHideChecklistPage(IReadOnlyList<GameEntry> candidates, Action<IReadOnlyList<GameEntry>> onHide)
    {
        _form = new BulkHideChecklistForm(candidates, onHide);
        Icon = new IconInfo("\uE73A");
        Title = "Select Games to Hide";
        Name = "Open Checkbox Multi-Select...";
    }

    public override IContent[] GetContent() => [_form];
}

internal sealed partial class BulkHideChecklistForm : FormContent
{
    private readonly IReadOnlyList<GameEntry> _candidates;
    private readonly Action<IReadOnlyList<GameEntry>> _onHide;

    public BulkHideChecklistForm(IReadOnlyList<GameEntry> candidates, Action<IReadOnlyList<GameEntry>> onHide)
    {
        _candidates = candidates;
        _onHide = onHide;

        TemplateJson = BuildChecklistTemplateJson();

        var data = new BulkChecklistData
        {
            Title = "Hide Multiple Games / Executables",
            Description = "Check every item you want to remove from Exoplanetes, then click Hide Selected.",
            ActionTitle = "Hide Selected",
            Choices = candidates
                .Select((g, idx) => new BulkChoiceItem
                {
                    title = g.Store is StoreKind.Local or StoreKind.Manual
                        ? string.Format(CultureInfo.InvariantCulture, "[{0}] {1} — {2}", g.StoreLabel, g.Title, g.InstallDir)
                        : string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", g.StoreLabel, g.Title),
                    value = idx.ToString(CultureInfo.InvariantCulture),
                })
                .ToList(),
        };

        DataJson = JsonSerializer.Serialize(data, BulkChecklistJsonContext.Default.BulkChecklistData);
    }

    public override CommandResult SubmitForm(string payload)
    {
        var indices = BulkChecklistHelper.ParseSelectedIndices(payload, _candidates.Count);
        if (indices.Count == 0)
        {
            new ToastStatusMessage("No games were selected.").Show();
            return CommandResult.KeepOpen();
        }

        var selected = indices.Select(i => _candidates[i]).ToList();
        _onHide(selected);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Hid {0} game(s) from Exoplanetes.",
            selected.Count)).Show();
        return CommandResult.GoBack();
    }

    internal static string BuildChecklistTemplateJson() => """
    {
        "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
        "type": "AdaptiveCard",
        "version": "1.6",
        "body": [
            {
                "type": "TextBlock",
                "text": "${Title}",
                "weight": "Bolder",
                "size": "Medium"
            },
            {
                "type": "TextBlock",
                "text": "${Description}",
                "wrap": true,
                "isSubtle": true
            },
            {
                "type": "Input.ChoiceSet",
                "id": "SelectedIndices",
                "isMultiSelect": true,
                "style": "expanded",
                "choices": [
                    {
                        "$data": "${Choices}",
                        "title": "${title}",
                        "value": "${value}"
                    }
                ]
            }
        ],
        "actions": [
            {
                "type": "Action.Submit",
                "title": "${ActionTitle}"
            }
        ]
    }
    """;
}

/// <summary>
/// Adaptive Card multi-select checkbox page for restoring multiple hidden games at once.
/// </summary>
internal sealed partial class BulkRestoreChecklistPage : ContentPage
{
    private readonly BulkRestoreChecklistForm _form;

    public BulkRestoreChecklistPage(
        IReadOnlyList<(string HistoryKey, string DisplayTitle, string StoreLabel)> hiddenItems,
        Action onRestored)
    {
        _form = new BulkRestoreChecklistForm(hiddenItems, onRestored);
        Icon = new IconInfo("\uE890");
        Title = "Bulk Restore Hidden Games (Checkboxes)";
        Name = "Bulk Restore Checkboxes...";
    }

    public override IContent[] GetContent() => [_form];
}

internal sealed partial class BulkRestoreChecklistForm : FormContent
{
    private readonly IReadOnlyList<(string HistoryKey, string DisplayTitle, string StoreLabel)> _hiddenItems;
    private readonly Action _onRestored;

    public BulkRestoreChecklistForm(
        IReadOnlyList<(string HistoryKey, string DisplayTitle, string StoreLabel)> hiddenItems,
        Action onRestored)
    {
        _hiddenItems = hiddenItems;
        _onRestored = onRestored;

        TemplateJson = BulkHideChecklistForm.BuildChecklistTemplateJson();

        var data = new BulkChecklistData
        {
            Title = "Restore Multiple Hidden Games",
            Description = "Check every hidden item you want to restore to Exoplanetes, then click Restore Selected.",
            ActionTitle = "Restore Selected",
            Choices = hiddenItems
                .Select((item, idx) => new BulkChoiceItem
                {
                    title = string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", item.StoreLabel, item.DisplayTitle),
                    value = idx.ToString(CultureInfo.InvariantCulture),
                })
                .ToList(),
        };

        DataJson = JsonSerializer.Serialize(data, BulkChecklistJsonContext.Default.BulkChecklistData);
    }

    public override CommandResult SubmitForm(string payload)
    {
        var indices = BulkChecklistHelper.ParseSelectedIndices(payload, _hiddenItems.Count);
        if (indices.Count == 0)
        {
            new ToastStatusMessage("No games were selected.").Show();
            return CommandResult.KeepOpen();
        }

        var keys = indices.Select(i => _hiddenItems[i].HistoryKey).ToList();
        GameOverridesStore.SetHiddenByKeysBulk(keys, false);
        _onRestored();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Restored {0} game(s) to Exoplanetes.",
            keys.Count)).Show();
        return CommandResult.GoBack();
    }
}

internal static class BulkChecklistHelper
{
    public static List<int> ParseSelectedIndices(string payload, int maxCount)
    {
        var parsed = JsonSerializer.Deserialize(payload, BulkChecklistJsonContext.Default.BulkSelectionPayload);
        var raw = parsed?.SelectedIndices;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<int>();
        var seen = new HashSet<int>();
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                && index >= 0
                && index < maxCount
                && seen.Add(index))
            {
                result.Add(index);
            }
        }
        return result;
    }
}

internal sealed partial class ToggleGameSelectionCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;
    private readonly string _historyKey;

    public override string Name => "Toggle Selection";
    public override IconInfo Icon => new("\uE762");

    public ToggleGameSelectionCommand(BulkManageGamesPage page, string historyKey)
    {
        _page = page;
        _historyKey = historyKey;
    }

    public override CommandResult Invoke()
    {
        _page.ToggleSelection(_historyKey);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ApplyBulkHideCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;

    public override string Name => "Hide Selected Games";
    public override IconInfo Icon => new("\uED1A");

    public ApplyBulkHideCommand(BulkManageGamesPage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        var count = _page.ApplySelectedHide();
        if (count > 0)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Hid {0} game(s) from Exoplanetes.",
                count)).Show();
        }
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ApplyBulkRemoveManualCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;

    public override string Name => "Permanently Remove Selected Manual Games";
    public override IconInfo Icon => new("\uE74D");

    public ApplyBulkRemoveManualCommand(BulkManageGamesPage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        var count = _page.ApplySelectedRemoveManual();
        if (count > 0)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Permanently removed {0} manual game(s).",
                count)).Show();
        }
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SelectAllFilteredCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;
    private readonly IReadOnlyList<GameEntry> _filtered;

    public override string Name => "Select All Matching";
    public override IconInfo Icon => new("\uE8B3");

    public SelectAllFilteredCommand(BulkManageGamesPage page, IReadOnlyList<GameEntry> filtered)
    {
        _page = page;
        _filtered = filtered;
    }

    public override CommandResult Invoke()
    {
        _page.SelectAll(_filtered);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SelectStoreBatchCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;
    private readonly IReadOnlyList<GameEntry> _filtered;
    private readonly StoreKind _store;
    private readonly string _storeLabel;

    public override string Name => string.Format(CultureInfo.InvariantCulture, "Select All {0} Games", _storeLabel);
    public override IconInfo Icon => new("\uE71D");

    public SelectStoreBatchCommand(BulkManageGamesPage page, IReadOnlyList<GameEntry> filtered, StoreKind store, string storeLabel)
    {
        _page = page;
        _filtered = filtered;
        _store = store;
        _storeLabel = storeLabel;
    }

    public override CommandResult Invoke()
    {
        var count = _page.SelectByStore(_filtered, _store);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Selected {0} {1} game(s).",
            count,
            _storeLabel)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SelectFolderBatchCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;
    private readonly IReadOnlyList<GameEntry> _filtered;
    private readonly string _installDir;

    public override string Name => string.Format(
        CultureInfo.InvariantCulture,
        "Select All in Folder ({0})",
        Path.GetFileName(_installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

    public override IconInfo Icon => new("\uE8B7");

    public SelectFolderBatchCommand(BulkManageGamesPage page, IReadOnlyList<GameEntry> filtered, string installDir)
    {
        _page = page;
        _filtered = filtered;
        _installDir = installDir;
    }

    public override CommandResult Invoke()
    {
        var count = _page.SelectByFolder(_filtered, _installDir);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Selected {0} game(s) in folder.",
            count)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class InvertSelectionCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;
    private readonly IReadOnlyList<GameEntry> _filtered;

    public override string Name => "Invert Selection";
    public override IconInfo Icon => new("\uE8AB");

    public InvertSelectionCommand(BulkManageGamesPage page, IReadOnlyList<GameEntry> filtered)
    {
        _page = page;
        _filtered = filtered;
    }

    public override CommandResult Invoke()
    {
        _page.InvertSelection(_filtered);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ClearSelectionCommand : InvokableCommand
{
    private readonly BulkManageGamesPage _page;

    public override string Name => "Clear Selection";
    public override IconInfo Icon => new("\uE8E6");

    public ClearSelectionCommand(BulkManageGamesPage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        _page.ClearSelection();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ToggleRestoreSelectionCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;
    private readonly string _historyKey;

    public override string Name => "Toggle Selection";
    public override IconInfo Icon => new("\uE762");

    public ToggleRestoreSelectionCommand(BulkRestoreManagePage page, string historyKey)
    {
        _page = page;
        _historyKey = historyKey;
    }

    public override CommandResult Invoke()
    {
        _page.ToggleSelection(_historyKey);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SelectAllRestoreCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;
    private readonly IReadOnlyList<string> _keys;

    public override string Name => "Select All Matching";
    public override IconInfo Icon => new("\uE8B3");

    public SelectAllRestoreCommand(BulkRestoreManagePage page, IReadOnlyList<string> keys)
    {
        _page = page;
        _keys = keys;
    }

    public override CommandResult Invoke()
    {
        _page.SelectAll(_keys);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class InvertRestoreSelectionCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;
    private readonly IReadOnlyList<string> _keys;

    public override string Name => "Invert Selection";
    public override IconInfo Icon => new("\uE8AB");

    public InvertRestoreSelectionCommand(BulkRestoreManagePage page, IReadOnlyList<string> keys)
    {
        _page = page;
        _keys = keys;
    }

    public override CommandResult Invoke()
    {
        _page.InvertSelection(_keys);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ClearRestoreSelectionCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;

    public override string Name => "Clear Selection";
    public override IconInfo Icon => new("\uE8E6");

    public ClearRestoreSelectionCommand(BulkRestoreManagePage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        _page.ClearSelection();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ApplyBulkRestoreCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;

    public override string Name => "Restore Selected Hidden Games";
    public override IconInfo Icon => new("\uE890");

    public ApplyBulkRestoreCommand(BulkRestoreManagePage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        var count = _page.ApplyRestore();
        if (count > 0)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Restored {0} hidden game(s) to Exoplanetes.",
                count)).Show();
        }
        return CommandResult.GoBack();
    }
}

internal sealed partial class ApplyBulkResetOverridesCommand : InvokableCommand
{
    private readonly BulkRestoreManagePage _page;

    public override string Name => "Reset Selected Overrides to Default";
    public override IconInfo Icon => new("\uE7A7");

    public ApplyBulkResetOverridesCommand(BulkRestoreManagePage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        var count = _page.ApplyReset();
        if (count > 0)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Reset {0} override(s) to default.",
                count)).Show();
        }
        return CommandResult.GoBack();
    }
}

internal sealed partial class GoBackFromBulkCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
