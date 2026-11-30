using System.ComponentModel;
using System.Diagnostics;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal static class GameScanner
{
    /// <summary>
    /// Loads the cached game list from library_cache.json + ManualGamesStore without touching
    /// Steam, Epic, GOG, Xbox, Quiver, Emulators, or custom local folders on disk.
    /// </summary>
    public static IReadOnlyList<GameEntry> LoadCachedUnfiltered(bool includeIgdbArt = false)
    {
        var cached = LibraryCacheStore.Read();
        var manual = ManualGamesStore.Scan();

        var combined = new List<GameEntry>(cached.Count + manual.Count);
        var seenManualKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in cached)
        {
            if (game.Store == StoreKind.Manual)
            {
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

        var merged = MergePlayHistoryAndAchievements(combined);
        if (includeIgdbArt)
        {
            for (int i = 0; i < merged.Count; i++)
            {
                merged[i] = ArtworkService.ApplyCachedIgdbArtwork(merged[i], igdbEnabled: true);
            }
        }
        return merged;
    }

    /// <summary>
    /// Loads cached games and applies live overrides, play history, achievement summaries,
    /// cached artwork (when IGDB toggle is ON), and sorting without running any filesystem/registry scans.
    /// </summary>
    public static IReadOnlyList<GameEntry> LoadCached(SettingsManager? settings = null)
    {
        var igdbEnabled = settings?.EnableIgdbArtwork == true;
        var raw = LoadCachedUnfiltered(includeIgdbArt: igdbEnabled);
        return ApplyOverridesAndSort(raw);
    }

    /// <summary>
    /// Explicitly scans all enabled game sources (including emulators and local achievement counts) in parallel
    /// and persists the raw snapshot to library_cache.json. Only invoked when the user explicitly requests a scan.
    /// </summary>
    public static IReadOnlyList<GameEntry> ScanUnfiltered(SettingsManager settings, Action? onThumbnailsUpdated = null)
    {
        var tasks = new List<Task<IReadOnlyList<GameEntry>>>(8);

        if (settings.ScanSteam)
        {
            var syncOwned = settings.SyncUninstalledOwnedGames;
            var apiKey = syncOwned ? settings.SteamWebApiKey : string.Empty;
            tasks.Add(Task.Run(() => ScanSteamWithOwned(onThumbnailsUpdated, syncOwned, apiKey)));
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

        if (settings.ScanEmulators)
        {
            tasks.Add(Task.Run(() => EmulatorScanner.Scan(settings)));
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

        // Refresh strictly offline/local achievement counts (Steam local Binary VDF & Steam emulators) during manual scan.
        AchievementService.ScanLocalSummaries(results, settings);

        var merged = MergePlayHistoryAndAchievements(results);
        LibraryCacheStore.Save(merged);

        if (settings.EnableIgdbArtwork)
        {
            for (int i = 0; i < merged.Count; i++)
            {
                merged[i] = ArtworkService.ApplyCachedIgdbArtwork(merged[i], igdbEnabled: true);
            }
        }

        return merged;
    }

    /// <summary>
    /// Installed Steam games, plus (opt-in, with a saved Web API key) owned games that are not installed.
    /// </summary>
    private static IReadOnlyList<GameEntry> ScanSteamWithOwned(Action? onThumbnailsUpdated, bool syncOwned, string apiKey)
    {
        var installed = SteamScanner.Scan(onThumbnailsUpdated);
        SteamOwnedGamesService.SetProblem(null);
        if (!syncOwned)
        {
            return installed;
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            SteamOwnedGamesService.SetProblem("Owned Steam games are on, but no Steam Web API key is saved.");
            return installed;
        }

        var steamId = SteamLifecycle.GetCurrentSteamId64();
        if (steamId is null)
        {
            SteamOwnedGamesService.SetProblem("Could not find your Steam account in loginusers.vdf.");
            return installed;
        }

        var owned = SteamOwnedGamesService.FetchOwnedGames(apiKey, steamId.Value);
        if (owned.Count == 0)
        {
            return installed;
        }

        var installedIds = new HashSet<string>(installed.Select(g => g.SourceId), StringComparer.Ordinal);
        var uninstalled = SteamScanner.BuildUninstalledEntries(owned, installedIds);
        if (uninstalled.Count == 0)
        {
            return installed;
        }

        return [.. installed, .. uninstalled];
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

    private static List<GameEntry> MergePlayHistoryAndAchievements(List<GameEntry> results)
    {
        var statsMap = LaunchHistory.ReadStats();
        var achMap = AchievementService.ReadSummaries();

        for (int i = 0; i < results.Count; i++)
        {
            var game = results[i];
            bool changed = false;

            long? effectiveLastPlayed = game.LastPlayedUnix;
            long? effectivePlaytime = game.PlaytimeMinutes;
            var status = game.Status;
            long? completedUnix = game.CompletedUnix;
            int launchCount = game.LaunchCount;

            if (statsMap.TryGetValue(game.HistoryKey, out var stats))
            {
                var mergedLastPlayed = Math.Max(game.LastPlayedUnix ?? 0, stats.LastPlayedUnix);
                effectiveLastPlayed = mergedLastPlayed > 0 ? mergedLastPlayed : game.LastPlayedUnix;

                long mergedPlaytime = game.Store == StoreKind.Steam
                    ? Math.Max(game.PlaytimeMinutes ?? 0, stats.TrackedPlaytimeMinutes)
                    : (game.PlaytimeMinutes ?? 0) + stats.TrackedPlaytimeMinutes;

                effectivePlaytime = mergedPlaytime > 0 ? mergedPlaytime : game.PlaytimeMinutes;
                status = GameCompletionStatusExtensions.ParseOrDefault(stats.Status);
                completedUnix = stats.CompletedUnix;
                launchCount = stats.LaunchCount;
                changed = true;
            }

            int achUnlocked = game.AchievementsUnlocked;
            int achTotal = game.AchievementsTotal;
            string? achSource = game.AchievementsSource;
            int? raGameId = game.RetroAchievementsGameId;

            if (achMap.TryGetValue(game.HistoryKey, out var achSummary))
            {
                // Enforce emulator-only scope for RetroAchievements summaries as well.
                bool isRaEntry = string.Equals(achSummary.Source, "RetroAchievements", StringComparison.OrdinalIgnoreCase);
                if (!isRaEntry || game.Store.IsEmulator())
                {
                    achUnlocked = achSummary.Unlocked;
                    achTotal = achSummary.Total;
                    achSource = achSummary.Source;
                    raGameId ??= achSummary.RetroAchievementsGameId;
                    changed = true;
                }
            }

            if (changed)
            {
                results[i] = game with
                {
                    LastPlayedUnix = effectiveLastPlayed,
                    PlaytimeMinutes = effectivePlaytime,
                    Status = status,
                    CompletedUnix = completedUnix,
                    LaunchCount = launchCount,
                    AchievementsUnlocked = achUnlocked,
                    AchievementsTotal = achTotal,
                    AchievementsSource = achSource,
                    RetroAchievementsGameId = raGameId,
                };
            }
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

                var effectiveHeroPath = !string.IsNullOrWhiteSpace(ov.CustomHeroPath) && File.Exists(ov.CustomHeroPath)
                    ? ov.CustomHeroPath.Trim()
                    : game.HeroPath;

                var effectiveArgs = !string.IsNullOrWhiteSpace(ov.LaunchArguments)
                    ? ov.LaunchArguments.Trim()
                    : game.LaunchArguments;

                var effectiveCore = !string.IsNullOrWhiteSpace(ov.EmulatorCorePath)
                    ? ov.EmulatorCorePath.Trim()
                    : game.EmulatorCorePath;

                var effectivePlaytime = game.PlaytimeMinutes;
                if (ov.ManualPlaytimeOffsetMinutes is > 0)
                {
                    effectivePlaytime = (effectivePlaytime ?? 0) + ov.ManualPlaytimeOffsetMinutes.Value;
                }

                results.Add(game with
                {
                    Title = effectiveTitle,
                    IconPath = effectiveIconPath,
                    HeroPath = effectiveHeroPath,
                    IsPinned = ov.Pinned,
                    LaunchArguments = effectiveArgs,
                    RunAsAdmin = ov.RunAsAdmin,
                    SteamNoJoy = ov.SteamNoJoy,
                    SaveFolderPath = ov.SaveFolderPath,
                    ScreenshotFolderPath = ov.ScreenshotFolderPath,
                    GameNote = ov.GameNote,
                    EmulatorCorePath = effectiveCore,
                    SteamAppIdOverride = ov.SteamAppIdOverride,
                    RetroAchievementsGameId = ov.RetroAchievementsGameId ?? game.RetroAchievementsGameId,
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

            // Owned-but-not-installed Steam games go after everything installed.
            int installedCmp = b.IsInstalled.CompareTo(a.IsInstalled);
            if (installedCmp != 0)
            {
                return installedCmp;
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

    public static (bool Ok, string? Error, long RecordedUnix, string? Notice) Launch(
        GameEntry game,
        bool trackPlaytimeSession = true,
        Action<GameEntry, long, long>? onSessionRecorded = null,
        SteamLaunchMode steamLaunchMode = SteamLaunchMode.Normal,
        EpicLaunchMode epicLaunchMode = EpicLaunchMode.Silent)
    {
        bool closeSteamAfter = game.Store == StoreKind.Steam && steamLaunchMode == SteamLaunchMode.SilentCloseAfter;
        string? notice = null;
        try
        {
            ProcessStartInfo psi;

            if (game.Store == StoreKind.Steam && !game.IsInstalled)
            {
                return (false, "This game is not installed. Use Install to open Steam's install dialog.", 0, null);
            }

            if (game.Store.IsEmulator())
            {
                if (!File.Exists(game.LaunchTarget))
                {
                    return (false, $"Emulator executable not found: {game.LaunchTarget}", 0, null);
                }

                var romToCheck = game.RomPath ?? string.Empty;
                var physicalRom = romToCheck.Contains('#', StringComparison.Ordinal)
                    ? romToCheck[..romToCheck.IndexOf('#', StringComparison.Ordinal)]
                    : romToCheck;

                if (!string.IsNullOrWhiteSpace(physicalRom) && !File.Exists(physicalRom))
                {
                    return (false, $"ROM file not found: {physicalRom}", 0, null);
                }

                var builtPsi = EmulatorScanner.BuildDirectLaunchProcessStartInfo(game);
                if (builtPsi is null)
                {
                    return (false, "Could not build direct emulator launch command.", 0, null);
                }
                psi = builtPsi;
            }
            else
            {
                if (!string.IsNullOrEmpty(game.InstallDir) && !Directory.Exists(game.InstallDir))
                {
                    return (false, $"Install folder not found: {game.InstallDir}", 0, null);
                }

                bool isFileTarget = game.Store is StoreKind.Local or StoreKind.Manual or StoreKind.Gog or StoreKind.Quiver;
                if (isFileTarget && !File.Exists(game.LaunchTarget))
                {
                    return (false, $"Game executable or shortcut not found: {game.LaunchTarget}", 0, null);
                }

                var target = game.LaunchTarget;
                var args = game.LaunchArguments?.Trim();
                bool steamColdStart = closeSteamAfter && !SteamLifecycle.IsSteamRunning();

                psi = new ProcessStartInfo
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
                else if (game.Store == StoreKind.Steam
                    && steamLaunchMode.IsSilent()
                    && SteamLifecycle.BuildSilentLaunch(
                        game.SourceId,
                        args,
                        coldStartFlags: steamColdStart,
                        noJoy: game.SteamNoJoy) is { } silentSteam)
                {
                    psi = silentSteam;
                    if (steamColdStart)
                    {
                        // Steam was closed: this launch starts it, so Exoplanetes may close it again afterwards.
                        SteamLifecycle.MarkStartingSteam();
                    }
                    else if (closeSteamAfter && !SteamLifecycle.OwnsRunningSteam())
                    {
                        // By design only a Steam that Exoplanetes started is closed again.
                        SteamLifecycleLog.Write($"Launching {game.SourceId}: Steam (pid {SteamLifecycle.GetSteamPid()}) was already running, it stays open");
                        notice = "Steam was already running, so it stays open after you play. Close-after only applies when Exoplanetes starts Steam (turn off \"Run Steam when my computer starts\" in Steam's settings to use it after every boot).";
                    }
                }
                else if (game.Store == StoreKind.Steam && !string.IsNullOrEmpty(args))
                {
                    var appId = game.SourceId;
                    psi.FileName = $"steam://run/{appId}//{Uri.EscapeDataString(args)}";
                }
                else if (game.Store == StoreKind.Epic)
                {
                    // Always through the Epic Games Launcher (sign-in, updates, cloud saves, anti-cheat such as
                    // Fortnite's): never the game's exe. Silent keeps the launcher in the tray.
                    psi.FileName = epicLaunchMode.ApplyTo(target);
                }
                else
                {
                    psi.FileName = target;
                }

                if (!string.IsNullOrEmpty(game.WorkingDir) && Directory.Exists(game.WorkingDir))
                {
                    psi.WorkingDirectory = game.WorkingDir;
                }
            }

            var startedProcess = Process.Start(psi);
            if (startedProcess is not null
                && (psi.FileName.EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase) || game.Store == StoreKind.Epic))
            {
                // steam.exe may be the long-lived Steam client itself, and an Epic launch link can hand back the
                // Epic Games Launcher it started; never time either as the game.
                // The tracker then attaches to the real game process inside InstallDir.
                startedProcess.Dispose();
                startedProcess = null;
            }
            var recorded = LaunchHistory.RecordLaunch(game);
            AchievementWatcherService.NotifyGameLaunched(game);
            int launchedPid = 0;
            try
            {
                launchedPid = startedProcess?.Id ?? 0;
            }
            catch
            {
                // Process already gone; live-alerts finds the game by InstallDir instead.
            }
            bool tracked = trackPlaytimeSession || closeSteamAfter;

            // Live-alerts "start": right away only when the real game pid is known (direct launch) or nothing will
            // track the session. Otherwise (Steam, Epic, Xbox links) the session tracker sends it once it finds
            // the game process, so live-alerts doesn't open its Achievements tab while Steam is still starting.
            bool startNow = !tracked || launchedPid > 0;
            if (startNow)
            {
                AchievementWatcherService.NotifyLiveAlertsGameEvent(game, "start", launchedPid);
            }

            if (tracked)
            {
                // Close-after mode needs the session watcher even with playtime tracking off; it then records nothing.
                SessionTracker.TrackLaunch(
                    game,
                    startedProcess,
                    recorded,
                    trackPlaytimeSession ? onSessionRecorded : null,
                    recordSession: trackPlaytimeSession,
                    closeSteamAfter: closeSteamAfter,
                    liveAlertsStartSent: startNow);
            }
            else
            {
                startedProcess?.Dispose();
            }

            return (true, null, recorded, notice);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator elevation (UAC) was cancelled.", 0, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, 0, null);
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
