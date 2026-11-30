namespace Exoplanetes.Models;

internal sealed class CachedGameDto
{
    public int Store { get; set; }
    public string SourceId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string InstallDir { get; set; } = string.Empty;
    public string LaunchTarget { get; set; } = string.Empty;
    public string? WorkingDir { get; set; }
    public string? IconPath { get; set; }
    public string? HeroPath { get; set; }
    public string? HeroUrl { get; set; }
    public long? LastPlayedUnix { get; set; }
    public long? PlaytimeMinutes { get; set; }
    public string? LaunchArguments { get; set; }
    public string? EmulatorCorePath { get; set; }
    public string? RomPath { get; set; }
    public int AchievementsUnlocked { get; set; }
    public int AchievementsTotal { get; set; }
    public string? AchievementsSource { get; set; }
    public int? RetroAchievementsGameId { get; set; }

    // Absent in caches written before owned-but-uninstalled Steam games existed, so it defaults to true.
    public bool IsInstalled { get; set; } = true;

    public static CachedGameDto FromGameEntry(GameEntry game) => new()
    {
        Store = (int)game.Store,
        SourceId = game.SourceId,
        Title = game.Title,
        InstallDir = game.InstallDir,
        LaunchTarget = game.LaunchTarget,
        WorkingDir = game.WorkingDir,
        IconPath = game.IconPath,
        HeroPath = game.HeroPath,
        HeroUrl = game.HeroUrl,
        LastPlayedUnix = game.LastPlayedUnix,
        PlaytimeMinutes = game.PlaytimeMinutes,
        LaunchArguments = game.LaunchArguments,
        EmulatorCorePath = game.EmulatorCorePath,
        RomPath = game.RomPath,
        AchievementsUnlocked = game.AchievementsUnlocked,
        AchievementsTotal = game.AchievementsTotal,
        AchievementsSource = game.AchievementsSource,
        RetroAchievementsGameId = game.RetroAchievementsGameId,
        IsInstalled = game.IsInstalled,
    };

    public GameEntry ToGameEntry()
    {
        var store = Enum.IsDefined(typeof(StoreKind), Store) ? (StoreKind)Store : StoreKind.Local;
        return new GameEntry(
            Store: store,
            SourceId: SourceId,
            Title: Title,
            InstallDir: InstallDir,
            LaunchTarget: LaunchTarget,
            WorkingDir: WorkingDir,
            IconPath: IconPath,
            HeroPath: HeroPath,
            HeroUrl: HeroUrl,
            LastPlayedUnix: LastPlayedUnix,
            PlaytimeMinutes: PlaytimeMinutes,
            LaunchArguments: LaunchArguments,
            EmulatorCorePath: EmulatorCorePath,
            RomPath: RomPath,
            AchievementsUnlocked: AchievementsUnlocked,
            AchievementsTotal: AchievementsTotal,
            AchievementsSource: AchievementsSource,
            RetroAchievementsGameId: RetroAchievementsGameId,
            IsInstalled: IsInstalled);
    }
}

internal sealed class LibraryCacheFile
{
    public long LastScannedUnix { get; set; }
    public List<CachedGameDto> Games { get; set; } = [];
}
