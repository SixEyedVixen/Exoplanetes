using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSerializable(typeof(Dictionary<string, long>))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

/// <summary>
/// Persists last-launched timestamps locally in %APPDATA%\Exoplanetes\history.json
/// with a write-through in-memory cache.
/// </summary>
internal static class LaunchHistory
{
    private static readonly Lock FileLock = new();
    private static Dictionary<string, long>? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static string HistoryFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "history.json");

    public static Dictionary<string, long> Read()
    {
        lock (FileLock)
        {
            return new Dictionary<string, long>(GetCacheLocked(), StringComparer.OrdinalIgnoreCase);
        }
    }

    public static long Record(GameEntry game)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (FileLock)
        {
            var history = GetCacheLocked();
            history[game.HistoryKey] = now;
            WriteCoreLocked(history);
        }
        return now;
    }

    private static Dictionary<string, long> GetCacheLocked()
    {
        try
        {
            var path = HistoryFilePath;
            if (!File.Exists(path))
            {
                _cache ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                _cachedWriteTimeUtc = DateTime.MinValue;
                return _cache;
            }

            var writeTime = File.GetLastWriteTimeUtc(path);
            if (_cache is not null && writeTime == _cachedWriteTimeUtc)
            {
                return _cache;
            }

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize(json, HistoryJsonContext.Default.DictionaryStringInt64);
            _cache = parsed is null
                ? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, long>(parsed, StringComparer.OrdinalIgnoreCase);
            _cachedWriteTimeUtc = writeTime;
            return _cache;
        }
        catch
        {
            _cache ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            return _cache;
        }
    }

    private static void WriteCoreLocked(Dictionary<string, long> history)
    {
        try
        {
            var path = HistoryFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(history, HistoryJsonContext.Default.DictionaryStringInt64);
            var tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
            _cache = history;
            _cachedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Recording history is best-effort and must never block launching.
        }
    }
}
