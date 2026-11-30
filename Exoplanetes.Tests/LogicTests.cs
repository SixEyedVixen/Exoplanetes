using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;

namespace Exoplanetes.Tests;

public class FuzzySearchTests
{
    private static GameEntry Game(string title, StoreKind store = StoreKind.Steam) =>
        new(store, title.ToLowerInvariant(), title, @"C:\Games\" + title, "target");

    private static int Score(GameEntry game, string query) =>
        FuzzySearch.Score(game, new SearchableGameMetadata(game), FuzzySearch.ParseQuery(query));

    [Fact]
    public void Acronyms_match()
    {
        Assert.True(Score(Game("Baldur's Gate 3"), "bg3") > 0);
        Assert.True(Score(Game("Cyberpunk 2077"), "cp77") > 0);
    }

    [Fact]
    public void Prefix_beats_fuzzy_and_unrelated_is_zero()
    {
        var cyber = Game("Cyberpunk 2077");
        Assert.True(Score(cyber, "cyber") > Score(Game("Escape from Cybertown"), "cyber"));
        Assert.Equal(0, Score(cyber, "zzzz"));
    }

    [Fact]
    public void Store_prefixes_filter()
    {
        var q = FuzzySearch.ParseQuery("steam: bg3");
        Assert.Equal(StoreKind.Steam, q.StoreFilter);
        Assert.Equal(["bg3"], q.Terms);
        Assert.Equal(0, Score(Game("Baldur's Gate 3", StoreKind.Gog), "steam: bg3"));
    }

    [Theory]
    [InlineData("ps1:", "DuckStation")]
    [InlineData("duckstation:", "DuckStation")]
    [InlineData("wiiu:", "Cemu")]
    [InlineData("x360:", "Xenia")]
    [InlineData("nds:", "MelonDs")]
    [InlineData("ps4:", "ShadPs4")]
    [InlineData("psp:", "Ppsspp")]
    public void Emulator_prefixes_filter(string prefix, string expected)
    {
        Assert.Equal(Enum.Parse<StoreKind>(expected), FuzzySearch.ParseQuery(prefix).StoreFilter);
    }

    [Fact]
    public void Emu_filter_keeps_only_emulators()
    {
        Assert.True(Score(Game("Crash Bandicoot", StoreKind.DuckStation), "emu: crash") > 0);
        Assert.Equal(0, Score(Game("Crash Bandicoot", StoreKind.Steam), "emu: crash"));
    }

    [Fact]
    public void Achievement_filters()
    {
        var near = Game("Hades") with { AchievementsTotal = 10, AchievementsUnlocked = 8 };
        var done = Game("Celeste") with { AchievementsTotal = 10, AchievementsUnlocked = 10 };
        Assert.True(Score(near, "near:") > 0);
        Assert.Equal(0, Score(done, "near:"));
        Assert.True(Score(done, "perfect:") > 0);
    }
}

public class ProcessChainWaiterTests
{
    [Fact]
    public async Task Chain_ends_when_the_last_follow_on_process_exits()
    {
        long now = 100;
        int remaining = 2;
        var end = await ProcessChainWaiter.WaitForChainAsync(
            () => { now += 60; return Task.CompletedTask; },
            () => remaining-- > 0 ? () => { now += 600; return Task.CompletedTask; } : null,
            () => now,
            _ => { now += 3; return Task.CompletedTask; },
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(3));

        // launcher 60 s, then two game processes of 600 s each; the last look-around adds nothing to the end.
        Assert.Equal(100 + 60 + 600 + 600, end);
    }

    [Fact]
    public async Task Follow_on_found_after_a_few_looks()
    {
        int calls = 0;
        var step = await ProcessChainWaiter.FindFollowOnAsync(
            () => ++calls == 3 ? () => Task.CompletedTask : null,
            _ => Task.CompletedTask,
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(3));
        Assert.NotNull(step);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task No_follow_on_gives_up_after_the_window()
    {
        int calls = 0;
        var step = await ProcessChainWaiter.FindFollowOnAsync(
            () => { calls++; return null; },
            _ => Task.CompletedTask,
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(3));
        Assert.Null(step);
        Assert.Equal(6, calls); // at 0, 3, 6, 9, 12 and 15 s
    }

    [Theory]
    [InlineData(1000L, 1200L, 1200L)]
    [InlineData(1300L, 1200L, 1300L)]
    [InlineData(1000L, null, 1000L)]
    [InlineData(null, 1200L, 1200L)]
    [InlineData(null, null, 5000L)]
    public void Steam_session_ends_at_the_later_of_processes_and_running_flag(long? processes, long? steam, long expected)
    {
        Assert.Equal(expected, ProcessChainWaiter.SessionEnd(processes, steam, 5000));
    }
}

public class SharedDataMergeTests
{
    [Fact]
    public void Play_history_adds_playtime_and_keeps_latest()
    {
        var a = new PlayHistoryFile();
        a.Games["steam:1"] = new GamePlayStats { LastPlayedUnix = 100, TrackedPlaytimeMinutes = 30, LaunchCount = 2, Status = "playing" };
        a.Sessions.Add(new PlaySessionRecord { HistoryKey = "steam:1", StartedUnix = 10, EndedUnix = 100 });
        var b = new PlayHistoryFile();
        b.Games["STEAM:1"] = new GamePlayStats { LastPlayedUnix = 200, TrackedPlaytimeMinutes = 45, LaunchCount = 3, Status = "completed", CompletedUnix = 150 };
        b.Games["epic:x"] = new GamePlayStats { LastPlayedUnix = 50, TrackedPlaytimeMinutes = 5, LaunchCount = 1 };
        b.Sessions.Add(new PlaySessionRecord { HistoryKey = "steam:1", StartedUnix = 150, EndedUnix = 200 });
        b.Sessions.Add(new PlaySessionRecord { HistoryKey = "STEAM:1", StartedUnix = 10, EndedUnix = 100 }); // same session

        var merged = SharedDataMigration.MergePlayHistory(a, b);

        var s = merged.Games["steam:1"];
        Assert.Equal(200, s.LastPlayedUnix);
        Assert.Equal(75, s.TrackedPlaytimeMinutes);
        Assert.Equal(5, s.LaunchCount);
        Assert.Equal("completed", s.Status);
        Assert.Equal(150, s.CompletedUnix);
        Assert.True(merged.Games.ContainsKey("epic:x"));
        Assert.Equal(2, merged.Sessions.Count);
        Assert.Equal(200, merged.Sessions[0].EndedUnix);
    }

