using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal sealed class SteamEmuSchemaEntryDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("hidden")]
    public JsonElement Hidden { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }
}

internal sealed class SteamEmuUnlockStateDto
{
    [JsonPropertyName("earned")]
    public bool Earned { get; set; }

    [JsonPropertyName("earned_time")]
    public long EarnedTime { get; set; }

    [JsonPropertyName("achieved")]
    public bool Achieved { get; set; }

    [JsonPropertyName("unlock_time")]
    public long UnlockTime { get; set; }

    [JsonPropertyName("unlocked")]
    public bool Unlocked { get; set; }

    [JsonPropertyName("progress")]
    public int Progress { get; set; }

    [JsonPropertyName("max_progress")]
    public int MaxProgressSnake { get; set; }

    [JsonPropertyName("cur_progress")]
    public int CurProgressSnake { get; set; }

    [JsonPropertyName("CurProgress")]
    public int CurProgress { get; set; }

    [JsonPropertyName("MaxProgress")]
    public int MaxProgress { get; set; }
}

internal sealed class RaConsoleGameEntryDto
{
    [JsonPropertyName("ID")]
    public int Id { get; set; }

    [JsonPropertyName("Title")]
    public string? Title { get; set; }

    [JsonPropertyName("Hashes")]
    public List<string>? Hashes { get; set; }
}

internal sealed class RaAchievementDto
{
    [JsonPropertyName("ID")]
    public long Id { get; set; }

    [JsonPropertyName("Title")]
    public string? Title { get; set; }

    [JsonPropertyName("Description")]
    public string? Description { get; set; }

    [JsonPropertyName("Points")]
    public int Points { get; set; }

    [JsonPropertyName("DateEarned")]
    public string? DateEarned { get; set; }

    [JsonPropertyName("DateEarnedHardcore")]
    public string? DateEarnedHardcore { get; set; }

    [JsonPropertyName("BadgeName")]
    public string? BadgeName { get; set; }

    [JsonPropertyName("NumAwarded")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int NumAwarded { get; set; }
}

internal sealed class RaGameProgressResponseDto
{
    [JsonPropertyName("ID")]
    public int Id { get; set; }

    [JsonPropertyName("Title")]
    public string? Title { get; set; }

    [JsonPropertyName("NumAwardedToUser")]
    public int NumAwardedToUser { get; set; }

    [JsonPropertyName("NumAwardedToUserHardcore")]
    public int NumAwardedToUserHardcore { get; set; }

    [JsonPropertyName("NumAchievements")]
    public int NumAchievements { get; set; }

