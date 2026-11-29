using System.Text;
using System.Xml;
using Exoplanetes.Models;
using Microsoft.Win32;

namespace Exoplanetes.Services;

/// <summary>
/// Discovers locally installed Xbox / PC Game Pass / Microsoft Store PC games via
/// drive .GamingRoot pointers, streaming MicrosoftGame.config XML manifests,
/// and the local AppModel package registry — zero UWP APIs or logins required.
/// </summary>
internal static class XboxScanner
{
    private static readonly XmlReaderSettings SafeXmlSettings = new()
    {
        IgnoreComments = true,
        IgnoreWhitespace = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    public static IReadOnlyList<GameEntry> Scan()
    {
        var xboxRoots = DiscoverXboxGameRoots();
        if (xboxRoots.Count == 0)
        {
            return [];
        }

        var packageFamilyMap = ReadPackageFamilyMap();
        if (packageFamilyMap.Count == 0)
        {
            return [];
        }

        var games = new List<GameEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rootDir in xboxRoots)
        {
            IEnumerable<string> gameFolders;
            try
            {
                gameFolders = Directory.EnumerateDirectories(rootDir);
            }
            catch
            {
                continue;
            }

            foreach (var gameFolder in gameFolders)
            {
                try
                {
                    var contentDir = Path.Combine(gameFolder, "Content");
                    var configPath = File.Exists(Path.Combine(contentDir, "MicrosoftGame.config"))
                        ? Path.Combine(contentDir, "MicrosoftGame.config")
                        : Path.Combine(gameFolder, "MicrosoftGame.config");

                    if (!File.Exists(configPath))
                    {
                        continue;
                    }

                    var baseDir = Path.GetDirectoryName(configPath) ?? gameFolder;
                    var parsed = ParseMicrosoftGameConfig(configPath);
                    if (parsed is null || string.IsNullOrWhiteSpace(parsed.IdentityName))
                    {
                        continue;
                    }

                    if (!packageFamilyMap.TryGetValue(parsed.IdentityName, out var pfn))
                    {
                        continue;
                    }

                    var appId = !string.IsNullOrWhiteSpace(parsed.ExecutableId) ? parsed.ExecutableId : "App";
                    var sourceId = $"{pfn}!{appId}";
                    if (!seenIds.Add(sourceId))
                    {
                        continue;
                    }

                    var title = ResolveTitle(parsed.DisplayName, gameFolder);
                    var iconPath = ResolveExistingAsset(baseDir, parsed.LogoCandidates);

                    games.Add(new GameEntry(
                        Store: StoreKind.Xbox,
                        SourceId: sourceId,
                        Title: title,
                        InstallDir: Path.GetFullPath(gameFolder),
                        LaunchTarget: $"shell:AppsFolder\\{sourceId}",
                        WorkingDir: Path.GetFullPath(gameFolder),
                        IconPath: iconPath,
                        HeroPath: ResolveExistingAsset(baseDir, parsed.HeroCandidates)));
                }
                catch
                {
                    // Skip malformed or inaccessible Xbox game manifests.
                }
            }
        }

        return games;
    }

    private static List<string> DiscoverXboxGameRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var driveRoot = drive.RootDirectory.FullName;
                var gamingRootFile = Path.Combine(driveRoot, ".GamingRoot");
                if (File.Exists(gamingRootFile))
                {
                    var relativeFolder = ReadGamingRootFolder(gamingRootFile);
                    if (!string.IsNullOrWhiteSpace(relativeFolder))
                    {
                        var candidate = Path.Combine(driveRoot, relativeFolder);
                        if (Directory.Exists(candidate))
                        {
                            roots.Add(Path.GetFullPath(candidate));
                        }
                    }
                }

