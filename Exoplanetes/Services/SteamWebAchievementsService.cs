using System.Globalization;
using System.Net;
using System.Text.Json;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Optional Steam Web fallback for achievements. Used only during a manual library scan, only when a
/// Steam Web API key is saved, and only for games with nothing unlocked locally. Each game is asked
/// about once: the answer is saved to %APPDATA%\Exoplanetes\steam_web_achievements\&lt;appId&gt;.json and
/// read from there afterwards, with no further network requests. The key is never logged or shown.
/// </summary>
internal static class SteamWebAchievementsService
{
    public const string SourceName = "Steam Web";

    private const int MaxConcurrentRequests = 4;

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>Short, key-free note about the last scan's problem (null when it worked or did not run).</summary>
    public static string? LastProblem { get; private set; }

    private static string CacheDir => DataPaths.Roaming("steam_web_achievements");

    private static string CachePath(string appId) => Path.Combine(CacheDir, appId + ".json");

    public static bool HasCached(string appId) => IsValidAppId(appId) && File.Exists(CachePath(appId));

    /// <summary>The saved result for one game, or null when the game was never fetched or has no achievements.</summary>
    public static GameAchievementSnapshot? ReadCached(string? appId)
    {
        if (!IsValidAppId(appId))
        {
            return null;
        }

        var path = CachePath(appId!);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize(File.ReadAllText(path), AchievementJsonContext.Default.GameAchievementSnapshot);
            return snapshot is { Items.Count: > 0 } ? snapshot : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Fetches and saves results for the given app ids that have never been fetched. Runs synchronously
    /// (called from the library scan). Stops early on a bad key, a private profile or rate limiting.
    /// </summary>
    public static void FetchMissing(IReadOnlyCollection<string> appIds, string apiKey, ulong steamId64)
    {
        LastProblem = null;
        var pending = appIds.Where(IsValidAppId).Distinct(StringComparer.Ordinal).Where(id => !HasCached(id)).ToList();
        if (pending.Count == 0 || string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        string? problem = null;

        try
        {
            Parallel.ForEachAsync(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentRequests, CancellationToken = stop.Token },
                async (appId, token) =>
                {
                    var outcome = await FetchOneAsync(appId, apiKey.Trim(), steamId64, token).ConfigureAwait(false);
                    if (outcome is { } stopReason)
                    {
                        problem ??= stopReason;
                        await stop.CancelAsync().ConfigureAwait(false);
                    }
                }).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Stopped early; the reason is in problem.
        }

        LastProblem = problem;
    }

    /// <summary>Returns a reason when the whole run should stop, otherwise null.</summary>
    private static async Task<string?> FetchOneAsync(string appId, string apiKey, ulong steamId64, CancellationToken token)
    {
        var url = "https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v1/"
            + "?key=" + Uri.EscapeDataString(apiKey)
            + "&steamid=" + steamId64.ToString(CultureInfo.InvariantCulture)
            + "&appid=" + appId
            + "&l=english&format=json";

        try
        {
            using var response = await SharedHttp.GetAsync(url, token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Unauthorized)
            {
                return "Steam Web achievements: the saved Steam Web API key was rejected.";
            }

            if (response.StatusCode is HttpStatusCode.TooManyRequests)
            {
                return "Steam Web achievements: Steam is rate limiting requests, try the scan again later.";
            }

            var parsed = ParsePlayerAchievements(body, out var error);
            if (parsed is not null)
            {
                Save(appId, parsed);
                return null;
            }

            if (error is not null && error.Contains("not public", StringComparison.OrdinalIgnoreCase))
            {
                return "Steam Web achievements: your Steam profile's game details are private.";
            }

            if (response.StatusCode is HttpStatusCode.Forbidden)
            {
                return "Steam Web achievements: Steam refused the request (check the key and that game details are public).";
            }

            if (error is not null && error.Contains("no stats", StringComparison.OrdinalIgnoreCase))
            {
                // The game has no achievements: remember that so it is not asked again.
                Save(appId, new GameAchievementSnapshot { Source = SourceName });
            }

            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // One unreachable game should not stop the rest; it is retried on the next scan.
            return null;
        }
    }

    /// <summary>
    /// Parses ISteamUserStats/GetPlayerAchievements JSON. Returns null (with Steam's error text, if any)
    /// when the answer has no achievement list.
    /// </summary>
    internal static GameAchievementSnapshot? ParsePlayerAchievements(string json, out string? error)
    {
        error = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("playerstats", out var stats))
            {
                return null;
            }

            if (stats.TryGetProperty("error", out var errorEl) && errorEl.ValueKind == JsonValueKind.String)
            {
                error = errorEl.GetString();
            }

            if (!stats.TryGetProperty("achievements", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var items = new List<AchievementItem>(list.GetArrayLength());
            foreach (var el in list.EnumerateArray())
            {
                var id = el.TryGetProperty("apiname", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                bool unlocked = el.TryGetProperty("achieved", out var achEl) && achEl.TryGetInt32(out int ach) && ach != 0;
                long unlockTime = el.TryGetProperty("unlocktime", out var tEl) && tEl.TryGetInt64(out long t) ? t : 0;
                var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var desc = el.TryGetProperty("description", out var dEl) ? dEl.GetString() : null;

                items.Add(new AchievementItem
                {
                    Id = id.Trim(),
                    Name = string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(),
                    Description = desc?.Trim() ?? string.Empty,
                    Unlocked = unlocked,
                    UnlockedUnix = unlocked && unlockTime > 0 ? unlockTime : null,
                });
            }

            return new GameAchievementSnapshot
            {
                Source = SourceName,
                UnlockedCount = items.Count(i => i.Unlocked),
                TotalCount = items.Count,
                Items = items,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Save(string appId, GameAchievementSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var path = CachePath(appId);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, AchievementJsonContext.Default.GameAchievementSnapshot));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // A failed write only means the game is asked again on the next scan.
        }
    }

    private static bool IsValidAppId(string? appId) =>
        !string.IsNullOrWhiteSpace(appId)
        && uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
        && id > 0;
}
