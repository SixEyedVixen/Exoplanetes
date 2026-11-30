using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, long>))]
[JsonSerializable(typeof(PlayHistoryFile))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

/// <summary>
/// Persists unified last-played timestamps, tracked playtime minutes, launch counts,
/// completion statuses, and a capped recent session log in %APPDATA%\Exoplanetes\play_history.json
/// with automatic one-time migration from legacy history.json and write-through in-memory caching.
/// </summary>
internal static class LaunchHistory
{
    private const int MaxSessionRecords = 250;

    private static readonly Lock FileLock = new();
    private static PlayHistoryFile? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static string AppDataDir => DataPaths.RoamingDir;

    private static string PlayHistoryFilePath => Path.Combine(AppDataDir, "play_history.json");
    private static string LegacyHistoryFilePath => Path.Combine(AppDataDir, "history.json");

    public static Dictionary<string, GamePlayStats> ReadStats()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            var copy = new Dictionary<string, GamePlayStats>(data.Games.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in data.Games)
            {
                copy[key] = CloneStats(value);
            }
            return copy;
        }
    }

    public static GamePlayStats? GetStats(string historyKey)
    {
        if (string.IsNullOrWhiteSpace(historyKey))
        {
            return null;
        }

        lock (FileLock)
        {
            var data = GetCacheLocked();
            return data.Games.TryGetValue(historyKey, out var value) ? CloneStats(value) : null;
        }
    }

    public static IReadOnlyList<PlaySessionRecord> ReadSessions()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            return data.Sessions
                .Select(s => new PlaySessionRecord
                {
                    HistoryKey = s.HistoryKey,
                    Title = s.Title,
                    StoreLabel = s.StoreLabel,
                    StartedUnix = s.StartedUnix,
                    EndedUnix = s.EndedUnix,
                    DurationMinutes = s.DurationMinutes,
                })
                .ToList();
        }
    }

    public static (int PlayingCount, int CompletedCount, int BacklogCount) GetStatusCounts()
    {
        lock (FileLock)
        {
            var data = GetCacheLocked();
            int playing = 0;
            int completed = 0;
            int backlog = 0;

            foreach (var stats in data.Games.Values)
            {
                switch (GameCompletionStatusExtensions.ParseOrDefault(stats.Status))
                {
                    case GameCompletionStatus.Playing:
                        playing++;
                        break;
                    case GameCompletionStatus.Completed:
                        completed++;
                        break;
                    case GameCompletionStatus.Backlog:
                        backlog++;
                        break;
                }
            }

            return (playing, completed, backlog);
        }
    }

    public static long RecordLaunch(GameEntry game)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(PlayHistoryFilePath);
            var data = GetCacheLocked();
            if (!data.Games.TryGetValue(game.HistoryKey, out var stats))
            {
                stats = new GamePlayStats();
                data.Games[game.HistoryKey] = stats;
            }

            stats.LastPlayedUnix = Math.Max(stats.LastPlayedUnix, now);
            stats.LaunchCount++;
            stats.LastTitle = game.Title;
            stats.StoreLabel = game.StoreLabel;

            var currentStatus = GameCompletionStatusExtensions.ParseOrDefault(stats.Status);
            if (currentStatus is GameCompletionStatus.None or GameCompletionStatus.Backlog)
            {
                stats.Status = GameCompletionStatus.Playing.ToStorageValue();
            }

            WriteCoreLocked(data);
        }
        return now;
    }

    public static long RecordSessionDuration(GameEntry game, long startedUnix, long endedUnix)
    {
        long elapsedSeconds = Math.Max(0, endedUnix - startedUnix);
        if (elapsedSeconds < 30)
        {
            return 0;
        }

        long minutes = Math.Max(1, (long)Math.Round(elapsedSeconds / 60.0));
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(PlayHistoryFilePath);
            var data = GetCacheLocked();
            if (!data.Games.TryGetValue(game.HistoryKey, out var stats))
            {
                stats = new GamePlayStats();
                data.Games[game.HistoryKey] = stats;
            }

            stats.LastPlayedUnix = Math.Max(stats.LastPlayedUnix, endedUnix);
            stats.TrackedPlaytimeMinutes += minutes;
            stats.LastTitle = game.Title;
            stats.StoreLabel = game.StoreLabel;

            data.Sessions.Insert(0, new PlaySessionRecord
            {
                HistoryKey = game.HistoryKey,
                Title = game.Title,
                StoreLabel = game.StoreLabel,
                StartedUnix = startedUnix,
                EndedUnix = endedUnix,
                DurationMinutes = minutes,
            });

            if (data.Sessions.Count > MaxSessionRecords)
            {
                data.Sessions.RemoveRange(MaxSessionRecords, data.Sessions.Count - MaxSessionRecords);
            }

            WriteCoreLocked(data);
            return stats.TrackedPlaytimeMinutes;
        }
    }

    public static (GameCompletionStatus Status, long? CompletedUnix) SetStatus(
        GameEntry game,
        GameCompletionStatus status)
    {
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(PlayHistoryFilePath);
            var data = GetCacheLocked();
            if (!data.Games.TryGetValue(game.HistoryKey, out var stats))
            {
                stats = new GamePlayStats();
                data.Games[game.HistoryKey] = stats;
            }

            stats.Status = status.ToStorageValue();
            stats.LastTitle = game.Title;
            stats.StoreLabel = game.StoreLabel;

            if (status == GameCompletionStatus.Completed)
            {
                stats.CompletedUnix ??= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            else if (status == GameCompletionStatus.None)
            {
                stats.CompletedUnix = null;
            }

            WriteCoreLocked(data);
            return (status, stats.CompletedUnix);
        }
    }

    public static (GameCompletionStatus NextStatus, long? CompletedUnix) CycleStatus(GameEntry game)
    {
        var current = GetStats(game.HistoryKey);
        var currentStatus = GameCompletionStatusExtensions.ParseOrDefault(current?.Status);
        var next = currentStatus switch
        {
            GameCompletionStatus.None => GameCompletionStatus.Playing,
            GameCompletionStatus.Playing => GameCompletionStatus.Completed,
            GameCompletionStatus.Completed => GameCompletionStatus.Backlog,
            GameCompletionStatus.Backlog => GameCompletionStatus.None,
            _ => GameCompletionStatus.Playing,
        };

        return SetStatus(game, next);
    }

    public static void ClearSessions()
    {
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(PlayHistoryFilePath);
            var data = GetCacheLocked();
            if (data.Sessions.Count == 0)
            {
                return;
            }

            data.Sessions.Clear();
            WriteCoreLocked(data);
        }
    }

    private static PlayHistoryFile GetCacheLocked()
    {
        try
        {
            var path = PlayHistoryFilePath;
            if (File.Exists(path))
            {
                var writeTime = File.GetLastWriteTimeUtc(path);
                if (_cache is not null && writeTime == _cachedWriteTimeUtc)
                {
                    return _cache;
                }

                var json = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize(json, HistoryJsonContext.Default.PlayHistoryFile);
                _cache = NormalizeLoadedFile(parsed);
                _cachedWriteTimeUtc = writeTime;
                return _cache;
            }

            // One-time migration from legacy history.json if present.
            if (_cache is null)
            {
                var migrated = new PlayHistoryFile();
                if (File.Exists(LegacyHistoryFilePath))
                {
                    try
                    {
                        var legacyJson = File.ReadAllText(LegacyHistoryFilePath);
                        var legacy = JsonSerializer.Deserialize(legacyJson, HistoryJsonContext.Default.DictionaryStringInt64);
                        if (legacy is not null)
                        {
                            foreach (var (key, unix) in legacy)
                            {
                                migrated.Games[key] = new GamePlayStats
                                {
                                    LastPlayedUnix = unix,
                                    LaunchCount = 1,
                                };
                            }
                            WriteCoreLocked(migrated);
                            return migrated;
                        }
                    }
                    catch
                    {
                        // Ignore corrupt legacy file.
                    }
                }

                _cache = migrated;
                _cachedWriteTimeUtc = DateTime.MinValue;
            }

            return _cache;
        }
        catch
        {
            _cache ??= new PlayHistoryFile();
            return _cache;
        }
    }

    private static PlayHistoryFile NormalizeLoadedFile(PlayHistoryFile? parsed)
    {
        var result = new PlayHistoryFile();
        if (parsed?.Games is not null)
        {
            foreach (var (key, val) in parsed.Games)
            {
                if (!string.IsNullOrWhiteSpace(key) && val is not null)
                {
                    result.Games[key] = val;
                }
            }
        }

        if (parsed?.Sessions is not null)
        {
            result.Sessions.AddRange(parsed.Sessions.Take(MaxSessionRecords));
        }

        return result;
    }

    private static void WriteCoreLocked(PlayHistoryFile data)
    {
        try
        {
            var path = PlayHistoryFilePath;
            Directory.CreateDirectory(AppDataDir);
            var json = JsonSerializer.Serialize(data, HistoryJsonContext.Default.PlayHistoryFile);
            SharedFile.WriteAllTextAtomic(path, json);
            _cache = data;
            _cachedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Recording play history is best-effort and must never block launching.
        }
    }

    private static GamePlayStats CloneStats(GamePlayStats source) => new()
    {
        LastPlayedUnix = source.LastPlayedUnix,
        TrackedPlaytimeMinutes = source.TrackedPlaytimeMinutes,
        LaunchCount = source.LaunchCount,
        Status = source.Status,
        CompletedUnix = source.CompletedUnix,
        LastTitle = source.LastTitle,
        StoreLabel = source.StoreLabel,
    };
}
