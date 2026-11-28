using System.Diagnostics;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal static class GameScanner
{
    public static IReadOnlyList<GameEntry> ScanUnfiltered(SettingsManager settings)
    {
        var results = new List<GameEntry>();

        if (settings.ScanSteam)
        {
            results.AddRange(SteamScanner.Scan());
        }

        if (settings.ScanEpic)
        {
            results.AddRange(EpicScanner.Scan());
        }

        if (settings.ScanLocalFolders)
        {
            results.AddRange(LocalFolderScanner.Scan(
                settings.LocalFolders,
                settings.ScanDepth,
                settings.IncludeShortcuts));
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

    public static IReadOnlyList<GameEntry> ScanAll(SettingsManager settings)
    {
        var raw = ScanUnfiltered(settings);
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

                results.Add(game with
                {
                    Title = effectiveTitle,
                    IconPath = effectiveIconPath,
                });
            }
            else
            {
                results.Add(game);
            }
        }

        return results
            .OrderByDescending(g => g.LastPlayedUnix ?? 0)
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Store)
            .ToList();
    }

    public static (bool Ok, string? Error) Launch(GameEntry game)
    {
        try
        {
            if (!Directory.Exists(game.InstallDir))
            {
                return (false, $"Install folder not found: {game.InstallDir}");
            }

            if (game.Store == StoreKind.Local && !File.Exists(game.LaunchTarget))
            {
                return (false, $"Game executable or shortcut not found: {game.LaunchTarget}");
            }

            var psi = new ProcessStartInfo
            {
                FileName = game.LaunchTarget,
                UseShellExecute = true,
            };

            if (!string.IsNullOrEmpty(game.WorkingDir) && Directory.Exists(game.WorkingDir))
            {
                psi.WorkingDirectory = game.WorkingDir;
            }

            Process.Start(psi);
            LaunchHistory.Record(game);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static void OpenInstallFolder(GameEntry game)
    {
        try
        {
            if (Directory.Exists(game.InstallDir))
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