    [JsonPropertyName("NumDistinctPlayers")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int NumDistinctPlayers { get; set; }

    [JsonPropertyName("Achievements")]
    public Dictionary<string, RaAchievementDto>? Achievements { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AchievementsSummaryCacheFile))]
[JsonSerializable(typeof(GameAchievementSnapshot))]
[JsonSerializable(typeof(List<SteamEmuSchemaEntryDto>))]
[JsonSerializable(typeof(Dictionary<string, SteamEmuUnlockStateDto>))]
[JsonSerializable(typeof(List<RaConsoleGameEntryDto>))]
[JsonSerializable(typeof(RaGameProgressResponseDto))]
internal sealed partial class AchievementJsonContext : JsonSerializerContext;

/// <summary>
/// Unified zero-idle-RAM achievement service supporting:
/// 1) Steam Emulators (Goldberg, GSE Fork, Nemirtingas, RUNE/CODEX/EMPRESS) &amp; Achievement Watcher local data.
/// 2) Official Steam local Binary VDF stats (appcache\stats\UserGameStatsSchema_*.bin &amp; UserGameStats_*.bin).
/// 3) RetroAchievements Web API — strictly enabled ONLY for emulated console/handheld games (StoreKind.IsEmulator()).
/// </summary>
internal static partial class AchievementService
{
    [System.Text.RegularExpressions.GeneratedRegex(@"\bunlocked\s*=\s*true\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex UserStatsUnlockedRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|[{,\s])time\s*=\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex UserStatsTimeRegex();


    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly Lock CacheLock = new();
    private static AchievementsSummaryCacheFile? _summaryCache;
    private static DateTime _summaryWriteUtc = DateTime.MinValue;

    private static string AppDataRoot => DataPaths.RoamingDir;

    private static string SummaryCachePath => Path.Combine(AppDataRoot, "achievements_cache.json");
    private static string RaCacheDir => Path.Combine(AppDataRoot, "ra_cache");

    public static Dictionary<string, AchievementSummaryEntry> ReadSummaries()
    {
        lock (CacheLock)
        {
            var data = GetSummaryCacheLocked();
            var copy = new Dictionary<string, AchievementSummaryEntry>(data.Games.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, val) in data.Games)
            {
                copy[key] = new AchievementSummaryEntry
                {
                    Source = val.Source,
                    Unlocked = val.Unlocked,
                    Total = val.Total,
                    RetroAchievementsGameId = val.RetroAchievementsGameId,
                    LastUpdatedUnix = val.LastUpdatedUnix,
                };
            }
            return copy;
        }
    }

    public static void SaveSummary(string historyKey, GameAchievementSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(historyKey) || snapshot.TotalCount <= 0)
        {
            return;
        }

        lock (CacheLock)
        {
            using var crossProcess = SharedFile.Lock(SummaryCachePath);
            var data = GetSummaryCacheLocked();
            data.Games[historyKey] = new AchievementSummaryEntry
            {
                Source = snapshot.Source,
                Unlocked = snapshot.UnlockedCount,
                Total = snapshot.TotalCount,
                RetroAchievementsGameId = snapshot.RetroAchievementsGameId,
                LastUpdatedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            WriteSummaryCacheLocked(data);
        }
    }

    /// <summary>
    /// Runs strictly offline/local achievement summary discovery during an explicit Library Scan (Ctrl+R).
    /// Zero network requests are performed here; RetroAchievements is fetched lazily on demand for emulators only.
    /// </summary>
    public static void ScanLocalSummaries(IReadOnlyList<GameEntry> games, SettingsManager settings)
    {
        if (!settings.EnableAchievements)
        {
            return;
        }

        var steamRoot = GameUtilitiesService.FindSteamRoot();
        var updates = new Dictionary<string, AchievementSummaryEntry>(StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Games with nothing unlocked locally that were never asked about on the Steam Web API.
        var webCandidates = new List<(GameEntry Game, string AppId)>();

        void Record(GameEntry game, GameAchievementSnapshot? snapshot)
        {
            if (snapshot is not null && snapshot.TotalCount > 0)
            {
                updates[game.HistoryKey] = new AchievementSummaryEntry
                {
                    Source = snapshot.Source,
                    Unlocked = snapshot.UnlockedCount,
                    Total = snapshot.TotalCount,
                    LastUpdatedUnix = now,
                };
            }
        }

        foreach (var game in games)
        {
            if (game.Store.IsEmulator())
            {
                // Emulators use RetroAchievements lazily (never Steam local/SteamEmu).
                continue;
            }

            var snapshot = LoadLocalPcAchievements(game, steamRoot);
            Record(game, snapshot);

            if (snapshot is null || snapshot.UnlockedCount == 0)
            {
                var appId = ResolveSteamAppId(game);
                if (!string.IsNullOrWhiteSpace(appId) && !SteamWebAchievementsService.HasCached(appId))
                {
                    webCandidates.Add((game, appId));
                }
            }
        }

        var apiKey = settings.SteamWebApiKey;

        // Hand-added games with no Steam app id: look the title up once on Steam's public store search.
        var noAppId = games.Where(g => g.Store is StoreKind.Manual or StoreKind.Local && string.IsNullOrWhiteSpace(ResolveSteamAppId(g))).ToList();
        if (noAppId.Count > 0)
        {
            SteamSchemaService.DetectMissingAppIds([.. noAppId.SelectMany(CandidateTitles)]);
            foreach (var game in noAppId)
            {
                var appId = ResolveSteamAppId(game);
                if (!string.IsNullOrWhiteSpace(appId))
                {
                    var snapshot = LoadLocalPcAchievements(game, steamRoot);
                    Record(game, snapshot);
                    if ((snapshot is null || snapshot.UnlockedCount == 0) && !SteamWebAchievementsService.HasCached(appId))
                    {
                        webCandidates.Add((game, appId));
                    }
                }
            }
        }

        // Games with nothing unlocked and no achievement list on disk: fetch the Steam list once (no key needed).
        var needSchema = webCandidates
            .Where(c => LoadSchemaForApp(c.AppId, c.Game.InstallDir, steamRoot) is null)
            .ToList();
        if (needSchema.Count > 0)
        {
            SteamSchemaService.FetchMissingSchemas([.. needSchema.Select(c => c.AppId)], apiKey);
            foreach (var (game, _) in needSchema)
            {
                Record(game, LoadLocalPcAchievements(game, steamRoot));
            }
        }

        // Steam Web fallback: only here (a library scan), only with a saved key, and only once per game.
        if (webCandidates.Count > 0 && !string.IsNullOrWhiteSpace(apiKey))
        {
            var steamId = SteamLifecycle.GetCurrentSteamId64();
            if (steamId is { } id)
            {
                SteamWebAchievementsService.FetchMissing([.. webCandidates.Select(c => c.AppId)], apiKey, id);
                foreach (var (game, _) in webCandidates)
                {
                    Record(game, LoadLocalPcAchievements(game, steamRoot));
                }
            }
        }

        if (updates.Count == 0)
        {
            return;
        }

        lock (CacheLock)
        {
            using var crossProcess = SharedFile.Lock(SummaryCachePath);
            var data = GetSummaryCacheLocked();
            foreach (var (key, entry) in updates)
            {
                data.Games[key] = entry;
            }
            WriteSummaryCacheLocked(data);
        }
    }

    /// <summary>
    /// Lazily loads the complete achievement list for a single game when opening AchievementsPage.
    /// Enforces that RetroAchievements ONLY runs for emulator games (StoreKind.IsEmulator()).
    /// </summary>
    public static async Task<(GameAchievementSnapshot? Snapshot, string? Notice)> LoadGameAchievementsAsync(
        GameEntry game,
        SettingsManager settings,
        bool forceRefresh = false)
    {
        // Strict rule: RetroAchievements ONLY activates for emulators.
        if (game.Store.IsEmulator())
        {
            if (!settings.EnableRetroAchievements)
            {
                return (null, "RetroAchievements is turned OFF. Enable 'RetroAchievements (Emulators Only)' in Configure Emulators, Achievements & IGDB Artwork.");
            }

            if (string.IsNullOrWhiteSpace(settings.RetroAchievementsUsername)
                || string.IsNullOrWhiteSpace(settings.RetroAchievementsApiKey))
            {
                return (null, "Enter your RetroAchievements username and Web API key in Configure Emulators, Achievements & IGDB Artwork.");
            }

            return await LoadRetroAchievementsAsync(game, settings, forceRefresh).ConfigureAwait(false);
        }

        if (!settings.EnableAchievements)
        {
            return (null, "Local achievements are turned OFF in Configure Emulators, Achievements & IGDB Artwork.");
        }

        var steamRoot = GameUtilitiesService.FindSteamRoot();
        var localSnapshot = LoadLocalPcAchievements(game, steamRoot);
        if (localSnapshot is not null && localSnapshot.TotalCount > 0)
        {
            SaveSummary(game.HistoryKey, localSnapshot);
            return (localSnapshot, null);
        }

        return (null, "No local Steam stats, Steam emulator files, Achievement Watcher cache, or saved Steam Web results found for this game. With a Steam Web API key saved, a library scan (Ctrl+R) fetches Steam achievements for games with nothing unlocked locally.");
    }

    public static List<AchievementItem>? LoadSchemaForApp(string appId, string? installDir, string? steamRoot)
    {
        return LoadSchemaFromSteamSettings(installDir ?? string.Empty)
            ?? LoadSchemaFromAchievementWatcher(appId)
            ?? LoadSchemaFromSteamBinaryVdf(steamRoot, appId)
            ?? SteamSchemaService.ReadCachedSchema(appId);
    }

    public static GameAchievementSnapshot? BuildSnapshotFromLocalFile(
        string filePath,
        string sourceName,
        string appId,
        string? installDir,
        string? steamRoot)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        var schemaItems = LoadSchemaForApp(appId, installDir, steamRoot);
        var fileName = Path.GetFileName(filePath);
        if (fileName.StartsWith("UserGameStats_", StringComparison.OrdinalIgnoreCase)
            && !fileName.StartsWith("UserGameStatsSchema_", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(steamRoot))
            {
                return null;
            }

            return TryLoadSteamLocalBinaryFile(filePath, steamRoot, appId, schemaItems);
        }

        var unlocks = ParseUnlockFile(filePath, schemaItems);
        if (unlocks is null)
        {
            return null;
        }

        var items = MergeSchemaAndUnlocks(schemaItems, unlocks);
        if (items.Count == 0)
        {
            return null;
        }

        return new GameAchievementSnapshot
        {
            Source = sourceName,
            UnlockedCount = items.Count(i => i.Unlocked),
            TotalCount = items.Count,
            Items = items,
        };
    }

    public static string? TryGetSteamAppName(string? steamRoot, string appId)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        try
        {
            var manifest = Path.Combine(steamRoot, "steamapps", $"appmanifest_{appId}.acf");
            if (File.Exists(manifest))
            {
                foreach (var raw in File.ReadLines(manifest))
                {
                    var trimmed = raw.Trim();
                    if (trimmed.StartsWith("\"name\"", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = trimmed.Split('"', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && parts[0].Equals("name", StringComparison.OrdinalIgnoreCase))
                        {
                            return parts[1].Trim();
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable manifests.
        }

        return null;
    }

    /// <summary>
    /// Local achievements for one PC game, plus any Steam Web results saved during an earlier library scan.
    /// No network requests are made here.
    /// </summary>
    public static GameAchievementSnapshot? LoadLocalSnapshot(GameEntry game, string? steamRoot)
        => LoadLocalPcAchievements(game, steamRoot);

    /// <summary>The Steam app id used for a game's achievements (store id, override, game files, or detected).</summary>
    public static string? ResolveAppId(GameEntry game) => ResolveSteamAppId(game);

    private static GameAchievementSnapshot? LoadLocalPcAchievements(GameEntry game, string? steamRoot)
    {
        var appId = ResolveSteamAppId(game);

        // Ubisoft games on a Uplay emulator (voices38 and other Goldberg-based builds).
        var uplay = UplayEmulatorAchievements.Load(game.InstallDir);
        if (string.IsNullOrWhiteSpace(appId))
        {
            return uplay is null ? null : BuildUplaySnapshot(uplay, null);
        }

        // 1) Load schema definitions first (needed by CRC32-indexed formats such as SmartSteamEmu stats.bin)
        var schemaItems = LoadSchemaForApp(appId, game.InstallDir, steamRoot);

        // 2) Every Steam Emulator unlock file for this game is read and combined, so one stale file
        //    can no longer hide newer unlocks stored in another.
        var combined = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<string>();

        if (uplay is not null)
        {
            if (uplay.Unlocks.Count > 0)
            {
                var mapped = schemaItems is { Count: > 0 }
                    ? UplayEmulatorAchievements.MapToSteamIds(uplay.Unlocks, schemaItems)
                    : null;
                if (mapped is null && schemaItems is not { Count: > 0 })
                {
                    schemaItems = uplay.Schema;
                }

                CombineUnlocks(combined, mapped ?? uplay.Unlocks);
                sources.Add(UplayEmulatorAchievements.SourceName);
            }
            else
            {
                schemaItems ??= uplay.Schema;
            }
        }

        foreach (var (source, unlocks) in FindSteamEmuUnlocks(appId, game.InstallDir, schemaItems))
        {
            CombineUnlocks(combined, unlocks);
            if (!sources.Contains(source, StringComparer.OrdinalIgnoreCase))
            {
                sources.Add(source);
            }
        }

        // 3) Official Steam local Binary VDF progress (appcache\stats\UserGameStats_<AccountId>_<AppId>.bin)
        GameAchievementSnapshot? steamSnapshot = null;
        if (!string.IsNullOrEmpty(steamRoot))
        {
            steamSnapshot = TryLoadSteamLocalBinaryAchievements(steamRoot, appId, schemaItems);
            if (steamSnapshot is { TotalCount: > 0 })
            {
                schemaItems ??= steamSnapshot.Items;
                var steamUnlocks = UnlocksFromItems(steamSnapshot.Items);
                if (steamUnlocks.Count > 0)
                {
                    CombineUnlocks(combined, steamUnlocks);
                    sources.Add("Steam Local");
                }
            }
            else
            {
                steamSnapshot = null;
            }
        }

        // 4) Steam Web results saved by a library scan (only exists when a Steam Web API key was saved
        //    and nothing was unlocked locally at scan time).
        var webSnapshot = SteamWebAchievementsService.ReadCached(appId);
        if (webSnapshot is { Items.Count: > 0 })
        {
            schemaItems ??= webSnapshot.Items;
            var webUnlocks = UnlocksFromItems(webSnapshot.Items);
            if (webUnlocks.Count > 0)
            {
                CombineUnlocks(combined, webUnlocks);
                sources.Add(SteamWebAchievementsService.SourceName);
            }
        }

        if (combined.Count == 0)
        {
            // Nothing unlocked anywhere: show Steam's local list (or the saved web list) with everything locked.
            if (steamSnapshot is not null)
            {
                return steamSnapshot;
            }

            if (webSnapshot is { Items.Count: > 0 })
            {
                return BuildSnapshot(SteamWebAchievementsService.SourceName, MergeSchemaAndUnlocks(webSnapshot.Items, combined));
            }

            // Nothing unlocked yet on a Uplay emulator game: still show the full list, all locked.
            if (uplay is not null && schemaItems is { Count: > 0 })
            {
                return BuildSnapshot(UplayEmulatorAchievements.SourceName, MergeSchemaAndUnlocks(schemaItems, combined));
            }

            return null;
        }

        var items = MergeSchemaAndUnlocks(schemaItems, combined);
        if (items.Count == 0)
        {
            return null;
        }

        return BuildSnapshot(sources.Count > 0 ? string.Join(" + ", sources) : "Local", items);
    }

    private static GameAchievementSnapshot? BuildUplaySnapshot(UplayEmulatorAchievements.Result uplay, List<AchievementItem>? schema)
    {
        var items = MergeSchemaAndUnlocks(schema ?? uplay.Schema, uplay.Unlocks);
        return items.Count == 0 ? null : BuildSnapshot(UplayEmulatorAchievements.SourceName, items);
    }

    private static GameAchievementSnapshot BuildSnapshot(string source, List<AchievementItem> items) => new()
    {
        Source = source,
        UnlockedCount = items.Count(i => i.Unlocked),
        TotalCount = items.Count,
        Items = items,
    };

    private static Dictionary<string, AchievementUnlockState> UnlocksFromItems(IEnumerable<AchievementItem> items)
    {
        var result = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Id) && (item.Unlocked || item.Progress > 0))
            {
                result[item.Id] = new AchievementUnlockState(item.Unlocked, item.UnlockedUnix, item.Progress, item.MaxProgress);
            }
        }

        return result;
    }

    /// <summary>
    /// Folds <paramref name="source"/> into <paramref name="target"/>: unlocked if any source says so,
    /// the earliest known unlock time, and the highest progress.
    /// </summary>
    internal static void CombineUnlocks(
        Dictionary<string, AchievementUnlockState> target,
        IReadOnlyDictionary<string, AchievementUnlockState> source)
    {
        foreach (var (id, incoming) in source)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            if (!target.TryGetValue(id, out var existing))
            {
                target[id] = incoming;
                continue;
            }

            bool unlocked = existing.Unlocked || incoming.Unlocked;
            long? time = null;
            if (unlocked)
            {
                long? a = existing.Unlocked && existing.UnlockedUnix is > 0 ? existing.UnlockedUnix : null;
                long? b = incoming.Unlocked && incoming.UnlockedUnix is > 0 ? incoming.UnlockedUnix : null;
                time = a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
            }

            target[id] = new AchievementUnlockState(
                unlocked,
                time,
                Math.Max(existing.Progress, incoming.Progress),
                Math.Max(existing.MaxProgress, incoming.MaxProgress));
        }
    }

    private static string? ResolveSteamAppId(GameEntry game)
    {
        if (!string.IsNullOrWhiteSpace(game.SteamAppIdOverride)
            && uint.TryParse(game.SteamAppIdOverride.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint ovId)
            && ovId > 0)
        {
            return ovId.ToString(CultureInfo.InvariantCulture);
        }

        if (game.Store == StoreKind.Steam
            && uint.TryParse(game.SourceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint steamId)
            && steamId > 0)
        {
            return steamId.ToString(CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(game.InstallDir) || !Directory.Exists(game.InstallDir))
        {
            return DetectedAppIdFor(game);
        }

        // Common files placed by Goldberg, GSE, Nemirtingas, RUNE, CODEX, and standalone builds
        string[] appIdFiles =
        [
            Path.Combine(game.InstallDir, "steam_appid.txt"),
            Path.Combine(game.InstallDir, "steam_settings", "steam_appid.txt"),
            Path.Combine(game.InstallDir, "Engine", "Binaries", "ThirdParty", "Steamworks", "Steamv157", "Win64", "steam_settings", "steam_appid.txt"),
        ];

        var foundSettingsSchema = FindSteamSettingsSchemaPath(game.InstallDir);
        if (foundSettingsSchema is not null)
        {
            appIdFiles = [.. appIdFiles, Path.Combine(Path.GetDirectoryName(foundSettingsSchema)!, "steam_appid.txt")];
        }

        foreach (var file in appIdFiles)
        {
            if (File.Exists(file))
            {
                try
                {
                    var text = File.ReadAllText(file).Trim();
                    if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) && id > 0)
                    {
                        return id.ToString(CultureInfo.InvariantCulture);
                    }
                }
                catch
                {
                    // Ignore IO errors.
                }
            }
        }

        // Check common emulator INI files for AppId=
        string[] iniFiles =
        [
            Path.Combine(game.InstallDir, "steam_emu.ini"),
            Path.Combine(game.InstallDir, "rune.ini"),
            Path.Combine(game.InstallDir, "codex.ini"),
            Path.Combine(game.InstallDir, "tenoke.ini"),
            Path.Combine(game.InstallDir, "steam_api64.ini"),
            Path.Combine(game.InstallDir, "steam_settings", "configs.main.ini"),
        ];

        foreach (var ini in iniFiles)
        {
            if (!File.Exists(ini))
            {
                continue;
            }

            try
            {
                foreach (var raw in File.ReadLines(ini))
                {
                    var line = raw.Trim();
                    if (!line.StartsWith("AppId", StringComparison.OrdinalIgnoreCase)
                        && !line.StartsWith("appid", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var eq = line.IndexOf('=', StringComparison.Ordinal);
                    if (eq > 0 && eq + 1 < line.Length)
                    {
                        var val = line[(eq + 1)..].Trim().Trim('"');
                        if (uint.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) && id > 0)
                        {
                            return id.ToString(CultureInfo.InvariantCulture);
                        }
                    }
                }
            }
            catch
            {
                // Ignore unreadable INI files.
            }
        }

        return DetectedAppIdFor(game);
    }

    /// <summary>Titles a hand-added game might be listed under on Steam: its title and its folder names.</summary>
    internal static List<string> CandidateTitles(GameEntry game)
    {
        var titles = new List<string>();
        if (!string.IsNullOrWhiteSpace(game.Title))
        {
            titles.Add(game.Title);
        }

        if (!string.IsNullOrWhiteSpace(game.InstallDir))
        {
            var dir = game.InstallDir.TrimEnd('\\', '/');
            for (int i = 0; i < 2 && !string.IsNullOrEmpty(dir); i++)
            {
                // "Game Name-3677" (repack ids) -> "Game Name"
                var name = TrailingRepackIdRegex().Replace(Path.GetFileName(dir), string.Empty).Trim();
                if (name.Length > 3)
                {
                    titles.Add(name);
                }

                dir = Path.GetDirectoryName(dir) ?? string.Empty;
            }
        }

        return titles;
    }

    private static string? DetectedAppIdFor(GameEntry game) =>
        game.Store is StoreKind.Manual or StoreKind.Local
            ? SteamSchemaService.ReadDetectedAppId(CandidateTitles(game))
            : null;

    [System.Text.RegularExpressions.GeneratedRegex(@"[-_ ]+\d+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TrailingRepackIdRegex();

    private static List<(string SourceName, Dictionary<string, AchievementUnlockState> Unlocks)> FindSteamEmuUnlocks(
        string appId,
        string installDir,
        IReadOnlyList<AchievementItem>? schemaItems)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var publicDocs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var candidates = new List<(string Source, string Path)>
        {
            ("GSE Fork", Path.Combine(appData, "GSE Saves", appId, "achievements.json")),
            ("Goldberg SteamEmu", Path.Combine(appData, "Goldberg SteamEmu Saves", appId, "achievements.json")),
            ("RUNE", Path.Combine(publicDocs, "Steam", "RUNE", appId, "achievements.json")),
            ("CODEX", Path.Combine(publicDocs, "Steam", "CODEX", appId, "achievements.json")),
            ("EMPRESS", Path.Combine(appData, "EMPRESS", appId, "remote", "achievements.json")),
            ("EMPRESS", Path.Combine(appData, "EMPRESS", appId, "remote", appId, "achievements.json")),
            ("EMPRESS", Path.Combine(publicDocs, "EMPRESS", appId, "remote", "achievements.json")),
            ("EMPRESS", Path.Combine(publicDocs, "EMPRESS", appId, "remote", appId, "achievements.json")),
            ("SmartSteamEmu", Path.Combine(appData, "SmartSteamEmu", appId, "stats.bin")),
        };

        // Nemirtingas stores under %APPDATA%\NemirtingasSteamEmu\<User>\<AppId>\achievements.json
        var nemDir = Path.Combine(appData, "NemirtingasSteamEmu");
        if (Directory.Exists(nemDir))
        {
            try
            {
                foreach (var userSub in Directory.EnumerateDirectories(nemDir))
                {
                    candidates.Add(("Nemirtingas", Path.Combine(userSub, appId, "achievements.json")));
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        if (!string.IsNullOrWhiteSpace(installDir))
        {
            candidates.Add(("Local SteamEmu", Path.Combine(installDir, "achievements.json")));
            candidates.Add(("Local SteamEmu", Path.Combine(installDir, "SteamData", "achievements.json")));
        }

        // Check INI / DAT / CFG formats (RUNE, CODEX, Goldberg legacy, SKIDROW, RLD!/3DM, Hoodlum, CreamAPI)
        candidates.Add(("RUNE", Path.Combine(publicDocs, "Steam", "RUNE", appId, "achievements.ini")));
        candidates.Add(("CODEX", Path.Combine(publicDocs, "Steam", "CODEX", appId, "achievements.ini")));
        candidates.Add(("CODEX", Path.Combine(appData, "Steam", "CODEX", appId, "achievements.ini")));
        candidates.Add(("GSE Fork", Path.Combine(appData, "GSE Saves", appId, "achievements.ini")));
        candidates.Add(("Goldberg SteamEmu", Path.Combine(appData, "Goldberg SteamEmu Saves", appId, "achievements.ini")));
        candidates.Add(("SKIDROW", Path.Combine(localAppData, "SKIDROW", appId, "achieve.dat")));
        candidates.Add(("SKIDROW", Path.Combine(docs, "SKIDROW", appId, "achieve.dat")));

        var programDataSteam = Path.Combine(programData, "Steam");
        if (Directory.Exists(programDataSteam))
        {
            try
            {
                foreach (var userSub in Directory.EnumerateDirectories(programDataSteam))
                {
                    candidates.Add(("RLD!/3DM", Path.Combine(userSub, appId, "stats", "achievements.ini")));
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        if (!string.IsNullOrWhiteSpace(installDir))
        {
            candidates.Add(("Hoodlum/SteamEmu", Path.Combine(installDir, "SteamEmu", "UserStats", "achiev.ini")));
            candidates.Add(("Hoodlum/SteamEmu", Path.Combine(installDir, "SteamEmu", "stats.ini")));
            candidates.Add(("Hoodlum", Path.Combine(installDir, "Profile", "VALVE", "Stats", "Achievements.Bin")));
            candidates.Add(("CreamAPI", Path.Combine(installDir, "stats", "CreamAPI.Achievements.cfg")));
        }

        // Same save locations as other launchers use: OnlineFix, RLD!, RLE, Razor1911, CreamAPI and SKIDROW
        // under the user profile, plus 3DMGAME / ALI213 / SteamData layouts inside the game folder.
        candidates.Add(("OnlineFix", Path.Combine(publicDocs, "OnlineFix", appId, "Stats", "Achievements.ini")));
        candidates.Add(("OnlineFix", Path.Combine(publicDocs, "OnlineFix", appId, "Achievements.ini")));
        candidates.Add(("RLD!", Path.Combine(programData, "RLD!", appId, "achievements.ini")));
        candidates.Add(("RLE", Path.Combine(appData, "RLE", appId, "achievements.ini")));
        candidates.Add(("Razor1911", Path.Combine(appData, ".1911", appId, "achievement")));
        candidates.Add(("CreamAPI", Path.Combine(appData, "CreamAPI", appId, "stats", "CreamAPI.Achievements.cfg")));
        candidates.Add(("SmartSteamEmu", Path.Combine(appData, "SmartSteamEmu", appId, "User", "Achievements.ini")));
        candidates.Add(("SKIDROW", Path.Combine(docs, "SKIDROW", appId, "SteamEmu", "UserStats", "achiev.ini")));
        candidates.Add(("SKIDROW", Path.Combine(docs, "Player", appId, "SteamEmu", "UserStats", "achiev.ini")));
        candidates.Add(("SKIDROW", Path.Combine(localAppData, "SKIDROW", appId, "SteamEmu", "UserStats", "achiev.ini")));

        // Portable Goldberg / GSE releases (local_save.txt or configs.user.ini local_save_path) keep saves in the game folder.
        foreach (var portableRoot in FindPortableSaveRoots(installDir))
        {
            candidates.Add(("GSE Portable", Path.Combine(portableRoot, appId, "achievements.json")));
            candidates.Add(("GSE Portable", Path.Combine(portableRoot, "achievements.json")));
            foreach (var sub in EnumerateDirectoriesSafe(Path.Combine(portableRoot, appId)))
            {
                candidates.Add(("GSE Portable", Path.Combine(sub, "achievements.json")));
            }
        }

        // Goldberg / GSE sometimes keep achievements.json one folder deeper (<AppId>\<profile>\achievements.json).
        foreach (var saveRoot in new[] { Path.Combine(appData, "GSE Saves", appId), Path.Combine(appData, "Goldberg SteamEmu Saves", appId) })
        {
            foreach (var sub in EnumerateDirectoriesSafe(saveRoot))
            {
                candidates.Add((saveRoot.Contains("GSE Saves", StringComparison.OrdinalIgnoreCase) ? "GSE Fork" : "Goldberg SteamEmu", Path.Combine(sub, "achievements.json")));
            }
        }

        if (!string.IsNullOrWhiteSpace(installDir))
        {
            candidates.Add(("Local SteamEmu", Path.Combine(installDir, "SteamData", "user_stats.ini")));
            foreach (var profile in EnumerateDirectoriesSafe(Path.Combine(installDir, "3DMGAME")))
            {
                candidates.Add(("3DM", Path.Combine(profile, "stats", "achievements.ini")));
            }

            foreach (var profile in EnumerateDirectoriesSafe(Path.Combine(installDir, "Profile")))
            {
                candidates.Add(("ALI213", Path.Combine(profile, "Stats", "Achievements.Bin")));
            }
        }

        var found = new List<(string SourceName, Dictionary<string, AchievementUnlockState> Unlocks)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, path) in candidates)
        {
            if (!seenPaths.Add(path) || !File.Exists(path))
            {
                continue;
            }

            var parsed = ParseUnlockFile(path, schemaItems);
            if (parsed is { Count: > 0 })
            {
                found.Add((source, parsed));
            }
        }

        return found;
    }

    /// <summary>
    /// Save folders of portable Goldberg / GSE releases: the folder named in local_save.txt (beside the steam_api
    /// DLL or inside steam_settings) or in steam_settings\configs.user.ini "local_save_path", resolved against the
    /// folder that holds steam_settings. Returns only folders that exist.
    /// </summary>
    internal static List<string> FindPortableSaveRoots(string? installDir)
    {
        var roots = new List<string>();
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
        {
            return roots;
        }

        var baseDirs = new List<string> { installDir };
        var schemaPath = FindSteamSettingsSchemaPath(installDir);
        if (schemaPath is not null)
        {
            var settingsDir = Path.GetDirectoryName(schemaPath)!;
            var owner = Path.GetDirectoryName(settingsDir);
            if (!string.IsNullOrEmpty(owner))
            {
                baseDirs.Add(owner);
            }
        }

        void AddRoot(string baseDir, string? value)
        {
            var trimmed = value?.Trim().Trim('"').Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(baseDir, trimmed));
                if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    roots.Add(full);
                }
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        foreach (var baseDir in baseDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var settingsDir = Path.Combine(baseDir, "steam_settings");
            foreach (var txt in new[] { Path.Combine(baseDir, "local_save.txt"), Path.Combine(settingsDir, "local_save.txt") })
            {
                if (!File.Exists(txt))
                {
                    continue;
                }

                try
                {
                    var line = File.ReadLines(txt).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        // An empty local_save.txt means "save next to the game"; check the usual folder names.
                        foreach (var name in new[] { "local_save", "saves", "SAVE" })
                        {
                            AddRoot(baseDir, name);
                        }
                    }
                    else
                    {
                        AddRoot(baseDir, line);
                    }
                }
                catch
                {
                    // Ignore unreadable files.
                }
            }

            var userIni = Path.Combine(settingsDir, "configs.user.ini");
            if (File.Exists(userIni))
            {
                try
                {
                    foreach (var raw in File.ReadLines(userIni))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith("local_save_path", StringComparison.OrdinalIgnoreCase))
                        {
                            var eq = line.IndexOf('=', StringComparison.Ordinal);
                            if (eq > 0)
                            {
                                AddRoot(baseDir, line[(eq + 1)..]);
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable files.
                }
            }
        }

        return roots;
    }

    private static string[] EnumerateDirectoriesSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return [];
        }

        try
        {
            return Directory.GetDirectories(path);
        }
        catch
        {
            return [];
        }
    }

    public static Dictionary<string, AchievementUnlockState>? ParseUnlockFile(
        string path,
        IReadOnlyList<AchievementItem>? schemaItems = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var fileName = Path.GetFileName(path);
        if (fileName.Equals("stats.bin", StringComparison.OrdinalIgnoreCase))
        {
            return ParseSmartSteamEmuStatsBin(path, schemaItems);
        }

        if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return ParseSteamEmuAchievementsJson(path);
        }

        if (fileName.Equals("achievement", StringComparison.Ordinal))
        {
            var razor = ParseRazor1911(path);
            return razor.Count > 0 ? razor : null;
        }

        var iniParsed = ParseSteamEmuAchievementsIni(path);
        return iniParsed.Count > 0 ? iniParsed : null;
    }

    /// <summary>Razor1911 plain-text format: one "&lt;api_name&gt; &lt;0|1&gt; &lt;unix_time&gt;" per line.</summary>
    internal static Dictionary<string, AchievementUnlockState> ParseRazor1911(string path)
    {
        var result = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                bool unlocked = parts[1] == "1";
                long? time = unlocked && parts.Length >= 3
                    && long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long t) && t > 0
                    ? t
                    : null;
                result[parts[0]] = new AchievementUnlockState(unlocked, time);
            }
        }
        catch
        {
            // Ignore unreadable files.
        }

