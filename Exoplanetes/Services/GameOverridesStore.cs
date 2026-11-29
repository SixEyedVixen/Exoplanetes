using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, GameOverride>))]
internal sealed partial class GameOverridesJsonContext : JsonSerializerContext;

/// <summary>
/// Persists per-game visibility, pin, title, icon, launch arguments, elevation,
/// save folder, and playtime offset overrides in %APPDATA%\Exoplanetes\overrides.json
/// with a write-through in-memory cache.
/// </summary>
internal static class GameOverridesStore
{
    private static readonly Lock FileLock = new();
    private static Dictionary<string, GameOverride>? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static string OverridesFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "overrides.json");

    public static Dictionary<string, GameOverride> Read()
    {
        lock (FileLock)
        {
            var source = GetCacheLocked();
            var copy = new Dictionary<string, GameOverride>(source.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in source)
            {
                copy[key] = CloneOverride(value);
            }
            return copy;
        }
    }

    public static GameOverride? Get(string historyKey)
    {
        if (string.IsNullOrWhiteSpace(historyKey))
        {
            return null;
        }

        lock (FileLock)
        {
            return GetCacheLocked().TryGetValue(historyKey, out var value)
                ? CloneOverride(value)
                : null;
        }
    }

    public static int CountNonEmpty()
    {
        lock (FileLock)
        {
            var count = 0;
            foreach (var entry in GetCacheLocked().Values)
            {
                if (!entry.IsEmpty)
                {
                    count++;
                }
            }
            return count;
        }
    }

    public static (int HiddenCount, int CustomizedCount, int PinnedCount) GetSummaryCounts()
    {
        lock (FileLock)
        {
            int hiddenCount = 0;
            int customizedCount = 0;
            int pinnedCount = 0;

            foreach (var ov in GetCacheLocked().Values)
            {
                if (ov.IsEmpty)
                {
                    continue;
                }

                if (ov.Hidden)
                {
                    hiddenCount++;
                }

                if (ov.Pinned)
                {
                    pinnedCount++;
                }

                if (!string.IsNullOrWhiteSpace(ov.CustomTitle)
                    || !string.IsNullOrWhiteSpace(ov.CustomIconPath)
                    || !string.IsNullOrWhiteSpace(ov.LaunchArguments)
                    || !string.IsNullOrWhiteSpace(ov.SaveFolderPath)
                    || ov.RunAsAdmin
                    || ov.ManualPlaytimeOffsetMinutes is > 0)
                {
                    customizedCount++;
                }
            }

            return (hiddenCount, customizedCount, pinnedCount);
        }
    }

    public static void Save(string historyKey, GameOverride entry)
    {
        if (string.IsNullOrWhiteSpace(historyKey))
        {
            return;
        }

        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            var normalized = new GameOverride
            {
                Hidden = entry.Hidden,
                Pinned = entry.Pinned && !entry.Hidden,
                CustomTitle = NormalizeOptionalText(entry.CustomTitle),
                CustomIconPath = NormalizeIconPath(entry.CustomIconPath),
                LaunchArguments = NormalizeOptionalText(entry.LaunchArguments),
                RunAsAdmin = entry.RunAsAdmin,
                SaveFolderPath = NormalizeIconPath(entry.SaveFolderPath),
                ManualPlaytimeOffsetMinutes = entry.ManualPlaytimeOffsetMinutes is > 0 ? entry.ManualPlaytimeOffsetMinutes : null,
                OriginalTitle = NormalizeOptionalText(entry.OriginalTitle),
                StoreLabel = NormalizeOptionalText(entry.StoreLabel),
            };

            if (normalized.IsEmpty)
            {
                overrides.Remove(historyKey);
            }
            else
            {
                overrides[historyKey] = normalized;
            }

            WriteCoreLocked(overrides);
        }
    }

    public static void SetHidden(GameEntry game, bool hidden)
    {
        SetHiddenBulk([game], hidden);
    }

    public static void SetHiddenBulk(IEnumerable<GameEntry> games, bool hidden)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            var changed = false;

            foreach (var game in games)
            {
                overrides.TryGetValue(game.HistoryKey, out var existing);

                var updated = new GameOverride
                {
                    Hidden = hidden,
                    Pinned = hidden ? false : existing?.Pinned ?? false,
                    CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                    CustomIconPath = NormalizeIconPath(existing?.CustomIconPath),
                    LaunchArguments = NormalizeOptionalText(existing?.LaunchArguments),
                    RunAsAdmin = existing?.RunAsAdmin ?? false,
                    SaveFolderPath = NormalizeIconPath(existing?.SaveFolderPath),
                    ManualPlaytimeOffsetMinutes = existing?.ManualPlaytimeOffsetMinutes is > 0 ? existing.ManualPlaytimeOffsetMinutes : null,
                    OriginalTitle = NormalizeOptionalText(existing?.OriginalTitle) ?? game.Title,
                    StoreLabel = NormalizeOptionalText(existing?.StoreLabel) ?? game.StoreLabel,
                };

                if (updated.IsEmpty)
                {
                    changed |= overrides.Remove(game.HistoryKey);
                }
                else
                {
                    overrides[game.HistoryKey] = updated;
                    changed = true;
                }
            }

            if (changed)
            {
                WriteCoreLocked(overrides);
            }
        }
    }

    public static void SetHiddenByKey(string historyKey, bool hidden)
    {
        SetHiddenByKeysBulk([historyKey], hidden);
    }

    public static void SetHiddenByKeysBulk(IEnumerable<string> historyKeys, bool hidden)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            var changed = false;

            foreach (var historyKey in historyKeys)
            {
                if (string.IsNullOrWhiteSpace(historyKey))
                {
                    continue;
                }

                if (!overrides.TryGetValue(historyKey, out var existing))
                {
                    if (!hidden)
                    {
                        continue;
                    }

                    existing = new GameOverride();
                }

                existing.Hidden = hidden;
                if (hidden)
                {
                    existing.Pinned = false;
                }

                if (existing.IsEmpty)
                {
                    changed |= overrides.Remove(historyKey);
                }
                else
                {
                    overrides[historyKey] = existing;
                    changed = true;
                }
            }

            if (changed)
            {
                WriteCoreLocked(overrides);
            }
        }
    }

    public static bool TogglePinned(GameEntry game)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var nextPinned = !(existing?.Pinned ?? game.IsPinned);
            var updated = new GameOverride
            {
                Hidden = existing?.Hidden ?? false,
                Pinned = nextPinned,
                CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                CustomIconPath = NormalizeIconPath(existing?.CustomIconPath),
                LaunchArguments = NormalizeOptionalText(existing?.LaunchArguments),
                RunAsAdmin = existing?.RunAsAdmin ?? false,
                SaveFolderPath = NormalizeIconPath(existing?.SaveFolderPath),
                ManualPlaytimeOffsetMinutes = existing?.ManualPlaytimeOffsetMinutes is > 0 ? existing.ManualPlaytimeOffsetMinutes : null,
                OriginalTitle = NormalizeOptionalText(existing?.OriginalTitle) ?? game.Title,
                StoreLabel = NormalizeOptionalText(existing?.StoreLabel) ?? game.StoreLabel,
            };

            if (updated.IsEmpty)
            {
                overrides.Remove(game.HistoryKey);
            }
            else
            {
                overrides[game.HistoryKey] = updated;
            }

            WriteCoreLocked(overrides);
            return nextPinned;
        }
    }

    public static void SetCustomIcon(GameEntry game, string? iconPath, string? originalTitle = null)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var updated = new GameOverride
            {
                Hidden = existing?.Hidden ?? false,
                Pinned = existing?.Pinned ?? false,
                CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                CustomIconPath = NormalizeIconPath(iconPath),
                LaunchArguments = NormalizeOptionalText(existing?.LaunchArguments),
                RunAsAdmin = existing?.RunAsAdmin ?? false,
                SaveFolderPath = NormalizeIconPath(existing?.SaveFolderPath),
                ManualPlaytimeOffsetMinutes = existing?.ManualPlaytimeOffsetMinutes is > 0 ? existing.ManualPlaytimeOffsetMinutes : null,
                OriginalTitle = NormalizeOptionalText(existing?.OriginalTitle)
                    ?? NormalizeOptionalText(originalTitle)
                    ?? game.Title,
                StoreLabel = NormalizeOptionalText(existing?.StoreLabel) ?? game.StoreLabel,
            };

            if (updated.IsEmpty)
            {
                overrides.Remove(game.HistoryKey);
            }
            else
            {
                overrides[game.HistoryKey] = updated;
            }

            WriteCoreLocked(overrides);
        }
    }

    public static void SetSaveFolder(GameEntry game, string? saveFolderPath, string? originalTitle = null)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var updated = new GameOverride
            {
                Hidden = existing?.Hidden ?? false,
                Pinned = existing?.Pinned ?? false,
                CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                CustomIconPath = NormalizeIconPath(existing?.CustomIconPath),
                LaunchArguments = NormalizeOptionalText(existing?.LaunchArguments),
                RunAsAdmin = existing?.RunAsAdmin ?? false,
                SaveFolderPath = NormalizeIconPath(saveFolderPath),
                ManualPlaytimeOffsetMinutes = existing?.ManualPlaytimeOffsetMinutes is > 0 ? existing.ManualPlaytimeOffsetMinutes : null,
                OriginalTitle = NormalizeOptionalText(existing?.OriginalTitle)
                    ?? NormalizeOptionalText(originalTitle)
                    ?? game.Title,
                StoreLabel = NormalizeOptionalText(existing?.StoreLabel) ?? game.StoreLabel,
            };

            if (updated.IsEmpty)
            {
                overrides.Remove(game.HistoryKey);
            }
            else
            {
                overrides[game.HistoryKey] = updated;
            }

            WriteCoreLocked(overrides);
        }
    }

    public static void Remove(string historyKey)
    {
        RemoveBulk([historyKey]);
    }

    public static int RemoveBulk(IEnumerable<string> historyKeys)
    {
        lock (FileLock)
        {
            var overrides = GetCacheLocked();
            int removed = 0;

            foreach (var historyKey in historyKeys)
            {
                if (!string.IsNullOrWhiteSpace(historyKey) && overrides.Remove(historyKey))
                {
                    removed++;
                }
            }

            if (removed > 0)
            {
                WriteCoreLocked(overrides);
            }

            return removed;
        }
    }

    public static void ResetAll()
    {
        lock (FileLock)
        {
            var empty = new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase);
            _cache = empty;
            WriteCoreLocked(empty);
        }
    }

    public static string? NormalizeOptionalText(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    public static string? NormalizeIconPath(string? value)
    {
        var trimmed = value?.Trim().Trim('"').Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static Dictionary<string, GameOverride> GetCacheLocked()
    {
        try
        {
            var path = OverridesFilePath;
            if (!File.Exists(path))
            {
                _cache ??= new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase);
                _cachedWriteTimeUtc = DateTime.MinValue;
                return _cache;
            }

            var writeTime = File.GetLastWriteTimeUtc(path);
            if (_cache is not null && writeTime == _cachedWriteTimeUtc)
            {
                return _cache;
            }

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize(json, GameOverridesJsonContext.Default.DictionaryStringGameOverride);
            _cache = parsed is null
                ? new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, GameOverride>(parsed, StringComparer.OrdinalIgnoreCase);
            _cachedWriteTimeUtc = writeTime;
            return _cache;
        }
        catch
        {
            _cache ??= new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase);
            return _cache;
        }
    }

    private static void WriteCoreLocked(Dictionary<string, GameOverride> overrides)
    {
        try
        {
            var path = OverridesFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(overrides, GameOverridesJsonContext.Default.DictionaryStringGameOverride);
            var tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
            _cache = overrides;
            _cachedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Persisting overrides is best-effort and must not crash the extension.
        }
    }

    private static GameOverride CloneOverride(GameOverride source) => new()
    {
        Hidden = source.Hidden,
        Pinned = source.Pinned,
        CustomTitle = source.CustomTitle,
        CustomIconPath = source.CustomIconPath,
        LaunchArguments = source.LaunchArguments,
        RunAsAdmin = source.RunAsAdmin,
        SaveFolderPath = source.SaveFolderPath,
        ManualPlaytimeOffsetMinutes = source.ManualPlaytimeOffsetMinutes,
        OriginalTitle = source.OriginalTitle,
        StoreLabel = source.StoreLabel,
    };
}
