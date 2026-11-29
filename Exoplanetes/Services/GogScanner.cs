using Exoplanetes.Models;
using Microsoft.Win32;

namespace Exoplanetes.Services;

/// <summary>
/// Discovers locally installed GOG / GOG Galaxy games directly from the Windows Registry
/// without filesystem crawling, logins, or external API calls.
/// </summary>
internal static class GogScanner
{
    private static readonly string[] RegistryPaths =
    [
        @"SOFTWARE\WOW6432Node\GOG.com\Games",
        @"SOFTWARE\GOG.com\Games",
    ];

    public static IReadOnlyList<GameEntry> Scan()
    {
        var games = new List<GameEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var regPath in RegistryPaths)
        {
            try
            {
                using var gamesRoot = Registry.LocalMachine.OpenSubKey(regPath);
                if (gamesRoot is null)
                {
                    continue;
                }

                foreach (var subKeyName in gamesRoot.GetSubKeyNames())
                {
                    try
                    {
                        using var gameKey = gamesRoot.OpenSubKey(subKeyName);
                        if (gameKey is null)
                        {
                            continue;
                        }

                        var gameId = ReadRegString(gameKey, "gameID") ?? subKeyName;
                        if (string.IsNullOrWhiteSpace(gameId) || !seenIds.Add(gameId))
                        {
                            continue;
                        }

                        // Skip DLC entries that depend on a parent game when no standalone executable exists.
                        var dependsOn = ReadRegString(gameKey, "dependsOn");
                        var exe = ReadRegString(gameKey, "exe");
                        var installPath = ReadRegString(gameKey, "path");
                        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                        {
                            continue;
                        }

                        var resolvedExe = ResolveExePath(installPath, exe);
                        if (string.IsNullOrEmpty(resolvedExe))
                        {
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(dependsOn) && string.IsNullOrWhiteSpace(ReadRegString(gameKey, "gameName")))
                        {
                            continue;
                        }

                        var title = ReadRegString(gameKey, "gameName")
                            ?? ReadRegString(gameKey, "GAMENAME")
                            ?? LocalFolderScanner.ResolveTitleCached(resolvedExe);

                        if (string.IsNullOrWhiteSpace(title))
                        {
                            continue;
                        }

                        var workingDir = ReadRegString(gameKey, "workingDir");
                        if (string.IsNullOrWhiteSpace(workingDir) || !Directory.Exists(workingDir))
                        {
                            workingDir = Path.GetDirectoryName(resolvedExe) ?? installPath;
                        }

                        var launchParam = ReadRegString(gameKey, "launchParam");
                        var iconPath = FindGogIcon(installPath, gameId, resolvedExe);

                        games.Add(new GameEntry(
                            Store: StoreKind.Gog,
                            SourceId: gameId,
                            Title: title.Trim(),
                            InstallDir: Path.GetFullPath(installPath),
                            LaunchTarget: resolvedExe,
                            WorkingDir: workingDir,
                            IconPath: iconPath,
                            LaunchArguments: string.IsNullOrWhiteSpace(launchParam) ? null : launchParam.Trim()));
                    }
                    catch
                    {
                        // Skip malformed registry entries.
                    }
                }
            }
            catch
            {
                // Ignore inaccessible registry hives.
            }
        }

        return games;
    }

    private static string? ResolveExePath(string installPath, string? rawExe)
    {
        if (!string.IsNullOrWhiteSpace(rawExe))
        {
            var trimmed = rawExe.Trim().Trim('"');
            if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }

            var combined = Path.Combine(installPath, trimmed);
            if (File.Exists(combined))
            {
                return Path.GetFullPath(combined);
            }
        }

        try
        {
            return Directory.EnumerateFiles(installPath, "*.exe", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(p => !LocalFolderScanner.IsUtilityExecutable(Path.GetFileNameWithoutExtension(p)));
        }
        catch
        {
            return null;
        }
    }

    private static string? FindGogIcon(string installPath, string gameId, string fallbackExe)
    {
        var gogIco = Path.Combine(installPath, $"goggame-{gameId}.ico");
        if (File.Exists(gogIco))
        {
            return gogIco;
        }

        try
        {
            var anyIco = Directory.EnumerateFiles(installPath, "goggame-*.ico", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (!string.IsNullOrEmpty(anyIco))
            {
                return anyIco;
            }
        }
        catch
        {
            // Fall back to executable icon.
        }

        return fallbackExe;
    }

    private static string? ReadRegString(RegistryKey key, string valueName) =>
        key.GetValue(valueName) is string s && !string.IsNullOrWhiteSpace(s) ? s : null;
}
