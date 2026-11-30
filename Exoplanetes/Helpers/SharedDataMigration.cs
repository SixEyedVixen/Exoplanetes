using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Exoplanetes.Models;
using Exoplanetes.Services;

namespace Exoplanetes.Helpers;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SharedDataMarker))]
internal sealed partial class SharedDataJsonContext : JsonSerializerContext;

internal sealed class SharedDataMarker
{
    public int Version { get; set; } = 1;

    public long MigratedUnix { get; set; }

    /// <summary>Package folders (under %LOCALAPPDATA%\Packages) that held Exoplanetes data; checked again on start.</summary>
    public List<string> PackageDirs { get; set; } = [];
}

/// <summary>
/// One-time move to the shared data folders (see <see cref="DataPaths"/>). Extension builds before 0.9 ran with
/// MSIX file-system virtualization, so their data sits in the package's private folders:
/// <list type="bullet">
/// <item>%LOCALAPPDATA%\Packages\&lt;package&gt;\LocalCache\Roaming\Exoplanetes (play history, overrides, caches)</item>
/// <item>%LOCALAPPDATA%\Packages\&lt;package&gt;\LocalCache\Local\Exoplanetes (icon cache, logs)</item>
/// <item>%LOCALAPPDATA%\Packages\&lt;package&gt;\LocalState (settings.json, secrets.json)</item>
/// </list>
/// The first start of either app backs up the shared folders' JSON files, merges each package folder in (play
/// history and playtime are added up, not overwritten) and renames the package folder to "*.merged-&lt;time&gt;" so it is
/// never merged twice. Later starts only look at package folders named "Exoplanetes*" and those found before.
/// </summary>
internal static class SharedDataMigration
{
    private const string MarkerFileName = "shared-data.json";
    private const int MaxSessionRecords = 250;

    private static readonly string[] MergedJsonFiles =
    [
        "play_history.json", "overrides.json", "manual_games.json", "library_cache.json", "achievements_cache.json",
    ];

    private static int _ran;

    /// <summary>Runs once per process, before any store is read. Never throws.</summary>
    public static void RunOnce()
    {
        if (Interlocked.Exchange(ref _ran, 1) == 1)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DataPaths.LocalDir);
            var markerPath = DataPaths.Local(MarkerFileName);
            using var gate = SharedFile.Lock(markerPath);

            var marker = ReadMarker(markerPath);
            var packagesRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages");
            var packageDirs = FindPackageDirs(packagesRoot, marker);
            var sources = packageDirs.Select(SourceFor).Where(s => s.HasData).ToList();

            bool firstRun = marker is null;
            marker ??= new SharedDataMarker();
            foreach (var dir in packageDirs)
            {
                if (!marker.PackageDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                {
                    marker.PackageDirs.Add(dir);
                }
            }

            if (sources.Count > 0)
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                BackupSharedFiles(DataPaths.Local("backups", $"before-shared-data-{stamp}"));
                foreach (var source in sources)
                {
                    MergeSource(source, stamp);
                }
            }

