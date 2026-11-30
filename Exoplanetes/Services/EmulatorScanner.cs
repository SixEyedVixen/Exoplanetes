using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

internal sealed class RetroArchPlaylistDto
{
    [JsonPropertyName("default_core_path")]
    public string? DefaultCorePath { get; set; }

    [JsonPropertyName("items")]
    public List<RetroArchPlaylistItemDto>? Items { get; set; }
}

internal sealed class RetroArchPlaylistItemDto
{
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("core_path")]
    public string? CorePath { get; set; }

    [JsonPropertyName("db_name")]
    public string? DbName { get; set; }
}

internal sealed class RyujinxConfigDto
{
    [JsonPropertyName("game_dirs")]
    public List<string>? GameDirs { get; set; }
}

[JsonSerializable(typeof(RetroArchPlaylistDto))]
[JsonSerializable(typeof(RyujinxConfigDto))]
internal sealed partial class EmulatorJsonContext : JsonSerializerContext;

/// <summary>
/// Discovers console &amp; handheld ROMs from installed/portable emulators and custom ROM mappings,
/// and builds direct-boot command lines for RetroArch, Dolphin, PCSX2, RPCS3, PPSSPP, Ryujinx, Azahar, and mGBA.
/// Only runs during an explicit manual Library Scan (Ctrl+R).
/// </summary>
internal static class EmulatorScanner
{
    private sealed record CustomMapping(StoreKind Emulator, string? ExePath, string RomFolder, string? CorePath);

    private static readonly string[] DolphinExtensions = [".iso", ".gcm", ".wbfs", ".rvz", ".gcz", ".ciso", ".wia", ".wad", ".dol", ".elf"];
    private static readonly string[] Pcsx2Extensions = [".iso", ".chd", ".cso", ".bin", ".gz"];
    private static readonly string[] PpssppExtensions = [".iso", ".cso", ".chd", ".pbp", ".elf"];
    private static readonly string[] RyujinxExtensions = [".nsp", ".xci", ".nca", ".nro"];
    private static readonly string[] AzaharExtensions = [".cci", ".3ds", ".cxi", ".cia", ".app"];
    private static readonly string[] MgbaExtensions = [".gba", ".gbc", ".gb", ".zip"];
    private static readonly string[] RetroArchExtensions = [".nes", ".sfc", ".smc", ".z64", ".n64", ".v64", ".gba", ".gbc", ".gb", ".nds", ".md", ".gen", ".sms", ".gg", ".32x", ".fds", ".lnx", ".a78", ".a26", ".cue", ".chd", ".iso", ".pbp", ".pce", ".zip", ".7z"];

    public static IReadOnlyList<GameEntry> Scan(SettingsManager settings)
    {
        if (!settings.ScanEmulators)
        {
            return [];
        }

        var results = new List<GameEntry>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var customMappings = ParseCustomMappings(settings.EmulatorRomMappings);

        try
        {
            ScanRetroArch(customMappings, results, seenKeys);
            ScanDolphin(customMappings, results, seenKeys);
            ScanPcsx2(customMappings, results, seenKeys);
            ScanRpcs3(customMappings, results, seenKeys);
            ScanPpsspp(customMappings, results, seenKeys);
            ScanRyujinx(customMappings, results, seenKeys);
            ScanAzahar(customMappings, results, seenKeys);
            ScanMgba(customMappings, results, seenKeys);
        }
        catch
        {
            // Keep any already-discovered emulator entries on unexpected IO errors.
        }

        return results;
    }

