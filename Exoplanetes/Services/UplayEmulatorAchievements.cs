using System.Globalization;
using System.Text.Json;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Ubisoft games running on a Goldberg-based Uplay emulator (upc_r2.ini / uplay_r2.ini / uplay_r1.ini next to the
/// loader DLL, as in voices38 builds). With "Achievements = 1" in the ini, the emulator writes Goldberg-style
/// achievements.json files under %APPDATA%\Goldberg UplayEmu Saves\&lt;Ubisoft app id&gt;\ (or a folder the ini names).
/// Keys are "&lt;AchKeyPrefix&gt;&lt;number&gt;"; names come from achievements_schema.json beside the ini when present,
/// otherwise from the Steam version's achievement list, matched by the number each key ends in.
/// Everything here is read on demand; nothing is kept in memory.
/// </summary>
internal static class UplayEmulatorAchievements
{
    public const string SourceName = "Uplay Emulator";

    private static readonly string[] IniNames = ["upc_r2.ini", "uplay_r2.ini", "uplay_r1.ini"];

    internal sealed record Config(
        string IniPath,
        string? GameId,
        string? KeyPrefix,
        bool AchievementsOn,
        IReadOnlyList<string> SaveBases,
        string? AchievementDir);

    internal sealed record Result(
        Dictionary<string, AchievementUnlockState> Unlocks,
        List<AchievementItem>? Schema,
        string? FilePath);

    /// <summary>Global folders the emulator saves to by default (watched live when they exist).</summary>
    public static IEnumerable<string> DefaultSaveRoots()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Path.Combine(appData, "Goldberg UplayEmu Saves");
        yield return Path.Combine(appData, "R1 UplayEmu Saves");
    }

    /// <summary>Finds the emulator ini in the game folder or one folder below it.</summary>
    public static Config? FindConfig(string? installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
        {
            return null;
        }

        var dirs = new List<string> { installDir };
        try
        {
            dirs.AddRange(Directory.GetDirectories(installDir));
        }
        catch
        {
            // Ignore unreadable folders.
        }

        foreach (var dir in dirs)
        {
            foreach (var name in IniNames)
            {
                var ini = Path.Combine(dir, name);
                if (File.Exists(ini))
                {
                    return ReadConfig(ini);
                }
            }
        }

        return null;
    }

    internal static Config? ReadConfig(string iniPath)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? section = null;
            foreach (var raw in File.ReadLines(iniPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1].Trim();
                    continue;
                }

                if (section is not null && !section.Equals("Settings", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    values[line[..eq].Trim()] = line[(eq + 1)..].Trim().Trim('"');
                }
            }
        }
        catch
        {
            return null;
        }

        var iniDir = Path.GetDirectoryName(iniPath) ?? string.Empty;
        string? Local(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(iniDir, value));
            }
            catch
            {
                return null;
            }
        }

        string? Get(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

        var bases = new List<string>();
        switch (Get("SaveType"))
        {
            case "1":
                if (Local(Get("SavePath") ?? "SAVE_GAMES") is { } p1)
                {
                    bases.Add(p1);
                }

                break;
            case "2":
                if (Local(Get("SavePath")) is { } p2)
                {
                    bases.Add(p2);
                }

                break;
        }

        bases.AddRange(DefaultSaveRoots());

        var gameId = Get("GameId");
        if (gameId is not null && !gameId.All(char.IsAsciiDigit))
        {
            gameId = null;
        }

        bool on = int.TryParse(Get("Achievements"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0;
        var achDir = Get("AchSaveType") == "1" ? Local(Get("AchSavePath")) : null;

        return new Config(iniPath, gameId, Get("AchKeyPrefix"), on, bases, achDir);
    }

    /// <summary>Every achievements.json this emulator could have written for the game.</summary>
    internal static List<string> CandidateFiles(Config config)
    {
        var files = new List<string>();
        if (config.AchievementDir is not null)
        {
            files.Add(Path.Combine(config.AchievementDir, "achievements.json"));
        }

        foreach (var root in config.SaveBases)
        {
            if (config.GameId is not null)
            {
                files.Add(Path.Combine(root, config.GameId, "achievements.json"));
                continue;
            }

            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root).Take(256))
                {
                    if (Path.GetFileName(dir).All(char.IsAsciiDigit))
                    {
                        files.Add(Path.Combine(dir, "achievements.json"));
                    }
                }
            }
            catch
            {
                // Ignore unreadable folders.
            }
        }

        return files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The game's unlocks. Without a GameId in the ini, a save folder is used only when its keys start with
    /// AchKeyPrefix, its keys match achievements_schema.json, or it is the only one there.
    /// </summary>
    public static Result? Load(string? installDir)
    {
        var config = FindConfig(installDir);
        if (config is null)
        {
            return null;
        }

        var schema = LoadSchemaFile(Path.GetDirectoryName(config.IniPath)!);
        var files = CandidateFiles(config);
        string? chosen = null;
        Dictionary<string, AchievementUnlockState>? unlocks = null;

        if (config.GameId is not null || config.AchievementDir is not null || files.Count == 1)
        {
            chosen = files.FirstOrDefault();
            unlocks = chosen is null ? null : AchievementService.ParseUnlockFile(chosen);
        }
        else
        {
            foreach (var file in files)
            {
                var parsed = AchievementService.ParseUnlockFile(file);
                if (parsed is not { Count: > 0 })
                {
                    continue;
                }

                bool prefixMatch = !string.IsNullOrEmpty(config.KeyPrefix)
                    && parsed.Keys.All(k => k.StartsWith(config.KeyPrefix, StringComparison.OrdinalIgnoreCase));
                bool schemaMatch = schema is { Count: > 0 }
                    && parsed.Keys.All(k => schema.Any(s => s.Id.Equals(k, StringComparison.OrdinalIgnoreCase)));
                if (prefixMatch || schemaMatch)
                {
                    chosen = file;
                    unlocks = parsed;
                    break;
                }
            }
        }

        return new Result(
            unlocks ?? new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase),
            schema,
            chosen);
    }

    /// <summary>achievements_schema.json beside the ini: { "&lt;key&gt;": { "displayName": ..., "description": ... } }.</summary>
    internal static List<AchievementItem>? LoadSchemaFile(string dir)
    {
        var path = Path.Combine(dir, "achievements_schema.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var items = new List<AchievementItem>();
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    items.Add(ItemFrom(prop.Name, prop.Value));
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var id = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        items.Add(ItemFrom(id, el));
                    }
                }
            }

            return items.Count > 0 ? items : null;
        }
        catch
        {
            return null;
        }
    }

    private static AchievementItem ItemFrom(string id, JsonElement el)
    {
        static string? Text(JsonElement parent, string name)
        {
            if (!parent.TryGetProperty(name, out var v))
            {
                return null;
            }

            if (v.ValueKind == JsonValueKind.String)
            {
                return v.GetString();
            }

            // Localized object: prefer english, else the first string.
            if (v.ValueKind == JsonValueKind.Object)
            {
                if (v.TryGetProperty("english", out var en) && en.ValueKind == JsonValueKind.String)
                {
                    return en.GetString();
                }

                foreach (var p in v.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        return p.Value.GetString();
                    }
                }
            }

            return null;
        }

        string? name = el.ValueKind == JsonValueKind.Object ? Text(el, "displayName") : null;
        string? desc = el.ValueKind == JsonValueKind.Object ? Text(el, "description") : null;
        bool hidden = el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty("hidden", out var h)
            && (h.ValueKind == JsonValueKind.True || (h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out int hv) && hv != 0));

        return new AchievementItem
        {
            Id = id.Trim(),
            Name = string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(),
            Description = desc?.Trim() ?? string.Empty,
            Hidden = hidden,
        };
    }

    /// <summary>The number a key ends in ("ACH_12" -> 12), or null.</summary>
    internal static int? TrailingNumber(string key)
    {
        int end = key.Length;
        int start = end;
        while (start > 0 && char.IsAsciiDigit(key[start - 1]))
        {
            start--;
        }

        return start < end && int.TryParse(key.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n
            : null;
    }

    /// <summary>
    /// Re-keys emulator unlocks to the Steam achievement ids by the number both end in. Returns null when the
    /// Steam ids carry no numbers or nothing matches, so the caller keeps the emulator's own keys.
    /// </summary>
    internal static Dictionary<string, AchievementUnlockState>? MapToSteamIds(
        IReadOnlyDictionary<string, AchievementUnlockState> unlocks,
        IReadOnlyList<AchievementItem> steamSchema)
    {
        var byNumber = new Dictionary<int, string>();
        foreach (var item in steamSchema)
        {
            if (TrailingNumber(item.Id) is { } n)
            {
                byNumber.TryAdd(n, item.Id);
            }
        }

        if (byNumber.Count == 0)
        {
            return null;
        }

        var mapped = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, state) in unlocks)
        {
            if (TrailingNumber(key) is not { } n || !byNumber.TryGetValue(n, out var steamId))
            {
                return null;
            }

            mapped[steamId] = state;
        }

        return mapped;
    }
}
