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

    [Fact]
    public void Combined_unlocks_keep_any_unlock_the_earliest_time_and_highest_progress()
    {
        var target = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = new(true, 200),
            ["B"] = new(false, null, 3, 10),
        };
        var other = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = new(true, 100),
            ["B"] = new(true, 300, 10, 10),
            ["C"] = new(false, null),
        };

        AchievementService.CombineUnlocks(target, other);

        Assert.Equal(new AchievementUnlockState(true, 100), target["A"]);
        Assert.Equal(new AchievementUnlockState(true, 300, 10, 10), target["B"]);
        Assert.False(target["C"].Unlocked);
    }

    [Fact]
    public void Razor1911_text_file_parses_unlocks()
    {
        var path = Path.Combine(_temp, "achievement");
        File.WriteAllText(path, "ACH_ONE 1 1700000000\nACH_TWO 0 0\n");

        var parsed = AchievementService.ParseUnlockFile(path);

        Assert.NotNull(parsed);
        Assert.Equal(new AchievementUnlockState(true, 1700000000), parsed["ACH_ONE"]);
        Assert.False(parsed["ACH_TWO"].Unlocked);
    }

    [Fact]
    public void User_stats_ini_inline_tables_parse_unlocks()
    {
        var path = Path.Combine(_temp, "user_stats.ini");
        File.WriteAllText(path, """
            [ACHIEVEMENTS]
            "ACH_WIN"={unlocked = true, time = 1700000123}
            "ACH_LOSE"={unlocked = false, time = 0}
            """);

        var parsed = AchievementService.ParseUnlockFile(path);

        Assert.NotNull(parsed);
        Assert.Equal(new AchievementUnlockState(true, 1700000123), parsed["ACH_WIN"]);
        Assert.False(parsed["ACH_LOSE"].Unlocked);
    }

    [Fact]
    public void OnlineFix_ini_reads_achieved_and_timestamp()
    {
        var path = Path.Combine(_temp, "Achievements.ini");
        File.WriteAllText(path, """
            [ACH_FIRST]
            achieved=true
            timestamp=1700000456
            [ACH_SECOND]
            Achieved=true
            TimeUnlocked=1700000789
            """);

        var parsed = AchievementService.ParseUnlockFile(path);

        Assert.NotNull(parsed);
        Assert.Equal(new AchievementUnlockState(true, 1700000456), parsed["ACH_FIRST"]);
        Assert.Equal(new AchievementUnlockState(true, 1700000789), parsed["ACH_SECOND"]);
    }

    [Fact]
    public void Steam_settings_schema_is_found_in_a_nested_coldclient_folder()
    {
        var gameDir = Path.Combine(_temp, "SomeGame");
        var schemaDir = Path.Combine(gameDir, "Binaries", "Win64", "coldclient", "steam_settings");
        Directory.CreateDirectory(schemaDir);
        Directory.CreateDirectory(Path.Combine(gameDir, "Content", "steam_settings"));
        var schema = Path.Combine(schemaDir, "achievements.json");
        File.WriteAllText(schema, "[]");

        Assert.Equal(schema, AchievementService.FindSteamSettingsSchemaPath(gameDir));
    }

    [Fact]
    public void Steam_web_player_achievements_parse_names_and_unlocks()
    {
        const string json = """
            {"playerstats":{"steamID":"7656","gameName":"Portal","achievements":[
              {"apiname":"ACH_A","achieved":1,"unlocktime":1700000000,"name":"First","description":"Do it"},
              {"apiname":"ACH_B","achieved":0,"unlocktime":0,"name":"Second","description":""}
            ],"success":true}}
            """;

        var snapshot = SteamWebAchievementsService.ParsePlayerAchievements(json, out var error);

        Assert.Null(error);
        Assert.NotNull(snapshot);
        Assert.Equal(1, snapshot.UnlockedCount);
        Assert.Equal(2, snapshot.TotalCount);
        Assert.Equal("First", snapshot.Items[0].Name);
        Assert.Equal(1700000000, snapshot.Items[0].UnlockedUnix);
        Assert.Null(snapshot.Items[1].UnlockedUnix);
    }

    [Fact]
    public void Steam_web_errors_return_no_snapshot_with_the_reason()
    {
        var snapshot = SteamWebAchievementsService.ParsePlayerAchievements(
            """{"playerstats":{"error":"Requested app has no stats","success":false}}""",
            out var error);

        Assert.Null(snapshot);
        Assert.Equal("Requested app has no stats", error);
    }

    [Fact]
    public void Portable_gse_save_folders_come_from_local_save_txt_and_configs_user_ini()
    {
        var gameDir = Path.Combine(_temp, "PortableGame");
        var settingsDir = Path.Combine(gameDir, "steam_settings");
        Directory.CreateDirectory(settingsDir);
        File.WriteAllText(Path.Combine(settingsDir, "achievements.json"), "[]");
        File.WriteAllText(Path.Combine(gameDir, "local_save.txt"), "MySaves\n");
        File.WriteAllText(Path.Combine(settingsDir, "configs.user.ini"), "[user::saves]\nlocal_save_path=./OtherSaves\n");
        Directory.CreateDirectory(Path.Combine(gameDir, "MySaves", "480"));
        Directory.CreateDirectory(Path.Combine(gameDir, "OtherSaves"));

        var roots = AchievementService.FindPortableSaveRoots(gameDir);

        Assert.Contains(Path.Combine(gameDir, "MySaves"), roots);
        Assert.Contains(Path.Combine(gameDir, "OtherSaves"), roots);
    }

    [Fact]
    public void Uplay_emulator_saves_are_read_from_the_ini_save_path()
    {
        var gameDir = Path.Combine(_temp, "UbiGame");
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(gameDir, "upc_r2.ini"), """
            [Settings]
            Username = player
            Achievements = 1
            GameId = 98765
            SaveType = 2
            SavePath = MySaves

            [DLC]
            5829
            """);
        var saveDir = Path.Combine(gameDir, "MySaves", "98765");
        Directory.CreateDirectory(saveDir);
        File.WriteAllText(Path.Combine(saveDir, "achievements.json"), """
            { "ACH_3": { "earned": true, "earned_time": 1700000000 }, "ACH_4": { "earned": false, "earned_time": 0 } }
            """);
        File.WriteAllText(Path.Combine(gameDir, "achievements_schema.json"), """
            { "ACH_3": { "displayName": "Third", "description": "Do three" }, "ACH_4": { "displayName": "Fourth" } }
            """);

        var result = UplayEmulatorAchievements.Load(gameDir);

        Assert.NotNull(result);
        Assert.True(result.Unlocks["ACH_3"].Unlocked);
        Assert.False(result.Unlocks["ACH_4"].Unlocked);
        Assert.Equal("Third", Assert.Single(result.Schema!, i => i.Id == "ACH_3").Name);
    }

    [Fact]
    public void Uplay_keys_map_to_steam_ids_by_their_trailing_number()
    {
        var unlocks = new Dictionary<string, AchievementUnlockState>(StringComparer.OrdinalIgnoreCase)
        {
            ["AC4R_12"] = new(true, 5),
        };
        List<AchievementItem> steam = [new() { Id = "ACHIEVEMENT_12" }, new() { Id = "ACHIEVEMENT_2" }];

        var mapped = UplayEmulatorAchievements.MapToSteamIds(unlocks, steam);

        Assert.NotNull(mapped);
        Assert.True(mapped["ACHIEVEMENT_12"].Unlocked);
        Assert.Null(UplayEmulatorAchievements.MapToSteamIds(unlocks, [new() { Id = "FIRST_BLOOD" }]));
    }

    [Fact]
    public void Steam_schema_for_game_parses_names_and_hidden()
    {
        var items = SteamSchemaService.ParseSchemaForGame("""
            {"game":{"availableGameStats":{"achievements":[
              {"name":"ACH_A","displayName":"First","description":"Do it","hidden":0},
              {"name":"ACH_B","displayName":"Secret","hidden":1}]}}}
            """);

        Assert.NotNull(items);
        Assert.Equal(2, items.Count);
        Assert.Equal("First", items[0].Name);
        Assert.True(items[1].Hidden);
    }

    [Fact]
    public void Community_page_rows_pair_with_global_percentages()
    {
        const string html = """
            <div class="achieveRow "><div class="achieveTxtHolder"><div class="achievePercent">80.5%</div>
            <div class="achieveTxt"><h3>Easy One</h3><h5>Start the game</h5></div></div></div>
            <div class="achieveRow "><div class="achieveTxtHolder"><div class="achievePercent">3.1%</div>
            <div class="achieveTxt"><h3>Hard &amp; Rare</h3><h5>Finish everything</h5></div></div></div>
            """;
        var percents = SteamSchemaService.ParseGlobalPercentages("""
            {"achievementpercentages":{"achievements":[{"name":"ACH_RARE","percent":"3.1"},{"name":"ACH_EASY","percent":80.5}]}}
            """);

        var items = SteamSchemaService.MatchPageToPercentages(percents, SteamSchemaService.ParseCommunityPage(html));

        Assert.Equal("Easy One", Assert.Single(items, i => i.Id == "ACH_EASY").Name);
        Assert.Equal("Hard & Rare", Assert.Single(items, i => i.Id == "ACH_RARE").Name);
    }

    [Fact]
    public void Store_search_accepts_only_an_exact_title_match()
    {
        const string json = """
            {"total":2,"items":[
              {"id":242050,"name":"Assassin's Creed® IV Black Flag™"},
              {"id":3751950,"name":"Assassin's Creed Black Flag Resynced"}]}
            """;
        var key = SteamSchemaService.NormalizeTitle("Assassins Creed Black Flag Resynced");

        Assert.Equal("3751950", SteamSchemaService.MatchStoreSearch(json, key));
        Assert.Null(SteamSchemaService.MatchStoreSearch(json, SteamSchemaService.NormalizeTitle("Black Flag")));
    }

    [Fact]
    public void Repack_folder_names_become_candidate_titles()
    {
        var game = new GameEntry(StoreKind.Manual, "x", "ACBlackFlag", Path.Combine(_temp, "Assassin's Creed Black Flag Resynced-3677", "voices38"), "x.exe");

        var titles = AchievementService.CandidateTitles(game);

        Assert.Contains("Assassin's Creed Black Flag Resynced", titles);
    }
}
