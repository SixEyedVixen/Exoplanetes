using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Lightweight, toggleable live Achievement Watcher (~1-4 MB when ON, 0 MB when OFF).
/// Uses kernel ReadDirectoryChangesW via FileSystemWatcher with 500 ms per-file debouncing,
/// diffs against cached baseline unlock state, and emits new unlocks / progress to live-alerts.
/// </summary>
internal static partial class AchievementWatcherService
{
    private const int DebounceMs = 500;
    private const int FreshUnlockWindowSeconds = 30;

    private readonly record struct BaselineItemState(bool Unlocked, int Progress, int MaxProgress);

    private static readonly Lock LifecycleLock = new();
    private static readonly List<FileSystemWatcher> Watchers = [];
    private static readonly HashSet<string> WatchedDirectories = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Timer> DebounceTimers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Dictionary<string, BaselineItemState>> Baselines = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new(StringComparer.OrdinalIgnoreCase);

    private static SettingsManager? _settings;

    /// <summary>Settings shared with background helpers (session tracker, RetroAchievements live alerts).</summary>
    internal static SettingsManager? CurrentSettings => _settings;
    private static CancellationTokenSource? _cts;
    private static volatile bool _isRunning;
    private static volatile bool _baselineReady;

    [GeneratedRegex(@"^UserGameStats_\d+_(\d+)\.bin$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SteamUserStatsFileRegex();

    public static void SyncWithSettings(SettingsManager settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (LifecycleLock)
        {
            _settings = settings;
            if (settings.AchievementWatcherEnabled)
            {
                if (!_isRunning)
                {
                    StartLocked(settings);
                }
            }
            else if (_isRunning)
            {
                StopLocked();
            }
        }
    }

    public static void NotifyGameLaunched(GameEntry game)
    {
        if (!_isRunning || game.Store.IsEmulator() || string.IsNullOrWhiteSpace(game.InstallDir))
        {
            return;
        }

        List<(string Dir, string SourceHint, bool Recursive, FileSystemWatcher Watcher)> newlyAdded = [];
        CancellationToken token;

        lock (LifecycleLock)
        {
            if (!_isRunning || _cts is null)
            {
                return;
            }

            token = _cts.Token;
            TryAddWatcherLocked(game.InstallDir, "Local SteamEmu", recursive: false, enableImmediately: false, newlyAdded);
            AddGameLocalWatchersLocked(game.InstallDir, enableImmediately: false, newlyAdded);
        }

        if (newlyAdded.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var roots = newlyAdded.Select(static x => (x.Dir, x.SourceHint, x.Recursive)).ToList();
            await BaselineRootsAsync(roots, markReadyOnFinish: false, token).ConfigureAwait(false);

            lock (LifecycleLock)
            {
                if (!_isRunning || token.IsCancellationRequested)
                {
                    return;
                }

                foreach (var entry in newlyAdded)
                {
                    try
                    {
                        entry.Watcher.EnableRaisingEvents = true;
                    }
                    catch
                    {
                        // Watcher may have been disposed during shutdown.
                    }
                }
            }
        }, token);
    }

    /// <summary>
    /// Tells live-alerts a game was launched ("start") or has closed ("stop"), so its
    /// Achievements tab only shows while a game is running. Fire-and-forget; only
    /// while the achievement watcher (the live-alerts integration) is enabled.
    /// </summary>
    public static void NotifyLiveAlertsGameEvent(GameEntry game, string state, int pid = 0)
    {
        var settings = _settings;
        if (settings is null || !settings.AchievementWatcherEnabled)
        {
            return;
        }

        var payload = new LiveAlertGamePayload
        {
            State = state,
            AppId = game.SourceId,
            Game = game.Title,
            InstallDir = game.InstallDir,
            Pid = pid,
        };
        bool httpFallback = settings.LiveAlertsUseHttpFallback;
        int port = settings.LiveAlertsBridgePort;
        _ = Task.Run(async () =>
        {
            try
            {
                await LiveAlertsIpcClient.SendGameEventAsync(payload, httpFallback, port).ConfigureAwait(false);
            }
            catch
            {
                // live-alerts not running: nothing to tell.
            }
        });
    }

    public static void Shutdown()
    {
        lock (LifecycleLock)
        {
            StopLocked();
            _settings = null;
        }
    }

    private static void StartLocked(SettingsManager settings)
    {
        _cts = new CancellationTokenSource();
        _isRunning = true;
        _baselineReady = false;

        var addedWatchers = new List<(string Dir, string SourceHint, bool Recursive, FileSystemWatcher Watcher)>();
        foreach (var (dir, sourceHint, recursive) in GetSharedWatchRoots())
        {
            TryAddWatcherLocked(dir, sourceHint, recursive, enableImmediately: true, addedWatchers);
        }

        // Attach narrow watchers only for cached games that already contain local emu achievement dirs.
        foreach (var game in LibraryCacheStore.Read())
        {
            if (!game.Store.IsEmulator() && !string.IsNullOrWhiteSpace(game.InstallDir))
            {
                AddGameLocalWatchersLocked(game.InstallDir, enableImmediately: true, addedWatchers);
            }
        }

        var token = _cts.Token;
        var allRoots = addedWatchers.Select(static x => (x.Dir, x.SourceHint, x.Recursive)).ToList();
        _ = Task.Run(() => BaselineRootsAsync(allRoots, markReadyOnFinish: true, token), token);
    }

    private static void StopLocked()
    {
        _isRunning = false;
        _baselineReady = false;

        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // Ignore cancellation errors.
        }

        _cts?.Dispose();
        _cts = null;

        foreach (var watcher in Watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch
            {
                // Ignore disposal errors.
            }
        }

        Watchers.Clear();
        WatchedDirectories.Clear();

        foreach (var timer in DebounceTimers.Values)
        {
            try
            {
                timer.Dispose();
            }
            catch
            {
                // Ignore disposal errors.
            }
        }

        DebounceTimers.Clear();
        Baselines.Clear();
        FileLocks.Clear();
    }

