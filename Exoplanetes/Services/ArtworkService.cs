using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal sealed record ArtworkAsset(string Kind, string Label, string FilePath);

internal sealed class TwitchTokenResponseDto
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }
}

internal sealed class IgdbImageDto
{
    [JsonPropertyName("image_id")]
    public string? ImageId { get; set; }
}

internal sealed class IgdbGameDto
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("cover")]
    public IgdbImageDto? Cover { get; set; }

    [JsonPropertyName("artworks")]
    public List<IgdbImageDto>? Artworks { get; set; }

    [JsonPropertyName("screenshots")]
    public List<IgdbImageDto>? Screenshots { get; set; }
}

[JsonSerializable(typeof(TwitchTokenResponseDto))]
[JsonSerializable(typeof(List<IgdbGameDto>))]
internal sealed partial class IgdbJsonContext : JsonSerializerContext;

/// <summary>
/// Discovers local multi-art assets (covers, heroes, logos, emulator boxart, local screenshots)
/// and optionally fetches compact artwork from IGDB API v4 when the user toggles IGDB ON.
/// Zero images are held in RAM; only disk file paths under %APPDATA%\Exoplanetes\art_cache\ are stored.
/// </summary>
internal static class ArtworkService
{
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly Lock TokenLock = new();
    private static string? _cachedAccessToken;
    private static string? _cachedTokenClientId;
    private static DateTimeOffset _tokenExpiresUtc = DateTimeOffset.MinValue;

