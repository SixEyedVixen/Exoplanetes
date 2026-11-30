using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Tracks playtime for games launched through Exoplanetes with 0% idle CPU and ~0 MB idle RAM.
/// Uses kernel Process.WaitForExitAsync() directly for executable launches. Steam games wait for Steam's own
/// HKCU\Software\Valve\Steam\Apps\{appid}\Running flag (launchers such as Paradox's can take minutes and wait
/// for Play), then attach to the game process in game.InstallDir and follow it (and the processes it hands over to)
/// until both the last of them exited and Steam cleared the Running flag. Other protocol launchers (Xbox) or
/// bootstrappers get a bounded 30-second attach window inside game.InstallDir; Epic launch links get 5 minutes,
/// because the Epic Games Launcher may have to start, sign in, sync cloud saves or update the game first.
/// A session lasts until no process from game.InstallDir is left (bootstrapper, anti-cheat wrapper, game client).
/// </summary>
internal static partial class SessionTracker
{
    private const long MinAutoBackupSessionSeconds = 120;

    // Steam can take a while to start, update itself, sign in and run a third-party launcher.
    private static readonly TimeSpan SteamStartTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SteamPollInterval = TimeSpan.FromSeconds(2);

    // Looking for the game process in InstallDir after a protocol or bootstrapper launch.
    private static readonly TimeSpan AttachPollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultAttachTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EpicAttachTimeout = TimeSpan.FromMinutes(5);

    // After the tracked process exits, how long to look for the next one (bootstrapper -> anti-cheat -> game client).
    private static readonly TimeSpan FollowOnWindow = TimeSpan.FromSeconds(15);

    private static readonly ConcurrentDictionary<string, SessionState> ActiveSessions =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One tracked session per game. A repeat launch while it runs can still ask for close-after.</summary>
    private sealed class SessionState
    {
        public volatile bool CloseSteamAfter;
    }

