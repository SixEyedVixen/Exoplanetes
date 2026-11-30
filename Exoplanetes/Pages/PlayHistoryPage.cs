using System.Globalization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

/// <summary>
/// Displays games organized by completion status (Playing, Completed, Backlog &amp; On Hold, Dropped),
/// recently played titles, and the capped session log — strictly from cached library + play_history.json
/// with zero filesystem or registry scanning.
/// </summary>
internal sealed partial class PlayHistoryPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private readonly IconInfo _fallbackIcon;
    private string _currentSearch = string.Empty;

    public PlayHistoryPage(SettingsManager settings, Action onChanged)
    {
        _settings = settings;
        _onChanged = onChanged;
        _fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        Icon = new IconInfo("\uE81C");
        Title = "Play History & Completed Games";
        Name = "Play History & Completed Games...";
        PlaceholderText = "Filter by title, store, or status (playing, completed, backlog, on hold, dropped, session)...";

        EmptyContent = new CommandItem(new GoBackFromHistoryCommand())
        {
            Title = "No play history or completed games yet",
            Subtitle = "Launch a game or press Ctrl+D on any game to mark it Playing, Completed, or Backlog.",
            Icon = new IconInfo("\uE81C"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var cachedGames = GameScanner.LoadCached(_settings);
        var cachedByKey = new Dictionary<string, GameEntry>(cachedGames.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var game in cachedGames)
        {
            cachedByKey.TryAdd(game.HistoryKey, game);
        }

        var statsMap = LaunchHistory.ReadStats();
        var sessions = LaunchHistory.ReadSessions();
        var mergedEntries = new Dictionary<string, HistoryGameEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var (historyKey, stats) in statsMap)
        {
            var status = GameCompletionStatusExtensions.ParseOrDefault(stats.Status);
            bool hasMeaningfulData = status != GameCompletionStatus.None
                || stats.LastPlayedUnix > 0
                || stats.TrackedPlaytimeMinutes > 0
                || stats.LaunchCount > 0;

            if (!hasMeaningfulData)
            {
                continue;
            }

            if (cachedByKey.TryGetValue(historyKey, out var liveGame))
            {
                mergedEntries[historyKey] = new HistoryGameEntry(liveGame, IsInstalledInCache: true);
            }
            else
            {
                var fallback = CreateFallbackGame(historyKey, stats);
                mergedEntries[historyKey] = new HistoryGameEntry(fallback, IsInstalledInCache: false);
            }
        }

        // Include Steam/cached games that have launcher-reported LastPlayedUnix even before launching via Exoplanetes.
        foreach (var game in cachedGames)
        {
            if ((game.Status != GameCompletionStatus.None || game.LastPlayedUnix is > 0)
                && !mergedEntries.ContainsKey(game.HistoryKey))
            {
                mergedEntries[game.HistoryKey] = new HistoryGameEntry(game, IsInstalledInCache: true);
            }
        }

        var query = _currentSearch.Trim();
        var playing = new List<HistoryGameEntry>();
        var completed = new List<HistoryGameEntry>();
        var backlogAndHold = new List<HistoryGameEntry>();
        var recentlyPlayed = new List<HistoryGameEntry>();
        var dropped = new List<HistoryGameEntry>();

        foreach (var entry in mergedEntries.Values)
        {
            if (!string.IsNullOrEmpty(query) && !MatchesGameQuery(entry.Game, query))
            {
                continue;
            }

            switch (entry.Game.Status)
            {
                case GameCompletionStatus.Playing:
                    playing.Add(entry);
                    break;
                case GameCompletionStatus.Completed:
                    completed.Add(entry);
                    break;
                case GameCompletionStatus.Backlog:
                case GameCompletionStatus.OnHold:
                    backlogAndHold.Add(entry);
                    break;
                case GameCompletionStatus.Dropped:
                    dropped.Add(entry);
                    break;
                default:
                    if (entry.Game.LastPlayedUnix is > 0)
                    {
                        recentlyPlayed.Add(entry);
                    }
                    break;
            }
        }

        playing.Sort(CompareByLastPlayedDescThenTitle);
        completed.Sort(CompareCompletedDescThenTitle);
        backlogAndHold.Sort(CompareBacklogAndHold);
        recentlyPlayed.Sort(CompareByLastPlayedDescThenTitle);
        dropped.Sort(CompareByLastPlayedDescThenTitle);

        var filteredSessions = string.IsNullOrEmpty(query)
            ? sessions.Take(25).ToList()
            : sessions.Where(s => MatchesSessionQuery(s, query)).Take(25).ToList();

        var items = new List<IListItem>(
            playing.Count + completed.Count + backlogAndHold.Count + filteredSessions.Count + Math.Min(recentlyPlayed.Count, 30) + dropped.Count + 1);

        foreach (var entry in playing)
        {
            items.Add(BuildGameHistoryItem(entry, "Currently Playing"));
        }

        foreach (var entry in completed)
        {
            items.Add(BuildGameHistoryItem(entry, "Completed"));
        }

        foreach (var entry in backlogAndHold)
        {
            items.Add(BuildGameHistoryItem(entry, "Backlog & On Hold"));
        }

        foreach (var session in filteredSessions)
        {
            cachedByKey.TryGetValue(session.HistoryKey, out var liveGame);
            items.Add(BuildSessionItem(session, liveGame));
        }

        foreach (var entry in recentlyPlayed.Take(30))
        {
            items.Add(BuildGameHistoryItem(entry, "Recently Played"));
        }

        foreach (var entry in dropped)
        {
            items.Add(BuildGameHistoryItem(entry, "Dropped"));
        }

        if (string.IsNullOrEmpty(query))
        {
            if (cachedGames.Count > 0)
            {
                items.Add(new ListItem(new BacklogRoulettePage(_settings, RefreshHistory))
                {
                    Title = "Pick Random Backlog Game",
                    Subtitle = "Roll a random pick from your Backlog or unplayed library",
                    Icon = new IconInfo("\uE8B1"),
                    Section = "Manage",
                    Tags = [new Tag("Random")],
                });
            }

            if (sessions.Count > 0)
            {
                items.Add(new ListItem(new ClearPlaySessionsCommand(RefreshHistory))
                {
                    Title = string.Format(CultureInfo.InvariantCulture, "Clear Session Log ({0} recorded)", sessions.Count),
                    Subtitle = "Clears the session timeline while preserving total playtime and completion statuses",
                    Icon = new IconInfo("\uE74D"),
                    Section = "Manage",
                    Tags = [new Tag("History")],
                });
            }
        }

        return [.. items];
    }

    private void RefreshHistory()
    {
        _onChanged();
        RaiseItemsChanged();
    }

    private void OnStatusUpdated(string _, GameCompletionStatus __, long? ___)
    {
        RefreshHistory();
    }

    private void OnGameLaunched(GameEntry _, long __)
    {
        RefreshHistory();
    }

    private void OnSessionRecorded(GameEntry _, long __, long ___)
    {
        RefreshHistory();
    }

    private ListItem BuildGameHistoryItem(HistoryGameEntry entry, string section)
    {
        var game = entry.Game;
        var icon = GameIcons.Get(game.IconPath, _fallbackIcon);


        var subtitleParts = new List<string>(5) { game.StoreLabel };

        if (game.PlaytimeMinutes is > 0)
        {
            subtitleParts.Add(FormatDurationMinutes(game.PlaytimeMinutes.Value));
        }

        if (game.Status == GameCompletionStatus.Completed && game.CompletedUnix is > 0)
        {
            var completedDt = DateTimeOffset.FromUnixTimeSeconds(game.CompletedUnix.Value).ToLocalTime();
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "Completed {0}",
                completedDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        else if (game.LastPlayedUnix is > 0)
        {
            var lastDt = DateTimeOffset.FromUnixTimeSeconds(game.LastPlayedUnix.Value).ToLocalTime();
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "Last played {0}",
                lastDt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        }

        if (game.LaunchCount > 0)
        {
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} launch{1}",
                game.LaunchCount,
                game.LaunchCount == 1 ? string.Empty : "es"));
        }

        if (!entry.IsInstalledInCache)
        {
            subtitleParts.Add("Not in current library cache");
        }

        var tags = new List<Tag>(3);
        var statusLabel = game.Status.ToDisplayLabel();
        if (!string.IsNullOrEmpty(statusLabel))
        {
            tags.Add(new Tag(statusLabel));
        }
        tags.Add(new Tag(game.StoreLabel));

        ICommand primaryCommand = entry.IsInstalledInCache
            ? new LaunchGameCommand(game, _settings, OnGameLaunched, OnSessionRecorded)
            : new CycleGameStatusCommand(game, OnStatusUpdated);

        var moreCommands = new List<IContextItem>(9)
        {
            new CommandContextItem(new CycleGameStatusCommand(game, OnStatusUpdated))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.D),
            },
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.Completed, OnStatusUpdated)),
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.Playing, OnStatusUpdated)),
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.Backlog, OnStatusUpdated)),
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.OnHold, OnStatusUpdated)),
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.Dropped, OnStatusUpdated)),
            new CommandContextItem(new SetGameStatusCommand(game, GameCompletionStatus.None, OnStatusUpdated)),
        };

        if (entry.IsInstalledInCache)
        {
            moreCommands.Add(new CommandContextItem(new EditGamePage(game, _settings, RefreshHistory))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.E),
            });
            moreCommands.Add(new CommandContextItem(new BackupSaveCommand(game, _settings))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.B),
            });
            moreCommands.Add(new CommandContextItem(new OpenInstallFolderCommand(game))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.O),
            });
        }

        return new ListItem(primaryCommand)
        {
            Title = game.Title,
            Subtitle = string.Join("  •  ", subtitleParts),
            Icon = icon,
            Section = section,
            Tags = [.. tags],
            MoreCommands = [.. moreCommands],
        };
    }

    private ListItem BuildSessionItem(PlaySessionRecord session, GameEntry? liveGame)
    {
        var started = DateTimeOffset.FromUnixTimeSeconds(session.StartedUnix).ToLocalTime();
        var ended = DateTimeOffset.FromUnixTimeSeconds(session.EndedUnix).ToLocalTime();
        var durationText = FormatDurationMinutes(session.DurationMinutes);
        var timeRange = string.Format(
            CultureInfo.InvariantCulture,
            "{0} – {1}",
            started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ended.ToString("HH:mm", CultureInfo.InvariantCulture));

        var storeLabel = string.IsNullOrWhiteSpace(session.StoreLabel) ? "Game" : session.StoreLabel;
        var icon = GameIcons.Get(liveGame?.IconPath, new IconInfo("\uE81C"));


        ICommand primaryCommand = liveGame is not null
            ? new LaunchGameCommand(liveGame, _settings, OnGameLaunched, OnSessionRecorded)
            : new UnavailableSessionGameCommand(session.Title);

        var moreCommands = new List<IContextItem>(3);
        if (liveGame is not null)
        {
            moreCommands.Add(new CommandContextItem(new CycleGameStatusCommand(liveGame, OnStatusUpdated))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.D),
            });
            moreCommands.Add(new CommandContextItem(new BackupSaveCommand(liveGame, _settings))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.B),
            });
        }
        moreCommands.Add(new CommandContextItem(new ClearPlaySessionsCommand(RefreshHistory)));

        return new ListItem(primaryCommand)
        {
            Title = session.Title,
            Subtitle = string.Format(
                CultureInfo.InvariantCulture,
                "{0}  •  {1}  •  {2}",
                storeLabel,
                durationText,
                timeRange),
            Icon = icon,
            Section = "Recent Sessions",
            Tags = [new Tag(durationText), new Tag(storeLabel)],
            MoreCommands = [.. moreCommands],
        };
    }

    internal static string FormatDurationMinutes(long minutes)
    {
        if (minutes >= 60)
        {
            var hours = minutes / 60.0;
            return string.Format(CultureInfo.InvariantCulture, "{0:0.1} hrs", hours);
        }

        return string.Format(CultureInfo.InvariantCulture, "{0} min", minutes);
    }

    private static bool MatchesGameQuery(GameEntry game, string query)
    {
        var statusLabel = game.Status.ToDisplayLabel();
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool matched = game.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || game.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(statusLabel) && statusLabel.Contains(term, StringComparison.OrdinalIgnoreCase))
                || (game.Status == GameCompletionStatus.Completed && "done".Contains(term, StringComparison.OrdinalIgnoreCase));
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchesSessionQuery(PlaySessionRecord session, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool matched = session.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || session.StoreLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || "session".Contains(term, StringComparison.OrdinalIgnoreCase);
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }

    private static int CompareByLastPlayedDescThenTitle(HistoryGameEntry a, HistoryGameEntry b)
    {
        int cmp = (b.Game.LastPlayedUnix ?? 0).CompareTo(a.Game.LastPlayedUnix ?? 0);
        return cmp != 0 ? cmp : string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareCompletedDescThenTitle(HistoryGameEntry a, HistoryGameEntry b)
    {
        long aStamp = a.Game.CompletedUnix ?? a.Game.LastPlayedUnix ?? 0;
        long bStamp = b.Game.CompletedUnix ?? b.Game.LastPlayedUnix ?? 0;
        int cmp = bStamp.CompareTo(aStamp);
        return cmp != 0 ? cmp : string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareBacklogAndHold(HistoryGameEntry a, HistoryGameEntry b)
    {
        int statusCmp = a.Game.Status.CompareTo(b.Game.Status);
        return statusCmp != 0 ? statusCmp : string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
    }

    private static GameEntry CreateFallbackGame(string historyKey, GamePlayStats stats)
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

        var title = !string.IsNullOrWhiteSpace(stats.LastTitle) ? stats.LastTitle.Trim() : historyKey;
        return new GameEntry(
            Store: store,
            SourceId: sourceId,
            Title: title,
            InstallDir: string.Empty,
            LaunchTarget: sourceId,
            LastPlayedUnix: stats.LastPlayedUnix > 0 ? stats.LastPlayedUnix : null,
            PlaytimeMinutes: stats.TrackedPlaytimeMinutes > 0 ? stats.TrackedPlaytimeMinutes : null,
            Status: GameCompletionStatusExtensions.ParseOrDefault(stats.Status),
            CompletedUnix: stats.CompletedUnix,
            LaunchCount: stats.LaunchCount);
    }

    private sealed record HistoryGameEntry(GameEntry Game, bool IsInstalledInCache);
}

