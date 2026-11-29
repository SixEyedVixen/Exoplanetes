using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<ManualGameEntry>))]
internal sealed partial class ManualGamesJsonContext : JsonSerializerContext;

/// <summary>
/// Persists manually multi-added individual game executables and shortcuts
/// in %APPDATA%\Exoplanetes\manual_games.json with a write-through in-memory cache.
/// </summary>
internal static class ManualGamesStore
{
    private static readonly Lock FileLock = new();
    private static List<ManualGameEntry>? _cache;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;

    private static readonly string[] AllowedExtensions = [".exe", ".lnk", ".url", ".bat", ".cmd"];

    private static string ManualGamesFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "manual_games.json");

    public static IReadOnlyList<GameEntry> Scan()
    {
        List<ManualGameEntry> snapshot;
        lock (FileLock)
        {
            snapshot = [.. GetCacheLocked()];
        }

        if (snapshot.Count == 0)
        {
            return [];
        }

        var games = new List<GameEntry>(snapshot.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in snapshot)
        {
            if (string.IsNullOrWhiteSpace(entry.TargetPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(entry.TargetPath.Trim().Trim('"'));
            }
            catch
            {
                continue;
            }

            if (!seen.Add(fullPath) || !File.Exists(fullPath))
            {
                continue;
            }

            var installDir = Path.GetDirectoryName(fullPath) ?? string.Empty;
            var workingDir = !string.IsNullOrWhiteSpace(entry.WorkingDir) && Directory.Exists(entry.WorkingDir)
                ? entry.WorkingDir
                : installDir;
            var title = !string.IsNullOrWhiteSpace(entry.DefaultTitle)
                ? entry.DefaultTitle.Trim()
                : LocalFolderScanner.ResolveTitleCached(fullPath);

            games.Add(new GameEntry(
                Store: StoreKind.Manual,
                SourceId: fullPath.ToLowerInvariant(),
                Title: title,
                InstallDir: installDir,
                LaunchTarget: fullPath,
                WorkingDir: workingDir,
                IconPath: fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fullPath : null));
        }

        return games;
    }

    public static int Count()
    {
        lock (FileLock)
        {
            return GetCacheLocked().Count;
        }
    }

    public static (int Added, int Duplicates, int Skipped) AddRange(IEnumerable<string> filePaths)
    {
        lock (FileLock)
        {
            var entries = GetCacheLocked();
            var existingPaths = new HashSet<string>(
                entries.Select(e => e.TargetPath),
                StringComparer.OrdinalIgnoreCase);

            int added = 0;
            int duplicates = 0;
            int skipped = 0;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            foreach (var rawPath in filePaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    skipped++;
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(rawPath.Trim().Trim('"'));
                }
                catch
                {
                    skipped++;
                    continue;
                }

                if (!File.Exists(fullPath) || !IsAllowedGameFile(fullPath))
                {
                    skipped++;
                    continue;
                }

                if (!existingPaths.Add(fullPath))
                {
                    duplicates++;
                    continue;
                }

                var dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
                entries.Add(new ManualGameEntry
                {
                    TargetPath = fullPath,
                    WorkingDir = dir,
                    DefaultTitle = LocalFolderScanner.ResolveTitleCached(fullPath),
                    AddedUnix = now,
                });
                added++;
            }

            if (added > 0)
            {
                WriteCoreLocked(entries);
            }

            return (added, duplicates, skipped);
        }
    }

    public static int RemoveBulk(IEnumerable<string> targetPathsOrSourceIds)
    {
        var removeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in targetPathsOrSourceIds)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var cleaned = raw.StartsWith("manual:", StringComparison.OrdinalIgnoreCase)
                ? raw["manual:".Length..]
                : raw;

            try
            {
                removeSet.Add(Path.GetFullPath(cleaned.Trim().Trim('"')));
            }
            catch
            {
                removeSet.Add(cleaned.Trim());
            }
        }

        if (removeSet.Count == 0)
        {
            return 0;
        }

        lock (FileLock)
        {
            var entries = GetCacheLocked();
            var removed = entries.RemoveAll(e => removeSet.Contains(e.TargetPath));
            if (removed > 0)
            {
                WriteCoreLocked(entries);
            }
            return removed;
        }
    }

    private static bool IsAllowedGameFile(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var allowed in AllowedExtensions)
        {
            if (ext.Equals(allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static List<ManualGameEntry> GetCacheLocked()
    {
        try
        {
            var path = ManualGamesFilePath;
            if (!File.Exists(path))
            {
                _cache ??= [];
                _cachedWriteTimeUtc = DateTime.MinValue;
                return _cache;
            }

            var writeTime = File.GetLastWriteTimeUtc(path);
            if (_cache is not null && writeTime == _cachedWriteTimeUtc)
            {
                return _cache;
            }

            var json = File.ReadAllText(path);
            _cache = JsonSerializer.Deserialize(json, ManualGamesJsonContext.Default.ListManualGameEntry) ?? [];
            _cachedWriteTimeUtc = writeTime;
            return _cache;
        }
        catch
        {
            _cache ??= [];
            return _cache;
        }
    }

    private static void WriteCoreLocked(List<ManualGameEntry> entries)
    {
        try
        {
            var path = ManualGamesFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(entries, ManualGamesJsonContext.Default.ListManualGameEntry);
            var tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
            _cache = entries;
            _cachedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            // Persisting manual games is best-effort and must not crash the extension.
        }
    }
}
