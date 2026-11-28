using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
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
/// Searchable multi-select page for hiding multiple games/exes in one batch,
/// with an option to switch to a multi-checkbox Adaptive Card view.
/// </summary>
internal sealed partial class BulkManageGamesPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _scanLock = new();
    private IReadOnlyList<GameEntry> _visibleGames = [];
    private string _currentSearch = string.Empty;
    private bool _hasScanned;

    public BulkManageGamesPage(SettingsManager settings, Action onChanged)
    {
        _settings = settings;
        _onChanged = onChanged;

        Icon = new IconInfo("\uE762");
        Title = "Bulk Hide / Remove Games";
        Name = "Bulk Hide / Remove Games...";
        PlaceholderText = "Filter by title, store, or folder (Enter toggles selection)...";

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
        var query = _currentSearch.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? snapshot
            : snapshot.Where(g => MatchesQuery(g, query)).ToList();

        var items = new List<IListItem>(filtered.Count + 3);

        if (_selectedKeys.Count > 0)
        {
            items.Add(new ListItem(new ApplyBulkHideCommand(this))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Hide {0} Selected Game(s)", _selectedKeys.Count),
                Subtitle = "Apply and hide all checked items from Exoplanetes",
                Icon = new IconInfo("\uED1A"),
                Tags = [new Tag("Apply")],
            });
        }

        if (filtered.Count > 0)
        {
            items.Add(new ListItem(new BulkHideChecklistPage(filtered, ApplyChecklistHide))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Open Checkbox Multi-Select ({0} matching)...", filtered.Count),
                Subtitle = "Tick checkboxes for all unwanted .exes and hide them in one click",
                Icon = new IconInfo("\uE73A"),
                Tags = [new Tag("Checkboxes")],
            });
        }

        foreach (var game in filtered)
        {
            var isSelected = _selectedKeys.Contains(game.HistoryKey);
            var icon = !string.IsNullOrEmpty(game.IconPath) && File.Exists(game.IconPath)
                ? new IconInfo(game.IconPath)
                : IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

            var subtitle = game.Store == StoreKind.Local
                ? string.Format(CultureInfo.InvariantCulture, "{0}  •  {1}", game.StoreLabel, game.InstallDir)
                : game.StoreLabel;

            var contextItems = new List<IContextItem>();
            if (_selectedKeys.Count > 0)
            {
                contextItems.Add(new CommandContextItem(new ApplyBulkHideCommand(this)));
            }
            contextItems.Add(new CommandContextItem(new SelectAllFilteredCommand(this, filtered))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.A),
            });
            if (_selectedKeys.Count > 0)
            {
                contextItems.Add(new CommandContextItem(new ClearSelectionCommand(this)));
            }
            contextItems.Add(new CommandContextItem(new BulkHideChecklistPage(filtered, ApplyChecklistHide)));

            items.Add(new ListItem(new ToggleGameSelectionCommand(this, game.HistoryKey))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "{0} {1}", isSelected ? "[✓]" : "[ ]", game.Title),
                Subtitle = subtitle,
                Icon = icon,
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

    internal void ClearSelection()
    {
        _selectedKeys.Clear();
        RaiseItemsChanged();
    }

    internal int ApplySelectedHide()
    {
        var all = GetVisibleGames();
        var toHide = all.Where(g => _selectedKeys.Contains(g.HistoryKey)).ToList();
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

    private IReadOnlyList<GameEntry> GetVisibleGames()
    {
        lock (_scanLock)
        {
            if (!_hasScanned)
            {
                _visibleGames = GameScanner.ScanAll(_settings);
                _hasScanned = true;
            }
            return _visibleGames;
        }
    }

    private void RefreshSnapshot()
    {
        lock (_scanLock)
        {
            _visibleGames = GameScanner.ScanAll(_settings);
            _hasScanned = true;
        }
    }

    private static bool MatchesQuery(GameEntry game, string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var term in terms)
        {
            if (!game.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !game.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !game.InstallDir.Contains(term, StringComparison.OrdinalIgnoreCase))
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
                    title = g.Store == StoreKind.Local
                        ? string.Format(CultureInfo.InvariantCulture, "{0} ({1} — {2})", g.Title, g.StoreLabel, g.InstallDir)
                        : string.Format(CultureInfo.InvariantCulture, "{0} ({1})", g.Title, g.StoreLabel),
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
        Title = "Bulk Restore Hidden Games";
        Name = "Bulk Restore Hidden Games...";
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
                    title = string.Format(CultureInfo.InvariantCulture, "{0} ({1})", item.DisplayTitle, item.StoreLabel),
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

internal sealed partial class GoBackFromBulkCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
