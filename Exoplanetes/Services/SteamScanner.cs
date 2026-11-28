using System.Globalization;
using Exoplanetes.Models;
using Microsoft.Win32;

namespace Exoplanetes.Services;

internal static class SteamScanner
{
    private static readonly HashSet<uint> ExcludedAppIds =
    [
        228980, // Steamworks Common Redistributables
    ];

    public static IReadOnlyList<GameEntry> Scan()
    {
        var steamRoot = FindSteamRoot();
        if (string.IsNullOrEmpty(steamRoot) || !Directory.Exists(steamRoot))
        {
            return [];
        }

        var activity = ReadActivity(steamRoot);
        var libraries = GetLibraryPaths(steamRoot);
        var games = new List<GameEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var libraryPath in libraries)
        {
            var steamAppsDir = Path.Combine(libraryPath, "steamapps");
            if (!Directory.Exists(steamAppsDir))
            {
                continue;
            }

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf");
            }
            catch
            {
                continue;
            }

            foreach (var manifestPath in manifests)
            {
                try
                {
                    var text = File.ReadAllText(manifestPath);
                    var vdf = VdfNode.Parse(text);
                    var appState = vdf.GetNode("AppState") ?? vdf;

                    var appIdStr = appState.GetString("appid");
                    var name = appState.GetString("name");
                    var installDirName = appState.GetString("installdir");
                    var stateFlagsStr = appState.GetString("StateFlags");

                    if (!uint.TryParse(appIdStr, out uint appId) || appId == 0 || ExcludedAppIds.Contains(appId))
                    {
                        continue;
                    }

                    // Bit 2 (4) indicates FullyInstalled.
                    if (int.TryParse(stateFlagsStr, out int flags) && (flags & 4) == 0)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(installDirName) ||
                        installDirName.Contains("..", StringComparison.Ordinal) ||
                        Path.IsPathRooted(installDirName))
                    {
                        continue;
                    }

                    var installDir = Path.Combine(steamAppsDir, "common", installDirName);
                    if (!Directory.Exists(installDir))
                    {
                        continue;
                    }

                    if (!seenIds.Add(appIdStr!))
                    {
                        continue;
                    }

                    var title = string.IsNullOrWhiteSpace(name) ? $"Steam App {appId}" : name.Trim();
                    activity.TryGetValue(appId, out var played);

                    games.Add(new GameEntry(
                        Store: StoreKind.Steam,
                        SourceId: appIdStr!,
                        Title: title,
                        InstallDir: installDir,
                        LaunchTarget: $"steam://rungameid/{appId}",
                        WorkingDir: installDir,
                        IconPath: FindSteamIcon(steamRoot, appId, installDir),
                        HeroPath: FindLibraryArt(steamRoot, appId, "library_hero.jpg"),
                        LastPlayedUnix: played.LastPlayed,
                        PlaytimeMinutes: played.PlaytimeMinutes));
                }
                catch
                {
                    // Skip malformed manifests without failing the rest of the library.
                }
            }
        }

        return games;
    }

    private static string? FindSteamRoot()
    {
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (hkcu?.GetValue("SteamPath") is string path && Directory.Exists(path))
            {
                return Path.GetFullPath(path);
            }

            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            if (hklm?.GetValue("InstallPath") is string installPath && Directory.Exists(installPath))
            {
                return Path.GetFullPath(installPath);
            }
        }
        catch
        {
            // Fall through to common install path.
        }

        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(defaultPath) ? defaultPath : null;
    }

    private static List<string> GetLibraryPaths(string steamRoot)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(steamRoot),
        };

        var libraryFoldersPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFoldersPath))
        {
            return [.. paths];
        }

        try
        {
            var root = VdfNode.Parse(File.ReadAllText(libraryFoldersPath));
            var foldersNode = root.GetNode("libraryfolders") ?? root;
            foreach (var child in foldersNode.Children.Values)
            {
                var path = child.IsObject ? child.GetString("path") : child.Value;
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    paths.Add(Path.GetFullPath(path));
                }
            }
        }
        catch
        {
            // Primary Steam root remains valid if libraryfolders.vdf is unreadable.
        }

        return [.. paths];
    }

    private static Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)> ReadActivity(string steamRoot)
    {
        var result = new Dictionary<uint, (long? LastPlayed, long? PlaytimeMinutes)>();
        var userDataDir = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(userDataDir))
        {
            return result;
        }

        foreach (var accountDir in Directory.EnumerateDirectories(userDataDir))
        {
            var localConfigPath = Path.Combine(accountDir, "config", "localconfig.vdf");
            if (!File.Exists(localConfigPath))
            {
                continue;
            }

            try
            {
                var vdf = VdfNode.Parse(File.ReadAllText(localConfigPath));
                var apps = vdf.GetNode("UserLocalConfigStore", "Software", "Valve", "Steam", "apps")
                    ?? vdf.GetNode("Software", "Valve", "Steam", "apps");
                if (apps is null)
                {
                    continue;
                }

                foreach (var (idStr, appNode) in apps.Children)
                {
                    if (!uint.TryParse(idStr, out uint appId) || !appNode.IsObject)
                    {
                        continue;
                    }

                    long? lastPlayed = long.TryParse(appNode.GetString("LastPlayed"), out var lp) && lp > 0 ? lp : null;
                    long? playtime = long.TryParse(appNode.GetString("Playtime"), out var pt) && pt > 0 ? pt : null;
                    if (lastPlayed is null && playtime is null)
                    {
                        continue;
                    }

                    if (!result.TryGetValue(appId, out var existing) || (lastPlayed ?? 0) >= (existing.LastPlayed ?? 0))
                    {
                        result[appId] = (lastPlayed, playtime);
                    }
                }
            }
            catch
            {
                // Ignore corrupt user config files.
            }
        }

        return result;
    }

    private static string? FindLibraryArt(string steamRoot, uint appId, string fileName)
    {
        var dir = Path.Combine(steamRoot, "appcache", "librarycache", appId.ToString(CultureInfo.InvariantCulture));
        if (!Directory.Exists(dir))
        {
            return null;
        }

        var direct = Path.Combine(dir, fileName);
        if (File.Exists(direct))
        {
            return direct;
        }

        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var nested = Path.Combine(subDir, fileName);
                if (File.Exists(nested))
                {
                    return nested;
                }
            }
        }
        catch
        {
            // Ignore unreadable cache dirs.
        }

        return null;
    }

    private static string? FindSteamIcon(string steamRoot, uint appId, string installDir)
    {
        return FindLibraryArt(steamRoot, appId, "library_600x900.jpg")
            ?? FindLibraryArt(steamRoot, appId, "header.jpg")
            ?? FindPrimaryExeInDir(installDir);
    }

    private static string? FindPrimaryExeInDir(string installDir)
    {
        try
        {
            return Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(p => !LocalFolderScanner.IsUtilityExecutable(Path.GetFileNameWithoutExtension(p)));
        }
        catch
        {
            return null;
        }
    }
}
