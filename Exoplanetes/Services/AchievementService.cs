using System.Globalization;
using System.Security.Cryptography;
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
internal static class AchievementService
{
    private const long MaxMd5HashRomBytes = 64L * 1024L * 1024L; // Never hash multi-GB optical disc ISOs.

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly Lock CacheLock = new();
    private static AchievementsSummaryCacheFile? _summaryCache;
    private static DateTime _summaryWriteUtc = DateTime.MinValue;

    private static string AppDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes");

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

        foreach (var game in games)
        {
            if (game.Store.IsEmulator())
            {
                // Emulators use RetroAchievements lazily (never Steam local/SteamEmu).
                continue;
            }

            var snapshot = LoadLocalPcAchievements(game, steamRoot);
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

        if (updates.Count == 0)
        {
            return;
        }

        lock (CacheLock)
        {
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

        return (null, "No local Steam stats, Goldberg/GSE/Nemirtingas/RUNE/EMPRESS files, or Achievement Watcher cache found for this game.");
    }

    private static GameAchievementSnapshot? LoadLocalPcAchievements(GameEntry game, string? steamRoot)
    {
        var appId = ResolveSteamAppId(game);
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        // 1) Check Steam Emulator unlock files (Goldberg, GSE, Nemirtingas, RUNE, CODEX, EMPRESS)
        var emuUnlock = TryFindSteamEmuUnlocks(appId, game.InstallDir);

        // 2) Load schema definitions (from steam_settings/achievements.json, Achievement Watcher cache, or Steam Binary VDF schema)
        var schemaItems = LoadSchemaFromSteamSettings(game.InstallDir)
            ?? LoadSchemaFromAchievementWatcher(appId)
            ?? LoadSchemaFromSteamBinaryVdf(steamRoot, appId);

        if (emuUnlock is not null)
        {
            var items = MergeSchemaAndUnlocks(schemaItems, emuUnlock.Value.Unlocks);
            int unlockedCount = items.Count(i => i.Unlocked);
            return new GameAchievementSnapshot
            {
                Source = emuUnlock.Value.SourceName,
                UnlockedCount = unlockedCount,
                TotalCount = items.Count,
                Items = items,
            };
        }

        // 3) Check official Steam local Binary VDF progress (appcache\stats\UserGameStats_<AccountId>_<AppId>.bin)
        if (!string.IsNullOrEmpty(steamRoot))
        {
            var steamSnapshot = TryLoadSteamLocalBinaryAchievements(steamRoot, appId, schemaItems);
            if (steamSnapshot is not null && steamSnapshot.TotalCount > 0)
            {
                return steamSnapshot;
            }
        }

        return null;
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
            return null;
        }

        // Common files placed by Goldberg, GSE, Nemirtingas, RUNE, CODEX, and standalone builds
        string[] appIdFiles =
        [
            Path.Combine(game.InstallDir, "steam_appid.txt"),
            Path.Combine(game.InstallDir, "steam_settings", "steam_appid.txt"),
            Path.Combine(game.InstallDir, "Engine", "Binaries", "ThirdParty", "Steamworks", "Steamv157", "Win64", "steam_settings", "steam_appid.txt"),
        ];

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

        return null;
    }

