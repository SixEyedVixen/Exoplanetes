using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, GameOverride>))]
internal sealed partial class GameOverridesJsonContext : JsonSerializerContext;

/// <summary>
/// Persists per-game visibility, pin, title, icon, hero art, launch arguments, elevation,
/// save folder, screenshot folder, notes, emulator core, achievement IDs, and playtime offset
/// overrides in %APPDATA%\Exoplanetes\overrides.json with a write-through in-memory cache.
/// </summary>
internal static class GameOverridesStore
{
    private static readonly Lock FileLock = new();
    private static Dictionary<string, GameOverride>? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static string OverridesFilePath => DataPaths.Roaming("overrides.json");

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

                if (ov.HasCustomizations)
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
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
            var overrides = GetCacheLocked();
            var normalized = NormalizeOverride(entry);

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
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
            var overrides = GetCacheLocked();
            var changed = false;

            foreach (var game in games)
            {
                overrides.TryGetValue(game.HistoryKey, out var existing);
                var updated = CopyExistingWithMetadata(existing, game, originalTitle: null);
                updated.Hidden = hidden;
                if (hidden)
                {
                    updated.Pinned = false;
                }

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
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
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
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
            var overrides = GetCacheLocked();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var nextPinned = !(existing?.Pinned ?? game.IsPinned);
            var updated = CopyExistingWithMetadata(existing, game, originalTitle: null);
            updated.Pinned = nextPinned && !updated.Hidden;

            if (updated.IsEmpty)
            {
                overrides.Remove(game.HistoryKey);
            }
            else
            {
                overrides[game.HistoryKey] = updated;
            }

            WriteCoreLocked(overrides);
            return updated.Pinned;
        }
    }

    public static void SetCustomIcon(GameEntry game, string? iconPath, string? originalTitle = null)
    {
        UpdateSingleField(game, originalTitle, ov => ov.CustomIconPath = NormalizeIconPath(iconPath));
    }

    public static void SetCustomHero(GameEntry game, string? heroPath, string? originalTitle = null)
    {
        UpdateSingleField(game, originalTitle, ov => ov.CustomHeroPath = NormalizeIconPath(heroPath));
    }

    public static void SetSaveFolder(GameEntry game, string? saveFolderPath, string? originalTitle = null)
    {
        UpdateSingleField(game, originalTitle, ov => ov.SaveFolderPath = NormalizeIconPath(saveFolderPath));
    }

    public static void SetScreenshotFolder(GameEntry game, string? screenshotFolderPath, string? originalTitle = null)
    {
        UpdateSingleField(game, originalTitle, ov => ov.ScreenshotFolderPath = NormalizeIconPath(screenshotFolderPath));
    }

    public static void SetGameNote(GameEntry game, string? note, string? originalTitle = null)
    {
        UpdateSingleField(game, originalTitle, ov => ov.GameNote = NormalizeMultilineText(note));
    }

    public static void Remove(string historyKey)
    {
        RemoveBulk([historyKey]);
    }

    public static int RemoveBulk(IEnumerable<string> historyKeys)
    {
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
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
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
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

    public static string? NormalizeMultilineText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
    }

    public static string? NormalizeIconPath(string? value)
    {
        var trimmed = value?.Trim().Trim('"').Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static void UpdateSingleField(GameEntry game, string? originalTitle, Action<GameOverride> mutator)
    {
        lock (FileLock)
        {
            using var crossProcess = SharedFile.Lock(OverridesFilePath);
            var overrides = GetCacheLocked();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var updated = CopyExistingWithMetadata(existing, game, originalTitle);
            mutator(updated);
            updated = NormalizeOverride(updated);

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

    private static GameOverride CopyExistingWithMetadata(GameOverride? existing, GameEntry game, string? originalTitle)
    {
        var copy = existing is not null ? CloneOverride(existing) : new GameOverride();
        copy.OriginalTitle = NormalizeOptionalText(existing?.OriginalTitle)
            ?? NormalizeOptionalText(originalTitle)
            ?? game.Title;
        copy.StoreLabel = NormalizeOptionalText(existing?.StoreLabel) ?? game.StoreLabel;
        return copy;
    }

    private static GameOverride NormalizeOverride(GameOverride entry) => new()
    {
        Hidden = entry.Hidden,
        Pinned = entry.Pinned && !entry.Hidden,
        CustomTitle = NormalizeOptionalText(entry.CustomTitle),
        CustomIconPath = NormalizeIconPath(entry.CustomIconPath),
        CustomHeroPath = NormalizeIconPath(entry.CustomHeroPath),
        LaunchArguments = NormalizeOptionalText(entry.LaunchArguments),
        RunAsAdmin = entry.RunAsAdmin,
        SteamNoJoy = entry.SteamNoJoy,
        SaveFolderPath = NormalizeIconPath(entry.SaveFolderPath),
        ScreenshotFolderPath = NormalizeIconPath(entry.ScreenshotFolderPath),
        GameNote = NormalizeMultilineText(entry.GameNote),
        EmulatorCorePath = NormalizeIconPath(entry.EmulatorCorePath),
        SteamAppIdOverride = NormalizeOptionalText(entry.SteamAppIdOverride),
        RetroAchievementsGameId = entry.RetroAchievementsGameId is > 0 ? entry.RetroAchievementsGameId : null,
        ManualPlaytimeOffsetMinutes = entry.ManualPlaytimeOffsetMinutes is > 0 ? entry.ManualPlaytimeOffsetMinutes : null,
        OriginalTitle = NormalizeOptionalText(entry.OriginalTitle),
        StoreLabel = NormalizeOptionalText(entry.StoreLabel),
    };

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
            SharedFile.WriteAllTextAtomic(path, json);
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
        CustomHeroPath = source.CustomHeroPath,
        LaunchArguments = source.LaunchArguments,
        RunAsAdmin = source.RunAsAdmin,
        SteamNoJoy = source.SteamNoJoy,
        SaveFolderPath = source.SaveFolderPath,
        ScreenshotFolderPath = source.ScreenshotFolderPath,
        GameNote = source.GameNote,
        EmulatorCorePath = source.EmulatorCorePath,
        SteamAppIdOverride = source.SteamAppIdOverride,
        RetroAchievementsGameId = source.RetroAchievementsGameId,
        ManualPlaytimeOffsetMinutes = source.ManualPlaytimeOffsetMinutes,
        OriginalTitle = source.OriginalTitle,
        StoreLabel = source.StoreLabel,
    };
}
