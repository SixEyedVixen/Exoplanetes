using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal sealed class QuiverAppDto
{
    [JsonPropertyName("repository")]
    public string? Repository { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("folderName")]
    public string? FolderName { get; set; }

    [JsonPropertyName("installPath")]
    public string? InstallPath { get; set; }

    [JsonPropertyName("executable")]
    public string? Executable { get; set; }

    [JsonPropertyName("selectedExecutable")]
    public string? SelectedExecutable { get; set; }
}

internal sealed class QuiverWrapperDto
{
    [JsonPropertyName("apps")]
    public List<QuiverAppDto>? Apps { get; set; }

    [JsonPropertyName("games")]
    public List<QuiverAppDto>? Games { get; set; }
}

[JsonSerializable(typeof(List<QuiverAppDto>))]
[JsonSerializable(typeof(QuiverWrapperDto))]
internal sealed partial class QuiverJsonContext : JsonSerializerContext;

/// <summary>
/// Discovers installed games and native PC ports/recompilations managed by
/// Quiver Launcher (%APPDATA%\com.quiverlauncher.app) and legacy RecompLauncher
/// (%APPDATA%\com.recomplauncher.app / %APPDATA%\ReCompLauncher).
/// </summary>
internal static class QuiverScanner
{
    private static readonly string[] ConfigFileNames = ["apps.json", "games.json"];

    public static IReadOnlyList<GameEntry> Scan(string? customQuiverFolder = null)
    {
        var roots = GetCandidateRoots(customQuiverFolder);
        if (roots.Count == 0)
        {
            return [];
        }

        var games = new List<GameEntry>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            var foundFromManifest = ScanFromManifests(root, games, seenTargets);
            if (!foundFromManifest)
            {
                ScanAppsDirectoryFallback(root, games, seenTargets);
            }
        }