        return result;
    }

    private static Dictionary<string, AchievementUnlockState>? ParseSteamEmuAchievementsJson(string path)
    {
        try
        {
            var json = File.ReadAllText(path).Trim();
            if (!json.StartsWith('{'))
            {
                return null;
            }

            var map = JsonSerializer.Deserialize(json, AchievementJsonContext.Default.DictionaryStringSteamEmuUnlockStateDto);
            if (map is null)
            {
                return null;
            }

            var result = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, state) in map)
            {
                if (string.IsNullOrWhiteSpace(key) || state is null)
                {
                    continue;
                }

                int curProgress = Math.Max(state.CurProgress, Math.Max(state.CurProgressSnake, state.Progress));
                int maxProgress = Math.Max(state.MaxProgress, state.MaxProgressSnake);
                bool unlocked = state.Earned
                    || state.Achieved
                    || state.Unlocked
                    || (maxProgress > 0 && curProgress > 0 && curProgress >= maxProgress);
                long ts = state.EarnedTime > 0 ? state.EarnedTime : state.UnlockTime;
                result[key] = new AchievementUnlockState(unlocked, ts > 0 ? ts : null, curProgress, maxProgress);
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, AchievementUnlockState>? ParseSmartSteamEmuStatsBin(
        string path,
        IReadOnlyList<AchievementItem>? schemaItems)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 4)
            {
                return null;
            }

