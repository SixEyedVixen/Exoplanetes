using System.Text;
using Exoplanetes.Models;
using Exoplanetes.Services;

namespace Exoplanetes.Tests;

public sealed class ParserTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "exoplanetes-tests-" + Guid.NewGuid().ToString("N"));

    public ParserTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Text_vdf_parses_nested_objects_and_comments()
    {
        const string text = """
            "libraryfolders"
            {
                // a comment
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "apps"
                    {
                        "730"		"123"
                    }
                }
            }
            """;
        var root = VdfNode.Parse(text);
        Assert.Equal(@"C:\Program Files (x86)\Steam", root.GetString("libraryfolders", "0", "path"));
        Assert.Equal("123", root.GetString("libraryfolders", "0", "apps", "730"));
        Assert.Null(root.GetString("libraryfolders", "1", "path"));
    }

    [Fact]
    public void Binary_vdf_reads_maps_strings_and_ints()
    {
        using var ms = new MemoryStream();
        void Str(string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            ms.Write(b);
            ms.WriteByte(0);
        }

        ms.WriteByte(0x00);
        Str("stats");
        ms.WriteByte(0x01);
        Str("name");
        Str("ACH_WIN");
        ms.WriteByte(0x02);
        Str("data");
        ms.Write(BitConverter.GetBytes(5));
        ms.WriteByte(0x08);
        ms.WriteByte(0x08);

        var root = AchievementService.BinaryVdfReader.ParseBytes(ms.ToArray());
        Assert.NotNull(root);
        var stats = root.Children["stats"];
        Assert.Equal("ACH_WIN", stats.GetString("name"));
        Assert.Equal(5, stats.Ints["data"]);
    }

    /// <summary>Tiny binary VDF writer: maps, strings and int32s.</summary>
    private sealed class Vdf
    {
        private readonly MemoryStream _ms = new();

        public Vdf Map(string key, Action<Vdf> body)
        {
            _ms.WriteByte(0x00);
            Str(key);
            body(this);
            _ms.WriteByte(0x08);
            return this;
        }

        public Vdf S(string key, string value)
        {
            _ms.WriteByte(0x01);
            Str(key);
            Str(value);
            return this;
        }

        public Vdf I(string key, int value)
        {
            _ms.WriteByte(0x02);
            Str(key);
            _ms.Write(BitConverter.GetBytes(value));
            return this;
        }

        public byte[] Bytes()
        {
            _ms.WriteByte(0x08);
            return _ms.ToArray();
        }

        private void Str(string s)
        {
            _ms.Write(Encoding.UTF8.GetBytes(s));
            _ms.WriteByte(0);
        }
    }

    [Fact]
    public void Steam_local_stats_with_current_schema_layout_show_achievements()
    {
        // Same shape as today's appcache\stats\UserGameStatsSchema_<appid>.bin: stats keyed by id, no "id" field.
        var schema = new Vdf().Map("394360", v => v
            .I("version", 51)
            .Map("stats", s => s
                .Map("1", st => st
                    .S("type", "ACHIEVEMENTS")
                    .Map("bits", b => b
                        .Map("0", a => a.S("name", "first").Map("display", d => d.Map("name", n => n.S("english", "First Steps")).I("hidden", 0)))
                        .Map("1", a => a.S("name", "second").Map("display", d => d.Map("name", n => n.S("english", "Second")).I("hidden", 0)))
                        .Map("2", a => a.S("name", "third").Map("display", d => d.Map("name", n => n.S("english", "Third")).I("hidden", 1)))))))
            .Bytes();
        var user = new Vdf().Map("cache", c => c
            .I("crc", 123)
            .Map("1", st => st.I("data", 0b101).Map("AchievementTimes", t => t.I("0", 1_700_000_000).I("2", 1_700_000_500))))
            .Bytes();

        var steamRoot = Path.Combine(_temp, "Steam");
        var stats = Directory.CreateDirectory(Path.Combine(steamRoot, "appcache", "stats")).FullName;
        File.WriteAllBytes(Path.Combine(stats, "UserGameStatsSchema_394360.bin"), schema);
        var userFile = Path.Combine(stats, "UserGameStats_1_394360.bin");
        File.WriteAllBytes(userFile, user);

        var snapshot = AchievementService.BuildSnapshotFromLocalFile(userFile, "Steam", "394360", installDir: null, steamRoot);

        Assert.NotNull(snapshot);
        Assert.Equal(3, snapshot.TotalCount);
        Assert.Equal(2, snapshot.UnlockedCount);
        Assert.Equal("First Steps", snapshot.Items[0].Name);
        Assert.True(snapshot.Items[0].Unlocked);
        Assert.Equal(1_700_000_000, snapshot.Items[0].UnlockedUnix);
        Assert.False(snapshot.Items[1].Unlocked);
        Assert.True(snapshot.Items[2].Unlocked);
        Assert.True(snapshot.Items[2].Hidden);

        // Nothing unlocked yet (Steam keeps only the cache header): all achievements show, locked.
        File.WriteAllBytes(userFile, new Vdf().Map("cache", c => c.I("crc", 0).I("PendingChanges", 0)).Bytes());
        var none = AchievementService.BuildSnapshotFromLocalFile(userFile, "Steam", "394360", installDir: null, steamRoot);
        Assert.NotNull(none);
        Assert.Equal(3, none.TotalCount);
        Assert.Equal(0, none.UnlockedCount);
    }

    [Fact]
    public void Epic_classic_manifest_becomes_launchable_game()
    {
        var install = Directory.CreateDirectory(Path.Combine(_temp, "Games", "Fortnite")).FullName;
        var manifests = Directory.CreateDirectory(Path.Combine(_temp, "Manifests")).FullName;
        File.WriteAllText(Path.Combine(manifests, "a.item"), $$"""
            {
              "DisplayName": "Fortnite",
              "AppName": "Fortnite",
              "CatalogNamespace": "fn",
              "CatalogItemId": "4fe75bbc5a674f4f9b356b5c90567da5",
              "InstallLocation": {{System.Text.Json.JsonSerializer.Serialize(install)}},
              "LaunchExecutable": "FortniteGame\\Binaries\\Win64\\FortniteLauncher.exe",
              "bIsIncompleteInstall": false,
              "AppCategories": ["public", "games", "applications"]
            }
            """);
        File.WriteAllText(Path.Combine(manifests, "b.item"), """
            { "DisplayName": "Half done", "AppName": "Half", "CatalogNamespace": "x", "CatalogItemId": "y",
              "InstallLocation": "C:\\nowhere", "LaunchExecutable": "a.exe", "bIsIncompleteInstall": true }
            """);

        var games = new List<GameEntry>();
        EpicScanner.ScanClassicManifestsIn(manifests, games, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var game = Assert.Single(games);
        Assert.Equal(StoreKind.Epic, game.Store);
        Assert.Equal("Fortnite", game.Title);
        Assert.Equal(EpicScanner.BuildLaunchUri("fn", "4fe75bbc5a674f4f9b356b5c90567da5", "Fortnite"), game.LaunchTarget);
        Assert.StartsWith("com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch", game.LaunchTarget, StringComparison.Ordinal);
    }

    [Fact]
    public void Epic_v2_journal_uses_last_record_and_catalog_title()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temp, "eglv2")).FullName;
        var gameDir = Directory.CreateDirectory(Path.Combine(_temp, "Games", "Hades")).FullName;
        var engineDir = Directory.CreateDirectory(Path.Combine(_temp, "Games", "UE")).FullName;
        string J(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        File.WriteAllLines(Path.Combine(root, "installations.jsonl"),
        [
            """{"version":1}""",
            $$"""{"installationId":"i1","complete":false,"dir":{{J(gameDir)}},"namespace":"min","itemId":"item1","artifactId":"Hades","launchExecutable":"Hades.exe"}""",
            $$"""{"installationId":"i1","complete":true,"version":"1.0","dir":{{J(gameDir)}},"namespace":"min","itemId":"item1","artifactId":"Hades","launchExecutable":"x64\\Hades.exe"}""",
            $$"""{"installationId":"i2","complete":true,"version":"5.4","dir":{{J(engineDir)}},"namespace":"ue","itemId":"ueitem","artifactId":"UE_5.4","launchExecutable":"Engine\\UnrealEditor.exe"}""",
            """{"installationId":"i3","complete":false,"dir":"C:\\x","namespace":"a","itemId":"b","artifactId":"Downloading","launchExecutable":"a.exe"}""",
        ]);
        Directory.CreateDirectory(Path.Combine(root, "cache", "prod"));
        File.WriteAllText(Path.Combine(root, "cache", "prod", "catalog-cache.json"), """
            { "items": { "item1": { "item": { "title": "Hades", "categories": [ { "path": "games" } ] } } } }
            """);

        var games = new List<GameEntry>();
        EpicV2Scanner.ScanFrom(root, games, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var game = Assert.Single(games);
        Assert.Equal("Hades", game.Title);
        Assert.Equal("Hades", game.SourceId);
        Assert.Equal(gameDir, game.InstallDir);
    }

    [Fact]
    public void Toml_reader_handles_multiline_arrays_and_escapes()
    {
        string[] lines =
        [
            "[GUI]",
            "installDirs = [",
            "    \"D:\\\\PS4\\\\Games\",  # main",
            "    'E:/More Games',",
            "]",
            "LastROMFolder = \"C:/ROMs/DS\"",
        ];
        Assert.Equal([@"D:\PS4\Games", @"E:\More Games"], EmulatorScanner.ParseTomlKeyStrings(lines, "installDirs"));
        Assert.Equal([@"C:\ROMs\DS"], EmulatorScanner.ParseTomlKeyStrings(lines, "LastROMFolder"));
        Assert.Empty(EmulatorScanner.ParseTomlKeyStrings(lines, "Missing"));
    }
}
