using System.Security.Cryptography;
using System.Text;
using Exoplanetes.Services;

namespace Exoplanetes.Tests;

#pragma warning disable CA5351 // RetroAchievements hashes are MD5 by definition.
public class RetroAchievementsRomHasherTests
{
    private static string Md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    private static string? Hash(byte[] data, int console)
    {
        using var stream = new MemoryStream(data);
        return RetroAchievementsRomHasher.HashStream(stream, console);
    }

    private static byte[] Payload(int length, int seed = 1)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void Nes_strips_iNES_header()
    {
        var payload = Payload(40960);
        var header = Concat("NES\x1a"u8.ToArray(), new byte[12]);
        Assert.Equal(Md5(payload), Hash(Concat(header, payload), RetroAchievementsRomHasher.Nintendo));
    }

    [Fact]
    public void Fds_strips_FDS_header()
    {
        var payload = Payload(65500);
        var header = Concat("FDS\x1a"u8.ToArray(), new byte[12]);
        Assert.Equal(Md5(payload), Hash(Concat(header, payload), RetroAchievementsRomHasher.FamicomDiskSystem));
    }

    [Fact]
    public void Nes_without_header_hashes_whole_file()
    {
        var data = Payload(32768);
        Assert.Equal(Md5(data), Hash(data, RetroAchievementsRomHasher.Nintendo));
    }

    [Fact]
    public void Snes_strips_copier_header_when_size_mod_8k_is_512()
    {
        var payload = Payload(0x2000 * 4);
        Assert.Equal(Md5(payload), Hash(Concat(new byte[512], payload), RetroAchievementsRomHasher.SuperNintendo));
    }

    [Fact]
    public void Snes_keeps_file_when_size_is_a_multiple_of_8k()
    {
        var data = Payload(0x2000 * 4);
        Assert.Equal(Md5(data), Hash(data, RetroAchievementsRomHasher.SuperNintendo));
    }

    [Fact]
    public void Snes_only_1k_aligned_header_is_not_stripped()
    {
        // 1024 * 3 + 512: size % 1024 == 512 but size % 0x2000 != 512, so rcheevos hashes everything.
        var data = Payload((1024 * 3) + 512);
        Assert.Equal(Md5(data), Hash(data, RetroAchievementsRomHasher.SuperNintendo));
    }

    [Fact]
    public void N64_byte_orders_hash_the_same_as_z64()
    {
        var z64 = Payload(4096);
        z64[0] = 0x80;
        z64[1] = 0x37;
        z64[2] = 0x12;
        z64[3] = 0x40;

        var v64 = (byte[])z64.Clone();
        for (int i = 0; i < v64.Length; i += 2)
        {
            (v64[i], v64[i + 1]) = (v64[i + 1], v64[i]);
        }

        var n64 = (byte[])z64.Clone();
        for (int i = 0; i < n64.Length; i += 4)
        {
            Array.Reverse(n64, i, 4);
        }

        Assert.Equal(0x37, v64[0]);
        Assert.Equal(0x40, n64[0]);
        var expected = Md5(z64);
        Assert.Equal(expected, Hash(z64, RetroAchievementsRomHasher.Nintendo64));
        Assert.Equal(expected, Hash(v64, RetroAchievementsRomHasher.Nintendo64));
        Assert.Equal(expected, Hash(n64, RetroAchievementsRomHasher.Nintendo64));
    }

    [Fact]
    public void N64_unknown_first_byte_is_not_a_rom()
    {
        var data = Payload(1024);
        data[0] = 0x12;
        Assert.Null(Hash(data, RetroAchievementsRomHasher.Nintendo64));
    }

    [Fact]
    public void Lynx_strips_64_byte_header()
    {
        var payload = Payload(2048);
        var header = Concat("LYNX\0"u8.ToArray(), new byte[59]);
        Assert.Equal(Md5(payload), Hash(Concat(header, payload), RetroAchievementsRomHasher.AtariLynx));
    }

    [Fact]
    public void Atari7800_strips_128_byte_header()
    {
        var payload = Payload(4096);
        var header = Concat([1], Encoding.ASCII.GetBytes("ATARI7800"), new byte[118]);
        Assert.Equal(128, header.Length);
        Assert.Equal(Md5(payload), Hash(Concat(header, payload), RetroAchievementsRomHasher.Atari7800));
    }

    [Fact]
    public void PcEngine_strips_512_bytes_when_size_has_512_bit()
    {
        var payload = Payload(131072);
        Assert.Equal(Md5(payload), Hash(Concat(new byte[512], payload), RetroAchievementsRomHasher.PcEngine));
        Assert.Equal(Md5(payload), Hash(payload, RetroAchievementsRomHasher.PcEngine));
    }

    [Fact]
    public void NintendoDs_hashes_header_arm9_arm7_and_icon()
    {
        var file = Payload(0x300, seed: 7);
        void Put(int offset, uint value) => BitConverter.GetBytes(value).CopyTo(file, offset);
        Put(0x20, 0x200); // arm9 address
        Put(0x2C, 0x20);  // arm9 size
        Put(0x30, 0x220); // arm7 address
        Put(0x3C, 0x10);  // arm7 size
        Put(0x68, 0x280); // icon address: 0x80 bytes left in the file, rest zero-filled
        file[0] = 0x00;   // not a SuperCard header

        var icon = new byte[0xA00];
        Array.Copy(file, 0x280, icon, 0, 0x80);
        var expected = Md5(Concat(file[..0x160], file[0x200..0x220], file[0x220..0x230], icon));

        Assert.Equal(expected, Hash(file, RetroAchievementsRomHasher.NintendoDS));
    }

    [Fact]
    public void NintendoDs_too_short_header_has_no_hash()
    {
        Assert.Null(Hash(new byte[100], RetroAchievementsRomHasher.NintendoDS));
    }

    [Fact]
    public void GameBoy_is_plain_md5()
    {
        var data = Payload(32768);
        Assert.Equal(Md5(data), Hash(data, RetroAchievementsRomHasher.GameBoy));
    }

    [Fact]
    public void Disc_systems_are_not_hashed_here()
    {
        Assert.False(RetroAchievementsRomHasher.IsSupportedConsole(RetroAchievementsRomHasher.PlayStation));
        Assert.Null(Hash(Payload(4096), RetroAchievementsRomHasher.PlayStation));
    }
}