    /// <summary>
    /// Builds a direct-launch ProcessStartInfo that boots the emulator straight into the game ROM.
    /// </summary>
    public static ProcessStartInfo? BuildDirectLaunchProcessStartInfo(GameEntry game)
    {
        if (!game.Store.IsEmulator() || string.IsNullOrWhiteSpace(game.LaunchTarget) || !File.Exists(game.LaunchTarget))
        {
            return null;
        }

        var romPath = !string.IsNullOrWhiteSpace(game.RomPath) ? game.RomPath : game.SourceId;
        if (string.IsNullOrWhiteSpace(romPath))
        {
            return null;
        }

        var extraArgs = SplitArguments(game.LaunchArguments);
        var argList = new List<string>(6);

        switch (game.Store)
        {
            case StoreKind.RetroArch:
                if (!string.IsNullOrWhiteSpace(game.EmulatorCorePath) && File.Exists(game.EmulatorCorePath))
                {
                    argList.Add("-L");
                    argList.Add(game.EmulatorCorePath);
                }
                argList.Add(romPath);
                break;

            case StoreKind.Dolphin:
                argList.Add("-b");
                argList.Add("-e");
                argList.Add(romPath);
                break;

            case StoreKind.Pcsx2:
                argList.Add("-g");
                argList.Add(romPath);
                break;

            case StoreKind.Rpcs3:
                argList.Add("--no-gui");
                argList.Add(romPath);
                break;

            case StoreKind.Ppsspp:
                argList.Add(romPath);
                argList.Add("--fullscreen");
                break;

            case StoreKind.Ryujinx:
            case StoreKind.Azahar:
            case StoreKind.Mgba:
                argList.Add(romPath);
                break;
        }

        foreach (var extra in extraArgs)
        {
            argList.Add(extra);
        }

        var workingDir = !string.IsNullOrWhiteSpace(game.WorkingDir) && Directory.Exists(game.WorkingDir)
            ? game.WorkingDir
            : Path.GetDirectoryName(game.LaunchTarget) ?? string.Empty;

        if (game.RunAsAdmin)
        {
            var psiElevated = new ProcessStartInfo
            {
                FileName = game.LaunchTarget,
                Arguments = string.Join(" ", argList.Select(QuoteArg)),
                UseShellExecute = true,
                Verb = "runas",
            };
            if (!string.IsNullOrEmpty(workingDir))
            {
                psiElevated.WorkingDirectory = workingDir;
            }
            return psiElevated;
        }

        var psi = new ProcessStartInfo
        {
            FileName = game.LaunchTarget,
            UseShellExecute = false,
        };
        if (!string.IsNullOrEmpty(workingDir))
        {
            psi.WorkingDirectory = workingDir;
        }

        foreach (var arg in argList)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    private static void ScanRetroArch(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.RetroArch).ToList();
        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "retroarch.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RetroArch", "retroarch.exe"),
            @"C:\RetroArch-Win64\retroarch.exe",
            @"C:\RetroArch\retroarch.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RetroArch", "retroarch.exe"));

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var raDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var appDataRa = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RetroArch");
        var playlistDirs = new[] { Path.Combine(raDir, "playlists"), Path.Combine(appDataRa, "playlists") }
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var thumbRoots = new[] { Path.Combine(raDir, "thumbnails"), Path.Combine(appDataRa, "thumbnails") }
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var playlistDir in playlistDirs)
        {
            foreach (var lplFile in SafeEnumerateFiles(playlistDir, "*.lpl", SearchOption.TopDirectoryOnly))
            {
                ParseRetroArchPlaylist(lplFile, exePath, raDir, thumbRoots, results, seenKeys);
            }
        }

        // Also scan any explicit RetroArch custom ROM folder mappings
        foreach (var map in mappings)
        {
            var effectiveExe = !string.IsNullOrWhiteSpace(map.ExePath) && File.Exists(map.ExePath) ? map.ExePath : exePath;
            ScanRomDirectory(
                StoreKind.RetroArch,
                effectiveExe,
                map.RomFolder,
                RetroArchExtensions,
                corePath: map.CorePath,
                coverDir: null,
                results,
                seenKeys);
        }
    }

    private static void ParseRetroArchPlaylist(
        string lplPath,
        string exePath,
        string raDir,
        List<string> thumbRoots,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        try
        {
            var raw = File.ReadAllText(lplPath);
            var trimmed = raw.TrimStart();
            var playlistName = Path.GetFileNameWithoutExtension(lplPath);

            if (trimmed.StartsWith('{'))
            {
                var dto = JsonSerializer.Deserialize(trimmed, EmulatorJsonContext.Default.RetroArchPlaylistDto);
                if (dto?.Items is null)
                {
                    return;
                }

                foreach (var item in dto.Items)
                {
                    if (string.IsNullOrWhiteSpace(item.Path))
                    {
                        continue;
                    }

                    // RetroArch archive paths can look like "C:\roms\game.zip#inner.sfc"
                    var romPath = item.Path.Trim();
                    var physicalPath = romPath.Contains('#', StringComparison.Ordinal)
                        ? romPath[..romPath.IndexOf('#', StringComparison.Ordinal)]
                        : romPath;

                    if (!File.Exists(physicalPath))
                    {
                        continue;
                    }

                    var core = ResolveRetroArchCore(item.CorePath, dto.DefaultCorePath, raDir);
                    var title = !string.IsNullOrWhiteSpace(item.Label)
                        ? item.Label.Trim()
                        : CleanRomTitle(Path.GetFileNameWithoutExtension(physicalPath));
                    var dbName = !string.IsNullOrWhiteSpace(item.DbName)
                        ? Path.GetFileNameWithoutExtension(item.DbName)
                        : playlistName;

                    var (iconPath, heroPath) = FindRetroArchThumbnails(thumbRoots, dbName, title);

                    AddEmulatorGame(
                        StoreKind.RetroArch,
                        exePath,
                        romPath,
                        Path.GetDirectoryName(physicalPath) ?? string.Empty,
                        title,
                        core,
                        iconPath,
                        heroPath,
                        results,
                        seenKeys);
                }
            }
            else
            {
                // Legacy 6-line .lpl playlist format
                var lines = File.ReadAllLines(lplPath);
                for (int i = 0; i + 5 < lines.Length; i += 6)
                {
                    var romPath = lines[i].Trim();
                    var label = lines[i + 1].Trim();
                    var corePath = lines[i + 2].Trim();
                    var dbName = Path.GetFileNameWithoutExtension(lines[i + 5].Trim());

                    var physicalPath = romPath.Contains('#', StringComparison.Ordinal)
                        ? romPath[..romPath.IndexOf('#', StringComparison.Ordinal)]
                        : romPath;

                    if (string.IsNullOrWhiteSpace(physicalPath) || !File.Exists(physicalPath))
                    {
                        continue;
                    }

                    var core = ResolveRetroArchCore(corePath, null, raDir);
                    var title = !string.IsNullOrWhiteSpace(label)
                        ? label
                        : CleanRomTitle(Path.GetFileNameWithoutExtension(physicalPath));
                    var (iconPath, heroPath) = FindRetroArchThumbnails(thumbRoots, string.IsNullOrWhiteSpace(dbName) ? playlistName : dbName, title);

                    AddEmulatorGame(
                        StoreKind.RetroArch,
                        exePath,
                        romPath,
                        Path.GetDirectoryName(physicalPath) ?? string.Empty,
                        title,
                        core,
                        iconPath,
                        heroPath,
                        results,
                        seenKeys);
                }
            }
        }
        catch
        {
            // Skip malformed playlists.
        }
    }

    private static string? ResolveRetroArchCore(string? itemCore, string? defaultCore, string raDir)
    {
        foreach (var candidate in new[] { itemCore, defaultCore })
        {
            if (string.IsNullOrWhiteSpace(candidate)
                || string.Equals(candidate, "DETECT", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var expanded = Environment.ExpandEnvironmentVariables(candidate.Trim());
            if (File.Exists(expanded))
            {
                return expanded;
            }

            var relative = Path.Combine(raDir, "cores", Path.GetFileName(expanded));
            if (File.Exists(relative))
            {
                return relative;
            }
        }

        return null;
    }

    private static (string? IconPath, string? HeroPath) FindRetroArchThumbnails(
        List<string> thumbRoots,
        string playlistName,
        string label)
    {
        if (thumbRoots.Count == 0 || string.IsNullOrWhiteSpace(playlistName) || string.IsNullOrWhiteSpace(label))
        {
            return (null, null);
        }

        // Libretro replaces & * / : ` < > ? \ | " with _
        var sanitized = SanitizeLibretroName(label) + ".png";
        string? icon = null;
        string? hero = null;

        foreach (var root in thumbRoots)
        {
            var box = Path.Combine(root, playlistName, "Named_Boxarts", sanitized);
            var snap = Path.Combine(root, playlistName, "Named_Snaps", sanitized);
            var title = Path.Combine(root, playlistName, "Named_Titles", sanitized);

            icon ??= File.Exists(box) ? box : (File.Exists(title) ? title : null);
            hero ??= File.Exists(snap) ? snap : (File.Exists(title) ? title : null);
        }

        return (icon, hero);
    }

    private static void ScanDolphin(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Dolphin).ToList();
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "Dolphin.exe",
            Path.Combine(pf, "Dolphin-x64", "Dolphin.exe"),
            Path.Combine(pf, "Dolphin", "Dolphin.exe"),
            Path.Combine(localAppData, "Programs", "Dolphin", "Dolphin.exe"),
            @"C:\Emulators\Dolphin\Dolphin.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var romDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var iniPath in new[]
        {
            Path.Combine(emuDir, "User", "Config", "Dolphin.ini"),
            Path.Combine(appData, "Dolphin Emulator", "Config", "Dolphin.ini"),
            Path.Combine(docs, "Dolphin Emulator", "Config", "Dolphin.ini"),
        })
        {
            foreach (var dir in ReadIniPrefixValues(iniPath, "ISOPath"))
            {
                romDirs.Add(dir);
            }
        }

        foreach (var map in mappings)
        {
            romDirs.Add(map.RomFolder);
        }

        var coverDir = FirstExistingDirectory(
            Path.Combine(emuDir, "User", "Cache", "GameCovers"),
            Path.Combine(appData, "Dolphin Emulator", "Cache", "GameCovers"),
            Path.Combine(docs, "Dolphin Emulator", "Cache", "GameCovers"));

        foreach (var dir in romDirs)
        {
            ScanRomDirectory(StoreKind.Dolphin, exePath, dir, DolphinExtensions, null, coverDir, results, seenKeys);
        }
    }

    private static void ScanPcsx2(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Pcsx2).ToList();
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "pcsx2-qt.exe",
            Path.Combine(pf, "PCSX2", "pcsx2-qt.exe"),
            Path.Combine(localAppData, "Programs", "PCSX2", "pcsx2-qt.exe"),
            @"C:\Emulators\PCSX2\pcsx2-qt.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var romDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var iniPath in new[]
        {
            Path.Combine(emuDir, "inis", "PCSX2.ini"),
            Path.Combine(docs, "PCSX2", "inis", "PCSX2.ini"),
            Path.Combine(appData, "PCSX2", "inis", "PCSX2.ini"),
        })
        {
            foreach (var dir in ReadIniSectionValues(iniPath, "GameList", "Paths", "RecursivePaths"))
            {
                romDirs.Add(dir);
            }
        }

        foreach (var map in mappings)
        {
            romDirs.Add(map.RomFolder);
        }

        var coverDir = FirstExistingDirectory(
            Path.Combine(emuDir, "covers"),
            Path.Combine(docs, "PCSX2", "covers"),
            Path.Combine(appData, "PCSX2", "covers"));

        foreach (var dir in romDirs)
        {
            ScanRomDirectory(StoreKind.Pcsx2, exePath, dir, Pcsx2Extensions, null, coverDir, results, seenKeys);
        }
    }

    private static void ScanRpcs3(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Rpcs3).ToList();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "rpcs3.exe",
            Path.Combine(pf, "RPCS3", "rpcs3.exe"),
            @"C:\Emulators\RPCS3\rpcs3.exe",
            @"C:\RPCS3\rpcs3.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Parse games.yml (TitleID: /path/to/game)
        foreach (var yml in new[] { Path.Combine(emuDir, "games.yml"), Path.Combine(appData, "rpcs3", "games.yml") })
        {
            if (!File.Exists(yml))
            {
                continue;
            }

            try
            {
                foreach (var line in File.ReadLines(yml))
                {
                    var colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon <= 0 || colon + 1 >= line.Length)
                    {
                        continue;
                    }

                    var titleId = line[..colon].Trim();
                    var rawPath = line[(colon + 1)..].Trim().Trim('"').Trim('\'').Replace('/', '\\');
                    if (string.IsNullOrWhiteSpace(rawPath) || !Directory.Exists(rawPath))
                    {
                        continue;
                    }

                    AddRpcs3GameFolder(exePath, rawPath, titleId, results, seenKeys);
                }
            }
            catch
            {
                // Ignore malformed games.yml.
            }
        }

        // Standard dev_hdd0\game installed titles + custom folders
        var hddGameDir = Path.Combine(emuDir, "dev_hdd0", "game");
        if (Directory.Exists(hddGameDir))
        {
            candidateRoots.Add(hddGameDir);
        }

        foreach (var map in mappings)
        {
            candidateRoots.Add(map.RomFolder);
        }

        foreach (var root in candidateRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var sub in SafeEnumerateDirectories(root))
            {
                AddRpcs3GameFolder(exePath, sub, Path.GetFileName(sub), results, seenKeys);
            }
        }
    }

    private static void AddRpcs3GameFolder(
        string exePath,
        string gameFolder,
        string fallbackId,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var eboot = FirstExistingFile(
            Path.Combine(gameFolder, "USRDIR", "EBOOT.BIN"),
            Path.Combine(gameFolder, "PS3_GAME", "USRDIR", "EBOOT.BIN"));

        if (string.IsNullOrEmpty(eboot))
        {
            return;
        }

        var metaDir = Directory.Exists(Path.Combine(gameFolder, "PS3_GAME"))
            ? Path.Combine(gameFolder, "PS3_GAME")
            : gameFolder;

        var icon = FirstExistingFile(Path.Combine(metaDir, "ICON0.PNG"));
        var hero = FirstExistingFile(Path.Combine(metaDir, "PIC1.PNG"));
        var sfoTitle = TryReadParamSfoTitle(Path.Combine(metaDir, "PARAM.SFO"));
        var title = !string.IsNullOrWhiteSpace(sfoTitle)
            ? sfoTitle
            : CleanRomTitle(Path.GetFileName(gameFolder));

        if (string.IsNullOrWhiteSpace(title))
        {
            title = fallbackId;
        }

        AddEmulatorGame(
            StoreKind.Rpcs3,
            exePath,
            eboot,
            gameFolder,
            title,
            corePath: null,
            iconPath: icon,
            heroPath: hero,
            results,
            seenKeys);
    }

    private static void ScanPpsspp(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Ppsspp).ToList();
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "PPSSPPWindows64.exe",
            Path.Combine(pf, "PPSSPP", "PPSSPPWindows64.exe"),
            @"C:\Emulators\PPSSPP\PPSSPPWindows64.exe",
            @"C:\PPSSPP\PPSSPPWindows64.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        foreach (var iniPath in new[]
        {
            Path.Combine(emuDir, "memstick", "PSP", "SYSTEM", "ppsspp.ini"),
            Path.Combine(docs, "PPSSPP", "PSP", "SYSTEM", "ppsspp.ini"),
            Path.Combine(appData, "PPSSPP", "PSP", "SYSTEM", "ppsspp.ini"),
        })
        {
            foreach (var romPath in ReadIniSectionAllValues(iniPath, "Recent"))
            {
                if (File.Exists(romPath) && HasExtension(romPath, PpssppExtensions))
                {
                    AddEmulatorGame(
                        StoreKind.Ppsspp,
                        exePath,
                        romPath,
                        Path.GetDirectoryName(romPath) ?? string.Empty,
                        CleanRomTitle(Path.GetFileNameWithoutExtension(romPath)),
                        null,
                        null,
                        null,
                        results,
                        seenKeys);
                }
            }
        }

        foreach (var map in mappings)
        {
            ScanRomDirectory(StoreKind.Ppsspp, exePath, map.RomFolder, PpssppExtensions, null, null, results, seenKeys);
        }
    }

    private static void ScanRyujinx(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Ryujinx).ToList();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "Ryujinx.exe",
            Path.Combine(pf, "Ryujinx", "Ryujinx.exe"),
            @"C:\Emulators\Ryujinx\Ryujinx.exe",
            @"C:\Ryujinx\Ryujinx.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var romDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cfgPath in new[]
        {
            Path.Combine(emuDir, "portable", "Config.json"),
            Path.Combine(appData, "Ryujinx", "Config.json"),
        })
        {
            if (!File.Exists(cfgPath))
            {
                continue;
            }

            try
            {
                var cfg = JsonSerializer.Deserialize(File.ReadAllText(cfgPath), EmulatorJsonContext.Default.RyujinxConfigDto);
                if (cfg?.GameDirs is not null)
                {
                    foreach (var dir in cfg.GameDirs)
                    {
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            romDirs.Add(dir);
                        }
                    }
                }
            }
            catch
            {
                // Ignore malformed Config.json.
            }
        }

        foreach (var map in mappings)
        {
            romDirs.Add(map.RomFolder);
        }

        foreach (var dir in romDirs)
        {
            ScanRomDirectory(StoreKind.Ryujinx, exePath, dir, RyujinxExtensions, null, null, results, seenKeys);
        }
    }

    private static void ScanAzahar(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Azahar).ToList();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "azahar.exe",
            Path.Combine(localAppData, "Azahar", "azahar.exe"),
            Path.Combine(pf, "Azahar", "azahar.exe"),
            @"C:\Emulators\Azahar\azahar.exe",
            Path.Combine(localAppData, "Lime3DS", "lime3ds-gui.exe"),
            Path.Combine(localAppData, "Citra", "canary-mingw", "citra-qt.exe"));

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var emuDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var romDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var iniPath in new[]
        {
            Path.Combine(emuDir, "user", "config", "qt-config.ini"),
            Path.Combine(appData, "Azahar", "config", "qt-config.ini"),
            Path.Combine(appData, "Lime3DS", "config", "qt-config.ini"),
            Path.Combine(appData, "Citra", "config", "qt-config.ini"),
        })
        {
            foreach (var dir in ReadQtGameDirs(iniPath))
            {
                romDirs.Add(dir);
            }
        }

        foreach (var map in mappings)
        {
            romDirs.Add(map.RomFolder);
        }

        foreach (var dir in romDirs)
        {
            ScanRomDirectory(StoreKind.Azahar, exePath, dir, AzaharExtensions, null, null, results, seenKeys);
        }
    }

    private static void ScanMgba(
        List<CustomMapping> customMappings,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        var mappings = customMappings.Where(m => m.Emulator == StoreKind.Mgba).ToList();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var exePath = FindExecutable(
            mappings.Select(m => m.ExePath),
            "mGBA.exe",
            Path.Combine(pf, "mGBA", "mGBA.exe"),
            Path.Combine(pf, "mGBA", "mgba-qt.exe"),
            @"C:\Emulators\mGBA\mGBA.exe",
            @"C:\Emulators\mGBA\mgba-qt.exe");

        if (string.IsNullOrEmpty(exePath))
        {
            return;
        }

        var qtIni = Path.Combine(appData, "mGBA", "qt.ini");
        if (File.Exists(qtIni))
        {
            foreach (var romPath in ReadIniPrefixValues(qtIni, "mru"))
            {
                if (File.Exists(romPath) && HasExtension(romPath, MgbaExtensions))
                {
                    AddEmulatorGame(
                        StoreKind.Mgba,
                        exePath,
                        romPath,
                        Path.GetDirectoryName(romPath) ?? string.Empty,
                        CleanRomTitle(Path.GetFileNameWithoutExtension(romPath)),
                        null,
                        null,
                        null,
                        results,
                        seenKeys);
                }
            }
        }

        foreach (var map in mappings)
        {
            ScanRomDirectory(StoreKind.Mgba, exePath, map.RomFolder, MgbaExtensions, null, null, results, seenKeys);
        }
    }

    private static void ScanRomDirectory(
        StoreKind store,
        string exePath,
        string romFolder,
        string[] allowedExtensions,
        string? corePath,
        string? coverDir,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        if (string.IsNullOrWhiteSpace(romFolder) || !Directory.Exists(romFolder))
        {
            return;
        }

        foreach (var file in SafeEnumerateFiles(romFolder, "*", SearchOption.AllDirectories, maxDepth: 2))
        {
            if (!HasExtension(file, allowedExtensions))
            {
                continue;
            }

            var rawBase = Path.GetFileNameWithoutExtension(file);
            var title = CleanRomTitle(rawBase);
            var iconPath = FindMatchingCover(coverDir, rawBase, title)
                ?? FindSiblingArtwork(Path.GetDirectoryName(file), rawBase);

            AddEmulatorGame(
                store,
                exePath,
                file,
                Path.GetDirectoryName(file) ?? romFolder,
                title,
                corePath,
                iconPath,
                heroPath: null,
                results,
                seenKeys);
        }
    }

    private static void AddEmulatorGame(
        StoreKind store,
        string exePath,
        string romPath,
        string installDir,
        string title,
        string? corePath,
        string? iconPath,
        string? heroPath,
        List<GameEntry> results,
        HashSet<string> seenKeys)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(romPath))
        {
            return;
        }

        var sourceId = romPath.ToLowerInvariant();
        var dedupeKey = $"{store}:{sourceId}";
        if (!seenKeys.Add(dedupeKey))
        {
            return;
        }

        results.Add(new GameEntry(
            Store: store,
            SourceId: sourceId,
            Title: title,
            InstallDir: installDir,
            LaunchTarget: exePath,
            WorkingDir: Path.GetDirectoryName(exePath),
            IconPath: iconPath ?? exePath,
            HeroPath: heroPath,
            EmulatorCorePath: corePath,
            RomPath: romPath));
    }

    private static List<CustomMapping> ParseCustomMappings(string raw)
    {
        var list = new List<CustomMapping>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return list;
        }

        foreach (var rawLine in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith('#'))
            {
                continue;
            }

            var parts = rawLine.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            if (!TryParseEmulatorKind(parts[0], out var emu))
            {
                continue;
            }

            string? exePath = null;
            string romFolder;
            string? corePath = null;

            if (parts.Length == 2)
            {
                romFolder = Environment.ExpandEnvironmentVariables(parts[1].Trim('"'));
            }
            else
            {
                exePath = string.IsNullOrWhiteSpace(parts[1]) ? null : Environment.ExpandEnvironmentVariables(parts[1].Trim('"'));
                romFolder = Environment.ExpandEnvironmentVariables(parts[2].Trim('"'));
                if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
                {
                    corePath = Environment.ExpandEnvironmentVariables(parts[3].Trim('"'));
                }
            }

            if (!string.IsNullOrWhiteSpace(romFolder))
            {
                list.Add(new CustomMapping(emu, exePath, romFolder, corePath));
            }
        }

        return list;
    }

    private static bool TryParseEmulatorKind(string raw, out StoreKind kind)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "retroarch":
            case "ra":
                kind = StoreKind.RetroArch;
                return true;
            case "dolphin":
            case "gc":
            case "wii":
                kind = StoreKind.Dolphin;
                return true;
            case "pcsx2":
            case "ps2":
                kind = StoreKind.Pcsx2;
                return true;
            case "rpcs3":
            case "ps3":
                kind = StoreKind.Rpcs3;
                return true;
            case "ppsspp":
            case "psp":
                kind = StoreKind.Ppsspp;
                return true;
            case "ryujinx":
            case "switch":
                kind = StoreKind.Ryujinx;
                return true;
            case "azahar":
            case "3ds":
            case "citra":
            case "lime3ds":
                kind = StoreKind.Azahar;
                return true;
            case "mgba":
            case "gba":
            case "gb":
            case "gbc":
                kind = StoreKind.Mgba;
                return true;
            default:
                kind = StoreKind.Local;
                return false;
        }
    }

    private static string? FindExecutable(IEnumerable<string?> customCandidates, string exeFileName, params string[] defaultPaths)
    {
        foreach (var candidate in customCandidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var path in defaultPaths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        // Check PATH for the emulator binary
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), exeFileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Skip malformed PATH segments.
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> ReadIniPrefixValues(string iniPath, string keyPrefix)
    {
        if (!File.Exists(iniPath))
        {
            yield break;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(iniPath);
        }
        catch
        {
            yield break;
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!line.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || eq + 1 >= line.Length)
            {
                continue;
            }

            var val = line[(eq + 1)..].Trim().Trim('"').Replace('/', '\\');
            if (!string.IsNullOrWhiteSpace(val))
            {
                yield return val;
            }
        }
    }

    private static IEnumerable<string> ReadIniSectionValues(string iniPath, string sectionName, params string[] keys)
    {
        if (!File.Exists(iniPath))
        {
            yield break;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(iniPath);
        }
        catch
        {
            yield break;
        }

        bool inSection = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = line[1..^1].Trim().Equals(sectionName, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || eq + 1 >= line.Length)
            {
                continue;
            }

            var key = line[..eq].Trim();
            if (!keys.Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var val = line[(eq + 1)..].Trim().Trim('"').Replace('/', '\\');
            if (!string.IsNullOrWhiteSpace(val) && Directory.Exists(val))
            {
                yield return val;
            }
        }
    }

    private static IEnumerable<string> ReadIniSectionAllValues(string iniPath, string sectionName)
    {
        if (!File.Exists(iniPath))
        {
            yield break;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(iniPath);
        }
        catch
        {
            yield break;
        }

        bool inSection = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = line[1..^1].Trim().Equals(sectionName, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || eq + 1 >= line.Length)
            {
                continue;
            }

            var val = line[(eq + 1)..].Trim().Trim('"').Replace('/', '\\');
            if (!string.IsNullOrWhiteSpace(val))
            {
                yield return val;
            }
        }
    }

    private static IEnumerable<string> ReadQtGameDirs(string iniPath)
    {
        if (!File.Exists(iniPath))
        {
            yield break;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(iniPath);
        }
        catch
        {
            yield break;
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!line.Contains("gamedirs", StringComparison.OrdinalIgnoreCase)
                || !line.Contains("path=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || eq + 1 >= line.Length)
            {
                continue;
            }

            var val = line[(eq + 1)..].Trim().Trim('"').Replace('/', '\\');
            if (Directory.Exists(val))
            {
                yield return val;
            }
        }
    }

    /// <summary>
    /// Lightweight binary reader for PS3 PARAM.SFO to extract the UTF-8 TITLE field without external libraries.
    /// </summary>
    private static string? TryReadParamSfoTitle(string sfoPath)
    {
        if (!File.Exists(sfoPath))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(sfoPath);
            if (bytes.Length < 20 || bytes[0] != 0x00 || bytes[1] != (byte)'P' || bytes[2] != (byte)'S' || bytes[3] != (byte)'F')
            {
                return null;
            }

            int keyTableStart = BitConverter.ToInt32(bytes, 8);
            int dataTableStart = BitConverter.ToInt32(bytes, 12);
            int entriesCount = BitConverter.ToInt32(bytes, 16);

            for (int i = 0; i < entriesCount; i++)
            {
                int entryPos = 20 + (i * 16);
                if (entryPos + 16 > bytes.Length)
                {
                    break;
                }

                ushort keyOffset = BitConverter.ToUInt16(bytes, entryPos);
                int dataLen = BitConverter.ToInt32(bytes, entryPos + 4);
                int dataOffset = BitConverter.ToInt32(bytes, entryPos + 12);

                int keyAbs = keyTableStart + keyOffset;
                if (keyAbs < 0 || keyAbs >= bytes.Length)
                {
                    continue;
                }

                int keyEnd = Array.IndexOf(bytes, (byte)0, keyAbs);
                if (keyEnd <= keyAbs)
                {
                    continue;
                }

                var keyName = Encoding.UTF8.GetString(bytes, keyAbs, keyEnd - keyAbs);
                if (!keyName.Equals("TITLE", StringComparison.Ordinal))
                {
                    continue;
                }

                int dataAbs = dataTableStart + dataOffset;
                if (dataAbs >= 0 && dataLen > 0 && dataAbs + dataLen <= bytes.Length)
                {
                    var rawTitle = Encoding.UTF8.GetString(bytes, dataAbs, dataLen).TrimEnd('\0').Trim();
                    return rawTitle.Replace('\n', ' ').Replace("  ", " ", StringComparison.Ordinal);
                }
            }
        }
        catch
        {
            // Ignore malformed PARAM.SFO files.
        }

        return null;
    }

    private static string? FindMatchingCover(string? coverDir, string rawFileName, string cleanTitle)
    {
        if (string.IsNullOrWhiteSpace(coverDir) || !Directory.Exists(coverDir))
        {
            return null;
        }

        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
        {
            var direct = Path.Combine(coverDir, rawFileName + ext);
            if (File.Exists(direct))
            {
                return direct;
            }

            var clean = Path.Combine(coverDir, cleanTitle + ext);
            if (File.Exists(clean))
            {
                return clean;
            }
        }

        return null;
    }

    private static string? FindSiblingArtwork(string? romDir, string rawFileName)
    {
        if (string.IsNullOrWhiteSpace(romDir) || !Directory.Exists(romDir))
        {
            return null;
        }

        foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
        {
            var candidate = Path.Combine(romDir, rawFileName + ext);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    internal static string CleanRomTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        // Strip trailing region/revision tags like "(USA)", "[!]", "(Rev 1)" for clean searching & IGDB matching.
        var sb = new StringBuilder(raw.Length);
        int parenDepth = 0;
        int bracketDepth = 0;
        foreach (char c in raw)
        {
            if (c == '(')
            {
                parenDepth++;
                continue;
            }
            if (c == ')' && parenDepth > 0)
            {
                parenDepth--;
                continue;
            }
            if (c == '[')
            {
                bracketDepth++;
                continue;
            }
            if (c == ']' && bracketDepth > 0)
            {
                bracketDepth--;
                continue;
            }
            if (parenDepth == 0 && bracketDepth == 0)
            {
                sb.Append(c == '_' ? ' ' : c);
            }
        }

        var cleaned = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? raw.Trim() : cleaned;
    }

    private static string SanitizeLibretroName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(c is '&' or '*' or '/' or ':' or '`' or '<' or '>' or '?' or '\\' or '|' or '"' ? '_' : c);
        }
        return sb.ToString();
    }

    private static bool HasExtension(string path, string[] extensions)
    {
        var ext = Path.GetExtension(path);
        foreach (var allowed in extensions)
        {
            if (ext.Equals(allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root, string pattern, SearchOption option, int maxDepth = 1)
    {
        if (option == SearchOption.TopDirectoryOnly || maxDepth <= 1)
        {
            string[] topFiles;
            try
            {
                topFiles = Directory.GetFiles(root, pattern, SearchOption.TopDirectoryOnly);
            }
            catch
            {
                yield break;
            }

            foreach (var f in topFiles)
            {
                yield return f;
            }
            yield break;
        }

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 1));

        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            string[] files;
            try
            {
                files = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var f in files)
            {
                yield return f;
            }

            if (depth < maxDepth)
            {
                foreach (var sub in SafeEnumerateDirectories(dir))
                {
                    queue.Enqueue((sub, depth + 1));
                }
            }
        }
    }

    private static string[] SafeEnumerateDirectories(string dir)
    {
        try
        {
            return Directory.GetDirectories(dir);
        }
        catch
        {
            return [];
        }
    }

    private static string? FirstExistingFile(params string[] paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }
        return null;
    }

    private static string? FirstExistingDirectory(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            if (Directory.Exists(dir))
            {
                return dir;
            }
        }
        return null;
    }

    private static List<string> SplitArguments(string? raw)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return args;
        }

        var current = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in raw)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args;
    }

    private static string QuoteArg(string arg) =>
        arg.Contains(' ', StringComparison.Ordinal) || arg.Contains('"', StringComparison.Ordinal)
            ? $"\"{arg.Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : arg;
}
