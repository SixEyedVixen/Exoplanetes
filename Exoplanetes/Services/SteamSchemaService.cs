using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Steam achievement names for games with no local list, and Steam app ids for games added by hand.
/// Both run only during a manual library scan, at most once per game: answers (including "nothing found")
/// are saved under %APPDATA%\Exoplanetes and read from disk afterwards. Nothing is kept in memory.
/// <list type="bullet">
/// <item>Names: with a Steam Web API key, ISteamUserStats/GetSchemaForGame; without one, Steam's public
/// IPlayerService/GetGameAchievements, then the public global achievements page matched to the keyless
/// global percentages list.</item>
/// <item>App ids: Steam's public store search, accepted only on an exact title match.</item>
/// </list>
/// </summary>
internal static partial class SteamSchemaService
{
    private const int MaxConcurrentRequests = 4;

    private static readonly HttpClient SharedHttp = CreateClient();

    private static readonly Lock AppIdLock = new();

    private static string SchemaDir => DataPaths.Roaming("steam_schema");

    private static string AppIdCachePath => DataPaths.Roaming("steam_appid_lookup.json");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Exoplanetes");
        return client;
    }

    // ---------- Achievement names ----------

    public static bool HasCachedSchema(string appId) => File.Exists(Path.Combine(SchemaDir, appId + ".json"));

    /// <summary>The saved Steam achievement list for an app, or null.</summary>
    public static List<AchievementItem>? ReadCachedSchema(string? appId)
    {
        if (!IsValidAppId(appId))
        {
            return null;
        }

        var path = Path.Combine(SchemaDir, appId + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize(File.ReadAllText(path), AchievementJsonContext.Default.GameAchievementSnapshot);
            return snapshot is { Items.Count: > 0 } ? snapshot.Items : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Fetches and saves achievement lists for apps never asked about. Synchronous (library scan).</summary>
    public static void FetchMissingSchemas(IReadOnlyCollection<string> appIds, string? apiKey)
    {
        var pending = appIds.Where(IsValidAppId).Distinct(StringComparer.Ordinal).Where(id => !HasCachedSchema(id)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        try
        {
            Parallel.ForEachAsync(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentRequests },
                async (appId, token) =>
                {
                    var (items, definitive) = await FetchSchemaAsync(appId, apiKey, token).ConfigureAwait(false);
                    if (items is { Count: > 0 } || definitive)
                    {
                        SaveSchema(appId, items ?? []);
                    }
                }).GetAwaiter().GetResult();
        }
        catch
        {
            // Network trouble: the missing ones are tried again on the next scan.
        }
    }

    /// <summary>Returns the list, and whether an empty answer is final (the app has no achievements).</summary>
    private static async Task<(List<AchievementItem>? Items, bool Definitive)> FetchSchemaAsync(
        string appId,
        string? apiKey,
        CancellationToken token)
    {
        bool anyAnswer = false;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var body = await GetStringAsync(
                "https://api.steampowered.com/ISteamUserStats/GetSchemaForGame/v2/?key=" + Uri.EscapeDataString(apiKey.Trim())
                + "&appid=" + appId + "&l=english&format=json",
                token).ConfigureAwait(false);
            if (body is not null)
            {
                anyAnswer = true;
                var items = ParseSchemaForGame(body);
                if (items is { Count: > 0 })
                {
                    return (items, true);
                }
            }
        }

        var gameAchievements = await GetStringAsync(
            "https://api.steampowered.com/IPlayerService/GetGameAchievements/v1/?appid=" + appId + "&language=english&format=json",
            token).ConfigureAwait(false);
        if (gameAchievements is not null)
        {
            anyAnswer = true;
            var items = ParseGameAchievements(gameAchievements);
            if (items is { Count: > 0 })
            {
                return (items, true);
            }
        }

        var percents = await GetStringAsync(
            "https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid=" + appId + "&format=json",
            token).ConfigureAwait(false);
        var page = await GetStringAsync(
            "https://steamcommunity.com/stats/" + appId + "/achievements/?l=english",
            token).ConfigureAwait(false);
        if (percents is not null)
        {
            var names = ParseGlobalPercentages(percents);
            if (names.Count > 0)
            {
                var rows = page is null ? [] : ParseCommunityPage(page);
                return (MatchPageToPercentages(names, rows), true);
            }

            anyAnswer = true;
        }

        // Answers came back but none had achievements: the app has none.
        return (null, anyAnswer && percents is not null);
    }

    private static async Task<string?> GetStringAsync(string url, CancellationToken token)
    {
        try
        {
            using var response = await SharedHttp.GetAsync(url, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                || (int)response.StatusCode >= 500)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    internal static List<AchievementItem>? ParseSchemaForGame(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("game", out var game)
                || !game.TryGetProperty("availableGameStats", out var stats)
                || !stats.TryGetProperty("achievements", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var items = new List<AchievementItem>();
            foreach (var el in list.EnumerateArray())
            {
                var id = Str(el, "name");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                items.Add(new AchievementItem
                {
                    Id = id.Trim(),
                    Name = Str(el, "displayName")?.Trim() is { Length: > 0 } n ? n : id.Trim(),
                    Description = Str(el, "description")?.Trim() ?? string.Empty,
                    Hidden = IsTruthy(el, "hidden"),
                });
            }

            return items;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static List<AchievementItem>? ParseGameAchievements(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.TryGetProperty("response", out var response) ? response : doc.RootElement;
            if (!root.TryGetProperty("achievements", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var items = new List<AchievementItem>();
            foreach (var el in list.EnumerateArray())
            {
                var id = Str(el, "internal_name");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                items.Add(new AchievementItem
                {
                    Id = id.Trim(),
                    Name = Str(el, "localized_name")?.Trim() is { Length: > 0 } n ? n : id.Trim(),
                    Description = Str(el, "localized_desc")?.Trim() ?? string.Empty,
                    Hidden = IsTruthy(el, "hidden"),
                });
            }

            return items;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Achievement api names with their global unlock percentage.</summary>
    internal static List<(string Name, double Percent)> ParseGlobalPercentages(string json)
    {
        var result = new List<(string, double)>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("achievementpercentages", out var root)
                || !root.TryGetProperty("achievements", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var el in list.EnumerateArray())
            {
                var name = Str(el, "name");
                if (string.IsNullOrWhiteSpace(name) || !el.TryGetProperty("percent", out var p))
                {
                    continue;
                }

                double percent = p.ValueKind == JsonValueKind.Number
                    ? p.GetDouble()
                    : double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
                result.Add((name.Trim(), percent));
            }
        }
        catch (JsonException)
        {
        }

        return result;
    }

    [GeneratedRegex(@"<div class=""achievePercent"">\s*([\d.]+)\s*%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PagePercentRegex();

    [GeneratedRegex(@"<h3[^>]*>([\s\S]*?)</h3>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageTitleRegex();

    [GeneratedRegex(@"<h5[^>]*>([\s\S]*?)</h5>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageDescRegex();

    [GeneratedRegex(@"<div class=""achieveRow\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageRowRegex();

    /// <summary>Rows of steamcommunity.com/stats/&lt;appid&gt;/achievements: title, description and global percent.</summary>
    internal static List<(string Title, string Description, double Percent)> ParseCommunityPage(string html)
    {
        var rows = new List<(string, string, double)>();
        var starts = PageRowRegex().Matches(html).Select(m => m.Index).ToList();
        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1] : Math.Min(html.Length, starts[i] + 5000);
            var chunk = html[starts[i]..end];
            var title = PageTitleRegex().Match(chunk);
            if (!title.Success)
            {
                continue;
            }

            var desc = PageDescRegex().Match(chunk);
            var pct = PagePercentRegex().Match(chunk);
            double percent = pct.Success && double.TryParse(pct.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : -1;
            rows.Add((Decode(title.Groups[1].Value), desc.Success ? Decode(desc.Groups[1].Value) : string.Empty, percent));
        }

        return rows;
    }

    /// <summary>
    /// The global page has names but no api names; the percentages list has api names but no names. Both are sorted
    /// by unlock percentage, so they are paired in that order, each pair checked to share its percentage. When they
    /// don't line up, only the api names are kept.
    /// </summary>
    internal static List<AchievementItem> MatchPageToPercentages(
        List<(string Name, double Percent)> percents,
        List<(string Title, string Description, double Percent)> rows)
    {
        var sorted = percents.OrderByDescending(p => p.Percent).ToList();
        var pageSorted = rows.OrderByDescending(r => r.Percent).ToList();
        bool aligned = pageSorted.Count == sorted.Count
            && sorted.Zip(pageSorted).All(pair => pair.Second.Percent < 0 || Math.Abs(pair.First.Percent - pair.Second.Percent) < 0.15);

        var items = new List<AchievementItem>(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
        {
            items.Add(new AchievementItem
            {
                Id = sorted[i].Name,
                Name = aligned ? pageSorted[i].Title : sorted[i].Name,
                Description = aligned ? pageSorted[i].Description : string.Empty,
                RarityPercent = sorted[i].Percent,
            });
        }

        return items;
    }

    private static void SaveSchema(string appId, List<AchievementItem> items)
    {
        try
        {
            Directory.CreateDirectory(SchemaDir);
            var path = Path.Combine(SchemaDir, appId + ".json");
            var snapshot = new GameAchievementSnapshot { Source = "Steam", TotalCount = items.Count, Items = items };
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(snapshot, AchievementJsonContext.Default.GameAchievementSnapshot));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch
        {
            // Asked again on the next scan.
        }
    }

    // ---------- App ids for games added by hand ----------

    /// <summary>The Steam app id found earlier for one of these titles, if any.</summary>
    public static string? ReadDetectedAppId(IEnumerable<string?> titles)
    {
        var cache = ReadAppIdCache();
        foreach (var title in titles)
        {
            var key = NormalizeTitle(title);
            if (key.Length > 0 && cache.TryGetValue(key, out var id) && IsValidAppId(id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// Looks up titles never asked about on Steam's public store search, keeping only exact title matches.
    /// Misses are remembered too, so each title is asked once.
    /// </summary>
    public static void DetectMissingAppIds(IReadOnlyCollection<string> titles)
    {
        var cache = ReadAppIdCache();
        var pending = titles.Select(NormalizeTitle).Where(t => t.Length > 2 && !cache.ContainsKey(t)).Distinct().ToList();
        var originals = titles.GroupBy(NormalizeTitle).ToDictionary(g => g.Key, g => g.First());
        if (pending.Count == 0)
        {
            return;
        }

        var found = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        try
        {
            Parallel.ForEachAsync(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentRequests },
                async (key, token) =>
                {
                    var body = await GetStringAsync(
                        "https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=" + Uri.EscapeDataString(originals[key]),
                        token).ConfigureAwait(false);
                    if (body is null)
                    {
                        return;
                    }

                    found[key] = MatchStoreSearch(body, key) ?? string.Empty;
                }).GetAwaiter().GetResult();
        }
        catch
        {
            // Unanswered titles are asked again on the next scan.
        }

        if (found.IsEmpty)
        {
            return;
        }

        lock (AppIdLock)
        {
            var latest = ReadAppIdCache();
            foreach (var (key, id) in found)
            {
                latest[key] = id;
            }

            try
            {
                Directory.CreateDirectory(DataPaths.RoamingDir);
                File.WriteAllText(AppIdCachePath + ".tmp", JsonSerializer.Serialize(latest, SteamSchemaJsonContext.Default.DictionaryStringString));
                File.Move(AppIdCachePath + ".tmp", AppIdCachePath, overwrite: true);
            }
            catch
            {
                // Asked again on the next scan.
            }
        }
    }

    /// <summary>The app id of the store search result whose name matches the title exactly (ignoring punctuation).</summary>
    internal static string? MatchStoreSearch(string json, string normalizedTitle)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (NormalizeTitle(Str(item, "name")) == normalizedTitle
                    && item.TryGetProperty("id", out var idEl)
                    && idEl.TryGetUInt32(out uint id)
                    && id > 0)
                {
                    return id.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>Lower-case letters and digits only ("Assassin's Creed® IV" -> "assassinscreediv").</summary>
    internal static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static Dictionary<string, string> ReadAppIdCache()
    {
        try
        {
            if (File.Exists(AppIdCachePath))
            {
                return JsonSerializer.Deserialize(File.ReadAllText(AppIdCachePath), SteamSchemaJsonContext.Default.DictionaryStringString)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
        catch
        {
            // Corrupt cache: start over.
        }

        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // ---------- helpers ----------

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool IsTruthy(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v)
        && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n != 0));

    private static string Decode(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", string.Empty)).Trim();

    private static bool IsValidAppId(string? appId) =>
        !string.IsNullOrWhiteSpace(appId)
        && uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
        && id > 0;
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class SteamSchemaJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
