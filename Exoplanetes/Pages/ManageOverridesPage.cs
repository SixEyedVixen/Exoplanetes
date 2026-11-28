using System.Globalization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Pages;

internal sealed partial class ManageOverridesPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onParentChanged;
    private readonly Lock _cacheLock = new();
    private Dictionary<string, GameEntry>? _unfilteredByKey;
    private string _currentSearch = string.Empty;

    public ManageOverridesPage(SettingsManager settings, Action onParentChanged)
    {
        _settings = settings;
        _onParentChanged = onParentChanged;

        Icon = new IconInfo("\uE890");
        Title = "Manage Hidden & Renamed Games";
        Name = "Manage Hidden & Renamed Games";
        PlaceholderText = "Search hidden, renamed, or custom-icon games...";

        EmptyContent = new CommandItem(new GoBackFromOverridesCommand())
        {
            Title = "No hidden or customized games",
            Subtitle = "Use 'Hide / Remove from Exoplanetes' or 'Edit / Configure Game...' on any game to customize it.",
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
        var overrides = GameOverridesStore.Read();
        var active = overrides
            .Where(kv => !kv.Value.IsEmpty)
            .ToList();

        if (active.Count == 0)
        {
            return [];
        }

        var rawGames = GetUnfilteredGamesByKey();
        var entries = new List<OverrideViewItem>(active.Count);

        foreach (var (historyKey, ov) in active)
        {
            rawGames.TryGetValue(historyKey, out var liveGame);

            var originalTitle = GameOverridesStore.NormalizeOptionalText(liveGame?.Title)
                ?? GameOverridesStore.NormalizeOptionalText(ov.OriginalTitle)
                ?? historyKey;

            var storeLabel = GameOverridesStore.NormalizeOptionalText(liveGame?.StoreLabel)
                ?? GameOverridesStore.NormalizeOptionalText(ov.StoreLabel)
                ?? InferStoreLabel(historyKey);

            var displayTitle = !string.IsNullOrWhiteSpace(ov.CustomTitle)
                ? ov.CustomTitle.Trim()
                : originalTitle;

            var targetGame = liveGame ?? CreateFallbackGameEntry(historyKey, originalTitle);

            entries.Add(new OverrideViewItem(
                HistoryKey: historyKey,
                Override: ov,
                LiveGame: liveGame,
                TargetGame: targetGame,
                OriginalTitle: originalTitle,
                DisplayTitle: displayTitle,
                StoreLabel: storeLabel));
        }

        var query = _currentSearch.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? entries
            : entries.Where(e => MatchesQuery(e, query)).ToList();

        filtered.Sort((a, b) =>
        {
            var hiddenCmp = b.Override.Hidden.CompareTo(a.Override.Hidden);
            if (hiddenCmp != 0)
            {
                return hiddenCmp;
            }

            return string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
        });

        var hiddenEntries = entries
            .Where(e => e.Override.Hidden)
            .OrderBy(e => e.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.HistoryKey, e.DisplayTitle, e.StoreLabel))
            .ToList();

        var hasBulkRestore = hiddenEntries.Count > 1;
        var items = new IListItem[filtered.Count + (hasBulkRestore ? 1 : 0)];
        int offset = 0;
        if (hasBulkRestore)
        {
            items[0] = new ListItem(new BulkRestoreChecklistPage(hiddenEntries, RefreshAll))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Bulk Restore Hidden Games ({0})...", hiddenEntries.Count),
                Subtitle = "Check multiple hidden items to restore them all at once",
                Icon = new IconInfo("\uE73A"),
                Tags = [new Tag("Bulk")],
            };
            offset = 1;
        }

        for (int i = 0; i < filtered.Count; i++)
        {
            items[i + offset] = BuildListItem(filtered[i], active.Count, hiddenEntries);
        }

        return items;
    }

    private void RefreshAll()
    {
        lock (_cacheLock)
        {
            _unfilteredByKey = null;
        }
        _onParentChanged();
        RaiseItemsChanged();
    }

    private Dictionary<string, GameEntry> GetUnfilteredGamesByKey()
    {
        lock (_cacheLock)
        {
            if (_unfilteredByKey is not null)
            {
                return _unfilteredByKey;
            }

            var map = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in GameScanner.ScanUnfiltered(_settings))
            {
                map.TryAdd(game.HistoryKey, game);
            }

            _unfilteredByKey = map;
            return map;
        }
    }

    private ListItem BuildListItem(
        OverrideViewItem entry,
        int totalOverridesCount,
        List<(string HistoryKey, string DisplayTitle, string StoreLabel)> hiddenEntries)
    {
        var ov = entry.Override;
        var icon = ResolveIcon(ov, entry.LiveGame);

        var tags = new List<Tag> { new(entry.StoreLabel) };
        if (ov.Hidden)
        {
            tags.Add(new Tag("Hidden"));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomTitle))
        {
            tags.Add(new Tag("Renamed"));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath))
        {
            tags.Add(new Tag("Custom Icon"));
        }

        var subtitleParts = new List<string>();
        if (ov.Hidden)
        {
            subtitleParts.Add("Hidden");
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomTitle)
            && !string.Equals(entry.DisplayTitle, entry.OriginalTitle, StringComparison.Ordinal))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Original: {0}", entry.OriginalTitle));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Icon: {0}", Path.GetFileName(ov.CustomIconPath)));
        }
        if (!string.IsNullOrEmpty(entry.LiveGame?.InstallDir))
        {
            subtitleParts.Add(entry.LiveGame.InstallDir);
        }
        else if (subtitleParts.Count == 0 || (ov.Hidden && subtitleParts.Count == 1))
        {
            subtitleParts.Add(entry.HistoryKey);
        }

        ICommand primaryCommand = ov.Hidden
            ? new UnhideGameCommand(entry.HistoryKey, entry.DisplayTitle, RefreshAll)
            : new EditGamePage(entry.TargetGame, RefreshAll, entry.OriginalTitle);

        var moreCommands = new List<IContextItem>();
        if (ov.Hidden)
        {
            moreCommands.Add(new CommandContextItem(new EditGamePage(entry.TargetGame, RefreshAll, entry.OriginalTitle)));
        }
        else
        {
            moreCommands.Add(new CommandContextItem(new HideOverrideGameCommand(entry.TargetGame, entry.DisplayTitle, RefreshAll)));
        }

        moreCommands.Add(new CommandContextItem(new ResetSingleOverrideCommand(entry.HistoryKey, entry.OriginalTitle, RefreshAll)));

        if (hiddenEntries.Count > 1)
        {
            moreCommands.Add(new CommandContextItem(new BulkRestoreChecklistPage(hiddenEntries, RefreshAll)));
        }

        if (totalOverridesCount > 1)
        {
            moreCommands.Add(new CommandContextItem(new ResetAllOverridesCommand(RefreshAll)));
        }

        return new ListItem(primaryCommand)
        {
            Title = entry.DisplayTitle,
            Subtitle = string.Join("  •  ", subtitleParts),
            Icon = icon,
            Tags = [.. tags],
            MoreCommands = [.. moreCommands],
        };
    }

    private static IconInfo ResolveIcon(GameOverride ov, GameEntry? liveGame)
    {
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath) && File.Exists(ov.CustomIconPath))
        {
            return new IconInfo(ov.CustomIconPath);
        }

        if (liveGame is not null && !string.IsNullOrEmpty(liveGame.IconPath) && File.Exists(liveGame.IconPath))
        {
            return new IconInfo(liveGame.IconPath);
        }

        return IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");
    }

    private static bool MatchesQuery(OverrideViewItem entry, string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var term in terms)
        {
            var matched = entry.DisplayTitle.Contains(term, StringComparison.OrdinalIgnoreCase)
                || entry.OriginalTitle.Contains(term, StringComparison.OrdinalIgnoreCase)
                || entry.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || entry.HistoryKey.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (entry.Override.Hidden && "hidden".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.CustomTitle) && "renamed".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.CustomIconPath) && "icon".Contains(term, StringComparison.OrdinalIgnoreCase));

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static string InferStoreLabel(string historyKey)
    {
        if (historyKey.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
        {
            return "Steam";
        }
        if (historyKey.StartsWith("epic:", StringComparison.OrdinalIgnoreCase))
        {
            return "Epic Games";
        }
        if (historyKey.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
        {
            return "Local";
        }
        return "Game";
    }

    private static GameEntry CreateFallbackGameEntry(string historyKey, string originalTitle)
    {
        var colonIndex = historyKey.IndexOf(':', StringComparison.Ordinal);
        var prefix = colonIndex > 0 ? historyKey[..colonIndex] : string.Empty;
        var sourceId = colonIndex >= 0 && colonIndex + 1 < historyKey.Length
            ? historyKey[(colonIndex + 1)..]
            : historyKey;

        var store = prefix.ToLowerInvariant() switch
        {
            "steam" => StoreKind.Steam,
            "epic" => StoreKind.Epic,
            _ => StoreKind.Local,
        };

        return new GameEntry(
            Store: store,
            SourceId: sourceId,
            Title: originalTitle,
            InstallDir: string.Empty,
            LaunchTarget: sourceId);
    }

    private sealed record OverrideViewItem(
        string HistoryKey,
        GameOverride Override,
        GameEntry? LiveGame,
        GameEntry TargetGame,
        string OriginalTitle,
        string DisplayTitle,
        string StoreLabel);
}

internal sealed partial class UnhideGameCommand : InvokableCommand
{
    private readonly string _historyKey;
    private readonly string _displayTitle;
    private readonly Action _onChanged;

    public override string Name => "Unhide / Restore to Exoplanetes";
    public override IconInfo Icon => new("\uE890");

    public UnhideGameCommand(string historyKey, string displayTitle, Action onChanged)
    {
        _historyKey = historyKey;
        _displayTitle = displayTitle;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetHiddenByKey(_historyKey, false);
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Restored \"{0}\" to Exoplanetes.",
            _displayTitle)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class HideOverrideGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _displayTitle;
    private readonly Action _onChanged;

    public override string Name => "Hide / Remove from Exoplanetes";
    public override IconInfo Icon => new("\uED1A");

    public HideOverrideGameCommand(GameEntry game, string displayTitle, Action onChanged)
    {
        _game = game;
        _displayTitle = displayTitle;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetHidden(_game, true);
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Hid \"{0}\" from Exoplanetes.",
            _displayTitle)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ResetSingleOverrideCommand : InvokableCommand
{
    private readonly string _historyKey;
    private readonly string _originalTitle;
    private readonly Action _onChanged;

    public override string Name => "Reset Title, Icon & Visibility to Default";
    public override IconInfo Icon => new("\uE7A7");

    public ResetSingleOverrideCommand(string historyKey, string originalTitle, Action onChanged)
    {
        _historyKey = historyKey;
        _originalTitle = originalTitle;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.Remove(_historyKey);
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Reset \"{0}\" to default.",
            _originalTitle)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ResetAllOverridesCommand : InvokableCommand
{
    private readonly Action _onChanged;

    public override string Name => "Reset All Hidden & Renamed Games";
    public override IconInfo Icon => new("\uE74D");

    public ResetAllOverridesCommand(Action onChanged)
    {
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.ResetAll();
        _onChanged();
        new ToastStatusMessage("Reset all hidden and customized games to default.").Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class GoBackFromOverridesCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
