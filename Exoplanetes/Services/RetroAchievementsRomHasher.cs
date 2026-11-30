using System.Buffers.Binary;
using System.Security.Cryptography;

// RetroAchievements identifies ROMs by MD5; this is identification, not security.
#pragma warning disable CA5351

namespace Exoplanetes.Services;

/// <summary>
/// RetroAchievements game hashes for cartridge systems, following rcheevos (src/rhash/hash_rom.c, master):
/// <list type="bullet">
/// <item>NES / FDS: skip the 16-byte "NES\x1a" / "FDS\x1a" header.</item>
/// <item>SNES: skip a 512-byte copier header when size % 0x2000 == 512.</item>
/// <item>N64: byte 0 picks the layout: 0x80 z64 (as is), 0x37 v64 (swap 16-bit), 0x40 n64 (swap 32-bit),
/// 0xE8/0x22 64DD (as is); anything else is not an N64 ROM (no hash).</item>
/// <item>Atari Lynx: skip the 64-byte "LYNX\0" header. Atari 7800: skip 128 bytes when "ATARI7800" is at offset 1.</item>
/// <item>PC Engine HuCard: skip 512 bytes when bit 9 (512) of the size is set (rcheevos tests size &amp; 512).</item>
/// <item>Nintendo DS: header (0x160 bytes) + arm9 code + arm7 code + 0xA00 bytes of icon/title, after an optional
/// 512-byte SuperCard header.</item>
/// <item>Other cartridge systems (Game Boy, GBA, Mega Drive, Master System, ...): MD5 of the whole file.</item>
/// </list>
/// Like rcheevos, only the first 64 MiB of a file is ever read. Disc systems return null (they need the
/// disc-specific rules, so the caller falls back to title matching).
/// </summary>
internal static class RetroAchievementsRomHasher
{
    /// <summary>rcheevos MAX_BUFFER_SIZE: larger files are hashed over their first 64 MiB only.</summary>
    public const long MaxBufferSize = 64L * 1024L * 1024L;

    // RetroAchievements console ids (rcheevos include/rc_consoles.h).
    public const int MegaDrive = 1;
    public const int Nintendo64 = 2;
    public const int SuperNintendo = 3;
    public const int GameBoy = 4;
    public const int GameBoyAdvance = 5;
    public const int GameBoyColor = 6;
    public const int Nintendo = 7;
    public const int PcEngine = 8;
    public const int Sega32X = 10;
    public const int MasterSystem = 11;
    public const int PlayStation = 12;
    public const int AtariLynx = 13;
    public const int GameGear = 15;
    public const int GameCube = 16;
    public const int AtariJaguar = 17;
    public const int NintendoDS = 18;
    public const int Wii = 19;
    public const int PlayStation2 = 21;
    public const int Atari2600 = 25;
    public const int Psp = 41;
    public const int Atari7800 = 51;
    public const int Nintendo3DS = 62;
    public const int PcEngineCD = 76;
    public const int NintendoDSi = 78;
    public const int FamicomDiskSystem = 81;

    private const int ChunkSize = 65536;

    /// <summary>Systems hashed from the ROM file here (cartridges and cartridge-like files).</summary>
    public static bool IsSupportedConsole(int consoleId) => consoleId is
        MegaDrive or Nintendo64 or SuperNintendo or GameBoy or GameBoyAdvance or GameBoyColor or Nintendo or
        PcEngine or Sega32X or MasterSystem or AtariLynx or GameGear or AtariJaguar or NintendoDS or Atari2600 or
        Atari7800 or NintendoDSi or FamicomDiskSystem;

    /// <summary>Hash of a ROM file as RetroAchievements computes it (lowercase hex), or null when not hashable here.</summary>
    public static string? HashFile(string path, int consoleId)
    {
        if (!IsSupportedConsole(consoleId) || IsArchive(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, FileOptions.SequentialScan);
        return HashStream(stream, consoleId);
    }

    /// <summary>Hash of seekable ROM data (lowercase hex), or null when it is not a valid ROM for the console.</summary>
    public static string? HashStream(Stream stream, int consoleId)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanRead)
        {
            throw new ArgumentException("The ROM stream must be readable and seekable.", nameof(stream));
        }

