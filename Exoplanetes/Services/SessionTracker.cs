using System.Collections.Concurrent;
using System.Diagnostics;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Tracks playtime for games launched through Exoplanetes with 0% idle CPU and ~0 MB idle RAM.
/// Uses kernel Process.WaitForExitAsync() directly for executable launches, with a bounded 30-second
/// attach window inside game.InstallDir for protocol launchers (Steam, Epic, Xbox) or bootstrappers.
/// </summary>
internal static class SessionTracker
{
    private const long MinAutoBackupSessionSeconds = 120;

    private static readonly ConcurrentDictionary<string, byte> ActiveSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public static void TrackLaunch(
        GameEntry game,
        Process? launchedProcess,
        long startedUnix,
        Action<GameEntry, long, long>? onSessionRecorded)
    {
        if (!ActiveSessions.TryAdd(game.HistoryKey, 0))
        {
            launchedProcess?.Dispose();
            return;
        }

        RetroAchievementsLiveService.Start(game, AchievementWatcherService.CurrentSettings);

        _ = Task.Run(async () =>
        {
            long sessionStartUnix = startedUnix;
            bool sessionRecorded = false;
            try
            {
                bool trackedDirect = false;

                if (launchedProcess is not null)
                {
                    using (launchedProcess)
                    {
                        var directStart = DateTimeOffset.UtcNow;
                        try
                        {
                            await launchedProcess.WaitForExitAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // Process may have already exited or access denied.
                        }

                        var directElapsed = (DateTimeOffset.UtcNow - directStart).TotalSeconds;
                        if (directElapsed >= 8.0)
                        {
                            trackedDirect = true;
                        }
                    }
                }

                // If launched via protocol URI (steam://, epic://, shell:AppsFolder) or a short bootstrapper,
                // look briefly (max 30 seconds) for the actual game process running from game.InstallDir.
                if (!trackedDirect && !string.IsNullOrWhiteSpace(game.InstallDir))
                {
                    var childProcess = await WaitForGameProcessInDirAsync(game.InstallDir).ConfigureAwait(false);
                    if (childProcess is not null)
                    {
                        using (childProcess)
                        {
                            sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            try
                            {
                                await childProcess.WaitForExitAsync().ConfigureAwait(false);
                            }
                            catch
                            {
                                // Ignore exit wait errors.
                            }
                        }

                        RecordAndNotify(game, sessionStartUnix, onSessionRecorded);
                        sessionRecorded = true;
                        return;
                    }
                }

                if (trackedDirect)
                {
                    RecordAndNotify(game, sessionStartUnix, onSessionRecorded);
                    sessionRecorded = true;
                }
            }
            catch
            {
                // Playtime tracking must never crash the extension host.
            }
            finally
            {
                ActiveSessions.TryRemove(game.HistoryKey, out _);
                RetroAchievementsLiveService.Stop(game);
                // Game closed (or never found): live-alerts hides its Achievements tab.
                AchievementWatcherService.NotifyLiveAlertsGameEvent(game, "stop");
                if (sessionRecorded)
                {
                    TryAutoBackupAfterSession(game, sessionStartUnix);
                }
            }
        });
    }

    /// <summary>
    /// Opt-in: backs up the game's saves after a real play session ends. Sessions shorter than
    /// two minutes (crash on launch, quick settings check) are skipped so they don't push useful
    /// backups out of the keep-latest-5 rotation.
    /// </summary>
    private static void TryAutoBackupAfterSession(GameEntry game, long sessionStartUnix)
    {
        var settings = AchievementWatcherService.CurrentSettings;
        if (settings is null || !settings.AutoBackupOnExit)
        {
            return;
        }

        var playedSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sessionStartUnix;
        if (playedSeconds < MinAutoBackupSessionSeconds)
        {
            return;
        }

        try
        {
            // Give the game a moment to finish flushing save files after its process exits.
            Thread.Sleep(TimeSpan.FromSeconds(5));
            SaveBackupService.BackupGame(game, settings);
        }
        catch
        {
            // Auto-backup is best effort and must never crash the extension host.
        }
    }

    private static void RecordAndNotify(
        GameEntry game,
        long startedUnix,
        Action<GameEntry, long, long>? onSessionRecorded)
    {
        var endedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var totalTrackedMinutes = LaunchHistory.RecordSessionDuration(game, startedUnix, endedUnix);
        if (totalTrackedMinutes > 0)
        {
            onSessionRecorded?.Invoke(game, totalTrackedMinutes, endedUnix);
        }
    }

    private static async Task<Process?> WaitForGameProcessInDirAsync(string installDir)
    {
        string normalizedDir;
        try
        {
            normalizedDir = Path.GetFullPath(installDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }
        catch
        {
            return null;
        }

        // Bounded attach window: 10 checks spaced 3 seconds apart (30s total), then stop cleanly.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);

            Process? matched = FindRunningProcessInDir(normalizedDir);
            if (matched is not null)
            {
                return matched;
            }
        }

        return null;
    }

    private static Process? FindRunningProcessInDir(string normalizedDirPrefix)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return null;
        }

        Process? winner = null;
        foreach (var proc in processes)
        {
            try
            {
                if (winner is not null)
                {
                    proc.Dispose();
                    continue;
                }

                var fileName = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(fileName)
                    && fileName.StartsWith(normalizedDirPrefix, StringComparison.OrdinalIgnoreCase)
                    && !LocalFolderScanner.IsUtilityExecutable(Path.GetFileNameWithoutExtension(fileName)))
                {
                    winner = proc;
                    continue;
                }
            }
            catch
            {
                // Access denied on system/elevated processes is expected and safely ignored.
            }

            proc.Dispose();
        }

        return winner;
    }
}