                var fallbackXboxGames = Path.Combine(driveRoot, "XboxGames");
                if (Directory.Exists(fallbackXboxGames))
                {
                    roots.Add(Path.GetFullPath(fallbackXboxGames));
                }
            }
        }
        catch
        {
            // Ignore drive enumeration failures.
        }

        return [.. roots];
    }

    /// <summary>
    /// Reads the Windows .GamingRoot binary header: 4-byte "RGBX" magic, 4-byte version,
    /// followed by a null-terminated UTF-16LE folder path (e.g. "XboxGames").
    /// </summary>
    private static string? ReadGamingRootFolder(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 10)
            {
                return null;
            }

            if (bytes[0] != (byte)'R' || bytes[1] != (byte)'G' || bytes[2] != (byte)'B' || bytes[3] != (byte)'X')
            {
                return null;
            }

            var raw = Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8);
            var nullIndex = raw.IndexOf('\0');
            if (nullIndex >= 0)
            {
                raw = raw[..nullIndex];
            }

            return raw.Trim().TrimStart('\\', '/');
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadPackageFamilyMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const string packagesKeyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        try
        {
            using var packagesKey = Registry.CurrentUser.OpenSubKey(packagesKeyPath);
            if (packagesKey is null)
            {
                return map;
            }

            foreach (var fullName in packagesKey.GetSubKeyNames())
            {
                if (TryExtractIdentityAndPfn(fullName, out var identityName, out var pfn))
                {
                    map[identityName] = pfn;
                }
            }
        }
        catch
        {
            // Ignore registry errors.
        }

        return map;
    }

    /// <summary>
    /// Extracts IdentityName and PackageFamilyName from a PackageFullName of form:
    /// {IdentityName}_{Major.Minor.Build.Rev}_{Arch}_{ResourceId}_{PublisherId}.
    /// </summary>
    private static bool TryExtractIdentityAndPfn(string fullName, out string identityName, out string packageFamilyName)
    {
        identityName = string.Empty;
        packageFamilyName = string.Empty;

        int lastUnderscore = fullName.LastIndexOf('_');
        if (lastUnderscore <= 0 || lastUnderscore >= fullName.Length - 1)
        {
            return false;
        }

        var publisherId = fullName[(lastUnderscore + 1)..];
        var prefix = fullName[..lastUnderscore];

        // Find the version segment (4 dot-separated numeric parts, e.g. "_1.0.12.0_")
        int searchPos = 0;
        while (searchPos < prefix.Length)
        {
            int underscore = prefix.IndexOf('_', searchPos);
            if (underscore <= 0 || underscore >= prefix.Length - 1)
            {
                break;
            }

            int nextUnderscore = prefix.IndexOf('_', underscore + 1);
            if (nextUnderscore > underscore + 1)
            {
                var segment = prefix.AsSpan(underscore + 1, nextUnderscore - underscore - 1);
                if (IsVersionSegment(segment))
                {
                    identityName = prefix[..underscore];
                    packageFamilyName = $"{identityName}_{publisherId}";
                    return true;
                }
            }

            searchPos = underscore + 1;
        }

        return false;
    }

    private static bool IsVersionSegment(ReadOnlySpan<char> segment)
    {
        int dots = 0;
        bool hasDigit = false;
        foreach (char c in segment)
        {
            if (c == '.')
            {
                if (!hasDigit)
                {
                    return false;
                }
                dots++;
                hasDigit = false;
            }
            else if (char.IsAsciiDigit(c))
            {
                hasDigit = true;
            }
            else
            {
                return false;
            }
        }
        return dots == 3 && hasDigit;
    }

    private static ParsedGameConfig? ParseMicrosoftGameConfig(string configPath)
    {
        string? identityName = null;
        string? executableId = null;
        string? displayName = null;
        var logoCandidates = new List<string>(3);
        var heroCandidates = new List<string>(2);

        using var stream = File.OpenRead(configPath);
        using var reader = XmlReader.Create(stream, SafeXmlSettings);

        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.Name.Equals("Identity", StringComparison.OrdinalIgnoreCase))
            {
                identityName = reader.GetAttribute("Name");
            }
            else if (reader.Name.Equals("Executable", StringComparison.OrdinalIgnoreCase) && executableId is null)
            {
                var id = reader.GetAttribute("Id");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    executableId = id.Trim();
                }
            }
            else if (reader.Name.Equals("ShellVisuals", StringComparison.OrdinalIgnoreCase))
            {
                displayName = reader.GetAttribute("DefaultDisplayName");
                AddIfPresent(logoCandidates, reader.GetAttribute("Square150x150Logo"));
                AddIfPresent(logoCandidates, reader.GetAttribute("Square44x44Logo"));
                AddIfPresent(logoCandidates, reader.GetAttribute("StoreLogo"));
                AddIfPresent(heroCandidates, reader.GetAttribute("SplashScreenImage"));
                AddIfPresent(heroCandidates, reader.GetAttribute("Square480x480Logo"));
            }
        }

        if (string.IsNullOrWhiteSpace(identityName))
        {
            return null;
        }

        return new ParsedGameConfig(identityName.Trim(), executableId, displayName, logoCandidates, heroCandidates);
    }

    private static void AddIfPresent(List<string> list, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            list.Add(value.Trim());
        }
    }

    private static string ResolveTitle(string? manifestDisplayName, string gameFolder)
    {
        if (!string.IsNullOrWhiteSpace(manifestDisplayName)
            && !manifestDisplayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            return manifestDisplayName.Trim();
        }

        return Path.GetFileName(gameFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private static string? ResolveExistingAsset(string baseDir, List<string> relativeCandidates)
    {
        foreach (var rel in relativeCandidates)
        {
            var normalized = rel.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            var full = Path.Combine(baseDir, normalized);
            if (File.Exists(full))
            {
                return full;
            }
        }
        return null;
    }

    private sealed record ParsedGameConfig(
        string IdentityName,
        string? ExecutableId,
        string? DisplayName,
        List<string> LogoCandidates,
        List<string> HeroCandidates);
}
