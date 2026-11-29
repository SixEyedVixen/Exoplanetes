using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Exoplanetes.Services;

/// <summary>
/// Opt-in global achievement unlock percentages from Steam's public, keyless
/// ISteamUserStats/GetGlobalAchievementPercentagesForApp endpoint.
/// Only queried when a live alert is about to be sent, cached on disk for 7 days per app
/// (%APPDATA%\Exoplanetes\rarity_cache\&lt;appId&gt;.json) and in memory while running.
/// </summary>
internal static class SteamRarityService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(30);

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    private static readonly ConcurrentDictionary<string, (DateTimeOffset FetchedUtc, Dictionary<string, double> Map)> Memory =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, DateTimeOffset> RecentFailures =
        new(StringComparer.OrdinalIgnoreCase);

    private static string CacheRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "rarity_cache");

    /// <summary>
    /// Returns the global unlock percentage for one achievement, or null when unknown.
    /// Never throws; any network or parse error yields null so the alert still goes out.
    /// </summary>
    public static async Task<double?> TryGetRarityAsync(string? appId, string achievementId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(appId)
            || string.IsNullOrWhiteSpace(achievementId)
            || !uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        var map = await GetMapAsync(appId, cancellationToken).ConfigureAwait(false);
        return map is not null && map.TryGetValue(achievementId, out var pct) ? pct : null;
    }

    private static async Task<Dictionary<string, double>?> GetMapAsync(string appId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (Memory.TryGetValue(appId, out var mem) && now - mem.FetchedUtc < CacheLifetime)
        {
            return mem.Map;
        }

        var cacheFile = Path.Combine(CacheRoot, appId + ".json");
        try
        {
            if (File.Exists(cacheFile) && now - File.GetLastWriteTimeUtc(cacheFile) < CacheLifetime)
            {
                var cached = ParsePercentages(await File.ReadAllBytesAsync(cacheFile, cancellationToken).ConfigureAwait(false));
                if (cached is not null)
                {
                    Memory[appId] = (new DateTimeOffset(File.GetLastWriteTimeUtc(cacheFile), TimeSpan.Zero), cached);
                    return cached;
                }
            }
        }
        catch
        {
            // Corrupt or locked cache file; fall through to a fresh fetch.
        }

        if (RecentFailures.TryGetValue(appId, out var failedAt) && now - failedAt < FailureBackoff)
        {
            return mem.Map;
        }

        try
        {
            var url = "https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v0002/?gameid="
                + Uri.EscapeDataString(appId);
            var bytes = await SharedHttp.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
            var fresh = ParsePercentages(bytes);
            if (fresh is null)
            {
                RecentFailures[appId] = now;
                return mem.Map;
            }

            Memory[appId] = (now, fresh);
            RecentFailures.TryRemove(appId, out _);

            try
            {
                Directory.CreateDirectory(CacheRoot);
                await File.WriteAllBytesAsync(cacheFile, bytes, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Cache write failures are harmless.
            }

            return fresh;
        }
        catch
        {
            RecentFailures[appId] = now;
            return mem.Map;
        }
    }

    /// <summary>
    /// Parses {"achievementpercentages":{"achievements":[{"name":"ID","percent":12.3}]}}.
    /// Steam has returned "percent" both as a number and as a string, so both are accepted.
    /// </summary>
    internal static Dictionary<string, double>? ParsePercentages(byte[] utf8Json)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8Json);
            if (!doc.RootElement.TryGetProperty("achievementpercentages", out var root)
                || !root.TryGetProperty("achievements", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var map = new Dictionary<string, double>(list.GetArrayLength(), StringComparer.OrdinalIgnoreCase);
            foreach (var entry in list.EnumerateArray())
            {
                if (!entry.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = nameEl.GetString();
                if (string.IsNullOrWhiteSpace(name) || !entry.TryGetProperty("percent", out var pctEl))
                {
                    continue;
                }

                double pct;
                if (pctEl.ValueKind == JsonValueKind.Number)
                {
                    pct = pctEl.GetDouble();
                }
                else if (pctEl.ValueKind != JsonValueKind.String
                    || !double.TryParse(pctEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
                {
                    continue;
                }

                map[name] = Math.Clamp(pct, 0.0, 100.0);
            }

            return map.Count > 0 ? map : null;
        }
        catch
        {
            return null;
        }
    }
}
