using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using Exoplanetes.Models;
using Microsoft.Win32;
using Windows.Graphics.Imaging;

namespace Exoplanetes.Services;

internal static class SteamScanner
{
    private static readonly HashSet<uint> ExcludedAppIds =
    [
        228980, // Steamworks Common Redistributables
    ];

    private static readonly ConcurrentDictionary<uint, byte> PendingThumbnails = new();
    private static readonly SemaphoreSlim ThumbnailGate = new(2, 2);

    public static IReadOnlyList<GameEntry> Scan(Action? onThumbnailsUpdated = null)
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
        List<(uint AppId, string SourcePath, string CachedPath)>? missingThumbnails = null;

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

                    if (!uint.TryParse(appIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint appId)
                        || appId == 0
                        || ExcludedAppIds.Contains(appId))
                    {
                        continue;
                    }

                    // Bit 2 (4) indicates FullyInstalled.
                    if (int.TryParse(stateFlagsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int flags)
                        && (flags & 4) == 0)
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

                    var iconPath = FindSteamIconFast(steamRoot, appId, installDir, ref missingThumbnails);

                    games.Add(new GameEntry(
                        Store: StoreKind.Steam,
                        SourceId: appIdStr!,
                        Title: title,
                        InstallDir: installDir,
                        LaunchTarget: $"steam://rungameid/{appId}",
                        WorkingDir: installDir,
                        IconPath: iconPath,
                        HeroPath: FindSteamHero(steamRoot, appId),
                        LastPlayedUnix: played.LastPlayed,
                        PlaytimeMinutes: played.PlaytimeMinutes));
                }
                catch
                {
                    // Skip malformed manifests without failing the rest of the library.
                }
            }
        }

        if (missingThumbnails is { Count: > 0 })
        {
            QueueBackgroundThumbnails(missingThumbnails, onThumbnailsUpdated);
        }

        return games;
    }

    /// <summary>
    /// Entries for owned Steam games that are not installed (from <see cref="SteamOwnedGamesService"/>).
    /// They use Steam's local library art when Steam has cached it; nothing is downloaded.
    /// </summary>
    public static IReadOnlyList<GameEntry> BuildUninstalledEntries(
        IReadOnlyList<SteamOwnedGame> owned,
        IReadOnlySet<string> installedAppIds)
    {
        var steamRoot = FindSteamRoot();
        var result = new List<GameEntry>();
        foreach (var game in owned)
        {
            var appIdStr = game.AppId.ToString(CultureInfo.InvariantCulture);
            if (ExcludedAppIds.Contains(game.AppId) || installedAppIds.Contains(appIdStr))
            {
                continue;
            }

            string? icon = null;
            string? hero = null;
            if (!string.IsNullOrEmpty(steamRoot))
            {
                icon = FindSquareCachedIcon(steamRoot, game.AppId);
                hero = FindSteamHero(steamRoot, game.AppId);
            }

            result.Add(new GameEntry(
                Store: StoreKind.Steam,
                SourceId: appIdStr,
                Title: string.IsNullOrWhiteSpace(game.Name) ? $"Steam App {appIdStr}" : game.Name.Trim(),
                InstallDir: string.Empty,
                LaunchTarget: $"steam://install/{appIdStr}",
                IconPath: icon,
                HeroPath: hero,
                LastPlayedUnix: game.LastPlayedUnix > 0 ? game.LastPlayedUnix : null,
                PlaytimeMinutes: game.PlaytimeMinutes > 0 ? game.PlaytimeMinutes : null,
                IsInstalled: false));
        }

        return result;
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

        try
        {
            foreach (var accountDir in Directory.EnumerateDirectories(userDataDir))
            {
                var localConfigPath = Path.Combine(accountDir, "config", "localconfig.vdf");
                if (!File.Exists(localConfigPath))
                {
                    continue;
                }

                try
                {
                    VdfNode.ReadSteamAppsActivity(localConfigPath, result);
                }
                catch
                {
                    // Ignore corrupt user config files.
                }
            }
        }
        catch
        {
            // Ignore unreadable userdata folder.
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

    private static string? FindSteamHero(string steamRoot, uint appId) =>
        FindLibraryArt(steamRoot, appId, "library_hero.jpg")
        ?? FindLibraryArt(steamRoot, appId, "library_header.jpg")
        ?? FindLibraryArt(steamRoot, appId, "header.jpg")
        ?? FindLibraryArt(steamRoot, appId, "library_600x900.jpg");

    private static string? FindSteamIconFast(
        string steamRoot,
        uint appId,
        string installDir,
        ref List<(uint AppId, string SourcePath, string CachedPath)>? missingThumbnails)
    {
        var direct = FindSquareCachedIcon(steamRoot, appId)
            ?? FindPrimaryExeInDir(installDir);
        if (direct is not null)
        {
            return direct;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData))
        {
            return null;
        }

        var sourcePath = FindLibraryArt(steamRoot, appId, "library_600x900.jpg")
            ?? FindLibraryArt(steamRoot, appId, "library_capsule.jpg")
            ?? FindLibraryArt(steamRoot, appId, "library_header.jpg")
            ?? FindLibraryArt(steamRoot, appId, "header.jpg");

        if (string.IsNullOrEmpty(sourcePath))
        {
            return null;
        }

        var cachedPath = Path.Combine(
            localAppData,
            "Exoplanetes",
            "icons",
            $"{appId.ToString(CultureInfo.InvariantCulture)}.png");

        try
        {
            if (File.Exists(cachedPath) && File.GetLastWriteTimeUtc(cachedPath) >= File.GetLastWriteTimeUtc(sourcePath))
            {
                return cachedPath;
            }
        }
        catch
        {
            // Fall through to queue regeneration.
        }

        missingThumbnails ??= [];
        missingThumbnails.Add((appId, sourcePath, cachedPath));
        return null;
    }

    private static void QueueBackgroundThumbnails(
        List<(uint AppId, string SourcePath, string CachedPath)> jobs,
        Action? onThumbnailsUpdated)
    {
        var toRun = new List<(uint AppId, string SourcePath, string CachedPath)>(jobs.Count);
        foreach (var job in jobs)
        {
            if (PendingThumbnails.TryAdd(job.AppId, 0))
            {
                toRun.Add(job);
            }
        }

        if (toRun.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            int generated = 0;
            try
            {
                var tasks = toRun.Select(async job =>
                {
                    await ThumbnailGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (await GenerateSquareThumbnailAsync(job.SourcePath, job.CachedPath).ConfigureAwait(false))
                        {
                            Interlocked.Increment(ref generated);
                        }
                    }
                    finally
                    {
                        PendingThumbnails.TryRemove(job.AppId, out _);
                        ThumbnailGate.Release();
                    }
                });

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // Background icon caching is best-effort.
            }

            if (generated > 0)
            {
                onThumbnailsUpdated?.Invoke();
            }
        });
    }

    private static string? FindSquareCachedIcon(string steamRoot, uint appId)
    {
        var appIdStr = appId.ToString(CultureInfo.InvariantCulture);

        var namedIco = Path.Combine(steamRoot, "steam", "games", $"{appIdStr}.ico");
        if (File.Exists(namedIco))
        {
            return namedIco;
        }

        var cacheDir = Path.Combine(steamRoot, "appcache", "librarycache", appIdStr);
        if (!Directory.Exists(cacheDir))
        {
            return null;
        }

        try
        {
            var candidates = Directory.EnumerateFiles(cacheDir, "*", SearchOption.TopDirectoryOnly)
                .Where(IsHashedIconCandidate)
                .OrderBy(GetIconExtensionPriority)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase);

            foreach (var candidate in candidates)
            {
                if (candidate.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) || IsSquareImageFileFast(candidate))
                {
                    return candidate;
                }
            }
        }
        catch
        {
            // Ignore unreadable cache dirs.
        }

        return null;
    }

    private static bool IsHashedIconCandidate(string path)
    {
        var ext = Path.GetExtension(path);
        if (!ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length != 40)
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static int GetIconExtensionPriority(string path)
    {
        if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return 2;
    }

    /// <summary>
    /// Reads image dimensions directly from PNG or JPEG headers without initializing WinRT WIC decoders.
    /// </summary>
    private static bool IsSquareImageFileFast(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 64);
            Span<byte> header = stackalloc byte[24];
            int read = stream.Read(header);
            if (read < 24)
            {
                return false;
            }

            // PNG signature: 89 50 4E 47 0D 0A 1A 0A, IHDR width at [16..20], height at [20..24]
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            {
                uint width = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
                uint height = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
                return width > 0 && width == height;
            }

            // JPEG signature: FF D8
            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                stream.Position = 2;
                return TryReadJpegDimensions(stream, out int width, out int height) && width > 0 && width == height;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadJpegDimensions(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> buf = stackalloc byte[7];

        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0)
            {
                return false;
            }

            if (b != 0xFF)
            {
                continue;
            }

            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                {
                    return false;
                }
            } while (marker == 0xFF);

            // Standalone markers without length
            if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            // Start of Scan (0xDA) means we passed all SOF headers
            if (marker == 0xDA)
            {
                return false;
            }

            int lenHi = stream.ReadByte();
            int lenLo = stream.ReadByte();
            if (lenHi < 0 || lenLo < 0)
            {
                return false;
            }

            int segmentLength = (lenHi << 8) | lenLo;
            if (segmentLength < 2)
            {
                return false;
            }

            // SOF markers: C0..CF except C4 (DHT), C8 (JPG), CC (DAC)
            bool isSof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                if (segmentLength < 7 || stream.Read(buf[..5]) < 5)
                {
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(buf[1..3]);
                width = BinaryPrimitives.ReadUInt16BigEndian(buf[3..5]);
                return true;
            }

            long skip = segmentLength - 2;
            if (stream.Position + skip > stream.Length)
            {
                return false;
            }
            stream.Position += skip;
        }
    }

    private static async Task<bool> GenerateSquareThumbnailAsync(string sourcePath, string cachedPath)
    {
        try
        {
            var iconsDir = Path.GetDirectoryName(cachedPath);
            if (!string.IsNullOrEmpty(iconsDir))
            {
                Directory.CreateDirectory(iconsDir);
            }

            var tmpPath = cachedPath + $".{Environment.ProcessId}.tmp";
            using (var inStream = File.OpenRead(sourcePath))
            {
                var decoder = await BitmapDecoder.CreateAsync(inStream.AsRandomAccessStream()).AsTask().ConfigureAwait(false);
                uint width = decoder.PixelWidth;
                uint height = decoder.PixelHeight;
                if (width == 0 || height == 0)
                {
                    return false;
                }

                uint minSide = Math.Min(width, height);
                double scale = minSide > 256 ? 256.0 / minSide : 1.0;
                uint scaledWidth = Math.Max(1u, (uint)Math.Round(width * scale));
                uint scaledHeight = Math.Max(1u, (uint)Math.Round(height * scale));
                uint cropSize = Math.Min(scaledWidth, scaledHeight);

                var transform = new BitmapTransform
                {
                    ScaledWidth = scaledWidth,
                    ScaledHeight = scaledHeight,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds
                    {
                        X = (scaledWidth - cropSize) / 2,
                        Y = (scaledHeight - cropSize) / 2,
                        Width = cropSize,
                        Height = cropSize,
                    },
                };

                var pixelData = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);

                using var outStream = File.Create(tmpPath);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream.AsRandomAccessStream())
                    .AsTask().ConfigureAwait(false);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    cropSize,
                    cropSize,
                    96,
                    96,
                    pixelData.DetachPixelData());
                await encoder.FlushAsync().AsTask().ConfigureAwait(false);
            }

            File.Move(tmpPath, cachedPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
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
