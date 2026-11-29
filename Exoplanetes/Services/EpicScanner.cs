using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal sealed class EpicManifestDto
{
    public string? DisplayName { get; set; }
    public string? AppName { get; set; }
    public string? CatalogNamespace { get; set; }
    public string? CatalogItemId { get; set; }
    public string? InstallLocation { get; set; }
    public string? LaunchExecutable { get; set; }

    [JsonPropertyName("bIsIncompleteInstall")]
    public bool Incomplete { get; set; }

    [JsonPropertyName("bIsApplication")]
    public bool? Application { get; set; }

    [JsonPropertyName("bIsExecutable")]
    public bool? Executable { get; set; }

    public string[]? AppCategories { get; set; }
}

[JsonSerializable(typeof(EpicManifestDto))]
internal sealed partial class EpicJsonContext : JsonSerializerContext;

internal static class EpicScanner
{
    public static IReadOnlyList<GameEntry> Scan()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(programData))
        {
            return [];
        }

        var manifestsDir = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifestsDir))
        {
            return [];
        }

        var catalogArt = ReadCatalogArtStreaming(manifestsDir);
        var games = new List<GameEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var itemPath in Directory.EnumerateFiles(manifestsDir, "*.item").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var bytes = File.ReadAllBytes(itemPath);
                var span = bytes.AsSpan();
                if (span.StartsWith(Encoding.UTF8.Preamble))
                {
                    span = span[Encoding.UTF8.Preamble.Length..];
                }

                var manifest = JsonSerializer.Deserialize(span, EpicJsonContext.Default.EpicManifestDto);
                if (manifest is null
                    || manifest.Incomplete
                    || manifest.Application == false
                    || manifest.Executable == false
                    || string.IsNullOrWhiteSpace(manifest.LaunchExecutable)
                    || string.IsNullOrWhiteSpace(manifest.AppName)
                    || string.IsNullOrWhiteSpace(manifest.DisplayName)
                    || string.IsNullOrWhiteSpace(manifest.InstallLocation))
                {
                    continue;
                }

                if (manifest.AppCategories is { Length: > 0 } &&
                    !manifest.AppCategories.Contains("games", StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!Path.IsPathRooted(manifest.InstallLocation) || !Directory.Exists(manifest.InstallLocation))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(manifest.CatalogNamespace) || string.IsNullOrWhiteSpace(manifest.CatalogItemId))
                {
                    continue;
                }

                if (!seenIds.Add(manifest.AppName))
                {
                    continue;
                }

                var exePath = Path.Combine(manifest.InstallLocation, manifest.LaunchExecutable);
                var iconPath = File.Exists(exePath) ? exePath : null;
                catalogArt.TryGetValue(manifest.CatalogItemId, out var heroUrl);

                var encodedId = string.Join(
                    "%3A",
                    Uri.EscapeDataString(manifest.CatalogNamespace),
                    Uri.EscapeDataString(manifest.CatalogItemId),
                    Uri.EscapeDataString(manifest.AppName));

                games.Add(new GameEntry(
                    Store: StoreKind.Epic,
                    SourceId: manifest.AppName,
                    Title: manifest.DisplayName.Trim(),
                    InstallDir: manifest.InstallLocation,
                    LaunchTarget: $"com.epicgames.launcher://apps/{encodedId}?action=launch&silent=true",
                    WorkingDir: manifest.InstallLocation,
                    IconPath: iconPath,
                    HeroUrl: heroUrl));
            }
            catch
            {
                // Skip invalid Epic manifests.
            }
        }

        return games;
    }

    /// <summary>
    /// Streams catcache.bin JSON using Utf8JsonReader so giant Epic catalog arrays are never
    /// materialized into managed DTO objects on the heap.
    /// </summary>
    private static Dictionary<string, string> ReadCatalogArtStreaming(string manifestsDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dataDir = Directory.GetParent(manifestsDir)?.FullName;
        if (string.IsNullOrEmpty(dataDir))
        {
            return result;
        }

        var cachePath = Path.Combine(dataDir, "Catalog", "catcache.bin");
        if (!File.Exists(cachePath))
        {
            return result;
        }

        try
        {
            var base64 = File.ReadAllText(cachePath).Trim();
            var jsonBytes = Convert.FromBase64String(base64);
            var reader = new Utf8JsonReader(jsonBytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });

            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return result;
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    reader.Skip();
                    continue;
                }

                string? itemId = null;
                string? heroUrl = null;

                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName)
                    {
                        continue;
                    }

                    if (reader.ValueTextEquals("id"u8))
                    {
                        reader.Read();
                        if (reader.TokenType == JsonTokenType.String)
                        {
                            itemId = reader.GetString();
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }
                    else if (reader.ValueTextEquals("keyImages"u8))
                    {
                        reader.Read();
                        if (reader.TokenType == JsonTokenType.StartArray)
                        {
                            heroUrl = ReadBestKeyImageUrl(ref reader);
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }
                    else
                    {
                        reader.Read();
                        reader.Skip();
                    }
                }

                if (!string.IsNullOrWhiteSpace(itemId) && !string.IsNullOrEmpty(heroUrl))
                {
                    result[itemId] = heroUrl;
                }
            }
        }
        catch
        {
            // Catalog cache is optional.
        }

        return result;
    }

    private static string? ReadBestKeyImageUrl(ref Utf8JsonReader reader)
    {
        string? bestUrl = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            string? type = null;
            string? url = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        type = reader.GetString();
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else if (reader.ValueTextEquals("url"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        url = reader.GetString();
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }

            if (bestUrl is null
                && (string.Equals(type, "DieselGameBox", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type, "OfferImageWide", StringComparison.OrdinalIgnoreCase))
                && IsTrustedEpicUrl(url))
            {
                bestUrl = url;
            }
        }

        return bestUrl;
    }

    private static bool IsTrustedEpicUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("epicgames.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".epicgames.com", StringComparison.OrdinalIgnoreCase));
    }
}
