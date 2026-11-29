using System.ComponentModel;
using System.Diagnostics;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal static class GameScanner
{
    /// <summary>
    /// Loads the cached game list from library_cache.json + ManualGamesStore without touching
    /// Steam, Epic, GOG, Xbox, Quiver, or custom local folders on disk.
    /// </summary>
    public static IReadOnlyList<GameEntry> LoadCachedUnfiltered()
    {
        var cached = LibraryCacheStore.Read();
        var manual = ManualGamesStore.Scan();

        var combined = new List<GameEntry>(cached.Count + manual.Count);
        var seenManualKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in cached)
        {
            if (game.Store == StoreKind.Manual)
            {
                // Always prefer live ManualGamesStore so multi-add/remove reflects immediately without full disk scan.
                continue;
            }
            combined.Add(game);
        }

        foreach (var game in manual)
        {
            if (seenManualKeys.Add(game.HistoryKey))
            {
                combined.Add(game);
            }
        }

        return MergePlayHistory(combined);
    }

    /// <summary>
    /// Loads cached games and applies live overrides, play history, completion status, and sorting
    /// without running any filesystem or registry scanners.
    /// </summary>
    public static IReadOnlyList<GameEntry> LoadCached()
    {
        var raw = LoadCachedUnfiltered();
        return ApplyOverridesAndSort(raw);
    }

    /// <summary>
    /// Explicitly scans all enabled game sources in parallel and persists the raw snapshot
    /// to library_cache.json. Only invoked when the user explicitly requests a scan.
    /// </summary>
    public static IReadOnlyList<GameEntry> ScanUnfiltered(SettingsManager settings, Action? onThumbnailsUpdated = null)
    {
        var tasks = new List<Task<IReadOnlyList<GameEntry>>>(7);

        if (settings.ScanSteam)
        {
            tasks.Add(Task.Run(() => SteamScanner.Scan(onThumbnailsUpdated)));
        }

        if (settings.ScanEpic)
        {
            tasks.Add(Task.Run(EpicScanner.Scan));
        }

        if (settings.ScanGog)
        {
            tasks.Add(Task.Run(GogScanner.Scan));
        }

        if (settings.ScanXbox)
        {
            tasks.Add(Task.Run(XboxScanner.Scan));
        }

        if (settings.ScanQuiver)
        {
            var quiverFolder = settings.QuiverFolder;
            tasks.Add(Task.Run(() => QuiverScanner.Scan(quiverFolder)));
        }

        if (settings.ScanLocalFolders)
        {
            var localFolders = settings.LocalFolders;
            var scanDepth = settings.ScanDepth;
            var includeShortcuts = settings.IncludeShortcuts;
            tasks.Add(Task.Run(() => LocalFolderScanner.Scan(localFolders, scanDepth, includeShortcuts)));
        }

        tasks.Add(Task.Run(ManualGamesStore.Scan));

        IReadOnlyList<GameEntry>[] batches;
        if (tasks.Count == 0)
        {
            LibraryCacheStore.Save([]);
            return [];
        }
        else if (tasks.Count == 1)
        {
            batches = [tasks[0].GetAwaiter().GetResult()];
        }
        else
        {
            batches = Task.WhenAll(tasks).GetAwaiter().GetResult();
        }

        int totalCount = 0;
        foreach (var batch in batches)
        {
            totalCount += batch.Count;
        }

        var results = new List<GameEntry>(totalCount);
        foreach (var batch in batches)
        {
            results.AddRange(batch);
        }

        LibraryCacheStore.Save(results);
        return MergePlayHistory(results);
    }

    /// <summary>
    /// Runs an explicit full scan across all enabled sources, updates library_cache.json,
    /// and returns filtered, override-merged, sorted games.
    /// </summary>
    public static IReadOnlyList<GameEntry> ScanAll(SettingsManager settings, Action? onThumbnailsUpdated = null)
    {
        var raw = ScanUnfiltered(settings, onThumbnailsUpdated);
        return ApplyOverridesAndSort(raw);
    }

    private static List<GameEntry> MergePlayHistory(List<GameEntry> results)
    {
        var statsMap = LaunchHistory.ReadStats();
        for (int i = 0; i < results.Count; i++)
        {
            var game = results[i];
            if (!statsMap.TryGetValue(game.HistoryKey, out var stats))
            {
                continue;
            }

            var mergedLastPlayed = Math.Max(game.LastPlayedUnix ?? 0, stats.LastPlayedUnix);
            long? effectiveLastPlayed = mergedLastPlayed > 0 ? mergedLastPlayed : game.LastPlayedUnix;

            // For Steam, take the max of Steam's localconfig.vdf playtime and tracked playtime
            // to prevent double-counting. For all other launchers, tracked playtime is authoritative.
            long mergedPlaytime = game.Store == StoreKind.Steam
                ? Math.Max(game.PlaytimeMinutes ?? 0, stats.TrackedPlaytimeMinutes)
                : (game.PlaytimeMinutes ?? 0) + stats.TrackedPlaytimeMinutes;

            long? effectivePlaytime = mergedPlaytime > 0 ? mergedPlaytime : game.PlaytimeMinutes;

            results[i] = game with
            {
                LastPlayedUnix = effectiveLastPlayed,
                PlaytimeMinutes = effectivePlaytime,
                Status = GameCompletionStatusExtensions.ParseOrDefault(stats.Status),
                CompletedUnix = stats.CompletedUnix,
                LaunchCount = stats.LaunchCount,
            };
        }

        return results;
    }

    private static List<GameEntry> ApplyOverridesAndSort(IReadOnlyList<GameEntry> raw)
    {
        var overrides = GameOverridesStore.Read();
        var results = new List<GameEntry>(raw.Count);

        foreach (var game in raw)
        {
            if (overrides.TryGetValue(game.HistoryKey, out var ov))
            {
                if (ov.Hidden)
                {
                    continue;
                }

                var effectiveTitle = !string.IsNullOrWhiteSpace(ov.CustomTitle)
                    ? ov.CustomTitle.Trim()
                    : game.Title;

                var effectiveIconPath = !string.IsNullOrWhiteSpace(ov.CustomIconPath) && File.Exists(ov.CustomIconPath)
                    ? ov.CustomIconPath.Trim()
                    : game.IconPath;

                var effectiveArgs = !string.IsNullOrWhiteSpace(ov.LaunchArguments)
                    ? ov.LaunchArguments.Trim()
                    : game.LaunchArguments;

                var effectivePlaytime = game.PlaytimeMinutes;
                if (ov.ManualPlaytimeOffsetMinutes is > 0)
                {
                    effectivePlaytime = (effectivePlaytime ?? 0) + ov.ManualPlaytimeOffsetMinutes.Value;
                }

                results.Add(game with
                {
                    Title = effectiveTitle,
                    IconPath = effectiveIconPath,
                    IsPinned = ov.Pinned,
                    LaunchArguments = effectiveArgs,
                    RunAsAdmin = ov.RunAsAdmin,
                    SaveFolderPath = ov.SaveFolderPath,
                    PlaytimeMinutes = effectivePlaytime,
                });
            }
            else
            {
                results.Add(game);
            }
        }

        results.Sort(static (a, b) =>
        {
            int pinCmp = b.IsPinned.CompareTo(a.IsPinned);
            if (pinCmp != 0)
            {
                return pinCmp;
            }

            int playedCmp = (b.LastPlayedUnix ?? 0).CompareTo(a.LastPlayedUnix ?? 0);
            if (playedCmp != 0)
            {
                return playedCmp;
            }

            int titleCmp = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            return titleCmp != 0 ? titleCmp : a.Store.CompareTo(b.Store);
        });

        return results;
    }

    public static (bool Ok, string? Error, long RecordedUnix) Launch(
        GameEntry game,
        bool trackPlaytimeSession = true,
        Action<GameEntry, long, long>? onSessionRecorded = null)
    {
        try
        {
            if (!string.IsNullOrEmpty(game.InstallDir) && !Directory.Exists(game.InstallDir))
            {
                return (false, $"Install folder not found: {game.InstallDir}", 0);
            }

            bool isFileTarget = game.Store is StoreKind.Local or StoreKind.Manual or StoreKind.Gog or StoreKind.Quiver;
            if (isFileTarget && !File.Exists(game.LaunchTarget))
            {
                return (false, $"Game executable or shortcut not found: {game.LaunchTarget}", 0);
            }

            var target = game.LaunchTarget;
            var args = game.LaunchArguments?.Trim();

            var psi = new ProcessStartInfo
            {
                UseShellExecute = true,
            };

            if (isFileTarget)
            {
                psi.FileName = target;
                if (!string.IsNullOrEmpty(args))
                {
                    psi.Arguments = args;
                }

                if (game.RunAsAdmin)
                {
                    psi.Verb = "runas";
                }
            }
            else if (game.Store == StoreKind.Steam && !string.IsNullOrEmpty(args))
            {
                var appId = game.SourceId;
                psi.FileName = $"steam://run/{appId}//{Uri.EscapeDataString(args)}";
            }
            else
            {
                psi.FileName = target;
            }

            if (!string.IsNullOrEmpty(game.WorkingDir) && Directory.Exists(game.WorkingDir))
            {
                psi.WorkingDirectory = game.WorkingDir;
            }

            var startedProcess = Process.Start(psi);
            var recorded = LaunchHistory.RecordLaunch(game);

            if (trackPlaytimeSession)
            {
                SessionTracker.TrackLaunch(game, startedProcess, recorded, onSessionRecorded);
            }
            else
            {
                startedProcess?.Dispose();
            }

            return (true, null, recorded);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator elevation (UAC) was cancelled.", 0);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, 0);
        }
    }

    public static void OpenInstallFolder(GameEntry game)
    {
        try
        {
            if (!string.IsNullOrEmpty(game.InstallDir) && Directory.Exists(game.InstallDir))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = game.InstallDir,
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // Ignore shell failures.
        }
    }
}