    [Fact]
    public void Identical_history_is_not_doubled()
    {
        var a = new PlayHistoryFile();
        a.Games["steam:1"] = new GamePlayStats { LastPlayedUnix = 100, TrackedPlaytimeMinutes = 30, LaunchCount = 2 };
        var b = new PlayHistoryFile();
        b.Games["steam:1"] = new GamePlayStats { LastPlayedUnix = 100, TrackedPlaytimeMinutes = 30, LaunchCount = 2 };
        Assert.Equal(30, SharedDataMigration.MergePlayHistory(a, b).Games["steam:1"].TrackedPlaytimeMinutes);
    }

    [Fact]
    public void Overrides_union_with_newer_winning()
    {
        var older = new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase)
        {
            ["steam:1"] = new() { Pinned = true },
            ["steam:2"] = new() { Hidden = true },
        };
        var newer = new Dictionary<string, GameOverride>(StringComparer.OrdinalIgnoreCase)
        {
            ["steam:1"] = new() { CustomTitle = "Renamed" },
        };
        var merged = SharedDataMigration.MergeOverrides(older, newer);
        Assert.Equal("Renamed", merged["steam:1"].CustomTitle);
        Assert.False(merged["steam:1"].Pinned);
        Assert.True(merged["steam:2"].Hidden);
    }

    [Fact]
    public void Manual_games_union_by_path()
    {
        var merged = SharedDataMigration.MergeManualGames(
            [new ManualGameEntry { TargetPath = @"C:\a.exe" }],
            [new ManualGameEntry { TargetPath = @"c:\A.exe" }, new ManualGameEntry { TargetPath = @"C:\b.exe" }]);
        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void Json_settings_merge_prefers_newer_values()
    {
        var older = System.Text.Json.Nodes.JsonNode.Parse("""{"a":1,"b":2}""")!.AsObject();
        var newer = System.Text.Json.Nodes.JsonNode.Parse("""{"b":3,"c":4}""")!.AsObject();
        var merged = SharedDataMigration.MergeJsonObjects(older, newer);
        Assert.Equal(1, merged["a"]!.GetValue<int>());
        Assert.Equal(3, merged["b"]!.GetValue<int>());
        Assert.Equal(4, merged["c"]!.GetValue<int>());
    }

    [Fact]
    public void Atomic_write_replaces_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "exo-atomic-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (SharedFile.Lock(path))
            {
                SharedFile.WriteAllTextAtomic(path, "one");
                SharedFile.WriteAllTextAtomic(path, "two");
            }

            Assert.Equal("two", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("v0.9.0", "0.9.0.0")]
    [InlineData("0.9", "0.9.0.0")]
    [InlineData("v1.2.3-beta+abc", "1.2.3.0")]
    public void Parses_tags(string tag, string expected)
    {
        Assert.Equal(Version.Parse(expected), UpdateChecker.TryParseVersion(tag));
    }

    [Fact]
    public void Compares_versions()
    {
        Assert.True(UpdateChecker.IsNewer(new Version(0, 9, 1), new Version(0, 9, 0)));
        Assert.False(UpdateChecker.IsNewer(new Version(0, 9), new Version(0, 9, 0)));
        Assert.False(UpdateChecker.IsNewer(new Version(0, 8, 2), new Version(0, 9, 0)));
    }

    [Fact]
    public void Reads_release_json_and_assets()
    {
        const string json = """
            {
              "tag_name": "v0.9.1",
              "html_url": "https://github.com/SixEyedVixen/Exoplanetes/releases/tag/v0.9.1",
              "assets": [
                { "name": "ExoplanetesLauncher-Setup-x64.exe", "size": 1234, "browser_download_url": "https://github.com/SixEyedVixen/Exoplanetes/releases/download/v0.9.1/ExoplanetesLauncher-Setup-x64.exe" },
                { "name": "ExoplanetesLauncher-Setup-arm64.exe", "size": 99, "browser_download_url": "https://evil.example/x.exe" }
              ]
            }
            """;
        var info = UpdateChecker.ParseRelease(json);
        Assert.NotNull(info);
        Assert.Equal(new Version(0, 9, 1, 0), info.Version);
        Assert.Equal(1234, UpdateChecker.FindAsset(info, "ExoplanetesLauncher-Setup-x64.exe")!.Size);
        Assert.Null(UpdateChecker.FindAsset(info, "ExoplanetesLauncher-Setup-arm64.exe")); // not served from github.com
    }

    [Fact]
    public void Update_check_modes_round_trip()
    {
        foreach (var mode in Enum.GetValues<UpdateCheckMode>())
        {
            Assert.Equal(mode, UpdateCheckModeExtensions.Parse(mode.ToStorageValue()));
        }

        Assert.Equal(UpdateCheckMode.Manual, UpdateCheckModeExtensions.Parse(null));
    }
}