        return consoleId switch
        {
            Nintendo or FamicomDiskSystem => HashWithHeaderRule(stream, HeaderSkipNes),
            SuperNintendo => HashWithHeaderRule(stream, static (_, size) => size % 0x2000 == 512 ? 512 : 0),
            AtariLynx => HashWithHeaderRule(stream, HeaderSkipLynx),
            Atari7800 => HashWithHeaderRule(stream, HeaderSkip7800),
            PcEngine => HashWithHeaderRule(stream, static (_, size) => (size & 512) != 0 ? 512 : 0),
            Nintendo64 => HashN64(stream),
            NintendoDS or NintendoDSi => HashNintendoDs(stream),
            _ when IsSupportedConsole(consoleId) => HashWithHeaderRule(stream, static (_, _) => 0),
            _ => null,
        };
    }

    private static bool IsArchive(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) || ext.Equals(".7z", StringComparison.OrdinalIgnoreCase);
    }

    private static int HeaderSkipNes(ReadOnlySpan<byte> head, long size)
    {
        // rcheevos: buffer_size > 16 && memcmp(buffer, "NES\x1a", 4) == 0 (same for "FDS\x1a").
        if (size > 16 && head.Length >= 4
            && (head[..4].SequenceEqual("NES\x1a"u8) || head[..4].SequenceEqual("FDS\x1a"u8)))
        {
            return 16;
        }

        return 0;
    }

    private static int HeaderSkipLynx(ReadOnlySpan<byte> head, long size) =>
        size > 64 && head.Length >= 5 && head[..5].SequenceEqual("LYNX\0"u8) ? 64 : 0;

    private static int HeaderSkip7800(ReadOnlySpan<byte> head, long size) =>
        size > 128 && head.Length >= 10 && head.Slice(1, 9).SequenceEqual("ATARI7800"u8) ? 128 : 0;

    /// <summary>
    /// rcheevos "buffered file" rule: the size it sees is min(file size, 64 MiB); a header rule may skip leading bytes.
    /// </summary>
    private static string HashWithHeaderRule(Stream stream, Func<ReadOnlySpan<byte>, long, int> headerSkip)
    {
        long size = Math.Min(stream.Length, MaxBufferSize);

        Span<byte> head = stackalloc byte[16];
        stream.Position = 0;
        int headLength = ReadFully(stream, head);
        int skip = headerSkip(head[..headLength], size);

        stream.Position = skip;
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        AppendRange(md5, stream, size - skip);
        return Finish(md5);
    }

    private static string? HashN64(Stream stream)
    {
        stream.Position = 0;
        int first = stream.ReadByte();
        bool swap16;
        bool swap32;
        switch (first)
        {
            case 0x80: // .z64, big-endian: as is
            case 0xE8: // 64DD (.ndd): as is
            case 0x22:
                swap16 = false;
                swap32 = false;
                break;
            case 0x37: // .v64, byte-swapped
                swap16 = true;
                swap32 = false;
                break;
            case 0x40: // .n64, little-endian
                swap16 = false;
                swap32 = true;
                break;
            default:
                return null; // rcheevos: "Not a Nintendo 64 ROM"
        }

        long remaining = Math.Min(stream.Length, MaxBufferSize);
        stream.Position = 0;
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[ChunkSize];
        while (remaining > 0)
        {
            int want = (int)Math.Min(buffer.Length, remaining);
            int read = ReadFully(stream, buffer.AsSpan(0, want));
            if (read <= 0)
            {
                break;
            }

            var chunk = buffer.AsSpan(0, read);
            if (swap16)
            {
                for (int i = 0; i + 1 < chunk.Length; i += 2)
                {
                    (chunk[i], chunk[i + 1]) = (chunk[i + 1], chunk[i]);
                }
            }
            else if (swap32)
            {
                for (int i = 0; i + 3 < chunk.Length; i += 4)
                {
                    (chunk[i], chunk[i + 3]) = (chunk[i + 3], chunk[i]);
                    (chunk[i + 1], chunk[i + 2]) = (chunk[i + 2], chunk[i + 1]);
                }
            }

            md5.AppendData(chunk);
            remaining -= read;
        }

        return Finish(md5);
    }

    private static string? HashNintendoDs(Stream stream)
    {
        var header = new byte[512];
        stream.Position = 0;
        if (ReadFully(stream, header) < header.Length)
        {
            return null; // rcheevos: "Failed to read header"
        }

        long offset = 0;
        if (header[0] == 0x2E && header[1] == 0x00 && header[2] == 0x00 && header[3] == 0xEA
            && header[0xB0] == 0x44 && header[0xB1] == 0x46 && header[0xB2] == 0x96 && header[0xB3] == 0x00)
        {
            // SuperCard header: the real cartridge header follows 512 bytes later.
            offset = 512;
            stream.Position = offset;
            Array.Clear(header);
            ReadFully(stream, header);
        }

        uint arm9Addr = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x20));
        uint arm9Size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x2C));
        uint arm7Addr = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x30));
        uint arm7Size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x3C));
        uint iconAddr = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x68));

        // rcheevos refuses more than 16 MB of code (it adds the sizes as uint32).
        if (unchecked(arm9Size + arm7Size) > 16u * 1024u * 1024u)
        {
            return null;
        }

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(header.AsSpan(0, 0x160));
        AppendBlock(md5, stream, offset + arm9Addr, (int)arm9Size);
        AppendBlock(md5, stream, offset + arm7Addr, (int)arm7Size);
        AppendBlock(md5, stream, offset + iconAddr, 0xA00);
        return Finish(md5);
    }

    /// <summary>Appends exactly <paramref name="length"/> bytes from <paramref name="position"/>, zero-filled past the end of the file.</summary>
    private static void AppendBlock(IncrementalHash md5, Stream stream, long position, int length)
    {
        if (length <= 0)
        {
            return;
        }

        var block = new byte[length];
        if (position < stream.Length)
        {
            stream.Position = position;
            ReadFully(stream, block);
        }

        md5.AppendData(block);
    }

    private static void AppendRange(IncrementalHash md5, Stream stream, long count)
    {
        var buffer = new byte[ChunkSize];
        while (count > 0)
        {
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read <= 0)
            {
                break;
            }

            md5.AppendData(buffer, 0, read);
            count -= read;
        }
    }

    private static int ReadFully(Stream stream, Span<byte> target)
    {
        int total = 0;
        while (total < target.Length)
        {
            int read = stream.Read(target[total..]);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static string Finish(IncrementalHash md5) => Convert.ToHexStringLower(md5.GetHashAndReset());
}