    private static (string SourceName, Dictionary<string, (bool Unlocked, long? UnlockedUnix)> Unlocks)? TryFindSteamEmuUnlocks(
        string appId,
        string installDir)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var publicDocs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);

        var jsonCandidates = new List<(string Source, string Path)>
        {
            ("GSE Fork", Path.Combine(appData, "GSE Saves", appId, "achievements.json")),
            ("Goldberg SteamEmu", Path.Combine(appData, "Goldberg SteamEmu Saves", appId, "achievements.json")),
            ("RUNE", Path.Combine(publicDocs, "Steam", "RUNE", appId, "achievements.json")),
            ("CODEX", Path.Combine(publicDocs, "Steam", "CODEX", appId, "achievements.json")),
            ("EMPRESS", Path.Combine(appData, "EMPRESS", appId, "remote", "achievements.json")),
            ("EMPRESS", Path.Combine(publicDocs, "EMPRESS", appId, "remote", "achievements.json")),
        };

        // Nemirtingas stores under %APPDATA%\NemirtingasSteamEmu\<User>\<AppId>\achievements.json
        var nemDir = Path.Combine(appData, "NemirtingasSteamEmu");
        if (Directory.Exists(nemDir))
        {
            try
            {
                foreach (var userSub in Directory.EnumerateDirectories(nemDir))
                {
                    jsonCandidates.Add(("Nemirtingas", Path.Combine(userSub, appId, "achievements.json")));
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        if (!string.IsNullOrWhiteSpace(installDir))
        {
            jsonCandidates.Add(("Local SteamEmu", Path.Combine(installDir, "achievements.json")));
            jsonCandidates.Add(("Local SteamEmu", Path.Combine(installDir, "SteamData", "achievements.json")));
        }

        foreach (var (source, path) in jsonCandidates)
        {
            if (File.Exists(path))
            {
                var parsed = ParseSteamEmuAchievementsJson(path);
                if (parsed is not null)
                {
                    return (source, parsed);
                }
            }
        }

        // Check INI format used by RUNE / CODEX / Goldberg legacy
        var iniCandidates = new List<(string Source, string Path)>
        {
            ("RUNE", Path.Combine(publicDocs, "Steam", "RUNE", appId, "achievements.ini")),
            ("CODEX", Path.Combine(publicDocs, "Steam", "CODEX", appId, "achievements.ini")),
            ("GSE Fork", Path.Combine(appData, "GSE Saves", appId, "achievements.ini")),
            ("Goldberg SteamEmu", Path.Combine(appData, "Goldberg SteamEmu Saves", appId, "achievements.ini")),
        };

        foreach (var (source, path) in iniCandidates)
        {
            if (File.Exists(path))
            {
                var parsed = ParseSteamEmuAchievementsIni(path);
                if (parsed.Count > 0)
                {
                    return (source, parsed);
                }
            }
        }

        return null;
    }

    private static Dictionary<string, (bool Unlocked, long? UnlockedUnix)>? ParseSteamEmuAchievementsJson(string path)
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

            var result = new Dictionary<string, (bool Unlocked, long? UnlockedUnix)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, state) in map)
            {
                if (string.IsNullOrWhiteSpace(key) || state is null)
                {
                    continue;
                }

                bool unlocked = state.Earned || state.Achieved || state.Unlocked;
                long ts = state.EarnedTime > 0 ? state.EarnedTime : state.UnlockTime;
                result[key] = (unlocked, ts > 0 ? ts : null);
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, (bool Unlocked, long? UnlockedUnix)> ParseSteamEmuAchievementsIni(string path)
    {
        var result = new Dictionary<string, (bool Unlocked, long? UnlockedUnix)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? currentSection = null;
            bool currentUnlocked = false;
            long? currentTime = null;

            void Flush()
            {
                if (!string.IsNullOrWhiteSpace(currentSection)
                    && !currentSection.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase))
                {
                    result[currentSection] = (currentUnlocked, currentTime);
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
                    continue;
                }

                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0 || eq + 1 >= line.Length)
                {
                    continue;
                }

                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();

                if (key.Equals("Achieved", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Unlocked", StringComparison.OrdinalIgnoreCase))
                {
                    currentUnlocked = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
                else if (key.Equals("UnlockTime", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Time", StringComparison.OrdinalIgnoreCase))
                {
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unix) && unix > 0)
                    {
                        currentTime = unix;
                    }
                }
            }

            Flush();
        }
        catch
        {
            // Ignore unreadable INI files.
        }

        return result;
    }

    private static List<AchievementItem>? LoadSchemaFromSteamSettings(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return null;
        }

        var schemaPath = Path.Combine(installDir, "steam_settings", "achievements.json");
        if (!File.Exists(schemaPath))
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
        Dictionary<string, (bool Unlocked, long? UnlockedUnix)> unlocks)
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
                var tmp = cacheFile + ".tmp";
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

        // 1) Fast MD5 hash lookup ONLY for small cartridge ROMs (<= 64 MB) to avoid multi-GB disc hashing.
        var romPath = game.RomPath;
        if (!string.IsNullOrWhiteSpace(romPath) && File.Exists(romPath))
        {
            try
            {
                var fi = new FileInfo(romPath);
                if (fi.Length > 0 && fi.Length <= MaxMd5HashRomBytes)
                {
                    using var stream = File.OpenRead(romPath);
#pragma warning disable CA5351 // RetroAchievements ROM identification API specifically requires MD5 hashes.
                    var hashBytes = await MD5.HashDataAsync(stream).ConfigureAwait(false);
#pragma warning restore CA5351
                    var md5Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();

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
                    var tmp = cachePath + ".tmp";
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
            StoreKind.Mgba => ext switch
            {
                ".gb" => 4,
                ".gbc" => 6,
                _ => 5, // GBA
            },
            StoreKind.RetroArch => ext switch
            {
                ".nes" => 7,
                ".sfc" or ".smc" => 3,
                ".z64" or ".n64" or ".v64" => 2,
                ".gba" => 5,
                ".gbc" => 6,
                ".gb" => 4,
                ".nds" => 18,
                ".md" or ".gen" => 1,
                ".sms" => 11,
                ".pce" => 8,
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
            foreach (var child in node.Children.Values)
            {
                if (child.Children.TryGetValue("bits", out var bitsNode)
                    && child.Ints.TryGetValue("id", out int statId))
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
            Directory.CreateDirectory(AppDataRoot);
            var path = SummaryCachePath;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, AchievementJsonContext.Default.AchievementsSummaryCacheFile));
            File.Move(tmp, path, overwrite: true);
            _summaryCache = data;
            _summaryWriteUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Best-effort cache write.
        }
    }

    private sealed class BinaryVdfNode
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

    private static class BinaryVdfReader
    {
        public static BinaryVdfNode? ParseFile(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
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