            int expectedCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0, 4));
            if (expectedCount <= 0 || bytes.Length < 4 + (expectedCount * 24))
            {
                return null;
            }

            Dictionary<uint, string>? crcToId = null;
            if (schemaItems is { Count: > 0 })
            {
                crcToId = new Dictionary<uint, string>(schemaItems.Count);
                foreach (var item in schemaItems)
                {
                    if (!string.IsNullOrWhiteSpace(item.Id))
                    {
                        crcToId[ComputeCrc32(item.Id)] = item.Id;
                    }
                }
            }

            var result = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < expectedCount; i++)
            {
                var rec = bytes.AsSpan(4 + (i * 24), 24);
                uint crc = BinaryPrimitives.ReadUInt32LittleEndian(rec[..4]);
                int unlockTime = BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(8, 4));
                int value = BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(20, 4));

                // Value > 1 is an integer stat, not a boolean achievement unlock.
                if (value is not (0 or 1))
                {
                    continue;
                }

                string id = crcToId is not null && crcToId.TryGetValue(crc, out var matchedId)
                    ? matchedId
                    : $"crc32:{crc:x8}";

                bool unlocked = value == 1;
                long? ts = unlocked && unlockTime > 0 ? unlockTime : null;
                result[id] = new AchievementUnlockState(unlocked, ts);
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }
            table[i] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in bytes)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static Dictionary<string, AchievementUnlockState> ParseSteamEmuAchievementsIni(string path)
    {
        var result = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
        var threeDmStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var threeDmTimes = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        var hoodlumAchieved = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var hoodlumTimes = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string? currentSection = null;
            bool currentUnlocked = false;
            long? currentTime = null;
            int currentProgress = 0;
            int currentMaxProgress = 0;

            static bool IsIgnoredHeaderSection(string section) =>
                section.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase)
                || section.Equals("Steam64", StringComparison.OrdinalIgnoreCase)
                || section.Equals("Steam", StringComparison.OrdinalIgnoreCase)
                || section.Equals("ACHIEVE_DATA", StringComparison.OrdinalIgnoreCase)
                || section.Equals("State", StringComparison.OrdinalIgnoreCase)
                || section.Equals("Time", StringComparison.OrdinalIgnoreCase)
                || section.Equals("Achievements", StringComparison.OrdinalIgnoreCase)
                || section.Equals("AchievementsUnlockTimes", StringComparison.OrdinalIgnoreCase);

            void Flush()
            {
                if (!string.IsNullOrWhiteSpace(currentSection) && !IsIgnoredHeaderSection(currentSection))
                {
                    bool unlocked = currentUnlocked
                        || (currentMaxProgress > 0 && currentProgress > 0 && currentProgress >= currentMaxProgress);
                    result[currentSection] = new AchievementUnlockState(unlocked, currentTime, currentProgress, currentMaxProgress);
                }
            }

            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Flush();
                    currentSection = line[1..^1].Trim();
                    currentUnlocked = false;
                    currentTime = null;
                    currentProgress = 0;
                    currentMaxProgress = 0;
                    continue;
                }

                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0 || eq + 1 >= line.Length)
                {
                    continue;
                }

                var key = line[..eq].Trim().Trim('"');
                var val = line[(eq + 1)..].Trim().Trim('"');

                if (string.Equals(currentSection, "State", StringComparison.OrdinalIgnoreCase))
                {
                    // 3DM format: [State] <api_name>=0101
                    threeDmStates[key] = val == "0101" || ParseIniBoolOrHex(val);
                    continue;
                }

                if (string.Equals(currentSection, "Time", StringComparison.OrdinalIgnoreCase))
                {
                    // 3DM format: [Time] <api_name>=<8-char LE hex>
                    threeDmTimes[key] = ParseIniTimestamp(val);
                    continue;
                }

                if (string.Equals(currentSection, "Achievements", StringComparison.OrdinalIgnoreCase))
                {
                    if (val.StartsWith('{'))
                    {
                        // SteamData\user_stats.ini: [ACHIEVEMENTS] "<api_name>"={unlocked = true, time = <unix>}
                        bool inlineUnlocked = UserStatsUnlockedRegex().IsMatch(val);
                        var timeMatch = UserStatsTimeRegex().Match(val);
                        long? inlineTime = inlineUnlocked && timeMatch.Success
                            && long.TryParse(timeMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long it) && it > 0
                            ? it
                            : null;
                        hoodlumAchieved[key] = inlineUnlocked;
                        hoodlumTimes[key] = inlineTime;
                        continue;
                    }

                    // Hoodlum / DARKSiDERS: [Achievements] <api_name>=1
                    hoodlumAchieved[key] = ParseIniBoolOrHex(val);
                    continue;
                }

                if (string.Equals(currentSection, "AchievementsUnlockTimes", StringComparison.OrdinalIgnoreCase))
                {
                    // Hoodlum / DARKSiDERS: [AchievementsUnlockTimes] <api_name>=<unix>
                    hoodlumTimes[key] = ParseIniTimestamp(val);
                    continue;
                }

                if (string.Equals(currentSection, "ACHIEVE_DATA", StringComparison.OrdinalIgnoreCase))
                {
                    // SKIDROW flat [ACHIEVE_DATA] <api_name>=1
                    if (!key.Equals("Achieved", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("Unlocked", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("State", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("UnlockTime", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("Time", StringComparison.OrdinalIgnoreCase))
                    {
                        result[key] = new AchievementUnlockState(ParseIniBoolOrHex(val), null);
                        continue;
                    }
                }

                if (key.Equals("Achieved", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Unlocked", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("State", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("HaveAchieved", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("earned", StringComparison.OrdinalIgnoreCase))
                {
                    currentUnlocked = ParseIniBoolOrHex(val);
                }
                else if (key.Equals("CurProgress", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("progress", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseIniIntOrHexLe(val, out int p))
                    {
                        currentProgress = p;
                    }
                }
                else if (key.Equals("MaxProgress", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("max_progress", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseIniIntOrHexLe(val, out int mp))
                    {
                        currentMaxProgress = mp;
                    }
                }
                else if (key.Equals("UnlockTime", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Time", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("HaveAchievedTime", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("HaveHaveAchievedTime", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("earned_time", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("timestamp", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("TimeUnlocked", StringComparison.OrdinalIgnoreCase))
                {
                    currentTime = ParseIniTimestamp(val);
                }
            }

            Flush();

            foreach (var (id, unlocked) in threeDmStates)
            {
                threeDmTimes.TryGetValue(id, out var ts);
                result[id] = new AchievementUnlockState(unlocked, unlocked ? ts : null);
            }

            foreach (var (id, unlocked) in hoodlumAchieved)
            {
                hoodlumTimes.TryGetValue(id, out var ts);
                result[id] = new AchievementUnlockState(unlocked, unlocked ? ts : null);
            }
        }
        catch
        {
            // Ignore unreadable INI files.
        }

        return result;
    }

    private static bool ParseIniBoolOrHex(string val)
    {
        if (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return TryParseHexLeUInt32(val, out uint u) && u == 1;
    }

    private static bool TryParseIniIntOrHexLe(string val, out int parsed)
    {
        if (TryParseHexLeUInt32(val, out uint hexVal) && hexVal <= int.MaxValue)
        {
            parsed = (int)hexVal;
            return true;
        }

        return int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 0;
    }

    private static long? ParseIniTimestamp(string val)
    {
        if (string.IsNullOrWhiteSpace(val))
        {
            return null;
        }

        if (TryParseHexLeUInt32(val, out uint hexUnix))
        {
            return hexUnix > 0 ? hexUnix : null;
        }

        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unix) && unix > 0)
        {
            // CreamAPI 7-digit unlocktime represents seconds/1000
            if (unix is >= 1_000_000L and < 10_000_000L)
            {
                unix *= 1000L;
            }
            else if (unix >= 100_000_000_000L)
            {
                unix /= 1000L;
            }

            return unix;
        }

        return null;
    }

    private static bool TryParseHexLeUInt32(string val, out uint result)
    {
        result = 0;
        if (val.Length != 8)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        for (int i = 0; i < 4; i++)
        {
            if (!byte.TryParse(val.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return false;
            }
        }

        result = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        return true;
    }

    private static List<AchievementItem>? LoadSchemaFromSteamSettings(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return null;
        }

        var schemaPath = FindSteamSettingsSchemaPath(installDir);
        if (schemaPath is null)
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(schemaPath).Trim();
            if (!json.StartsWith('['))
            {
                return null;
            }

            var rawList = JsonSerializer.Deserialize(json, AchievementJsonContext.Default.ListSteamEmuSchemaEntryDto);
            if (rawList is null || rawList.Count == 0)
            {
                return null;
            }

            var baseDir = Path.GetDirectoryName(schemaPath) ?? installDir;
            var items = new List<AchievementItem>(rawList.Count);
            foreach (var entry in rawList)
            {
                if (string.IsNullOrWhiteSpace(entry.Name))
                {
                    continue;
                }

                bool hidden = entry.Hidden.ValueKind == JsonValueKind.Number && entry.Hidden.TryGetInt32(out int h) && h != 0
                    || entry.Hidden.ValueKind == JsonValueKind.True
                    || (entry.Hidden.ValueKind == JsonValueKind.String && entry.Hidden.GetString() == "1");

                string? iconPath = null;
                if (!string.IsNullOrWhiteSpace(entry.Icon))
                {
                    var candidate = Path.Combine(baseDir, entry.Icon.Replace('/', '\\'));
                    if (File.Exists(candidate))
                    {
                        iconPath = candidate;
                    }
                }

                items.Add(new AchievementItem
                {
                    Id = entry.Name.Trim(),
                    Name = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name.Trim() : entry.DisplayName.Trim(),
                    Description = entry.Description?.Trim() ?? string.Empty,
                    Hidden = hidden,
                    IconPath = iconPath,
                });
            }

            return items.Count > 0 ? items : null;
        }
        catch
        {
            return null;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Path, long CheckedTicks)> SteamSettingsLookups =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan SteamSettingsMissRetry = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> SteamSettingsSkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "audio", "config", "configs", "content", "data", "intermediate", "localization", "logs", "movies",
        "music", "pak", "paks", "saved", "saves", "shaders", "sound", "sounds", "textures", "videos",
    };

    /// <summary>
    /// Finds steam_settings\achievements.json (or coldclient\steam_settings\achievements.json) in the game folder or
    /// a few levels below it, breadth-first, skipping big asset folders. Results are remembered per folder; a miss is
    /// re-checked after 10 minutes so newly added files are picked up.
    /// </summary>
    internal static string? FindSteamSettingsSchemaPath(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return null;
        }

        var now = DateTime.UtcNow.Ticks;
        if (SteamSettingsLookups.TryGetValue(installDir, out var cached))
        {
            if (cached.Path is not null && File.Exists(cached.Path))
            {
                return cached.Path;
            }

            if (cached.Path is null && now - cached.CheckedTicks < SteamSettingsMissRetry.Ticks)
            {
                return null;
            }
        }

        var found = SearchSteamSettingsSchema(installDir);
        SteamSettingsLookups[installDir] = (found, now);
        return found;
    }

    private static string? SearchSteamSettingsSchema(string installDir)
    {
        const int MaxDepth = 4;
        const int MaxDirectories = 400;

        if (!Directory.Exists(installDir))
        {
            return null;
        }

        // Official Steam installs never ship steam_settings, so only their top folder is checked.
        var normalizedDir = installDir.Replace('/', '\\');
        int maxDepth = normalizedDir.Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) ? 0 : MaxDepth;

        var level = new List<string> { installDir };
        int visited = 0;
        for (int depth = 0; depth <= maxDepth && level.Count > 0; depth++)
        {
            var next = new List<string>();
            foreach (var dir in level)
            {
                if (visited++ >= MaxDirectories)
                {
                    return null;
                }

                foreach (var relative in new[] { "steam_settings", Path.Combine("coldclient", "steam_settings") })
                {
                    var candidate = Path.Combine(dir, relative, "achievements.json");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                foreach (var sub in EnumerateDirectoriesSafe(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (!SteamSettingsSkipDirs.Contains(name)
                        && !name.Equals("steam_settings", StringComparison.OrdinalIgnoreCase))
                    {
                        next.Add(sub);
                    }
                }
            }

            level = next;
        }

        return null;
    }

    private static List<AchievementItem>? LoadSchemaFromAchievementWatcher(string appId)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] candidatePaths =
        [
            Path.Combine(appData, "Achievement Watcher", "steam_cache", "schema", "english", $"{appId}.db"),
            Path.Combine(appData, "Achievement Watcher Next", "steam_cache", "schema", "english", $"{appId}.db"),
        ];

        foreach (var path in candidatePaths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("achievement", out var achRoot)
                    || !achRoot.TryGetProperty("list", out var listEl)
                    || listEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var items = new List<AchievementItem>();
                foreach (var el in listEl.EnumerateArray())
                {
                    var id = el.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var display = el.TryGetProperty("displayName", out var dEl) ? dEl.GetString() : id;
                    var desc = el.TryGetProperty("description", out var descEl) ? descEl.GetString() : string.Empty;
                    bool hidden = el.TryGetProperty("hidden", out var hEl)
                        && ((hEl.ValueKind == JsonValueKind.Number && hEl.TryGetInt32(out int hi) && hi != 0)
                            || hEl.ValueKind == JsonValueKind.True);

                    items.Add(new AchievementItem
                    {
                        Id = id,
                        Name = string.IsNullOrWhiteSpace(display) ? id : display,
                        Description = desc ?? string.Empty,
                        Hidden = hidden,
                    });
                }

                if (items.Count > 0)
                {
                    return items;
                }
            }
            catch
            {
                // Ignore corrupt AW schema files.
            }
        }

        return null;
    }

    private static List<AchievementItem>? LoadSchemaFromSteamBinaryVdf(string? steamRoot, string appId)
    {
        if (string.IsNullOrEmpty(steamRoot))
        {
            return null;
        }

        var schemaPath = Path.Combine(steamRoot, "appcache", "stats", $"UserGameStatsSchema_{appId}.bin");
        if (!File.Exists(schemaPath))
        {
            return null;
        }

        var root = BinaryVdfReader.ParseFile(schemaPath);
        if (root is null)
        {
            return null;
        }

        var items = new List<AchievementItem>();
        ExtractSteamSchemaAchievements(root, items);
        return items.Count > 0 ? items : null;
    }

    private static GameAchievementSnapshot? TryLoadSteamLocalBinaryAchievements(
        string steamRoot,
        string appId,
        List<AchievementItem>? preloadedSchema)
    {
        var statsDir = Path.Combine(steamRoot, "appcache", "stats");
        if (!Directory.Exists(statsDir))
        {
            return null;
        }

        string? userStatsFile = null;
        try
        {
            userStatsFile = Directory.EnumerateFiles(statsDir, $"UserGameStats_*_{appId}.bin", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrEmpty(userStatsFile))
        {
            return null;
        }

        return TryLoadSteamLocalBinaryFile(userStatsFile, steamRoot, appId, preloadedSchema);
    }

    private static GameAchievementSnapshot? TryLoadSteamLocalBinaryFile(
        string userStatsFile,
        string steamRoot,
        string appId,
        List<AchievementItem>? preloadedSchema)
    {
        var statsDir = Path.Combine(steamRoot, "appcache", "stats");
        var schemaPath = Path.Combine(statsDir, $"UserGameStatsSchema_{appId}.bin");
        var schemaRoot = File.Exists(schemaPath) ? BinaryVdfReader.ParseFile(schemaPath) : null;
        var userRoot = BinaryVdfReader.ParseFile(userStatsFile);
        if (userRoot is null)
        {
            return null;
        }

        // Parse Steam local stat bitfields & unlock times from UserGameStats_<AccountId>_<AppId>.bin
        var statValues = new Dictionary<int, uint>();
        var unlockTimestamps = new Dictionary<(int StatId, int Bit), long>();
        ExtractSteamUserStats(userRoot, statValues, unlockTimestamps);

        if (schemaRoot is not null)
        {
            var items = BuildSteamItemsFromBinarySchema(schemaRoot, statValues, unlockTimestamps);
            if (items.Count > 0)
            {
                return new GameAchievementSnapshot
                {
                    Source = "Steam Local",
                    UnlockedCount = items.Count(i => i.Unlocked),
                    TotalCount = items.Count,
                    Items = items,
                };
            }
        }

        if (preloadedSchema is { Count: > 0 } && statValues.Count > 0)
        {
            int unlockedBits = 0;
            foreach (var mask in statValues.Values)
            {
                unlockedBits += System.Numerics.BitOperations.PopCount(mask);
            }

            return new GameAchievementSnapshot
            {
                Source = "Steam Local",
                UnlockedCount = Math.Min(unlockedBits, preloadedSchema.Count),
                TotalCount = preloadedSchema.Count,
                Items = preloadedSchema,
            };
        }

        return null;
    }

    private static List<AchievementItem> MergeSchemaAndUnlocks(
        List<AchievementItem>? schemaItems,
        Dictionary<string, AchievementUnlockState> unlocks)
    {
        var result = new List<AchievementItem>();
        var matchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (schemaItems is not null)
        {
            foreach (var schema in schemaItems)
            {
                unlocks.TryGetValue(schema.Id, out var state);
                matchedIds.Add(schema.Id);
                result.Add(new AchievementItem
                {
                    Id = schema.Id,
                    Name = schema.Name,
                    Description = schema.Description,
                    Hidden = schema.Hidden,
                    IconPath = schema.IconPath,
                    Unlocked = state.Unlocked,
                    UnlockedUnix = state.UnlockedUnix,
                    Progress = state.Progress,
                    MaxProgress = state.MaxProgress,
                });
            }
        }

        foreach (var (id, state) in unlocks)
        {
            if (matchedIds.Contains(id))
            {
                continue;
            }

            result.Add(new AchievementItem
            {
                Id = id,
                Name = id.Replace('_', ' '),
                Description = string.Empty,
                Unlocked = state.Unlocked,
                UnlockedUnix = state.UnlockedUnix,
                Progress = state.Progress,
                MaxProgress = state.MaxProgress,
            });
        }

        return result;
    }

    private static async Task<(GameAchievementSnapshot? Snapshot, string? Notice)> LoadRetroAchievementsAsync(
        GameEntry game,
        SettingsManager settings,
        bool forceRefresh)
    {
        if (!game.Store.IsEmulator())
        {
            return (null, null);
        }

        Directory.CreateDirectory(RaCacheDir);

        int? raGameId = game.RetroAchievementsGameId;
        if (raGameId is null or <= 0)
        {
            raGameId = await ResolveRetroAchievementsGameIdAsync(game, settings).ConfigureAwait(false);
        }

        if (raGameId is null or <= 0)
        {
            return (null, $"Could not auto-match \"{game.Title}\" on RetroAchievements. You can set its RetroAchievements Game ID in Edit Game (Ctrl+E).");
        }

        var cacheFile = Path.Combine(RaCacheDir, $"game_{raGameId.Value}.json");
        if (!forceRefresh && File.Exists(cacheFile))
        {
            try
            {
                var cached = JsonSerializer.Deserialize(File.ReadAllText(cacheFile), AchievementJsonContext.Default.GameAchievementSnapshot);
                if (cached is not null && cached.TotalCount > 0)
                {
                    SaveSummary(game.HistoryKey, cached);
                    return (cached, null);
                }
            }
            catch
            {
                // Fall through to fresh fetch.
            }
        }

        try
        {
            var user = Uri.EscapeDataString(settings.RetroAchievementsUsername.Trim());
            var key = Uri.EscapeDataString(settings.RetroAchievementsApiKey.Trim());
            var url = $"https://retroachievements.org/API/API_GetGameInfoAndUserProgress.php?u={user}&y={key}&g={raGameId.Value}";

            using var resp = await SharedHttp.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, $"RetroAchievements returned HTTP {(int)resp.StatusCode}. Verify your username and API key.");
            }

            var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var dto = JsonSerializer.Deserialize(json, AchievementJsonContext.Default.RaGameProgressResponseDto);
            if (dto is null)
            {
                return (null, "RetroAchievements returned an unreadable response.");
            }

            var items = new List<AchievementItem>();
            if (dto.Achievements is not null)
            {
                foreach (var ach in dto.Achievements.Values)
                {
                    var dateRaw = !string.IsNullOrWhiteSpace(ach.DateEarnedHardcore)
                        ? ach.DateEarnedHardcore
                        : ach.DateEarned;

                    bool unlocked = !string.IsNullOrWhiteSpace(dateRaw);
                    long? unlockedUnix = null;
                    if (unlocked && DateTimeOffset.TryParse(
                        dateRaw,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal,
                        out var parsedDt))
                    {
                        unlockedUnix = parsedDt.ToUnixTimeSeconds();
                    }

                    items.Add(new AchievementItem
                    {
                        Id = ach.Id.ToString(CultureInfo.InvariantCulture),
                        Name = ach.Title?.Trim() ?? $"Achievement #{ach.Id}",
                        Description = ach.Description?.Trim() ?? string.Empty,
                        Points = ach.Points,
                        Unlocked = unlocked,
                        UnlockedUnix = unlockedUnix,
                        BadgeName = string.IsNullOrWhiteSpace(ach.BadgeName) ? null : ach.BadgeName.Trim(),
                        RarityPercent = dto.NumDistinctPlayers > 0
                            ? Math.Clamp(ach.NumAwarded * 100.0 / dto.NumDistinctPlayers, 0.0, 100.0)
                            : null,
                    });
                }
            }

            var snapshot = new GameAchievementSnapshot
            {
                Source = "RetroAchievements",
                UnlockedCount = items.Count > 0 ? items.Count(i => i.Unlocked) : Math.Max(dto.NumAwardedToUser, dto.NumAwardedToUserHardcore),
                TotalCount = items.Count > 0 ? items.Count : dto.NumAchievements,
                RetroAchievementsGameId = raGameId.Value,
                Items = items,
            };

            try
            {
                var tmp = cacheFile + $".{Environment.ProcessId}.tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, AchievementJsonContext.Default.GameAchievementSnapshot));
                File.Move(tmp, cacheFile, overwrite: true);
            }
            catch
            {
                // Best-effort cache write.
            }

            SaveSummary(game.HistoryKey, snapshot);
            return (snapshot, null);
        }
        catch (Exception ex)
        {
            return (null, $"RetroAchievements request failed: {ex.Message}");
        }
    }

    private static async Task<int?> ResolveRetroAchievementsGameIdAsync(GameEntry game, SettingsManager settings)
    {
        var consoleId = InferRetroAchievementsConsoleId(game);
        if (consoleId is null)
        {
            return null;
        }

        var list = await GetCachedRaConsoleGameListAsync(consoleId.Value, settings).ConfigureAwait(false);
        if (list is null || list.Count == 0)
        {
            return null;
        }

        // 1) RetroAchievements hash lookup for cartridge ROMs, with rcheevos' per-system rules (headers stripped,
        //    N64 byte order normalized, DS code sections). Reads at most 64 MB; disc systems skip straight to titles.
        var romPath = game.RomPath;
        if (!string.IsNullOrWhiteSpace(romPath)
            && RetroAchievementsRomHasher.IsSupportedConsole(consoleId.Value)
            && File.Exists(romPath))
        {
            try
            {
                var fi = new FileInfo(romPath);
                var md5Hex = fi.Length > 0
                    ? await Task.Run(() => RetroAchievementsRomHasher.HashFile(romPath, consoleId.Value)).ConfigureAwait(false)
                    : null;
                if (md5Hex is not null)
                {
                    foreach (var entry in list)
                    {
                        if (entry.Hashes is not null
                            && entry.Hashes.Any(h => string.Equals(h, md5Hex, StringComparison.OrdinalIgnoreCase)))
                        {
                            return entry.Id;
                        }
                    }
                }
            }
            catch
            {
                // Fall back to title matching.
            }
        }

        // 2) Clean title match against the cached console list
        var cleanTitle = EmulatorScanner.CleanRomTitle(game.Title);
        foreach (var entry in list)
        {
            if (string.Equals(entry.Title?.Trim(), cleanTitle, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Id;
            }
        }

        foreach (var entry in list)
        {
            if (!string.IsNullOrWhiteSpace(entry.Title)
                && entry.Title.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Id;
            }
        }

        return null;
    }

    private static async Task<List<RaConsoleGameEntryDto>?> GetCachedRaConsoleGameListAsync(
        int consoleId,
        SettingsManager settings)
    {
        var cachePath = Path.Combine(RaCacheDir, $"console_{consoleId}.json");
        if (File.Exists(cachePath))
        {
            try
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath);
                if (age < TimeSpan.FromDays(14))
                {
                    return JsonSerializer.Deserialize(File.ReadAllText(cachePath), AchievementJsonContext.Default.ListRaConsoleGameEntryDto);
                }
            }
            catch
            {
                // Re-fetch on corrupt cache.
            }
        }

        try
        {
            var user = Uri.EscapeDataString(settings.RetroAchievementsUsername.Trim());
            var key = Uri.EscapeDataString(settings.RetroAchievementsApiKey.Trim());
            var url = $"https://retroachievements.org/API/API_GetGameList.php?z={user}&y={key}&i={consoleId}&f=1&h=1";

            using var resp = await SharedHttp.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize(json, AchievementJsonContext.Default.ListRaConsoleGameEntryDto);
            if (parsed is { Count: > 0 })
            {
                try
                {
                    var tmp = cachePath + $".{Environment.ProcessId}.tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, cachePath, overwrite: true);
                }
                catch
                {
                    // Best-effort cache write.
                }
            }

            return parsed;
        }
        catch
        {
            return null;
        }
    }

    private static int? InferRetroAchievementsConsoleId(GameEntry game)
    {
        var ext = Path.GetExtension(game.RomPath ?? string.Empty).ToLowerInvariant();
        return game.Store switch
        {
            StoreKind.Dolphin => ext is ".wbfs" or ".wad" or ".wia" ? 19 : 16, // Wii = 19, GameCube = 16
            StoreKind.Pcsx2 => 21, // PlayStation 2
            StoreKind.Ppsspp => 41, // PSP
            StoreKind.Azahar => 62, // Nintendo 3DS (if supported)
            StoreKind.DuckStation => 12, // PlayStation
            StoreKind.MelonDs => ext == ".dsi" ? 78 : 18, // Nintendo DSi / DS
            // Cemu (Wii U), Xenia (Xbox 360) and shadPS4 (PS4): no RetroAchievements support.
            StoreKind.Mgba => ext switch
            {
                ".gb" => 4,
                ".gbc" => 6,
                _ => 5, // GBA
            },
            StoreKind.RetroArch => ext switch
            {
                ".nes" => 7,
                ".fds" => 81,
                ".sfc" or ".smc" => 3,
                ".z64" or ".n64" or ".v64" => 2,
                ".gba" => 5,
                ".gbc" => 6,
                ".gb" => 4,
                ".nds" => 18,
                ".md" or ".gen" => 1,
                ".sms" => 11,
                ".gg" => 15,
                ".32x" => 10,
                ".pce" => 8,
                ".lnx" => 13,
                ".a78" => 51,
                ".a26" => 25,
                ".pbp" or ".cue" or ".chd" => 12, // PS1 default
                _ => null,
            },
            _ => null,
        };
    }

    private static void ExtractSteamSchemaAchievements(BinaryVdfNode node, List<AchievementItem> target)
    {
        foreach (var child in node.Children.Values)
        {
            if (child.Children.TryGetValue("bits", out var bitsNode))
            {
                foreach (var bit in bitsNode.Children.Values)
                {
                    var id = bit.GetString("name");
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var display = bit.GetNestedLocalizedString("display", "name") ?? id;
                    var desc = bit.GetNestedLocalizedString("display", "desc") ?? string.Empty;
                    bool hidden = bit.GetNestedInt("display", "hidden") != 0;

                    target.Add(new AchievementItem
                    {
                        Id = id,
                        Name = display,
                        Description = desc,
                        Hidden = hidden,
                    });
                }
            }

            ExtractSteamSchemaAchievements(child, target);
        }
    }

    private static void ExtractSteamUserStats(
        BinaryVdfNode node,
        Dictionary<int, uint> statValues,
        Dictionary<(int StatId, int Bit), long> unlockTimestamps)
    {
        foreach (var (key, child) in node.Children)
        {
            if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int statId))
            {
                if (child.Ints.TryGetValue("data", out int dataInt))
                {
                    statValues[statId] = unchecked((uint)dataInt);
                }

                if (child.Children.TryGetValue("AchievementTimes", out var timesNode))
                {
                    foreach (var (bitKey, unix) in timesNode.Ints)
                    {
                        if (int.TryParse(bitKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bitIdx) && unix > 0)
                        {
                            unlockTimestamps[(statId, bitIdx)] = unchecked((uint)unix);
                        }
                    }
                }
            }

            ExtractSteamUserStats(child, statValues, unlockTimestamps);
        }
    }

    private static List<AchievementItem> BuildSteamItemsFromBinarySchema(
        BinaryVdfNode schemaRoot,
        Dictionary<int, uint> statValues,
        Dictionary<(int StatId, int Bit), long> unlockTimestamps)
    {
        var items = new List<AchievementItem>();

        void Walk(BinaryVdfNode node)
        {
            foreach (var (childKey, child) in node.Children)
            {
                // Current Steam schemas key each stat by its id ("stats" > "1" > "bits") and have no "id" field;
                // older ones carry an explicit "id". Without this, every game showed no achievements at all.
                if (child.Children.TryGetValue("bits", out var bitsNode)
                    && (child.Ints.TryGetValue("id", out int statId)
                        || int.TryParse(childKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out statId)))
                {
                    statValues.TryGetValue(statId, out uint bitmask);

                    foreach (var (bitKey, bitNode) in bitsNode.Children)
                    {
                        var id = bitNode.GetString("name");
                        if (string.IsNullOrWhiteSpace(id))
                        {
                            continue;
                        }

                        int bitIndex = bitNode.Ints.TryGetValue("bit", out int explicitBit)
                            ? explicitBit
                            : (int.TryParse(bitKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kBit) ? kBit : -1);

                        bool unlocked = bitIndex >= 0 && bitIndex < 32 && ((bitmask & (1u << bitIndex)) != 0);
                        long? unlockTime = bitIndex >= 0 && unlockTimestamps.TryGetValue((statId, bitIndex), out long ts)
                            ? ts
                            : null;

                        var display = bitNode.GetNestedLocalizedString("display", "name") ?? id;
                        var desc = bitNode.GetNestedLocalizedString("display", "desc") ?? string.Empty;
                        bool hidden = bitNode.GetNestedInt("display", "hidden") != 0;

                        items.Add(new AchievementItem
                        {
                            Id = id,
                            Name = display,
                            Description = desc,
                            Hidden = hidden,
                            Unlocked = unlocked,
                            UnlockedUnix = unlockTime,
                        });
                    }
                }

                Walk(child);
            }
        }

        Walk(schemaRoot);
        return items;
    }

    private static AchievementsSummaryCacheFile GetSummaryCacheLocked()
    {
        try
        {
            var path = SummaryCachePath;
            if (!File.Exists(path))
            {
                _summaryCache ??= new AchievementsSummaryCacheFile();
                _summaryWriteUtc = DateTime.MinValue;
                return _summaryCache;
            }

            var wt = File.GetLastWriteTimeUtc(path);
            if (_summaryCache is not null && wt == _summaryWriteUtc)
            {
                return _summaryCache;
            }

            var parsed = JsonSerializer.Deserialize(File.ReadAllText(path), AchievementJsonContext.Default.AchievementsSummaryCacheFile);
            _summaryCache = parsed ?? new AchievementsSummaryCacheFile();
            _summaryCache.Games = new Dictionary<string, AchievementSummaryEntry>(_summaryCache.Games, StringComparer.OrdinalIgnoreCase);
            _summaryWriteUtc = wt;
            return _summaryCache;
        }
        catch
        {
            _summaryCache ??= new AchievementsSummaryCacheFile();
            return _summaryCache;
        }
    }

    private static void WriteSummaryCacheLocked(AchievementsSummaryCacheFile data)
    {
        try
        {
            var path = SummaryCachePath;
            SharedFile.WriteAllTextAtomic(path, JsonSerializer.Serialize(data, AchievementJsonContext.Default.AchievementsSummaryCacheFile));
            _summaryCache = data;
            _summaryWriteUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Best-effort cache write.
        }
    }

    internal sealed class BinaryVdfNode
    {
        public Dictionary<string, BinaryVdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Strings { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Ints { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? GetString(string key) => Strings.TryGetValue(key, out var val) ? val : null;

        public string? GetNestedLocalizedString(string childKey, string fieldKey)
        {
            if (!Children.TryGetValue(childKey, out var child))
            {
                return null;
            }

            if (child.Strings.TryGetValue(fieldKey, out var direct))
            {
                return direct;
            }

            if (child.Children.TryGetValue(fieldKey, out var locNode))
            {
                if (locNode.Strings.TryGetValue("english", out var eng))
                {
                    return eng;
                }

                foreach (var val in locNode.Strings.Values)
                {
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        return val;
                    }
                }
            }

            return null;
        }

        public int GetNestedInt(string childKey, string fieldKey)
        {
            if (!Children.TryGetValue(childKey, out var child))
            {
                return 0;
            }

            if (child.Ints.TryGetValue(fieldKey, out int i))
            {
                return i;
            }

            if (child.Strings.TryGetValue(fieldKey, out var s)
                && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }

            return 0;
        }
    }

    internal static class BinaryVdfReader
    {
        public static BinaryVdfNode? ParseFile(string path)
        {
            try
            {
                return ParseBytes(File.ReadAllBytes(path));
            }
            catch
            {
                return null;
            }
        }

        public static BinaryVdfNode? ParseBytes(byte[] bytes)
        {
            try
            {
                int pos = 0;
                var root = new BinaryVdfNode();
                ReadMap(bytes, ref pos, root, depth: 0);
                return root;
            }
            catch
            {
                return null;
            }
        }

        private static void ReadMap(byte[] data, ref int pos, BinaryVdfNode target, int depth)
        {
            if (depth > 16)
            {
                return;
            }

            while (pos < data.Length)
            {
                byte type = data[pos++];
                if (type is 0x08 or 0x0B)
                {
                    return;
                }

                var key = ReadNullTerminatedUtf8(data, ref pos);
                if (key is null)
                {
                    return;
                }

                switch (type)
                {
                    case 0x00: // Nested map
                        var child = new BinaryVdfNode();
                        ReadMap(data, ref pos, child, depth + 1);
                        target.Children[key] = child;
                        break;

                    case 0x01: // String
                        var str = ReadNullTerminatedUtf8(data, ref pos);
                        if (str is not null)
                        {
                            target.Strings[key] = str;
                        }
                        break;

                    case 0x02: // Int32
                    case 0x03: // Float32
                    case 0x04: // Pointer
                    case 0x06: // Color
                        if (pos + 4 > data.Length)
                        {
                            return;
                        }
                        if (type == 0x02)
                        {
                            target.Ints[key] = BitConverter.ToInt32(data, pos);
                        }
                        pos += 4;
                        break;

                    case 0x05: // WideString (UTF-16 null-terminated)
                        while (pos + 1 < data.Length)
                        {
                            ushort ch = BitConverter.ToUInt16(data, pos);
                            pos += 2;
                            if (ch == 0)
                            {
                                break;
                            }
                        }
                        break;

                    case 0x07: // UInt64
                    case 0x0A: // Int64
                        if (pos + 8 > data.Length)
                        {
                            return;
                        }
                        pos += 8;
                        break;

                    default:
                        return;
                }
            }
        }

        private static string? ReadNullTerminatedUtf8(byte[] data, ref int pos)
        {
            int start = pos;
            while (pos < data.Length && data[pos] != 0)
            {
                pos++;
            }

            if (pos >= data.Length)
            {
                return null;
            }

            var value = Encoding.UTF8.GetString(data, start, pos - start);
            pos++; // skip null terminator
            return value;
        }
    }
}
