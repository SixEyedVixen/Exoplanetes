using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, GameOverride>))]
internal sealed partial class GameOverridesJsonContext : JsonSerializerContext;

/// <summary>
/// Persists per-game visibility, title, and icon overrides in %APPDATA%\Exoplanetes\overrides.json.
/// </summary>
internal static class GameOverridesStore
{
    private static readonly Lock FileLock = new();

    private static string OverridesFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "overrides.json");

    public static Dictionary<string, GameOverride> Read()
    {
        lock (FileLock)
        {
            return ReadCore();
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
            return ReadCore().GetValueOrDefault(historyKey);
        }
    }

    public static int CountNonEmpty()
    {
        lock (FileLock)
        {
            var count = 0;
            foreach (var entry in ReadCore().Values)
            {
                if (!entry.IsEmpty)
                {
                    count++;
                }
            }
            return count;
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
            var overrides = ReadCore();
            var normalized = new GameOverride
            {
                Hidden = entry.Hidden,
                CustomTitle = NormalizeOptionalText(entry.CustomTitle),
                CustomIconPath = NormalizeIconPath(entry.CustomIconPath),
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

            WriteCore(overrides);
        }
    }

    public static void SetHidden(GameEntry game, bool hidden)
    {
        lock (FileLock)
        {
            var overrides = ReadCore();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var updated = new GameOverride
            {
                Hidden = hidden,
                CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                CustomIconPath = NormalizeIconPath(existing?.CustomIconPath),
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

            WriteCore(overrides);
        }
    }

    public static void SetHiddenByKey(string historyKey, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(historyKey))
        {
            return;
        }

        lock (FileLock)
        {
            var overrides = ReadCore();
            if (!overrides.TryGetValue(historyKey, out var existing))
            {
                if (!hidden)
                {
                    return;
                }

                existing = new GameOverride();
            }

            existing.Hidden = hidden;
            if (existing.IsEmpty)
            {
                overrides.Remove(historyKey);
            }
            else
            {
                overrides[historyKey] = existing;
            }

            WriteCore(overrides);
        }
    }

    public static void SetCustomIcon(GameEntry game, string? iconPath, string? originalTitle = null)
    {
        lock (FileLock)
        {
            var overrides = ReadCore();
            overrides.TryGetValue(game.HistoryKey, out var existing);

            var updated = new GameOverride
            {
                Hidden = existing?.Hidden ?? false,
                CustomTitle = NormalizeOptionalText(existing?.CustomTitle),
                CustomIconPath = NormalizeIconPath(iconPath),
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

            WriteCore(overrides);
        }
    }

    public static void Remove(string historyKey)
    {
        if (string.IsNullOrWhiteSpace(historyKey))
        {
            return;
        }

        lock (FileLock)
        {
            var overrides = ReadCore();
            if (overrides.Remove(historyKey))
            {
                WriteCore(overrides);
            }
        }
    }

    public static void ResetAll()
    {
        lock (FileLock)
        {
            WriteCore(new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase));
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

    private static Dictionary<string, GameOverride> ReadCore()
    {
        try
        {
            if (!File.Exists(OverridesFilePath))
            {
                return new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase);
            }

            var json = File.ReadAllText(OverridesFilePath);
            var parsed = JsonSerializer.Deserialize(json, GameOverridesJsonContext.Default.DictionaryStringGameOverride);
            return parsed is null
                ? new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, GameOverride>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteCore(Dictionary<string, GameOverride> overrides)
    {
        try
        {
            var dir = Path.GetDirectoryName(OverridesFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(overrides, GameOverridesJsonContext.Default.DictionaryStringGameOverride);
            File.WriteAllText(OverridesFilePath, json);
        }
        catch
        {
            // Persisting overrides is best-effort and must not crash the extension.
        }
    }
}
