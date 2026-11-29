using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSerializable(typeof(LibraryCacheFile))]
internal sealed partial class LibraryCacheJsonContext : JsonSerializerContext;

/// <summary>
/// Persists the last explicitly scanned game catalog in %APPDATA%\Exoplanetes\library_cache.json
/// so Exoplanetes opens in milliseconds with zero automatic disk or registry scanning.
/// </summary>
internal static class LibraryCacheStore
{
    private static readonly Lock FileLock = new();
    private static LibraryCacheFile? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static string CacheFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "library_cache.json");

    public static bool HasCache()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            return data is not null && data.LastScannedUnix > 0;
        }
    }

    public static long? GetLastScannedUnix()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            return data is { LastScannedUnix: > 0 } ? data.LastScannedUnix : null;
        }
    }

    public static IReadOnlyList<GameEntry> Read()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            if (data is null || data.Games.Count == 0)
            {
                return [];
            }

            var list = new List<GameEntry>(data.Games.Count);
            foreach (var dto in data.Games)
            {
                if (!string.IsNullOrWhiteSpace(dto.SourceId) && !string.IsNullOrWhiteSpace(dto.Title))
                {
                    list.Add(dto.ToGameEntry());
                }
            }
            return list;
        }
    }

    public static long Save(IReadOnlyList<GameEntry> rawGames)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var file = new LibraryCacheFile
        {
            LastScannedUnix = now,
            Games = new List<CachedGameDto>(rawGames.Count),
        };

        foreach (var game in rawGames)
        {
            file.Games.Add(CachedGameDto.FromGameEntry(game));
        }

        lock (FileLock)
        {
            WriteCoreLocked(file);
        }

        return now;
    }

    private static LibraryCacheFile? GetCacheLocked()
    {
        try
        {
            var path = CacheFilePath;
            if (!File.Exists(path))
            {
                _cache = null;
                _cachedWriteTimeUtc = DateTime.MinValue;
                return null;
            }

            var writeTime = File.GetLastWriteTimeUtc(path);
            if (_cache is not null && writeTime == _cachedWriteTimeUtc)
            {
                return _cache;
            }

            var json = File.ReadAllText(path);
            _cache = JsonSerializer.Deserialize(json, LibraryCacheJsonContext.Default.LibraryCacheFile);
            _cachedWriteTimeUtc = writeTime;
            return _cache;
        }
        catch
        {
            return _cache;
        }
    }

    private static void WriteCoreLocked(LibraryCacheFile data)
    {
        try
        {
            var path = CacheFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(data, LibraryCacheJsonContext.Default.LibraryCacheFile);
            var tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
            _cache = data;
            _cachedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Caching is best-effort and must never crash the extension.
        }
    }
}
