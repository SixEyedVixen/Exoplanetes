using System.Collections.Concurrent;
using System.Diagnostics;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Tracks playtime for games launched through Exoplanetes with 0% idle CPU and ~0 MB idle RAM.
/// Uses kernel Process.WaitForExitAsync() directly for executable launches. Steam games wait for Steam's own
/// HKCU\Software\Valve\Steam\Apps\{appid}\Running flag (launchers such as Paradox's can take minutes and wait
/// for Play), then attach to the game process in game.InstallDir. Other protocol launchers (Epic, Xbox) or
/// bootstrappers get a bounded 30-second attach window inside game.InstallDir.
/// </summary>
internal static class SessionTracker
{
    private const long MinAutoBackupSessionSeconds = 120;

    // Steam can take a while to start, update itself, sign in and run a third-party launcher.
    private static readonly TimeSpan SteamStartTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SteamPollInterval = TimeSpan.FromSeconds(2);

    private static readonly ConcurrentDictionary<string, byte> ActiveSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public static void TrackLaunch(
        GameEntry game,
        Process? launchedProcess,
        long startedUnix,
        Action<GameEntry, long, long>? onSessionRecorded,
        bool recordSession = true,
        bool closeSteamAfter = false)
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
            bool steamAppRan = false;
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

                if (!trackedDirect
                    && game.Store == StoreKind.Steam
                    && SteamLifecycle.IsNumericAppId(game.SourceId))
                {
                    // Steam games: Steam's own Running flag decides when the session starts and ends.
                    if (await WaitForSteamAppStartAsync(game.SourceId).ConfigureAwait(false))
                    {
                        steamAppRan = true;
                        SteamLifecycle.ConfirmOwnership();
                        sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                        var childProcess = string.IsNullOrWhiteSpace(game.InstallDir)
                            ? null
                            : await WaitForGameProcessInDirAsync(game.InstallDir, game.SourceId).ConfigureAwait(false);
                        if (childProcess is not null)
                        {
                            using (childProcess)
                            {
                                try
                                {
                                    await childProcess.WaitForExitAsync().ConfigureAwait(false);
                                }
                                catch
                                {
                                    // Ignore exit wait errors.
                                }
                            }
                        }
                        else
                        {
                            // No game process in InstallDir (yet): a launcher is still open, or the game lives
                            // elsewhere. Track until Steam says the app stopped.
                            await WaitForSteamAppStopAsync(game.SourceId).ConfigureAwait(false);
                        }

                        if (recordSession)
                        {
                            RecordAndNotify(game, sessionStartUnix, onSessionRecorded);
                            sessionRecorded = true;
                        }
                    }

                    return;
                }

                // If launched via protocol URI (epic://, shell:AppsFolder) or a short bootstrapper,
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

                        if (recordSession)
                        {
                            RecordAndNotify(game, sessionStartUnix, onSessionRecorded);
                            sessionRecorded = true;
                        }

                        return;
                    }
                }

                if (trackedDirect && recordSession)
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
                    // Before any Steam shutdown, so closing Steam never delays or races the backup.
                    TryAutoBackupAfterSession(game, sessionStartUnix);
                }

                if (closeSteamAfter && steamAppRan)
                {
                    await SteamLifecycle.CloseOwnedSteamAfterSessionAsync(game.SourceId).ConfigureAwait(false);
                }
            }
        });
    }

    /// <summary>
    /// Waits (registry poll every 2 s, a few registry reads, no process scans) until Steam reports the app running.
    /// Gives up after 10 minutes, but keeps waiting while Steam says the app is updating.
    /// </summary>
    private static async Task<bool> WaitForSteamAppStartAsync(string appId)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            if (SteamLifecycle.IsAppRunning(appId))
            {
                return true;
            }

            if (waited >= SteamStartTimeout && !SteamLifecycle.IsAppUpdating(appId))
            {
                return false;
            }

            await Task.Delay(SteamPollInterval).ConfigureAwait(false);
            waited += SteamPollInterval;
        }
    }

    private static async Task WaitForSteamAppStopAsync(string appId)
    {
        while (SteamLifecycle.IsAppRunning(appId))
        {
            await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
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

    /// <summary>
    /// Bounded attach window: 10 checks spaced 3 seconds apart (30s total). For Steam games
    /// (<paramref name="steamAppId"/> set) it stops early once Steam says the app is no longer running.
    /// </summary>
    private static async Task<Process?> WaitForGameProcessInDirAsync(string installDir, string? steamAppId = null)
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

        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (steamAppId is not null && attempt > 0 && !SteamLifecycle.IsAppRunning(steamAppId))
            {
                return null;
            }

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