    public static string ArtCacheRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "art_cache");

    public static string GetGameArtCacheDir(string historyKey)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(historyKey.ToLowerInvariant()));
        var hashHex = Convert.ToHexString(hashBytes)[..16].ToLowerInvariant();
        return Path.Combine(ArtCacheRoot, hashHex);
    }

    /// <summary>
    /// Best local cover image for a live-alerts achievement card: cached IGDB box cover, then Steam's
    /// vertical library cover, then the game's hero banner. File-existence checks only; no network.
    /// </summary>
    public static string? ResolveAlertCoverPath(GameEntry? game, string? steamAppId)
    {
        static string? FirstExisting(params string?[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        try
        {
            string? igdbCover = game is null ? null : Path.Combine(GetGameArtCacheDir(game.HistoryKey), "igdb_cover.jpg");

            var steamId = !string.IsNullOrWhiteSpace(steamAppId)
                ? steamAppId
                : game?.Store == StoreKind.Steam ? game.SourceId : game?.SteamAppIdOverride;
            string? steamFlat = null;
            string? steamSub = null;
            if (!string.IsNullOrWhiteSpace(steamId))
            {
                var steamRoot = GameUtilitiesService.FindSteamRoot();
                if (!string.IsNullOrEmpty(steamRoot))
                {
                    var cacheDir = Path.Combine(steamRoot, "appcache", "librarycache");
                    steamFlat = Path.Combine(cacheDir, $"{steamId}_library_600x900.jpg");
                    steamSub = Path.Combine(cacheDir, steamId, "library_600x900.jpg");
                }
            }

            return FirstExisting(igdbCover, steamSub, steamFlat, game?.HeroPath);
        }
        catch
        {
            return null;
        }
    }

    public static void OpenArtCacheFolder()
    {
        try
        {
            Directory.CreateDirectory(ArtCacheRoot);
            Process.Start(new ProcessStartInfo
            {
                FileName = ArtCacheRoot,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Ignore shell errors.
        }
    }

    /// <summary>
    /// Applies cached IGDB cover/hero paths when IGDB artwork enrichment is toggled ON,
    /// without touching the network or holding bitmaps in RAM.
    /// </summary>
    public static GameEntry ApplyCachedIgdbArtwork(GameEntry game, bool igdbEnabled)
    {
        if (!igdbEnabled)
        {
            return game;
        }

        var dir = GetGameArtCacheDir(game.HistoryKey);
        if (!Directory.Exists(dir))
        {
            return game;
        }

        var coverPath = Path.Combine(dir, "igdb_cover.jpg");
        var heroPath = Path.Combine(dir, "igdb_hero.jpg");

        var effectiveIcon = game.IconPath;
        if ((string.IsNullOrEmpty(effectiveIcon) || effectiveIcon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            && File.Exists(coverPath))
        {
            effectiveIcon = coverPath;
        }

        // Prefer IGDB wide artwork over a missing hero or one that is only a portrait/low-res fallback
        // (Steam's 600x900 capsule or small header, an .exe icon).
        var effectiveHero = game.HeroPath;
        if (string.IsNullOrEmpty(effectiveHero) || !File.Exists(effectiveHero) || IsWeakHero(effectiveHero))
        {
            var igdbHero = FirstExisting(
                heroPath,
                Path.Combine(dir, "igdb_art_1.jpg"),
                Path.Combine(dir, "igdb_shot_1.jpg"));
            if (igdbHero is not null)
            {
                effectiveHero = igdbHero;
            }
        }

        if (effectiveIcon == game.IconPath && effectiveHero == game.HeroPath)
        {
            return game;
        }

        return game with
        {
            IconPath = effectiveIcon,
            HeroPath = effectiveHero,
        };
    }

    private static bool IsWeakHero(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("library_600x900.jpg", StringComparison.OrdinalIgnoreCase)
            || name.Equals("header.jpg", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_library_600x900.jpg", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FirstExisting(params string[] paths)
    {
        foreach (var p in paths)
        {
            if (File.Exists(p))
            {
                return p;
            }
        }
        return null;
    }

    /// <summary>
    /// Cached IGDB images for the details pane: the box cover, then artworks, then screenshots.
    /// Only checks file existence; nothing touches the network.
    /// </summary>
    public static (string? Cover, IReadOnlyList<string> Gallery) GetCachedIgdbImages(GameEntry game)
    {
        var dir = GetGameArtCacheDir(game.HistoryKey);
        if (!Directory.Exists(dir))
        {
            return (null, []);
        }

        var gallery = new List<string>(8);
        foreach (var prefix in new[] { "igdb_art_", "igdb_shot_" })
        {
            for (int i = 1; i <= 4; i++)
            {
                var file = Path.Combine(dir, $"{prefix}{i}.jpg");
                if (File.Exists(file))
                {
                    gallery.Add(file);
                }
            }
        }

        var cover = Path.Combine(dir, "igdb_cover.jpg");
        return (File.Exists(cover) ? cover : null, gallery);
    }

    /// <summary>
    /// Lazily enumerates all local artwork and cached IGDB images for a single game (loaded only when opening ArtworkGalleryPage).
    /// </summary>
    public static IReadOnlyList<ArtworkAsset> DiscoverGameArtwork(GameEntry game, bool includeIgdbCache)
    {
        var assets = new List<ArtworkAsset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string kind, string label, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)
                || !File.Exists(path)
                || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !seen.Add(path))
            {
                return;
            }
            assets.Add(new ArtworkAsset(kind, label, path));
        }

        // 1) Active Icon & Hero
        TryAdd("Active", "Current Game Icon / Cover", game.IconPath);
        TryAdd("Active", "Current Hero Banner", game.HeroPath);

        // 2) Steam local librarycache artwork (cover, hero, logo, header)
        var steamId = game.Store == StoreKind.Steam ? game.SourceId : game.SteamAppIdOverride;
        if (!string.IsNullOrWhiteSpace(steamId))
        {
            var steamRoot = GameUtilitiesService.FindSteamRoot();
            if (!string.IsNullOrEmpty(steamRoot))
            {
                var cacheDir = Path.Combine(steamRoot, "appcache", "librarycache");
                if (Directory.Exists(cacheDir))
                {
                    TryAdd("Steam Local", "Steam Vertical Cover", Path.Combine(cacheDir, $"{steamId}_library_600x900.jpg"));
                    TryAdd("Steam Local", "Steam Hero Banner", Path.Combine(cacheDir, $"{steamId}_library_hero.jpg"));
                    TryAdd("Steam Local", "Steam Title Logo", Path.Combine(cacheDir, $"{steamId}_logo.png"));
                    TryAdd("Steam Local", "Steam Header Capsule", Path.Combine(cacheDir, $"{steamId}_header.jpg"));

                    // Modern Steam subfolder layout: librarycache\<appId>\...
                    var appSub = Path.Combine(cacheDir, steamId);
                    if (Directory.Exists(appSub))
                    {
                        TryAdd("Steam Local", "Steam Vertical Cover", Path.Combine(appSub, "library_600x900.jpg"));
                        TryAdd("Steam Local", "Steam Hero Banner", Path.Combine(appSub, "library_hero.jpg"));
                        TryAdd("Steam Local", "Steam Title Logo", Path.Combine(appSub, "logo.png"));
                        TryAdd("Steam Local", "Steam Header Capsule", Path.Combine(appSub, "header.jpg"));
                    }
                }
            }
        }

        // 3) Cached IGDB artwork (only included when IGDB toggle is ON)
        if (includeIgdbCache)
        {
            var igdbDir = GetGameArtCacheDir(game.HistoryKey);
            if (Directory.Exists(igdbDir))
            {
                TryAdd("IGDB", "IGDB Box Cover", Path.Combine(igdbDir, "igdb_cover.jpg"));
                TryAdd("IGDB", "IGDB Hero Artwork", Path.Combine(igdbDir, "igdb_hero.jpg"));

                for (int i = 1; i <= 4; i++)
                {
                    TryAdd("IGDB", string.Format(CultureInfo.InvariantCulture, "IGDB Artwork #{0}", i), Path.Combine(igdbDir, $"igdb_art_{i}.jpg"));
                    TryAdd("IGDB", string.Format(CultureInfo.InvariantCulture, "IGDB Screenshot #{0}", i), Path.Combine(igdbDir, $"igdb_shot_{i}.jpg"));
                }
            }
        }

        // 4) Local game folder artwork files (cover, hero, banner, poster, ICON0, PIC1)
        if (!string.IsNullOrWhiteSpace(game.InstallDir) && Directory.Exists(game.InstallDir))
        {
            string[] commonArtFiles =
            [
                "cover.png", "cover.jpg", "poster.png", "poster.jpg",
                "hero.png", "hero.jpg", "banner.png", "banner.jpg",
                "logo.png", "ICON0.PNG", "PIC1.PNG",
                Path.Combine("PS3_GAME", "ICON0.PNG"),
                Path.Combine("PS3_GAME", "PIC1.PNG"),
            ];

            foreach (var rel in commonArtFiles)
            {
                var full = Path.Combine(game.InstallDir, rel);
                TryAdd("Local Folder", $"Local: {Path.GetFileName(rel)}", full);
            }
        }

        // 5) Recent local screenshots from the game's screenshot folder (capped at 6 for speed)
        var screenshotDir = GameUtilitiesService.ResolveScreenshotsFolder(game);
        if (!string.IsNullOrWhiteSpace(screenshotDir) && Directory.Exists(screenshotDir))
        {
            try
            {
                var recentShots = Directory.EnumerateFiles(screenshotDir, "*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Take(6);

                foreach (var shot in recentShots)
                {
                    TryAdd("Screenshot", $"Screenshot: {Path.GetFileName(shot)}", shot);
                }
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        return assets;
    }

    public static async Task<(bool Ok, string Message)> FetchIgdbArtworkForGameAsync(
        GameEntry game,
        SettingsManager settings)
    {
        if (!settings.EnableIgdbArtwork)
        {
            return (false, "IGDB artwork enrichment is currently turned OFF. Enable it in Configure Emulators, Achievements & IGDB Artwork.");
        }

        if (string.IsNullOrWhiteSpace(settings.IgdbClientId) || string.IsNullOrWhiteSpace(settings.IgdbClientSecret))
        {
            return (false, "Enter your Twitch Client ID and Client Secret in Configure Emulators, Achievements & IGDB Artwork to fetch IGDB art.");
        }

        try
        {
            var token = await GetTwitchAccessTokenAsync(settings.IgdbClientId.Trim(), settings.IgdbClientSecret.Trim()).ConfigureAwait(false);
            if (string.IsNullOrEmpty(token))
            {
                return (false, "Twitch / IGDB authentication failed. Verify your Client ID and Client Secret.");
            }

            var cleanTitle = EscapeApicalypseString(EmulatorScanner.CleanRomTitle(game.Title));
            if (string.IsNullOrWhiteSpace(cleanTitle))
            {
                return (false, "Game title is empty.");
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.igdb.com/v4/games");
            req.Headers.Add("Client-ID", settings.IgdbClientId.Trim());
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var query = $"search \"{cleanTitle}\"; fields name,cover.image_id,artworks.image_id,screenshots.image_id; limit 3;";
            req.Content = new StringContent(query, Encoding.UTF8, "text/plain");

            using var resp = await SharedHttp.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, $"IGDB returned HTTP {(int)resp.StatusCode}.");
            }

            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var matches = JsonSerializer.Deserialize(body, IgdbJsonContext.Default.ListIgdbGameDto);
            if (matches is null || matches.Count == 0)
            {
                return (false, $"No IGDB match found for \"{game.Title}\".");
            }

            var best = PickBestIgdbMatch(matches, game.Title);
            var cacheDir = GetGameArtCacheDir(game.HistoryKey);
            Directory.CreateDirectory(cacheDir);

            int downloaded = 0;

            if (!string.IsNullOrWhiteSpace(best.Cover?.ImageId))
            {
                var ok = await DownloadIgdbImageAsync(best.Cover.ImageId, "t_cover_big", Path.Combine(cacheDir, "igdb_cover.jpg")).ConfigureAwait(false);
                if (ok)
                {
                    downloaded++;
                }
            }

            string? heroImageId = best.Artworks?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.ImageId))?.ImageId
                ?? best.Screenshots?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.ImageId))?.ImageId;

            if (!string.IsNullOrWhiteSpace(heroImageId))
            {
                var ok = await DownloadIgdbImageAsync(heroImageId, "t_screenshot_big", Path.Combine(cacheDir, "igdb_hero.jpg")).ConfigureAwait(false);
                if (ok)
                {
                    downloaded++;
                }
            }

            if (best.Artworks is { Count: > 0 })
            {
                int artIdx = 1;
                foreach (var art in best.Artworks.Where(a => !string.IsNullOrWhiteSpace(a.ImageId)).Take(4))
                {
                    if (await DownloadIgdbImageAsync(art.ImageId!, "t_screenshot_big", Path.Combine(cacheDir, $"igdb_art_{artIdx}.jpg")).ConfigureAwait(false))
                    {
                        downloaded++;
                    }
                    artIdx++;
                }
            }

            if (best.Screenshots is { Count: > 0 })
            {
                int shotIdx = 1;
                foreach (var shot in best.Screenshots.Where(s => !string.IsNullOrWhiteSpace(s.ImageId)).Take(4))
                {
                    if (await DownloadIgdbImageAsync(shot.ImageId!, "t_screenshot_med", Path.Combine(cacheDir, $"igdb_shot_{shotIdx}.jpg")).ConfigureAwait(false))
                    {
                        downloaded++;
                    }
                    shotIdx++;
                }
            }

            return downloaded > 0
                ? (true, string.Format(CultureInfo.InvariantCulture, "Downloaded {0} IGDB artwork file(s) for \"{1}\".", downloaded, game.Title))
                : (false, $"IGDB matched \"{best.Name ?? game.Title}\", but no downloadable images were available.");
        }
        catch (Exception ex)
        {
            return (false, $"IGDB artwork fetch failed: {ex.Message}");
        }
    }

    public static async Task<(int Updated, int Skipped, string Message)> FetchMissingIgdbArtworkBatchAsync(
        IReadOnlyList<GameEntry> games,
        SettingsManager settings)
    {
        if (!settings.EnableIgdbArtwork)
        {
            return (0, games.Count, "IGDB artwork enrichment is turned OFF in settings.");
        }

        if (string.IsNullOrWhiteSpace(settings.IgdbClientId) || string.IsNullOrWhiteSpace(settings.IgdbClientSecret))
        {
            return (0, games.Count, "Configure Twitch Client ID & Secret first.");
        }

        int updated = 0;
        int skipped = 0;

        foreach (var game in games)
        {
            var dir = GetGameArtCacheDir(game.HistoryKey);
            bool alreadyHasLocalHero = !string.IsNullOrWhiteSpace(game.HeroPath) && File.Exists(game.HeroPath);
            bool alreadyHasIgdbCache = File.Exists(Path.Combine(dir, "igdb_cover.jpg"))
                || File.Exists(Path.Combine(dir, "igdb_hero.jpg"));

            if (alreadyHasLocalHero && !string.IsNullOrWhiteSpace(game.IconPath)
                && !game.IconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            if (alreadyHasIgdbCache)
            {
                skipped++;
                continue;
            }

            var (ok, _) = await FetchIgdbArtworkForGameAsync(game, settings).ConfigureAwait(false);
            if (ok)
            {
                updated++;
            }
            else
            {
                skipped++;
            }

            // Respect IGDB's 4 requests/sec rate limit cleanly.
            await Task.Delay(300).ConfigureAwait(false);
        }

        return (updated, skipped, string.Format(
            CultureInfo.InvariantCulture,
            "IGDB sync complete: updated {0} game(s), skipped {1}.",
            updated,
            skipped));
    }

    private static async Task<string?> GetTwitchAccessTokenAsync(string clientId, string clientSecret)
    {
        lock (TokenLock)
        {
            if (!string.IsNullOrEmpty(_cachedAccessToken)
                && string.Equals(_cachedTokenClientId, clientId, StringComparison.Ordinal)
                && DateTimeOffset.UtcNow < _tokenExpiresUtc)
            {
                return _cachedAccessToken;
            }
        }

        var url = $"https://id.twitch.tv/oauth2/token?client_id={Uri.EscapeDataString(clientId)}&client_secret={Uri.EscapeDataString(clientSecret)}&grant_type=client_credentials";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        using var resp = await SharedHttp.SendAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        var dto = JsonSerializer.Deserialize(json, IgdbJsonContext.Default.TwitchTokenResponseDto);
        if (string.IsNullOrWhiteSpace(dto?.AccessToken))
        {
            return null;
        }

        lock (TokenLock)
        {
            _cachedAccessToken = dto.AccessToken;
            _cachedTokenClientId = clientId;
            _tokenExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, dto.ExpiresIn - 120));
        }

        return dto.AccessToken;
    }

    private static async Task<bool> DownloadIgdbImageAsync(string imageId, string sizeSlug, string destPath)
    {
        try
        {
            var url = $"https://images.igdb.com/igdb/image/upload/{sizeSlug}/{imageId}.jpg";
            using var resp = await SharedHttp.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length < 512)
            {
                return false;
            }

            var tmp = destPath + $".{Environment.ProcessId}.tmp";
            await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
            File.Move(tmp, destPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IgdbGameDto PickBestIgdbMatch(List<IgdbGameDto> matches, string targetTitle)
    {
        var normalizedTarget = EmulatorScanner.CleanRomTitle(targetTitle);
        foreach (var match in matches)
        {
            if (string.Equals(match.Name?.Trim(), normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return match;
            }
        }

        return matches.FirstOrDefault(m => m.Cover is not null || m.Artworks is { Count: > 0 }) ?? matches[0];
    }

    private static string EscapeApicalypseString(string input) =>
        input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Trim();
}