    private static List<(string Dir, string SourceHint, bool Recursive)> GetSharedWatchRoots()
    {
        var list = new List<(string Dir, string SourceHint, bool Recursive)>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var publicDocs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        void AddIfExists(string path, string sourceHint, bool recursive)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                list.Add((path, sourceHint, recursive));
            }
        }

        AddIfExists(Path.Combine(appData, "GSE Saves"), "GSE Fork", true);
        AddIfExists(Path.Combine(appData, "Goldberg SteamEmu Saves"), "Goldberg SteamEmu", true);
        AddIfExists(Path.Combine(appData, "NemirtingasSteamEmu"), "Nemirtingas", true);
        AddIfExists(Path.Combine(appData, "SmartSteamEmu"), "SmartSteamEmu", true);
        AddIfExists(Path.Combine(appData, "EMPRESS"), "EMPRESS", true);
        AddIfExists(Path.Combine(publicDocs, "Steam", "RUNE"), "RUNE", true);
        AddIfExists(Path.Combine(publicDocs, "Steam", "CODEX"), "CODEX", true);
        AddIfExists(Path.Combine(publicDocs, "EMPRESS"), "EMPRESS", true);
        AddIfExists(Path.Combine(appData, "Steam", "CODEX"), "CODEX", true);
        AddIfExists(Path.Combine(programData, "Steam"), "RLD!/3DM", true);
        AddIfExists(Path.Combine(localAppData, "SKIDROW"), "SKIDROW", true);
        AddIfExists(Path.Combine(docs, "SKIDROW"), "SKIDROW", true);
        AddIfExists(Path.Combine(docs, "Player"), "SKIDROW", true);
        AddIfExists(Path.Combine(publicDocs, "OnlineFix"), "OnlineFix", true);
        AddIfExists(Path.Combine(programData, "RLD!"), "RLD!", true);
        AddIfExists(Path.Combine(appData, "RLE"), "RLE", true);
        AddIfExists(Path.Combine(appData, ".1911"), "Razor1911", true);
        AddIfExists(Path.Combine(appData, "CreamAPI"), "CreamAPI", true);
        foreach (var uplayRoot in UplayEmulatorAchievements.DefaultSaveRoots())
        {
            AddIfExists(uplayRoot, UplayEmulatorAchievements.SourceName, true);
        }

        var steamRoot = GameUtilitiesService.FindSteamRoot();
        if (!string.IsNullOrEmpty(steamRoot))
        {
            AddIfExists(Path.Combine(steamRoot, "appcache", "stats"), "Steam Local", false);
        }

        return list;
    }

    private static void AddGameLocalWatchersLocked(
        string installDir,
        bool enableImmediately,
        List<(string Dir, string SourceHint, bool Recursive, FileSystemWatcher Watcher)> addedWatchers)
    {
        if (!Directory.Exists(installDir))
        {
            return;
        }

        // Uplay emulator save folders named in the game's upc_r2.ini (SavePath / AchSavePath).
        if (UplayEmulatorAchievements.FindConfig(installDir) is { } uplayConfig)
        {
            var defaults = UplayEmulatorAchievements.DefaultSaveRoots().ToList();
            foreach (var dir in uplayConfig.SaveBases.Append(uplayConfig.AchievementDir))
            {
                if (dir is not null && !defaults.Contains(dir, StringComparer.OrdinalIgnoreCase) && Directory.Exists(dir))
                {
                    TryAddWatcherLocked(dir, UplayEmulatorAchievements.SourceName, recursive: true, enableImmediately, addedWatchers);
                }
            }
        }

        // Portable Goldberg / GSE save folders (local_save.txt / local_save_path) inside or next to the game folder.
        foreach (var portableRoot in AchievementService.FindPortableSaveRoots(installDir))
        {
            // Never watch the whole game folder recursively (local_save.txt containing ".").
            bool isGameFolder = string.Equals(
                portableRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
            TryAddWatcherLocked(portableRoot, "GSE Portable", recursive: !isGameFolder, enableImmediately, addedWatchers);
        }

        // Only watch small local achievement subfolders or top-level InstallDir when local achievements.json exists.
        if (File.Exists(Path.Combine(installDir, "achievements.json")))
        {
            TryAddWatcherLocked(installDir, "Local SteamEmu", recursive: false, enableImmediately, addedWatchers);
        }

        string[] subDirs =
        [
            Path.Combine(installDir, "SteamData"),
            Path.Combine(installDir, "SteamEmu", "UserStats"),
            Path.Combine(installDir, "SteamEmu"),
            Path.Combine(installDir, "Profile", "VALVE", "Stats"),
            Path.Combine(installDir, "stats"),
        ];

        // 3DMGAME\<profile>\stats and ALI213 Profile\<profile>\Stats layouts.
        foreach (var (parent, leaf) in new[] { (Path.Combine(installDir, "3DMGAME"), "stats"), (Path.Combine(installDir, "Profile"), "Stats") })
        {
            try
            {
                if (Directory.Exists(parent))
                {
                    foreach (var profile in Directory.EnumerateDirectories(parent))
                    {
                        var statsDir = Path.Combine(profile, leaf);
                        if (Directory.Exists(statsDir))
                        {
                            TryAddWatcherLocked(statsDir, "Local SteamEmu", recursive: false, enableImmediately, addedWatchers);
                        }
                    }
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        foreach (var sub in subDirs)
        {
            if (Directory.Exists(sub))
            {
                TryAddWatcherLocked(sub, "Local SteamEmu", recursive: false, enableImmediately, addedWatchers);
            }
        }
    }

    private static void TryAddWatcherLocked(
        string directory,
        string sourceHint,
        bool recursive,
        bool enableImmediately,
        List<(string Dir, string SourceHint, bool Recursive, FileSystemWatcher Watcher)> addedWatchers)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return;
        }

        if (!WatchedDirectories.Add(normalized))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(normalized)
            {
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                InternalBufferSize = recursive ? 16384 : 8192,
            };

            watcher.Changed += (_, e) => OnFileEvent(e.FullPath, sourceHint);
            watcher.Created += (_, e) => OnFileEvent(e.FullPath, sourceHint);
            watcher.Renamed += (_, e) => OnFileEvent(e.FullPath, sourceHint);
            watcher.EnableRaisingEvents = enableImmediately;
            Watchers.Add(watcher);
            addedWatchers.Add((normalized, sourceHint, recursive, watcher));
        }
        catch
        {
            WatchedDirectories.Remove(normalized);
        }
    }

    private static bool IsWatchedAchievementFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (name.Equals("achievements.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("achievements.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("stats.bin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("achieve.dat", StringComparison.OrdinalIgnoreCase)
            || name.Equals("achiev.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("stats.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Achievements.Bin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("CreamAPI.Achievements.cfg", StringComparison.OrdinalIgnoreCase)
            || name.Equals("user_stats.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("achievement", StringComparison.Ordinal))
        {
            return true;
        }

        return SteamUserStatsFileRegex().IsMatch(name);
    }

    private static void OnFileEvent(string fullPath, string sourceHint)
    {
        if (!_isRunning || !IsWatchedAchievementFile(fullPath))
        {
            return;
        }

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(fullPath);
        }
        catch
        {
            return;
        }

        var state = (Path: normalizedPath, SourceHint: sourceHint);
        DebounceTimers.AddOrUpdate(
            normalizedPath,
            _ => new Timer(OnDebounceTimerElapsed, state, DebounceMs, Timeout.Infinite),
            (_, existing) =>
            {
                try
                {
                    existing.Change(DebounceMs, Timeout.Infinite);
                }
                catch
                {
                    // Timer may be disposing during shutdown.
                }
                return existing;
            });
    }

    private static void OnDebounceTimerElapsed(object? stateObj)
    {
        if (!_isRunning || stateObj is not ValueTuple<string, string> state)
        {
            return;
        }

        var token = _cts?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested)
        {
            return;
        }

        _ = Task.Run(() => ProcessChangedFileAsync(state.Item1, state.Item2, emitAlerts: true, token), token);
    }

    private static async Task BaselineRootsAsync(
        List<(string Dir, string SourceHint, bool Recursive)> roots,
        bool markReadyOnFinish,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var (dir, sourceHint, recursive) in roots)
            {
                if (cancellationToken.IsCancellationRequested || !_isRunning)
                {
                    return;
                }

                if (!Directory.Exists(dir))
                {
                    continue;
                }

                var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(dir, "*", searchOption);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    if (cancellationToken.IsCancellationRequested || !_isRunning)
                    {
                        return;
                    }

                    if (IsWatchedAchievementFile(file))
                    {
                        await ProcessChangedFileAsync(file, sourceHint, emitAlerts: false, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch
        {
            // Baseline enumeration errors must never crash the extension.
        }
        finally
        {
            if (markReadyOnFinish)
            {
                _baselineReady = true;
            }
        }
    }

    private static async Task ProcessChangedFileAsync(
        string filePath,
        string sourceHint,
        bool emitAlerts,
        CancellationToken cancellationToken)
    {
        if (!_isRunning || cancellationToken.IsCancellationRequested || !File.Exists(filePath))
        {
            return;
        }

        var fileLock = FileLocks.GetOrAdd(filePath, static _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_isRunning || cancellationToken.IsCancellationRequested || !File.Exists(filePath))
            {
                return;
            }

            var steamRoot = GameUtilitiesService.FindSteamRoot();
            string? appId;
            GameEntry? matchedGame;
            GameAchievementSnapshot? snapshot;
            if (string.Equals(sourceHint, UplayEmulatorAchievements.SourceName, StringComparison.Ordinal))
            {
                // Uplay emulator folders are named by Ubisoft app id, so the game is found by its ini instead.
                matchedGame = FindUplayGameForFile(filePath);
                if (matchedGame is null)
                {
                    return;
                }

                appId = AchievementService.ResolveAppId(matchedGame) ?? matchedGame.SourceId;
                snapshot = AchievementService.LoadLocalSnapshot(matchedGame, steamRoot);
            }
            else
            {
                (appId, matchedGame, var resolvedSource) = ResolveContextForFile(filePath, sourceHint);
                if (string.IsNullOrWhiteSpace(appId))
                {
                    return;
                }

                snapshot = AchievementService.BuildSnapshotFromLocalFile(
                    filePath,
                    resolvedSource,
                    appId,
                    matchedGame?.InstallDir,
                    steamRoot);
            }

            if (snapshot is null || snapshot.Items.Count == 0)
            {
                return;
            }

            if (matchedGame is not null && snapshot.TotalCount > 0)
            {
                // The library count combines every source for the game, not just the file that changed.
                var combined = AchievementService.LoadLocalSnapshot(matchedGame, steamRoot);
                AchievementService.SaveSummary(matchedGame.HistoryKey, combined is { TotalCount: > 0 } ? combined : snapshot);
            }

            var nextMap = new Dictionary<string, BaselineItemState>(snapshot.Items.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var item in snapshot.Items)
            {
                nextMap[item.Id] = new BaselineItemState(item.Unlocked, item.Progress, item.MaxProgress);
            }

            bool hasPrev = Baselines.TryGetValue(filePath, out var prevMap);
            Baselines[filePath] = nextMap;

            if (!emitAlerts || !_baselineReady)
            {
                return;
            }

            var settings = _settings;
            if (settings is null || !settings.AchievementWatcherEnabled)
            {
                return;
            }

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var gameTitle = matchedGame?.Title
                ?? AchievementService.TryGetSteamAppName(steamRoot, appId)
                ?? $"Steam App {appId}";
            var fallbackIcon = !string.IsNullOrWhiteSpace(matchedGame?.IconPath) && File.Exists(matchedGame.IconPath)
                ? matchedGame.IconPath
                : string.Empty;
            var coverPath = ArtworkService.ResolveAlertCoverPath(matchedGame, appId);

            int totalCount = snapshot.Items.Count;
            int unlockedNow = snapshot.Items.Count(static i => i.Unlocked);
            int unlockedBefore = hasPrev && prevMap is not null ? prevMap.Values.Count(static v => v.Unlocked) : 0;
            bool justCompleted = totalCount > 0 && unlockedNow == totalCount && (!hasPrev || unlockedBefore < totalCount);

            var pending = new List<LiveAlertAchievementPayload>();
            foreach (var item in snapshot.Items)
            {
                bool shouldEmit = false;

                if (hasPrev && prevMap is not null)
                {
                    prevMap.TryGetValue(item.Id, out var prev);
                    if (!prev.Unlocked && item.Unlocked)
                    {
                        shouldEmit = true;
                    }
                    else if (!item.Unlocked && item.MaxProgress > 0 && item.Progress > prev.Progress)
                    {
                        shouldEmit = true;
                    }
                }
                else
                {
                    // Newly created file during active play: apply AW freshness window so copying old saves never spams.
                    if (item.Unlocked
                        && (item.UnlockedUnix is null or <= 0 || (nowUnix - item.UnlockedUnix.Value is >= -5 and <= FreshUnlockWindowSeconds)))
                    {
                        shouldEmit = true;
                    }
                    else if (!item.Unlocked && item.MaxProgress > 0 && item.Progress > 0)
                    {
                        shouldEmit = true;
                    }
                }

                if (!shouldEmit)
                {
                    continue;
                }

                var iconPath = !string.IsNullOrWhiteSpace(item.IconPath) && File.Exists(item.IconPath)
                    ? item.IconPath
                    : fallbackIcon;

                int maxProgress = item.Unlocked ? Math.Max(item.MaxProgress, 1) : item.MaxProgress;
                int progress = item.Unlocked ? Math.Max(item.Progress, maxProgress) : item.Progress;

                var payload = new LiveAlertAchievementPayload
                {
                    Type = "achievement",
                    Source = "exoplanetes",
                    AppId = appId,
                    Game = gameTitle,
                    AchievementId = item.Id,
                    Title = string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name,
                    Description = item.Description,
                    IconPath = iconPath,
                    Unlocked = item.Unlocked,
                    Progress = progress,
                    MaxProgress = maxProgress,
                    UnlockTime = item.UnlockedUnix is > 0 ? item.UnlockedUnix.Value : nowUnix,
                    CoverPath = coverPath,
                };

                if (item.Unlocked && settings.AlertRarityEnabled)
                {
                    payload.Rarity = await SteamRarityService.TryGetRarityAsync(appId, item.Id, cancellationToken).ConfigureAwait(false);
                }

                pending.Add(payload);
            }

            await SendWithCompletionTierAsync(pending, justCompleted, settings, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Watcher errors must never propagate out of background timer callbacks.
        }
        finally
        {
            fileLock.Release();
        }
    }

    /// <summary>
    /// Sends queued alerts in order. When this batch finished the game (every achievement unlocked),
    /// the last unlock is sent as "platinum" so live-alerts gives the 100% moment its top styling.
    /// </summary>
    internal static async Task SendWithCompletionTierAsync(
        List<LiveAlertAchievementPayload> pending,
        bool justCompleted,
        SettingsManager settings,
        CancellationToken cancellationToken)
    {
        if (justCompleted)
        {
            var finalUnlock = pending.LastOrDefault(static p => p.Unlocked);
            if (finalUnlock is not null)
            {
                finalUnlock.Tier = "platinum";
            }
        }

        foreach (var payload in pending)
        {
            await LiveAlertsIpcClient.SendAchievementAlertAsync(
                payload,
                settings.LiveAlertsUseHttpFallback,
                settings.LiveAlertsBridgePort,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static GameEntry? FindUplayGameForFile(string filePath)
    {
        foreach (var game in LibraryCacheStore.Read())
        {
            if (game.Store.IsEmulator())
            {
                continue;
            }

            var config = UplayEmulatorAchievements.FindConfig(game.InstallDir);
            if (config is null)
            {
                continue;
            }

            var chosen = UplayEmulatorAchievements.Load(game.InstallDir)?.FilePath;
            if (chosen is not null && string.Equals(Path.GetFullPath(chosen), filePath, StringComparison.OrdinalIgnoreCase))
            {
                return game;
            }
        }

        return null;
    }

    private static (string? AppId, GameEntry? Game, string SourceName) ResolveContextForFile(
        string filePath,
        string sourceHint)
    {
        var fileName = Path.GetFileName(filePath);
        var steamMatch = SteamUserStatsFileRegex().Match(fileName);
        if (steamMatch.Success)
        {
            var steamAppId = steamMatch.Groups[1].Value;
            return (steamAppId, FindGameByAppIdOrPath(steamAppId, filePath), "Steam Local");
        }

        string? extractedAppId = ExtractAppIdFromPath(filePath);
        GameEntry? matchedGame = FindGameByAppIdOrPath(extractedAppId, filePath);

        if (string.IsNullOrWhiteSpace(extractedAppId) && matchedGame is not null)
        {
            if (!string.IsNullOrWhiteSpace(matchedGame.SteamAppIdOverride))
            {
                extractedAppId = matchedGame.SteamAppIdOverride.Trim();
            }
            else if (matchedGame.Store == StoreKind.Steam)
            {
                extractedAppId = matchedGame.SourceId;
            }
            else if (!string.IsNullOrWhiteSpace(matchedGame.InstallDir))
            {
                extractedAppId = ReadAppIdFromInstallDir(matchedGame.InstallDir);
            }
        }

        return (extractedAppId, matchedGame, sourceHint);
    }

    private static string? ExtractAppIdFromPath(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
            {
                var segment = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(segment)
                    && segment.All(char.IsAsciiDigit)
                    && uint.TryParse(segment, out uint id)
                    && id > 0)
                {
                    return segment;
                }

                dir = Path.GetDirectoryName(dir);
            }
        }
        catch
        {
            // Ignore malformed paths.
        }

        return null;
    }

    private static GameEntry? FindGameByAppIdOrPath(string? appId, string filePath)
    {
        var games = LibraryCacheStore.Read();
        if (!string.IsNullOrWhiteSpace(appId))
        {
            foreach (var game in games)
            {
                if (string.Equals(game.SteamAppIdOverride, appId, StringComparison.OrdinalIgnoreCase)
                    || (game.Store == StoreKind.Steam && string.Equals(game.SourceId, appId, StringComparison.OrdinalIgnoreCase)))
                {
                    return game;
                }
            }
        }

        foreach (var game in games)
        {
            if (!string.IsNullOrWhiteSpace(game.InstallDir)
                && filePath.StartsWith(game.InstallDir, StringComparison.OrdinalIgnoreCase))
            {
                return game;
            }
        }

        return null;
    }

    private static string? ReadAppIdFromInstallDir(string installDir)
    {
        string[] appIdFiles =
        [
            Path.Combine(installDir, "steam_appid.txt"),
            Path.Combine(installDir, "steam_settings", "steam_appid.txt"),
        ];

        foreach (var file in appIdFiles)
        {
            try
            {
                if (File.Exists(file))
                {
                    var text = File.ReadAllText(file).Trim();
                    if (uint.TryParse(text, out uint id) && id > 0)
                    {
                        return text;
                    }
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        return null;
    }
}
