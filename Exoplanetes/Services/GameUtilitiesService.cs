using System.Diagnostics;
using Exoplanetes.Models;
using Microsoft.Win32;

namespace Exoplanetes.Services;

/// <summary>
/// Zero-idle-RAM utilities for opening per-game screenshot folders and PCGamingWiki pages.
/// </summary>
internal static class GameUtilitiesService
{
    public static string? ResolveScreenshotsFolder(GameEntry game)
    {
        // 1) Explicit per-game override
        if (!string.IsNullOrWhiteSpace(game.ScreenshotFolderPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(game.ScreenshotFolderPath.Trim().Trim('"'));
            if (Directory.Exists(expanded))
            {
                return expanded;
            }
        }

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var emuDir = !string.IsNullOrWhiteSpace(game.WorkingDir)
            ? game.WorkingDir
            : (!string.IsNullOrWhiteSpace(game.LaunchTarget) && File.Exists(game.LaunchTarget)
                ? Path.GetDirectoryName(game.LaunchTarget)
                : null);

        // 2) Steam screenshots: <SteamRoot>\userdata\<userId>\760\remote\<appId>\screenshots
        if (game.Store == StoreKind.Steam)
        {
            var steamScreenshots = FindSteamScreenshotsFolder(game.SourceId);
            if (!string.IsNullOrEmpty(steamScreenshots))
            {
                return steamScreenshots;
            }
        }

        // 3) Emulator-specific screenshot directories
        switch (game.Store)
        {
            case StoreKind.RetroArch:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    Path.Combine(appData, "RetroArch", "screenshots")) is { } raDir)
                {
                    return raDir;
                }
                break;

            case StoreKind.Dolphin:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "User", "ScreenShots"),
                    Path.Combine(docs, "Dolphin Emulator", "ScreenShots"),
                    Path.Combine(appData, "Dolphin Emulator", "ScreenShots")) is { } dolphinDir)
                {
                    return dolphinDir;
                }
                break;

            case StoreKind.Pcsx2:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "snaps"),
                    Path.Combine(docs, "PCSX2", "snaps"),
                    Path.Combine(appData, "PCSX2", "snaps")) is { } pcsx2Dir)
                {
                    return pcsx2Dir;
                }
                break;

            case StoreKind.Rpcs3:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    Path.Combine(appData, "rpcs3", "screenshots")) is { } rpcs3Dir)
                {
                    return rpcs3Dir;
                }
                break;

            case StoreKind.Ppsspp:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "memstick", "PSP", "SCREENSHOT"),
                    Path.Combine(docs, "PPSSPP", "PSP", "SCREENSHOT"),
                    Path.Combine(appData, "PPSSPP", "PSP", "SCREENSHOT")) is { } ppssppDir)
                {
                    return ppssppDir;
                }
                break;

            case StoreKind.Ryujinx:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "portable", "screenshots"),
                    Path.Combine(appData, "Ryujinx", "screenshots")) is { } ryuDir)
                {
                    return ryuDir;
                }
                break;

            case StoreKind.Azahar:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "user", "screenshots"),
                    Path.Combine(appData, "Azahar", "screenshots"),
                    Path.Combine(appData, "Citra", "screenshots")) is { } azaharDir)
                {
                    return azaharDir;
                }
                break;

            case StoreKind.Mgba:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    game.InstallDir) is { } mgbaDir)
                {
                    return mgbaDir;
                }
                break;

            case StoreKind.DuckStation:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DuckStation", "screenshots"),
                    Path.Combine(docs, "DuckStation", "screenshots")) is { } duckDir)
                {
                    return duckDir;
                }
                break;

            case StoreKind.Cemu:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    CombineIfValid(emuDir, "portable", "screenshots"),
                    Path.Combine(appData, "Cemu", "screenshots")) is { } cemuDir)
                {
                    return cemuDir;
                }
                break;

            case StoreKind.Xenia:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "screenshots"),
                    Path.Combine(docs, "Xenia", "screenshots")) is { } xeniaDir)
                {
                    return xeniaDir;
                }
                break;

            case StoreKind.ShadPs4:
                if (FirstExistingDir(
                    CombineIfValid(emuDir, "user", "screenshots"),
                    Path.Combine(appData, "shadPS4", "screenshots")) is { } shadDir)
                {
                    return shadDir;
                }
                break;
        }

        // 4) Per-game local "screenshots" subfolder
        if (!string.IsNullOrWhiteSpace(game.InstallDir))
        {
            if (FirstExistingDir(
                Path.Combine(game.InstallDir, "screenshots"),
                Path.Combine(game.InstallDir, "Screenshots")) is { } localSub)
            {
                return localSub;
            }
        }

        // 5) Fallback to Windows Game Bar Captures or Pictures\Screenshots
        return FirstExistingDir(
            Path.Combine(userProfile, "Videos", "Captures"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"));
    }

    public static (bool Ok, string Message) OpenScreenshotsFolder(GameEntry game)
    {
        var folder = ResolveScreenshotsFolder(game);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return (false, "No screenshots folder found. Set one in Edit Game (Ctrl+E) -> Browse Screenshots Folder.");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
            return (true, folder);
        }
        catch (Exception ex)
        {
            return (false, $"Could not open screenshots folder: {ex.Message}");
        }
    }

    public static (bool Ok, string? Error) OpenPcGamingWiki(GameEntry game)
    {
        try
        {
            string url;
            var steamId = game.Store == StoreKind.Steam ? game.SourceId : game.SteamAppIdOverride;
            if (!string.IsNullOrWhiteSpace(steamId) && uint.TryParse(steamId.Trim(), out uint appId) && appId > 0)
            {
                url = $"https://www.pcgamingwiki.com/api/appid.php?appid={appId}";
            }
            else
            {
                url = $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(game.Title)}";
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true,
            });
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static string? FindSteamRoot()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var path = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var normalized = path.Replace('/', '\\');
                if (Directory.Exists(normalized))
                {
                    return normalized;
                }
            }
        }
        catch
        {
            // Ignore registry errors.
        }

        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var defaultPath = Path.Combine(pf86, "Steam");
        return Directory.Exists(defaultPath) ? defaultPath : null;
    }

    private static string? FindSteamScreenshotsFolder(string appId)
    {
        var steamRoot = FindSteamRoot();
        if (string.IsNullOrEmpty(steamRoot))
        {
            return null;
        }

        var userDataDir = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(userDataDir))
        {
            return null;
        }

        string? bestMatch = null;
        DateTime bestTime = DateTime.MinValue;

        try
        {
            foreach (var userDir in Directory.EnumerateDirectories(userDataDir))
            {
                var candidate = Path.Combine(userDir, "760", "remote", appId, "screenshots");
                if (Directory.Exists(candidate))
                {
                    var wt = Directory.GetLastWriteTimeUtc(candidate);
                    if (bestMatch is null || wt > bestTime)
                    {
                        bestMatch = candidate;
                        bestTime = wt;
                    }
                }
            }
        }
        catch
        {
            // Ignore IO errors.
        }

        return bestMatch;
    }

    private static string? CombineIfValid(string? root, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var current = root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
        }
        return current;
    }

    private static string? FirstExistingDir(params string?[] candidates)
    {
        foreach (var dir in candidates)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                return dir;
            }
        }
        return null;
    }
}