    /// <param name="liveAlertsStartSent">
    /// True when the caller already told live-alerts the game started (direct launch, real pid known). Otherwise
    /// the tracker sends "start" once it actually finds the game (with that process's pid). "stop" is always sent once.
    /// </param>
    public static void TrackLaunch(
        GameEntry game,
        Process? launchedProcess,
        long startedUnix,
        Action<GameEntry, long, long>? onSessionRecorded,
        bool recordSession = true,
        bool closeSteamAfter = false,
        bool liveAlertsStartSent = false)
    {
        var state = new SessionState { CloseSteamAfter = closeSteamAfter };
        if (!ActiveSessions.TryAdd(game.HistoryKey, state))
        {
            // Launched again while the first launch is still tracked (double launch, or a normal steam:// launch
            // followed by a silent one): the running tracker handles it, and inherits close-after.
            if (closeSteamAfter && ActiveSessions.TryGetValue(game.HistoryKey, out var existing))
            {
                existing.CloseSteamAfter = true;
            }

            if (game.Store == StoreKind.Steam)
            {
                SteamLifecycleLog.Write($"{game.Title} ({game.SourceId}) launched again while already tracked; close-after {(closeSteamAfter ? "passed to" : "left as is on")} the running session");
            }

            launchedProcess?.Dispose();
            return;
        }

        if (game.Store == StoreKind.Steam)
        {
            SteamLifecycleLog.Write($"Tracking {game.Title} ({game.SourceId}); close Steam after: {closeSteamAfter}");
        }

        try
        {
            RetroAchievementsLiveService.Start(game, AchievementWatcherService.CurrentSettings);
        }
        catch
        {
            // Live alerts are optional; tracking (and close-after) must still run.
        }

        _ = Task.Run(async () =>
        {
            long sessionStartUnix = startedUnix;
            bool sessionRecorded = false;
            bool steamAppRan = false;
            bool startSent = liveAlertsStartSent;

            // Live-alerts shows its Achievements tab on "start": send it when the game is really there.
            void SendStart(Process? attached)
            {
                if (startSent)
                {
                    return;
                }

                startSent = true;
                int pid = 0;
                try
                {
                    pid = attached?.Id ?? 0;
                }
                catch
                {
                    // Already gone; live-alerts falls back to InstallDir.
                }

                try
                {
                    AchievementWatcherService.NotifyLiveAlertsGameEvent(game, "start", pid);
                }
                catch
                {
                    // Best effort.
                }
            }

            try
            {
                bool trackedDirect = false;
                long? directEndedUnix = null;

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
                            directEndedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        }
                    }

                    if (trackedDirect && !string.IsNullOrWhiteSpace(game.InstallDir))
                    {
                        // A launcher that ran 8+ s may have handed over to the game: keep timing any process from
                        // InstallDir that is running or starts within the follow-on window.
                        var normalizedDir = NormalizeDirPrefix(game.InstallDir);
                        if (normalizedDir is not null)
                        {
                            var next = await ProcessChainWaiter.FindFollowOnAsync(
                                () => WaitStepFor(FindRunningProcessInDir(normalizedDir)),
                                Task.Delay,
                                FollowOnWindow,
                                AttachPollInterval).ConfigureAwait(false);
                            if (next is not null)
                            {
                                directEndedUnix = await ProcessChainWaiter.WaitForChainAsync(
                                    next,
                                    () => WaitStepFor(FindRunningProcessInDir(normalizedDir)),
                                    static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                                    Task.Delay,
                                    FollowOnWindow,
                                    AttachPollInterval).ConfigureAwait(false);
                            }
                        }
                    }
                }

                if (!trackedDirect
                    && game.Store == StoreKind.Steam
                    && SteamLifecycle.IsNumericAppId(game.SourceId))
                {
                    // Steam games: Steam's own Running flag decides when the session starts and ends.
                    var appStarted = await WaitForSteamAppStartAsync(game.SourceId).ConfigureAwait(false);
                    if (!appStarted)
                    {
                        SteamLifecycleLog.Write($"App {game.SourceId} never showed as running in Steam; not closing Steam");
                    }

                    if (appStarted)
                    {
                        steamAppRan = true;
                        SteamLifecycle.ConfirmOwnership();
                        sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                        var childProcess = string.IsNullOrWhiteSpace(game.InstallDir)
                            ? null
                            : await WaitForGameProcessInDirAsync(game.InstallDir, game.SourceId).ConfigureAwait(false);

                        long? processesEndedUnix = null;
                        if (childProcess is not null)
                        {
                            SendStart(childProcess);

                            // Game's own launcher -> game client -> crash reporter: follow every process from
                            // InstallDir, not just the first one.
                            processesEndedUnix = await WaitForGameProcessesToExitAsync(childProcess, game.InstallDir!).ConfigureAwait(false);
                        }
                        else
                        {
                            // No game process in InstallDir (yet): a launcher is still open, or the game lives
                            // elsewhere. Steam says the app runs, so that is the start; track until Steam says it stopped.
                            SendStart(null);
                        }

                        // Steam keeps the Running flag while any of the app's processes (also ones outside
                        // InstallDir) run: the session ends when the last of those stopped.
                        var steamStoppedUnix = await WaitForSteamAppStopAsync(game.SourceId).ConfigureAwait(false);
                        var endedUnix = ProcessChainWaiter.SessionEnd(
                            processesEndedUnix,
                            steamStoppedUnix,
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                        if (recordSession)
                        {
                            RecordAndNotify(game, sessionStartUnix, onSessionRecorded, endedUnix);
                            sessionRecorded = true;
                        }
                    }

                    return;
                }

                // If launched via protocol URI (Epic launch link, shell:AppsFolder) or a short bootstrapper,
                // look for the actual game process running from game.InstallDir: up to 30 seconds, or 5 minutes for
                // Epic, whose launcher may have to start, sign in, sync cloud saves or update the game first.
                if (!trackedDirect && !string.IsNullOrWhiteSpace(game.InstallDir))
                {
                    var attachWindow = game.Store == StoreKind.Epic ? EpicAttachTimeout : DefaultAttachTimeout;
                    var childProcess = await WaitForGameProcessInDirAsync(game.InstallDir, attachWindow: attachWindow).ConfigureAwait(false);
                    if (childProcess is not null)
                    {
                        SendStart(childProcess);
                        sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        var endedUnix = await WaitForGameProcessesToExitAsync(childProcess, game.InstallDir).ConfigureAwait(false);

                        if (recordSession)
                        {
                            RecordAndNotify(game, sessionStartUnix, onSessionRecorded, endedUnix);
                            sessionRecorded = true;
                        }

                        return;
                    }
                }

                if (trackedDirect && recordSession)
                {
                    RecordAndNotify(game, sessionStartUnix, onSessionRecorded, directEndedUnix);
                    sessionRecorded = true;
                }
            }
            catch (Exception ex)
            {
                // Playtime tracking must never crash the extension host.
                if (game.Store == StoreKind.Steam)
                {
                    SteamLifecycleLog.Write($"Session tracking for {game.SourceId} failed: {ex.Message}");
                }
            }
            finally
            {
                ActiveSessions.TryRemove(game.HistoryKey, out _);

                // Each step on its own: one failing must not skip the backup or the Steam shutdown.
                try
                {
                    RetroAchievementsLiveService.Stop(game);
                }
                catch
                {
                    // Best effort.
                }

                try
                {
                    // Game closed (or never found): live-alerts hides its Achievements tab.
                    AchievementWatcherService.NotifyLiveAlertsGameEvent(game, "stop");
                }
                catch
                {
                    // Best effort.
                }

                if (sessionRecorded)
                {
                    // Before any Steam shutdown, so closing Steam never delays or races the backup.
                    TryAutoBackupAfterSession(game, sessionStartUnix);
                }

                if (state.CloseSteamAfter && steamAppRan)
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

    /// <summary>
    /// Waits until Steam clears the app's Running flag (or Steam itself is gone, so a stale flag can't keep the
    /// session open). Returns when that was seen, or null when the flag was already clear at the first check.
    /// </summary>
    private static async Task<long?> WaitForSteamAppStopAsync(string appId)
    {
        if (!SteamLifecycle.IsAppRunning(appId))
        {
            return null;
        }

        while (SteamLifecycle.IsAppRunning(appId) && SteamLifecycle.IsSteamRunning())
        {
            await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }

        return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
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
        Action<GameEntry, long, long>? onSessionRecorded,
        long? endedAtUnix = null)
    {
        var endedUnix = endedAtUnix ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var totalTrackedMinutes = LaunchHistory.RecordSessionDuration(game, startedUnix, endedUnix);
        if (totalTrackedMinutes > 0)
        {
            onSessionRecorded?.Invoke(game, totalTrackedMinutes, endedUnix);
        }
    }

    /// <summary>
    /// Bounded attach window: a check every 3 seconds for up to <paramref name="attachWindow"/> (30 s by default).
    /// For Steam games (<paramref name="steamAppId"/> set) it stops early once Steam says the app is no longer running.
    /// </summary>
    private static async Task<Process?> WaitForGameProcessInDirAsync(
        string installDir,
        string? steamAppId = null,
        TimeSpan? attachWindow = null)
    {
        var normalizedDir = NormalizeDirPrefix(installDir);
        if (normalizedDir is null)
        {
            return null;
        }

        var attempts = Math.Max(1, (int)Math.Ceiling((attachWindow ?? DefaultAttachTimeout) / AttachPollInterval));
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (steamAppId is not null && attempt > 0 && !SteamLifecycle.IsAppRunning(steamAppId))
            {
                return null;
            }

            await Task.Delay(AttachPollInterval).ConfigureAwait(false);

            Process? matched = FindRunningProcessInDir(normalizedDir);
            if (matched is not null)
            {
                return matched;
            }
        }

        return null;
    }

    /// <summary>
    /// Waits for <paramref name="first"/> to exit, then for any other process from <paramref name="installDir"/> that is
    /// running or starts within a few seconds (a bootstrapper hands over to an anti-cheat wrapper, which starts the
    /// game client). Returns when the last one exited, in Unix seconds. Disposes every process it waited on.
    /// </summary>
    private static Task<long> WaitForGameProcessesToExitAsync(Process first, string installDir)
    {
        var normalizedDir = NormalizeDirPrefix(installDir);
        return ProcessChainWaiter.WaitForChainAsync(
            WaitStepFor(first)!,
            () => normalizedDir is null ? null : WaitStepFor(FindRunningProcessInDir(normalizedDir)),
            static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Task.Delay,
            normalizedDir is null ? TimeSpan.Zero : FollowOnWindow,
            AttachPollInterval);
    }

    /// <summary>A "wait for this process to exit, then release it" step, or null for no process.</summary>
    private static Func<Task>? WaitStepFor(Process? process)
    {
        if (process is null)
        {
            return null;
        }

        return async () =>
        {
            using (process)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        };
    }

    private static string? NormalizeDirPrefix(string installDir)
    {
        try
        {
            return Path.GetFullPath(installDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }
        catch
        {
            return null;
        }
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

                var fileName = GetProcessImagePath(proc.Id);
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

    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// Full path of a process's exe, asking only for PROCESS_QUERY_LIMITED_INFORMATION. Unlike Process.MainModule this
    /// also works for games behind anti-cheat (Easy Anti-Cheat, BattlEye) that refuse memory-read access. Null when denied.
    /// </summary>
    private static string? GetProcessImagePath(int pid)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle.IsInvalid)
        {
            return null;
        }

        // UTF-16 code units; ushort keeps the buffer blittable for the source-generated P/Invoke.
        var buffer = new ushort[1024];
        var size = (uint)buffer.Length;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0 && size <= buffer.Length
            ? new string(MemoryMarshal.Cast<ushort, char>(buffer.AsSpan(0, (int)size)))
            : null;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(
        Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        uint flags,
        [Out] ushort[] exeName,
        ref uint size);
}
