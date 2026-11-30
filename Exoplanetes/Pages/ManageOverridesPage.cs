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
        Title = "Manage Hidden, Pinned & Customized Games";
        Name = "Manage Hidden & Customized Games";
        PlaceholderText = "Search hidden, pinned, renamed, icon, hero, note, args, admin, save, screenshots, or playtime...";

        EmptyContent = new CommandItem(new GoBackFromOverridesCommand())
        {
            Title = "No hidden or customized games",
            Subtitle = "Use 'Hide / Remove', 'Pin Favorite', or 'Edit / Configure Game...' on any game to customize it.",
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

            var pinnedCmp = b.Override.Pinned.CompareTo(a.Override.Pinned);
            if (pinnedCmp != 0)
            {
                return pinnedCmp;
            }

            return string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
        });

        var hiddenEntries = entries
            .Where(e => e.Override.Hidden)
            .OrderBy(e => e.StoreLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.HistoryKey, e.DisplayTitle, e.StoreLabel))
            .ToList();

        var bulkManageItems = entries
            .OrderBy(e => e.StoreLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.HistoryKey, e.DisplayTitle, e.StoreLabel, e.Override.Hidden))
            .ToList();

        var items = new List<IListItem>(filtered.Count + 2);

        if (entries.Count > 1)
        {
            items.Add(new ListItem(new BulkRestoreManagePage(bulkManageItems, RefreshAll))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Bulk Restore / Reset Overrides ({0})...", entries.Count),
                Subtitle = "Searchable, store-grouped multi-select to restore hidden games or reset overrides in batch",
                Icon = new IconInfo("\uE762"),
                Section = "Batch Actions",
                Tags = [new Tag("Bulk")],
            });
        }

        if (hiddenEntries.Count > 1)
        {
            items.Add(new ListItem(new BulkRestoreChecklistPage(hiddenEntries, RefreshAll))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Bulk Restore Hidden Checkboxes ({0})...", hiddenEntries.Count),
                Subtitle = "Tick checkboxes for multiple hidden games to restore them in one click",
                Icon = new IconInfo("\uE73A"),
                Section = "Batch Actions",
                Tags = [new Tag("Checkboxes")],
            });
        }

        foreach (var entry in filtered)
        {
            items.Add(BuildListItem(entry, active.Count, hiddenEntries, bulkManageItems));
        }

        return [.. items];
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
            foreach (var game in GameScanner.LoadCachedUnfiltered())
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
        List<(string HistoryKey, string DisplayTitle, string StoreLabel)> hiddenEntries,
        List<(string HistoryKey, string DisplayTitle, string StoreLabel, bool IsHidden)> bulkManageItems)
    {
        var ov = entry.Override;
        var icon = ResolveIcon(ov, entry.LiveGame);

        var tags = new List<Tag> { new(entry.StoreLabel) };
        if (ov.Hidden)
        {
            tags.Add(new Tag("Hidden"));
        }
        if (ov.Pinned)
        {
            tags.Add(new Tag("Pinned"));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomTitle))
        {
            tags.Add(new Tag("Renamed"));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath))
        {
            tags.Add(new Tag("Custom Icon"));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomHeroPath))
        {
            tags.Add(new Tag("Hero Art"));
        }
        if (!string.IsNullOrWhiteSpace(ov.GameNote))
        {
            tags.Add(new Tag("Note"));
        }
        if (!string.IsNullOrWhiteSpace(ov.LaunchArguments))
        {
            tags.Add(new Tag("Args"));
        }
        if (ov.RunAsAdmin)
        {
            tags.Add(new Tag("Admin"));
        }
        if (!string.IsNullOrWhiteSpace(ov.SaveFolderPath))
        {
            tags.Add(new Tag("Save Backup"));
        }
        if (!string.IsNullOrWhiteSpace(ov.ScreenshotFolderPath))
        {
            tags.Add(new Tag("Screenshots"));
        }
        if (ov.ManualPlaytimeOffsetMinutes is > 0)
        {
            tags.Add(new Tag("Playtime"));
        }

        var subtitleParts = new List<string>();
        if (ov.Hidden)
        {
            subtitleParts.Add("Hidden");
        }
        if (ov.Pinned)
        {
            subtitleParts.Add("Pinned");
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomTitle)
            && !string.Equals(entry.DisplayTitle, entry.OriginalTitle, StringComparison.Ordinal))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Original: {0}", entry.OriginalTitle));
        }
        if (!string.IsNullOrWhiteSpace(ov.GameNote))
        {
            subtitleParts.Add("Has notes");
        }
        if (!string.IsNullOrWhiteSpace(ov.LaunchArguments))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Args: {0}", ov.LaunchArguments));
        }
        if (ov.RunAsAdmin)
        {
            subtitleParts.Add("Run as Admin");
        }
        if (!string.IsNullOrWhiteSpace(ov.SaveFolderPath))
        {
            subtitleParts.Add("Save folder configured");
        }
        if (!string.IsNullOrWhiteSpace(ov.ScreenshotFolderPath))
        {
            subtitleParts.Add("Screenshots folder configured");
        }
        if (ov.ManualPlaytimeOffsetMinutes is > 0)
        {
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "+{0:0.0}h playtime",
                ov.ManualPlaytimeOffsetMinutes.Value / 60.0));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Icon: {0}", Path.GetFileName(ov.CustomIconPath)));
        }
        if (!string.IsNullOrWhiteSpace(ov.CustomHeroPath))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Hero: {0}", Path.GetFileName(ov.CustomHeroPath)));
        }
        if (!string.IsNullOrWhiteSpace(ov.EmulatorCorePath))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Core: {0}", Path.GetFileName(ov.EmulatorCorePath)));
        }
        if (!string.IsNullOrWhiteSpace(ov.SteamAppIdOverride))
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "Steam AppID: {0}", ov.SteamAppIdOverride));
        }
        if (ov.RetroAchievementsGameId is > 0)
        {
            subtitleParts.Add(string.Format(CultureInfo.InvariantCulture, "RA Game ID: {0}", ov.RetroAchievementsGameId.Value));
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
            : new EditGamePage(entry.TargetGame, _settings, RefreshAll, entry.OriginalTitle);

        var moreCommands = new List<IContextItem>();
        if (ov.Hidden)
        {
            moreCommands.Add(new CommandContextItem(new EditGamePage(entry.TargetGame, _settings, RefreshAll, entry.OriginalTitle)));
        }
        else
        {
            moreCommands.Add(new CommandContextItem(new HideOverrideGameCommand(entry.TargetGame, entry.DisplayTitle, RefreshAll)));
        }

        moreCommands.Add(new CommandContextItem(new ResetSingleOverrideCommand(entry.HistoryKey, entry.OriginalTitle, RefreshAll)));

        if (totalOverridesCount > 1)
        {
            moreCommands.Add(new CommandContextItem(new BulkRestoreManagePage(bulkManageItems, RefreshAll)));
        }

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
            Section = ov.Hidden ? "Hidden Games" : "Customized & Pinned Games",
            Tags = [.. tags],
            MoreCommands = [.. moreCommands],
        };
    }

    private static IconInfo ResolveIcon(GameOverride ov, GameEntry? liveGame)
    {
        if (!string.IsNullOrWhiteSpace(ov.CustomIconPath) && File.Exists(ov.CustomIconPath))
        {
            return GameIcons.Get(ov.CustomIconPath, new IconInfo(ov.CustomIconPath));
        }

        if (liveGame is not null && !string.IsNullOrEmpty(liveGame.IconPath) && File.Exists(liveGame.IconPath))
        {
            return GameIcons.Get(liveGame.IconPath, new IconInfo(liveGame.IconPath));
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
                || (entry.Override.Pinned && ("pinned".Contains(term, StringComparison.OrdinalIgnoreCase) || "favorite".Contains(term, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(entry.Override.CustomTitle) && "renamed".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.CustomIconPath) && "icon".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.CustomHeroPath) && ("hero".Contains(term, StringComparison.OrdinalIgnoreCase) || "banner".Contains(term, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(entry.Override.GameNote) && ("note".Contains(term, StringComparison.OrdinalIgnoreCase) || entry.Override.GameNote.Contains(term, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(entry.Override.LaunchArguments) && "args".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (entry.Override.RunAsAdmin && "admin".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.SaveFolderPath) && ("save".Contains(term, StringComparison.OrdinalIgnoreCase) || "backup".Contains(term, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(entry.Override.ScreenshotFolderPath) && "screenshots".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(entry.Override.EmulatorCorePath) && "core".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (entry.Override.ManualPlaytimeOffsetMinutes is > 0 && "playtime".Contains(term, StringComparison.OrdinalIgnoreCase));

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static string InferStoreLabel(string historyKey)
    {
        var colonIndex = historyKey.IndexOf(':', StringComparison.Ordinal);
        var prefix = colonIndex > 0 ? historyKey[..colonIndex] : string.Empty;
        return prefix.ToLowerInvariant() switch
        {
            "steam" => "Steam",
            "epic" => "Epic Games",
            "gog" => "GOG",
            "xbox" => "Xbox",
            "quiver" => "Quiver",
            "retroarch" => "RetroArch",
            "dolphin" => "Dolphin",
            "pcsx2" => "PCSX2",
            "rpcs3" => "RPCS3",
            "ppsspp" => "PPSSPP",
            "ryujinx" => "Ryujinx",
            "azahar" => "Azahar",
            "mgba" => "mGBA",
            "duckstation" => "DuckStation",
            "cemu" => "Cemu",
            "xenia" => "Xenia",
            "melonds" => "melonDS",
            "shadps4" => "shadPS4",
            "local" => "Local",
            "manual" => "Manual",
            _ => "Game",
        };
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
            "gog" => StoreKind.Gog,
            "xbox" => StoreKind.Xbox,
            "quiver" => StoreKind.Quiver,
            "retroarch" => StoreKind.RetroArch,
            "dolphin" => StoreKind.Dolphin,
            "pcsx2" => StoreKind.Pcsx2,
            "rpcs3" => StoreKind.Rpcs3,
            "ppsspp" => StoreKind.Ppsspp,
            "ryujinx" => StoreKind.Ryujinx,
            "azahar" => StoreKind.Azahar,
            "mgba" => StoreKind.Mgba,
            "duckstation" => StoreKind.DuckStation,
            "cemu" => StoreKind.Cemu,
            "xenia" => StoreKind.Xenia,
            "melonds" => StoreKind.MelonDs,
            "shadps4" => StoreKind.ShadPs4,
            "manual" => StoreKind.Manual,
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

    public override string Name => "Reset All Customizations & Visibility to Default";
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

    public override string Name => "Reset All Hidden, Pinned & Customized Games";
    public override IconInfo Icon => new("\uE74D");

    public ResetAllOverridesCommand(Action onChanged)
    {
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.ResetAll();
        _onChanged();
        new ToastStatusMessage("Reset all hidden, pinned, and customized games to default.").Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class GoBackFromOverridesCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