internal sealed partial class CycleGameStatusCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<string, GameCompletionStatus, long?> _onStatusChanged;

    public override string Name => _game.Status switch
    {
        GameCompletionStatus.None => "Mark as Playing",
        GameCompletionStatus.Playing => "Mark as Completed",
        GameCompletionStatus.Completed => "Move to Backlog",
        GameCompletionStatus.Backlog => "Clear Completion Status",
        _ => "Cycle Completion Status",
    };

    public override IconInfo Icon => new("\uE73E");

    public CycleGameStatusCommand(GameEntry game, Action<string, GameCompletionStatus, long?> onStatusChanged)
    {
        _game = game;
        _onStatusChanged = onStatusChanged;
    }

    public override CommandResult Invoke()
    {
        var (nextStatus, completedUnix) = LaunchHistory.CycleStatus(_game);
        _onStatusChanged(_game.HistoryKey, nextStatus, completedUnix);

        var label = nextStatus.ToDisplayLabel();
        var message = string.IsNullOrEmpty(label)
            ? string.Format(CultureInfo.InvariantCulture, "Cleared completion status for \"{0}\".", _game.Title)
            : string.Format(CultureInfo.InvariantCulture, "Marked \"{0}\" as {1}.", _game.Title, label);

        new ToastStatusMessage(message).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SetGameStatusCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly GameCompletionStatus _targetStatus;
    private readonly Action<string, GameCompletionStatus, long?> _onStatusChanged;

    public override string Name => _targetStatus switch
    {
        GameCompletionStatus.Playing => "Set Status: Playing",
        GameCompletionStatus.Completed => "Set Status: Completed",
        GameCompletionStatus.Backlog => "Set Status: Backlog",
        GameCompletionStatus.OnHold => "Set Status: On Hold",
        GameCompletionStatus.Dropped => "Set Status: Dropped",
        _ => "Clear Status",
    };

    public override IconInfo Icon => new(_targetStatus == GameCompletionStatus.Completed ? "\uE73E" : "\uE8EC");

    public SetGameStatusCommand(
        GameEntry game,
        GameCompletionStatus targetStatus,
        Action<string, GameCompletionStatus, long?> onStatusChanged)
    {
        _game = game;
        _targetStatus = targetStatus;
        _onStatusChanged = onStatusChanged;
    }

    public override CommandResult Invoke()
    {
        var (status, completedUnix) = LaunchHistory.SetStatus(_game, _targetStatus);
        _onStatusChanged(_game.HistoryKey, status, completedUnix);

        var label = status.ToDisplayLabel();
        var message = string.IsNullOrEmpty(label)
            ? string.Format(CultureInfo.InvariantCulture, "Cleared completion status for \"{0}\".", _game.Title)
            : string.Format(CultureInfo.InvariantCulture, "Marked \"{0}\" as {1}.", _game.Title, label);

        new ToastStatusMessage(message).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class BackupSaveCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;

    public override string Name => "Backup Save Game";
    public override IconInfo Icon => new("\uE74E");

    public BackupSaveCommand(GameEntry game, SettingsManager settings)
    {
        _game = game;
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Backing up saves for \"{0}\"...",
            _game.Title)).Show();

        var game = _game;
        var settings = _settings;
        _ = Task.Run(() =>
        {
            var (_, message) = SaveBackupService.BackupGame(game, settings);
            new ToastStatusMessage(message).Show();
        });

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class BackupAllSavesCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => "Backup All Game Saves (Ludusavi)";
    public override IconInfo Icon => new("\uE74E");

    public BackupAllSavesCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage("Starting Ludusavi backup for all detected game saves...").Show();

        var settings = _settings;
        _ = Task.Run(() =>
        {
            var (_, message) = SaveBackupService.BackupAllWithLudusavi(settings);
            new ToastStatusMessage(message).Show();
        });

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class OpenBackupsFolderCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => "Open Save Backups Folder";
    public override IconInfo Icon => new("\uE838");

    public OpenBackupsFolderCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        SaveBackupService.OpenBackupsFolder(_settings);
        return CommandResult.Dismiss();
    }
}

internal sealed partial class ClearPlaySessionsCommand : InvokableCommand
{
    private readonly Action _onCleared;

    public override string Name => "Clear Session Log";
    public override IconInfo Icon => new("\uE74D");

    public ClearPlaySessionsCommand(Action onCleared)
    {
        _onCleared = onCleared;
    }

    public override CommandResult Invoke()
    {
        LaunchHistory.ClearSessions();
        _onCleared();
        new ToastStatusMessage("Cleared play session log.").Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class UnavailableSessionGameCommand : InvokableCommand
{
    private readonly string _title;

    public override string Name => "Not in Current Library Cache";
    public override IconInfo Icon => new("\uE81C");

    public UnavailableSessionGameCommand(string title)
    {
        _title = title;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "\"{0}\" is not in your current library cache. Run Scan Library (Ctrl+R) if it is installed.",
            _title)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class GoBackFromHistoryCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