        return games;
    }

    private static List<string> GetCandidateRoots(string? customQuiverFolder)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(customQuiverFolder))
        {
            var expanded = Environment.ExpandEnvironmentVariables(customQuiverFolder.Trim().Trim('"'));
            if (Directory.Exists(expanded))
            {
                roots.Add(Path.GetFullPath(expanded));
            }
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            string[] candidates =
            [
                Path.Combine(appData, "com.quiverlauncher.app"),
                Path.Combine(appData, "com.recomplauncher.app"),
                Path.Combine(appData, "ReCompLauncher"),
                Path.Combine(appData, "QuiverLauncher"),
            ];

            foreach (var dir in candidates)
            {
                if (Directory.Exists(dir))
                {
                    roots.Add(Path.GetFullPath(dir));
                }
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            string[] localCandidates =
            [
                Path.Combine(localAppData, "com.quiverlauncher.app"),
                Path.Combine(localAppData, "QuiverLauncher"),
            ];

            foreach (var dir in localCandidates)
            {
                if (Directory.Exists(dir))
                {
                    roots.Add(Path.GetFullPath(dir));
                }
            }
        }

        return [.. roots];
    }

    private static bool ScanFromManifests(
        string rootDir,
        List<GameEntry> games,
        HashSet<string> seenTargets)
    {
        bool parsedAnyManifest = false;

        foreach (var fileName in ConfigFileNames)
        {
            var configPath = Path.Combine(rootDir, fileName);
            if (!File.Exists(configPath))
            {
                continue;
            }

            List<QuiverAppDto>? apps = TryReadManifestEntries(configPath);
            if (apps is null || apps.Count == 0)
            {
                continue;
            }

            parsedAnyManifest = true;
            foreach (var app in apps)
            {
                var installDir = ResolveInstallDir(rootDir, app);
                if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
                {
                    continue;
                }

                var exePath = ResolveExecutable(installDir, app);
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    continue;
                }

                var fullExe = Path.GetFullPath(exePath);
                if (!seenTargets.Add(fullExe))
                {
                    continue;
                }

                var title = ResolveTitle(app, installDir, fullExe);
                games.Add(new GameEntry(
                    Store: StoreKind.Quiver,
                    SourceId: fullExe.ToLowerInvariant(),
                    Title: title,
                    InstallDir: Path.GetFullPath(installDir),
                    LaunchTarget: fullExe,
                    WorkingDir: Path.GetDirectoryName(fullExe) ?? installDir,
                    IconPath: fullExe));
            }
        }

        return parsedAnyManifest;
    }

    private static void ScanAppsDirectoryFallback(
        string rootDir,
        List<GameEntry> games,
        HashSet<string> seenTargets)
    {
        var appsDir = Directory.Exists(Path.Combine(rootDir, "Apps"))
            ? Path.Combine(rootDir, "Apps")
            : rootDir;

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(appsDir);
        }
        catch
        {
            return;
        }

        foreach (var subDir in subDirs)
        {
            var dirName = Path.GetFileName(subDir);
            if (string.IsNullOrWhiteSpace(dirName)
                || dirName.StartsWith('.')
                || dirName.Equals("logs", StringComparison.OrdinalIgnoreCase)
                || dirName.Equals("cache", StringComparison.OrdinalIgnoreCase)
                || dirName.Equals("temp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Require either selected_executable.txt, version.txt, .quiver-mods.json, or a clear game executable.
            bool hasQuiverMarker = File.Exists(Path.Combine(subDir, "selected_executable.txt"))
                || File.Exists(Path.Combine(subDir, "version.txt"))
                || File.Exists(Path.Combine(subDir, ".quiver-mods.json"));

            if (!hasQuiverMarker && string.Equals(appsDir, rootDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var exePath = ResolveExecutable(subDir, null);
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                continue;
            }

            var fullExe = Path.GetFullPath(exePath);
            if (!seenTargets.Add(fullExe))
            {
                continue;
            }

            var title = ResolveTitle(null, subDir, fullExe);
            games.Add(new GameEntry(
                Store: StoreKind.Quiver,
                SourceId: fullExe.ToLowerInvariant(),
                Title: title,
                InstallDir: Path.GetFullPath(subDir),
                LaunchTarget: fullExe,
                WorkingDir: Path.GetDirectoryName(fullExe) ?? subDir,
                IconPath: fullExe));
        }
    }

    private static List<QuiverAppDto>? TryReadManifestEntries(string configPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(configPath);
            var span = bytes.AsSpan();
            int i = 0;
            while (i < span.Length && (span[i] == 0xEF || span[i] == 0xBB || span[i] == 0xBF || span[i] <= 0x20))
            {
                i++;
            }

            if (i >= span.Length)
            {
                return null;
            }

            if (span[i] == (byte)'[')
            {
                return JsonSerializer.Deserialize(span[i..], QuiverJsonContext.Default.ListQuiverAppDto);
            }

            if (span[i] == (byte)'{')
            {
                var wrapper = JsonSerializer.Deserialize(span[i..], QuiverJsonContext.Default.QuiverWrapperDto);
                return wrapper?.Apps ?? wrapper?.Games;
            }
        }
        catch
        {
            // Skip unreadable or malformed manifest JSON.
        }

        return null;
    }

    private static string? ResolveInstallDir(string rootDir, QuiverAppDto app)
    {
        if (!string.IsNullOrWhiteSpace(app.InstallPath))
        {
            var explicitPath = Environment.ExpandEnvironmentVariables(app.InstallPath.Trim().Trim('"'));
            if (Directory.Exists(explicitPath))
            {
                return explicitPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(app.FolderName))
        {
            string[] candidates =
            [
                Path.Combine(rootDir, "Apps", app.FolderName),
                Path.Combine(rootDir, "apps", app.FolderName),
                Path.Combine(rootDir, "Games", app.FolderName),
                Path.Combine(rootDir, app.FolderName),
            ];

            foreach (var dir in candidates)
            {
                if (Directory.Exists(dir))
                {
                    return dir;
                }
            }
        }

        return null;
    }

    private static string? ResolveExecutable(string installDir, QuiverAppDto? app)
    {
        // 1. Explicit executable field in apps.json
        var fromDto = !string.IsNullOrWhiteSpace(app?.SelectedExecutable)
            ? app.SelectedExecutable
            : app?.Executable;
        var resolved = ResolveRelativeOrAbsoluteExe(installDir, fromDto);
        if (resolved is not null)
        {
            return resolved;
        }

        // 2. Quiver's selected_executable.txt companion file
        var selectedExeFile = Path.Combine(installDir, "selected_executable.txt");
        if (File.Exists(selectedExeFile))
        {
            try
            {
                var text = File.ReadAllText(selectedExeFile).Trim();
                resolved = ResolveRelativeOrAbsoluteExe(installDir, text);
                if (resolved is not null)
                {
                    return resolved;
                }
            }
            catch
            {
                // Fall back to executable discovery.
            }
        }

        // 3. Top-level non-utility .exe, preferring one matching the folder name
        try
        {
            var folderName = Path.GetFileName(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var exes = Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(p => !LocalFolderScanner.IsUtilityExecutable(Path.GetFileNameWithoutExtension(p)))
                .ToList();

            if (exes.Count == 0)
            {
                // Check 1 level deep (common for extracted GitHub release archives)
                foreach (var sub in Directory.EnumerateDirectories(installDir))
                {
                    exes.AddRange(Directory.EnumerateFiles(sub, "*.exe", SearchOption.TopDirectoryOnly)
                        .Where(p => !LocalFolderScanner.IsUtilityExecutable(Path.GetFileNameWithoutExtension(p))));
                }
            }

            if (exes.Count == 0)
            {
                return null;
            }

            var exact = exes.FirstOrDefault(e =>
                Path.GetFileNameWithoutExtension(e).Contains(folderName, StringComparison.OrdinalIgnoreCase)
                || folderName.Contains(Path.GetFileNameWithoutExtension(e), StringComparison.OrdinalIgnoreCase));

            return exact ?? exes[0];
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveRelativeOrAbsoluteExe(string installDir, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var cleaned = rawPath.Trim().Trim('"');
        if (Path.IsPathRooted(cleaned) && File.Exists(cleaned))
        {
            return cleaned;
        }

        var combined = Path.Combine(installDir, cleaned);
        return File.Exists(combined) ? combined : null;
    }

    private static string ResolveTitle(QuiverAppDto? app, string installDir, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(app?.Title))
        {
            return app.Title.Trim();
        }

        if (!string.IsNullOrWhiteSpace(app?.Name))
        {
            return app.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(app?.FolderName))
        {
            return CleanDisplayName(app.FolderName);
        }

        if (!string.IsNullOrWhiteSpace(app?.Repository))
        {
            var slashIdx = app.Repository.LastIndexOf('/');
            var repoName = slashIdx >= 0 && slashIdx + 1 < app.Repository.Length
                ? app.Repository[(slashIdx + 1)..]
                : app.Repository;
            return CleanDisplayName(repoName);
        }

        var folderTitle = Path.GetFileName(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.IsNullOrWhiteSpace(folderTitle))
        {
            return CleanDisplayName(folderTitle);
        }

        return LocalFolderScanner.ResolveTitleCached(exePath);
    }

    private static string CleanDisplayName(string raw) =>
        raw.Replace('-', ' ').Replace('_', ' ').Trim();
}
