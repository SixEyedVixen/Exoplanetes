using System.Collections.Concurrent;
using System.Diagnostics;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal static class LocalFolderScanner
{
    private static readonly ConcurrentDictionary<string, (long LastWriteUtcTicks, string Title)> TitleCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ExcludedDirectoryNames =
    [
        "_commonredist", "redist", "directx", "support", "dotnet", "vc", "__installer",
        "crashreport", "crashhandler", "engine", "logs", "temp", "cache", "easyanticheat",
        "battleye", "prereq", "redistributables", "$recycle.bin", "system volume information",
    ];

    private static readonly string[] UtilityExecutableTokens =
    [
        "unins", "uninstall", "setup", "install", "redist", "vcredist", "dxsetup", "dotnet",
        "crash", "reporter", "unitycrashhandler", "ue4prereq", "ueprereq", "easyanticheat",
        "battleye", "updater", "patcher", "cleanup", "diagnostics", "activation",
        "bootstrapper", "vc_redist", "physx", "openal", "webhelper", "cefprocess",
        "subprocess", "crashpad", "zendesk",
    ];

    public static IReadOnlyList<string> ParseFolders(string rawFolders)
    {
        if (string.IsNullOrWhiteSpace(rawFolders))
        {
            return [];
        }

        return rawFolders
            .Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Environment.ExpandEnvironmentVariables(p.Trim().Trim('"')))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<GameEntry> Scan(string rawFolders, int maxDepth, bool includeShortcuts)
    {
        var folders = ParseFolders(rawFolders);
        if (folders.Count == 0)
        {
            return [];
        }

        var games = new List<GameEntry>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rootFolder in folders)
        {
            if (!Directory.Exists(rootFolder))
            {
                continue;
            }

            ScanDirectory(rootFolder, depth: 1, maxDepth: Math.Clamp(maxDepth, 1, 4), includeShortcuts, games, seenTargets);
        }

        return games;
    }

    private static void ScanDirectory(
        string directory,
        int depth,
        int maxDepth,
        bool includeShortcuts,
        List<GameEntry> games,
        HashSet<string> seenTargets)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            return;
        }

        var shortcuts = includeShortcuts
            ? files.Where(IsShortcutFile).Where(p => !IsUtilityExecutable(Path.GetFileNameWithoutExtension(p))).ToList()
            : [];

        var executables = files
            .Where(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Where(p => !IsUtilityExecutable(Path.GetFileNameWithoutExtension(p)))
            .ToList();

        if (depth >= 2)
        {
            var folderName = NormalizeName(Path.GetFileName(directory));
            if (shortcuts.Count > 0)
            {
                foreach (var shortcut in shortcuts)
                {
                    AddEntry(shortcut, directory, games, seenTargets);
                }
            }
            else if (executables.Count > 0)
            {
                var matched = executables
                    .Where(e =>
                    {
                        var exeNorm = NormalizeName(Path.GetFileNameWithoutExtension(e));
                        return exeNorm == folderName || folderName.Contains(exeNorm, StringComparison.Ordinal) || exeNorm.Contains(folderName, StringComparison.Ordinal);
                    })
                    .ToList();

                var chosen = matched.Count > 0 ? matched : executables;
                foreach (var exe in chosen)
                {
                    AddEntry(exe, directory, games, seenTargets);
                }
            }
        }
        else
        {
            foreach (var shortcut in shortcuts)
            {
                AddEntry(shortcut, directory, games, seenTargets);
            }

            foreach (var exe in executables)
            {
                AddEntry(exe, directory, games, seenTargets);
            }
        }

        if (depth >= maxDepth)
        {
            return;
        }

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(directory);
        }
        catch
        {
            return;
        }

        foreach (var subDir in subDirs)
        {
            var dirName = Path.GetFileName(subDir);
            if (IsExcludedDirectory(dirName))
            {
                continue;
            }

            ScanDirectory(subDir, depth + 1, maxDepth, includeShortcuts, games, seenTargets);
        }
    }

    private static void AddEntry(string filePath, string installDir, List<GameEntry> games, HashSet<string> seenTargets)
    {
        var fullPath = Path.GetFullPath(filePath);
        if (!seenTargets.Add(fullPath))
        {
            return;
        }

        var title = ResolveTitleCached(fullPath);
        games.Add(new GameEntry(
            Store: StoreKind.Local,
            SourceId: fullPath.ToLowerInvariant(),
            Title: title,
            InstallDir: installDir,
            LaunchTarget: fullPath,
            WorkingDir: Path.GetDirectoryName(fullPath) ?? installDir,
            IconPath: fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fullPath : null));
    }

    /// <summary>
    /// Resolves a clean display title for a game executable or shortcut, caching PE FileVersionInfo
    /// reads by (FullPath, LastWriteTimeUtc) to avoid repeated disk I/O across rescans.
    /// </summary>
    internal static string ResolveTitleCached(string filePath)
    {
        long lastWriteTicks = 0;
        try
        {
            lastWriteTicks = File.GetLastWriteTimeUtc(filePath).Ticks;
        }
        catch
        {
            // Ignore timestamp read errors.
        }

        if (TitleCache.TryGetValue(filePath, out var cached) && cached.LastWriteUtcTicks == lastWriteTicks)
        {
            return cached.Title;
        }

        var title = ResolveTitleCore(filePath);
        TitleCache[filePath] = (lastWriteTicks, title);
        return title;
    }

    private static string ResolveTitleCore(string filePath)
    {
        var fileNameTitle = Path.GetFileNameWithoutExtension(filePath);

        if (filePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(filePath);
                var candidate = !string.IsNullOrWhiteSpace(info.ProductName)
                    ? info.ProductName.Trim()
                    : info.FileDescription?.Trim();

                if (!string.IsNullOrWhiteSpace(candidate)
                    && candidate.Length >= 2
                    && !candidate.Contains("Bootstrap", StringComparison.OrdinalIgnoreCase)
                    && !candidate.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
                    && !candidate.Equals("Application", StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch
            {
                // Fall back to filename/folder name.
            }

            if (fileNameTitle.Equals("game", StringComparison.OrdinalIgnoreCase)
                || fileNameTitle.Equals("start", StringComparison.OrdinalIgnoreCase)
                || fileNameTitle.Equals("play", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetFileName(Path.GetDirectoryName(filePath));
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    return parent;
                }
            }
        }

        return fileNameTitle;
    }

    public static bool IsUtilityExecutable(string nameWithoutExt)
    {
        if (string.IsNullOrWhiteSpace(nameWithoutExt))
        {
            return true;
        }

        foreach (var token in UtilityExecutableTokens)
        {
            if (nameWithoutExt.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsShortcutFile(string path) =>
        path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedDirectory(string dirName)
    {
        if (string.IsNullOrWhiteSpace(dirName) || dirName.StartsWith('.'))
        {
            return true;
        }

        foreach (var excluded in ExcludedDirectoryNames)
        {
            if (dirName.Equals(excluded, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeName(string input)
    {
        Span<char> buffer = stackalloc char[input.Length];
        int len = 0;
        foreach (char c in input)
        {
            if (char.IsLetterOrDigit(c))
            {
                buffer[len++] = char.ToLowerInvariant(c);
            }
        }
        return new string(buffer[..len]);
    }
}