            if (firstRun || sources.Count > 0)
            {
                marker.MigratedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                SharedFile.WriteAllTextAtomic(markerPath, JsonSerializer.Serialize(marker, SharedDataJsonContext.Default.SharedDataMarker));
            }
        }
        catch
        {
            // Migration must never stop Exoplanetes from starting; the package folders are left as they were.
        }
    }

    private sealed record Source(string PackageDir, string RoamingDir, string LocalDir, string SettingsDir)
    {
        public bool HasData =>
            Directory.Exists(RoamingDir)
            || Directory.Exists(LocalDir)
            || File.Exists(Path.Combine(SettingsDir, "settings.json"))
            || File.Exists(Path.Combine(SettingsDir, "secrets.json"));
    }

    private static Source SourceFor(string packageDir) => new(
        packageDir,
        Path.Combine(packageDir, "LocalCache", "Roaming", DataPaths.FolderName),
        Path.Combine(packageDir, "LocalCache", "Local", DataPaths.FolderName),
        Path.Combine(packageDir, "LocalState"));

    private static SharedDataMarker? ReadMarker(string markerPath)
    {
        try
        {
            return File.Exists(markerPath)
                ? JsonSerializer.Deserialize(File.ReadAllText(markerPath), SharedDataJsonContext.Default.SharedDataMarker)
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// First run: every package folder with an Exoplanetes folder in its LocalCache (the package name can differ
    /// between sideloaded and Store builds). Later runs: "Exoplanetes*" package folders and those seen before.
    /// </summary>
    private static List<string> FindPackageDirs(string packagesRoot, SharedDataMarker? marker)
    {
        var found = new List<string>();
        if (!Directory.Exists(packagesRoot))
        {
            return found;
        }

        IEnumerable<string> candidates;
        try
        {
            candidates = marker is null
                ? Directory.EnumerateDirectories(packagesRoot).ToList()
                : Directory.EnumerateDirectories(packagesRoot, "Exoplanetes*").Concat(marker.PackageDirs).ToList();
        }
        catch
        {
            return found;
        }

        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                bool ours = Path.GetFileName(dir).StartsWith("Exoplanetes", StringComparison.OrdinalIgnoreCase)
                    || Directory.Exists(Path.Combine(dir, "LocalCache", "Roaming", DataPaths.FolderName))
                    || Directory.Exists(Path.Combine(dir, "LocalCache", "Local", DataPaths.FolderName));
                if (ours && Directory.Exists(dir))
                {
                    found.Add(dir);
                }
            }
            catch
            {
                // Unreadable package folder: not ours.
            }
        }

        return found;
    }

    private static void BackupSharedFiles(string backupDir)
    {
        void Copy(string from, string name, string subFolder)
        {
            var src = Path.Combine(from, name);
            if (File.Exists(src))
            {
                var dest = Path.Combine(backupDir, subFolder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, overwrite: true);
            }
        }

        foreach (var name in MergedJsonFiles)
        {
            Copy(DataPaths.RoamingDir, name, "Roaming");
        }

        Copy(DataPaths.LocalDir, "settings.json", "Local");
        Copy(DataPaths.LocalDir, "secrets.json", "Local");
    }

    private static void MergeSource(Source source, string stamp)
    {
        if (Directory.Exists(source.RoamingDir))
        {
            MergeRoaming(source.RoamingDir, DataPaths.RoamingDir);
            RenameAway(source.RoamingDir, stamp);
        }

        if (Directory.Exists(source.LocalDir))
        {
            CopyMissing(source.LocalDir, DataPaths.LocalDir);
            RenameAway(source.LocalDir, stamp);
        }

        foreach (var name in new[] { "settings.json", "secrets.json" })
        {
            var src = Path.Combine(source.SettingsDir, name);
            if (!File.Exists(src))
            {
                continue;
            }

            MergeJsonObjectFile(src, DataPaths.Local(name));
            try
            {
                File.Move(src, $"{src}.merged-{stamp}");
            }
            catch
            {
                // Left in place; it is merged again (newer values win, so that is harmless).
            }
        }
    }

    private static void RenameAway(string dir, string stamp)
    {
        try
        {
            Directory.Move(dir, $"{dir}.merged-{stamp}");
        }
        catch
        {
            // In use: try again next start. Re-merging only re-adds playtime when the folder still has history,
            // so take it out of the way at least.
            try
            {
                var history = Path.Combine(dir, "play_history.json");
                if (File.Exists(history))
                {
                    File.Move(history, $"{history}.merged-{stamp}");
                }
            }
            catch
            {
                // Give up quietly.
            }
        }
    }

    private static void MergeRoaming(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        Merge("play_history.json", HistoryJsonContext.Default.PlayHistoryFile, (target, src, _) => MergePlayHistory(target, src));
        Merge("overrides.json", GameOverridesJsonContext.Default.DictionaryStringGameOverride, (target, src, srcNewer) =>
            srcNewer ? MergeOverrides(target, src) : MergeOverrides(src, target));
        Merge("manual_games.json", ManualGamesJsonContext.Default.ListManualGameEntry, (target, src, _) => MergeManualGames(target, src));
        Merge("library_cache.json", LibraryCacheJsonContext.Default.LibraryCacheFile, (target, src, _) =>
            src.LastScannedUnix > target.LastScannedUnix ? src : target);
        MergeAchievementSummaries(Path.Combine(sourceDir, "achievements_cache.json"), Path.Combine(targetDir, "achievements_cache.json"));

        // Everything else (art, badge, rarity and console caches): copy what the shared folder doesn't have.
        CopyMissing(sourceDir, targetDir, skipTopLevel: MergedJsonFiles);

        void Merge<T>(string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, Func<T, T, bool, T> merge)
            where T : class
        {
            var src = Path.Combine(sourceDir, name);
            var dest = Path.Combine(targetDir, name);
            if (!File.Exists(src))
            {
                return;
            }

            using var crossProcess = SharedFile.Lock(dest);
            if (!File.Exists(dest))
            {
                File.Copy(src, dest);
                return;
            }

            var srcData = TryRead(src, info);
            var destData = TryRead(dest, info);
            if (srcData is null)
            {
                return;
            }

            var merged = destData is null
                ? srcData
                : merge(destData, srcData, File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(dest));
            SharedFile.WriteAllTextAtomic(dest, JsonSerializer.Serialize(merged, info));
        }
    }

    private static T? TryRead<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), info);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Adds two play histories together: launch counts and tracked minutes are summed (they come from different
    /// sessions), the latest last-played wins, sessions are combined without duplicates. Identical entries are
    /// taken once, so merging a copy of the same file does not double anything.
    /// </summary>
    internal static PlayHistoryFile MergePlayHistory(PlayHistoryFile a, PlayHistoryFile b)
    {
        var result = new PlayHistoryFile();
        foreach (var (key, stats) in a.Games)
        {
            result.Games[key] = Clone(stats);
        }

        foreach (var (key, other) in b.Games)
        {
            if (!result.Games.TryGetValue(key, out var mine))
            {
                result.Games[key] = Clone(other);
                continue;
            }

            if (SameStats(mine, other))
            {
                continue;
            }

            var newer = other.LastPlayedUnix > mine.LastPlayedUnix ? other : mine;
            var older = ReferenceEquals(newer, other) ? mine : other;
            var status = !string.Equals(newer.Status, "none", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(newer.Status)
                ? newer.Status
                : older.Status;

            result.Games[key] = new GamePlayStats
            {
                LastPlayedUnix = Math.Max(mine.LastPlayedUnix, other.LastPlayedUnix),
                TrackedPlaytimeMinutes = mine.TrackedPlaytimeMinutes + other.TrackedPlaytimeMinutes,
                LaunchCount = mine.LaunchCount + other.LaunchCount,
                Status = status,
                CompletedUnix = MinNonNull(mine.CompletedUnix, other.CompletedUnix),
                LastTitle = newer.LastTitle ?? older.LastTitle,
                StoreLabel = newer.StoreLabel ?? older.StoreLabel,
            };
        }

        var seen = new HashSet<(string, long, long)>();
        result.Sessions.AddRange(a.Sessions.Concat(b.Sessions)
            .Where(s => s is not null && seen.Add((s.HistoryKey.ToUpperInvariant(), s.StartedUnix, s.EndedUnix)))
            .OrderByDescending(s => s.EndedUnix)
            .Take(MaxSessionRecords));
        return result;
    }

    /// <summary>Union of both override sets; for a game in both, the entry from <paramref name="newer"/> wins.</summary>
    internal static Dictionary<string, GameOverride> MergeOverrides(
        Dictionary<string, GameOverride> older,
        Dictionary<string, GameOverride> newer)
    {
        var result = new Dictionary<string, GameOverride>(older, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in newer)
        {
            result[key] = value;
        }

        return result;
    }

    /// <summary>Union by target path (case-insensitive), keeping the first copy of each.</summary>
    internal static List<ManualGameEntry> MergeManualGames(List<ManualGameEntry> a, List<ManualGameEntry> b)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return a.Concat(b)
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.TargetPath) && seen.Add(e.TargetPath.Trim()))
            .ToList();
    }

    /// <summary>Top-level union of two JSON objects; keys in both take the value from <paramref name="newer"/>.</summary>
    internal static JsonObject MergeJsonObjects(JsonObject older, JsonObject newer)
    {
        var result = (JsonObject)older.DeepClone();
        foreach (var (key, value) in newer)
        {
            result[key] = value?.DeepClone();
        }

        return result;
    }

    private static void MergeJsonObjectFile(string src, string dest)
    {
        using var crossProcess = SharedFile.Lock(dest);
        if (!File.Exists(dest))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(src, dest);
            return;
        }

        if (JsonNode.Parse(File.ReadAllText(src)) is not JsonObject srcObj
            || JsonNode.Parse(File.ReadAllText(dest)) is not JsonObject destObj)
        {
            return;
        }

        var merged = File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(dest)
            ? MergeJsonObjects(destObj, srcObj)
            : MergeJsonObjects(srcObj, destObj);
        SharedFile.WriteAllTextAtomic(dest, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>achievements_cache.json: per game, the summary updated last wins.</summary>
    private static void MergeAchievementSummaries(string src, string dest)
    {
        if (!File.Exists(src))
        {
            return;
        }

        using var crossProcess = SharedFile.Lock(dest);
        if (!File.Exists(dest))
        {
            File.Copy(src, dest);
            return;
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(src)) is not JsonObject srcObj
                || JsonNode.Parse(File.ReadAllText(dest)) is not JsonObject destObj
                || srcObj["Games"] is not JsonObject srcGames)
            {
                return;
            }

            if (destObj["Games"] is not JsonObject destGames)
            {
                destGames = new JsonObject();
                destObj["Games"] = destGames;
            }

            foreach (var (key, value) in srcGames)
            {
                long Updated(JsonNode? n) => n?["LastUpdatedUnix"]?.GetValue<long>() ?? 0;
                if (!destGames.ContainsKey(key) || Updated(value) > Updated(destGames[key]))
                {
                    destGames[key] = value?.DeepClone();
                }
            }

            SharedFile.WriteAllTextAtomic(dest, destObj.ToJsonString());
        }
        catch
        {
            // A cache: losing the merge only means a rescan.
        }
    }

    private static void CopyMissing(string sourceDir, string targetDir, string[]? skipTopLevel = null)
    {
        foreach (var file in SafeFiles(sourceDir))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || (skipTopLevel is not null && skipTopLevel.Contains(relative, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                var dest = Path.Combine(targetDir, relative);
                if (!File.Exists(dest))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest);
                }
            }
            catch
            {
                // Cache files: skip what can't be copied.
            }
        }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static bool SameStats(GamePlayStats x, GamePlayStats y) =>
        x.LastPlayedUnix == y.LastPlayedUnix
        && x.TrackedPlaytimeMinutes == y.TrackedPlaytimeMinutes
        && x.LaunchCount == y.LaunchCount;

    private static long? MinNonNull(long? x, long? y) =>
        x is null ? y : y is null ? x : Math.Min(x.Value, y.Value);

    private static GamePlayStats Clone(GamePlayStats s) => new()
    {
        LastPlayedUnix = s.LastPlayedUnix,
        TrackedPlaytimeMinutes = s.TrackedPlaytimeMinutes,
        LaunchCount = s.LaunchCount,
        Status = s.Status,
        CompletedUnix = s.CompletedUnix,
        LastTitle = s.LastTitle,
        StoreLabel = s.StoreLabel,
    };
}
