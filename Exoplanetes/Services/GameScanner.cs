using System.ComponentModel;
using System.Diagnostics;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal static class GameScanner
{
    public static IReadOnlyList<GameEntry> ScanUnfiltered(SettingsManager settings, Action? onThumbnailsUpdated = null)
    {
        var tasks = new List<Task<IReadOnlyList<GameEntry>>>(6);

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

        var history = LaunchHistory.Read();
        for (int i = 0; i < results.Count; i++)
        {
            var game = results[i];
            if (history.TryGetValue(game.HistoryKey, out var lastLaunch))
            {
                var mergedLastPlayed = Math.Max(game.LastPlayedUnix ?? 0, lastLaunch);
                if (mergedLastPlayed > 0 && mergedLastPlayed != game.LastPlayedUnix)
                {
                    results[i] = game with { LastPlayedUnix = mergedLastPlayed };
                }
            }
        }

        return results;
    }

    public static IReadOnlyList<GameEntry> ScanAll(SettingsManager settings, Action? onThumbnailsUpdated = null)
    {
        var raw = ScanUnfiltered(settings, onThumbnailsUpdated);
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

                results.Add(game with
                {
                    Title = effectiveTitle,
                    IconPath = effectiveIconPath,
                    IsPinned = ov.Pinned,
                    LaunchArguments = effectiveArgs,
                    RunAsAdmin = ov.RunAsAdmin,
                });
            }
            else
            {
                results.Add(game);
            }
        }

        return results
            .OrderByDescending(g => g.IsPinned)
            .ThenByDescending(g => g.LastPlayedUnix ?? 0)
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Store)
            .ToList();
    }

    public static (bool Ok, string? Error, long RecordedUnix) Launch(GameEntry game)
    {
        try
        {
            if (!string.IsNullOrEmpty(game.InstallDir) && !Directory.Exists(game.InstallDir))
            {
                return (false, $"Install folder not found: {game.InstallDir}", 0);
            }

            bool isFileTarget = game.Store is StoreKind.Local or StoreKind.Manual or StoreKind.Gog;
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
                // Steam supports passing launch arguments via steam://run/{id}//{encodedArgs}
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

            Process.Start(psi);
            var recorded = LaunchHistory.Record(game);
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
