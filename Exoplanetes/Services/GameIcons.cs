using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.Graphics.Imaging;

namespace Exoplanetes.Services;

/// <summary>
/// Builds list icons that keep the source image's aspect ratio. Command Palette draws list icons in a
/// square box, so portrait covers (IGDB, RetroArch boxart) and wide banners (Xbox logos, headers) get
/// stretched. Non-square raster images are padded with transparent bars into a square PNG that is cached
/// under %LOCALAPPDATA%\Exoplanetes\icons\square and generated in the background on first use.
/// </summary>
internal static class GameIcons
{
    private const uint TargetSize = 256;

    private static readonly ConcurrentDictionary<string, byte> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static int _inFlight;
    private static int _generatedInBatch;

    /// <summary>Raised once after a batch of square icons has been written to disk.</summary>
    public static event Action? IconsUpdated;

    private static string CacheRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Exoplanetes",
        "icons",
        "square");

    public static IconInfo Get(string? path, IconInfo fallback)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return fallback;
        }

        return new IconInfo(ResolveSquarePath(path));
    }

    /// <summary>
    /// Returns a path to an aspect-correct square version of the image, or the original path when the
    /// file is already square, is not a raster image (exe/ico/lnk), or the square copy is still being made.
    /// </summary>
    public static string ResolveSquarePath(string path)
    {
        if (!IsRasterImage(path))
        {
            return path;
        }

        if (!ImageHeader.TryGetSize(path, out var width, out var height) || width <= 0 || height <= 0)
        {
            return path;
        }

        // Within 2% of square is close enough that stretching is invisible.
        if (Math.Abs(width - height) <= Math.Max(width, height) / 50)
        {
            return path;
        }

        string cachedPath;
        try
        {
            cachedPath = CachePathFor(path);
            if (File.Exists(cachedPath))
            {
                return cachedPath;
            }
        }
        catch
        {
            return path;
        }

        Queue(path, cachedPath);
        return path;
    }

    private static bool IsRasterImage(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static string CachePathFor(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path).Ticks;
        var key = $"{Path.GetFullPath(path).ToLowerInvariant()}|{stamp}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..20].ToLowerInvariant();
        return Path.Combine(CacheRoot, hash + ".png");
    }

    private static void Queue(string sourcePath, string cachedPath)
    {
        if (!Pending.TryAdd(cachedPath, 0))
        {
            return;
        }

        Interlocked.Increment(ref _inFlight);
        _ = Task.Run(async () =>
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (await GeneratePaddedSquareAsync(sourcePath, cachedPath).ConfigureAwait(false))
                {
                    Interlocked.Increment(ref _generatedInBatch);
                }
            }
            catch
            {
                // Best-effort: the original image keeps being used.
            }
            finally
            {
                Gate.Release();
                Pending.TryRemove(cachedPath, out _);
                if (Interlocked.Decrement(ref _inFlight) == 0 && Interlocked.Exchange(ref _generatedInBatch, 0) > 0)
                {
                    try
                    {
                        IconsUpdated?.Invoke();
                    }
                    catch
                    {
                        // Listener failures must not break icon generation.
                    }
                }
            }
        });
    }

    private static async Task<bool> GeneratePaddedSquareAsync(string sourcePath, string cachedPath)
    {
        Directory.CreateDirectory(CacheRoot);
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

            // Fit the longest side to TargetSize (never upscale), keeping the aspect ratio.
            uint longest = Math.Max(width, height);
            double scale = longest > TargetSize ? (double)TargetSize / longest : 1.0;
            uint scaledWidth = Math.Max(1u, (uint)Math.Round(width * scale));
            uint scaledHeight = Math.Max(1u, (uint)Math.Round(height * scale));
            uint side = Math.Max(scaledWidth, scaledHeight);

            var transform = new BitmapTransform
            {
                ScaledWidth = scaledWidth,
                ScaledHeight = scaledHeight,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);

            var src = pixelData.DetachPixelData();
            var dst = new byte[side * side * 4]; // zero-filled = fully transparent
            uint offsetX = (side - scaledWidth) / 2;
            uint offsetY = (side - scaledHeight) / 2;
            int srcStride = (int)scaledWidth * 4;
            int dstStride = (int)side * 4;

            for (int y = 0; y < scaledHeight; y++)
            {
                Buffer.BlockCopy(
                    src,
                    y * srcStride,
                    dst,
                    ((int)offsetY + y) * dstStride + (int)offsetX * 4,
                    srcStride);
            }

            using var outStream = File.Create(tmpPath);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream.AsRandomAccessStream())
                .AsTask().ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, side, side, 96, 96, dst);
            await encoder.FlushAsync().AsTask().ConfigureAwait(false);
        }

        File.Move(tmpPath, cachedPath, overwrite: true);
        return true;
    }
}

/// <summary>
/// Reads PNG/JPEG dimensions straight from the file header without spinning up a WIC decoder.
/// </summary>
internal static class ImageHeader
{
    public static bool TryGetSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 512);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24)
            {
                return false;
            }

            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
                return true;
            }

            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                stream.Position = 2;
                return TryReadJpegDimensions(stream, out width, out height);
            }
        }
        catch
        {
            // Unreadable file.
        }

        return false;
    }

    private static bool TryReadJpegDimensions(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> buf = stackalloc byte[5];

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

            if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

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

            bool isSof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                if (segmentLength < 7 || stream.Read(buf) < 5)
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
}
