using System.Globalization;
using System.Text.Json;

namespace Exoplanetes.Services;

internal readonly record struct SteamOwnedGame(uint AppId, string Name, long PlaytimeMinutes, long LastPlayedUnix);

/// <summary>
/// Optional: lists the games a Steam account owns via the Steam Web API (IPlayerService/GetOwnedGames),
/// so Exoplanetes can show games that are not installed. Called only during a manual library scan, only
/// when the user turned it on and saved their own key. The key is never logged or shown.
/// </summary>
internal static class SteamOwnedGamesService
{
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    /// <summary>Short, key-free note about the last fetch problem (null when the last fetch worked).</summary>
    public static string? LastProblem { get; private set; }

    public static void SetProblem(string? problem) => LastProblem = problem;

    public static IReadOnlyList<SteamOwnedGame> FetchOwnedGames(string apiKey, ulong steamId64)
    {
        LastProblem = null;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            LastProblem = "No Steam Web API key saved.";
            return [];
        }

        var url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/"
            + "?key=" + Uri.EscapeDataString(apiKey.Trim())
            + "&steamid=" + steamId64.ToString(CultureInfo.InvariantCulture)
            + "&include_appinfo=1&include_played_free_games=1&format=json";

        try
        {
            using var response = SharedHttp.GetAsync(url).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                // 401/403: bad key, or the profile's game details are private.
                LastProblem = string.Format(
                    CultureInfo.InvariantCulture,
                    "Steam Web API answered {0}. Check the key, and that your profile's game details are visible to the key's account.",
                    (int)response.StatusCode);
                return [];
            }

            using var stream = response.Content.ReadAsStream();
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("response", out var body)
                || !body.TryGetProperty("games", out var games)
                || games.ValueKind != JsonValueKind.Array)
            {
                LastProblem = "Steam returned no owned games (is the profile's game list private?).";
                return [];
            }

            var result = new List<SteamOwnedGame>(games.GetArrayLength());
            foreach (var game in games.EnumerateArray())
            {
                if (!game.TryGetProperty("appid", out var idEl) || !idEl.TryGetUInt32(out var appId) || appId == 0)
                {
                    continue;
                }

                var name = game.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;
                long playtime = game.TryGetProperty("playtime_forever", out var ptEl) && ptEl.TryGetInt64(out var pt) ? pt : 0;
                long lastPlayed = game.TryGetProperty("rtime_last_played", out var lpEl) && lpEl.TryGetInt64(out var lp) ? lp : 0;

                result.Add(new SteamOwnedGame(appId, name, playtime, lastPlayed));
            }

            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            // Exception messages could echo the request; report only the kind of failure.
            LastProblem = ex is TaskCanceledException
                ? "Steam Web API timed out."
                : "Could not reach the Steam Web API.";
            return [];
        }
    }
}
