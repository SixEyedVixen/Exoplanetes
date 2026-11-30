namespace Exoplanetes.Models;

internal enum StoreKind
{
    Steam,
    Epic,
    Gog,
    Xbox,
    Quiver,
    Local,
    Manual,
    RetroArch,
    Dolphin,
    Pcsx2,
    Rpcs3,
    Ppsspp,
    Ryujinx,
    Azahar,
    Mgba,
    DuckStation,
    Cemu,
    Xenia,
    MelonDs,
    ShadPs4,
}

internal static class StoreKindExtensions
{
    public static bool IsEmulator(this StoreKind store) => store is
        StoreKind.RetroArch or
        StoreKind.Dolphin or
        StoreKind.Pcsx2 or
        StoreKind.Rpcs3 or
        StoreKind.Ppsspp or
        StoreKind.Ryujinx or
        StoreKind.Azahar or
        StoreKind.Mgba or
        StoreKind.DuckStation or
        StoreKind.Cemu or
        StoreKind.Xenia or
        StoreKind.MelonDs or
        StoreKind.ShadPs4;
}

internal enum GameCompletionStatus
{
    None = 0,
    Playing = 1,
    Completed = 2,
    Backlog = 3,
    OnHold = 4,
    Dropped = 5,
}

internal static class GameCompletionStatusExtensions
{
    public static string ToDisplayLabel(this GameCompletionStatus status) => status switch
    {
        GameCompletionStatus.Playing => "Playing",
        GameCompletionStatus.Completed => "Completed",
        GameCompletionStatus.Backlog => "Backlog",
        GameCompletionStatus.OnHold => "On Hold",
        GameCompletionStatus.Dropped => "Dropped",
        _ => string.Empty,
    };

    public static GameCompletionStatus ParseOrDefault(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return GameCompletionStatus.None;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "playing" => GameCompletionStatus.Playing,
            "completed" or "done" or "finished" => GameCompletionStatus.Completed,
            "backlog" => GameCompletionStatus.Backlog,
            "onhold" or "on hold" => GameCompletionStatus.OnHold,
            "dropped" => GameCompletionStatus.Dropped,
            _ => GameCompletionStatus.None,
        };
    }

    public static string ToStorageValue(this GameCompletionStatus status) => status switch
    {
        GameCompletionStatus.Playing => "playing",
        GameCompletionStatus.Completed => "completed",
        GameCompletionStatus.Backlog => "backlog",
        GameCompletionStatus.OnHold => "onhold",
        GameCompletionStatus.Dropped => "dropped",
        _ => "none",
    };
}

internal sealed record GameEntry(
    StoreKind Store,
    string SourceId,
    string Title,
    string InstallDir,
    string LaunchTarget,
    string? WorkingDir = null,
    string? IconPath = null,
    string? HeroPath = null,
    string? HeroUrl = null,
    long? LastPlayedUnix = null,
    long? PlaytimeMinutes = null,
    bool IsPinned = false,
    string? LaunchArguments = null,
    bool RunAsAdmin = false,
    GameCompletionStatus Status = GameCompletionStatus.None,
    long? CompletedUnix = null,
    int LaunchCount = 0,
    string? SaveFolderPath = null,
    string? GameNote = null,
    string? ScreenshotFolderPath = null,
    string? EmulatorCorePath = null,
    string? RomPath = null,
    int AchievementsUnlocked = 0,
    int AchievementsTotal = 0,
    string? AchievementsSource = null,
    int? RetroAchievementsGameId = null,
    string? SteamAppIdOverride = null,
    bool IsInstalled = true,
    bool SteamNoJoy = false)
{
    public string StoreLabel => Store switch
    {
        StoreKind.Steam => "Steam",
        StoreKind.Epic => "Epic Games",
        StoreKind.Gog => "GOG",
        StoreKind.Xbox => "Xbox",
        StoreKind.Quiver => "Quiver",
        StoreKind.Local => "Local",
        StoreKind.Manual => "Manual",
        StoreKind.RetroArch => "RetroArch",
        StoreKind.Dolphin => "Dolphin",
        StoreKind.Pcsx2 => "PCSX2",
        StoreKind.Rpcs3 => "RPCS3",
        StoreKind.Ppsspp => "PPSSPP",
        StoreKind.Ryujinx => "Ryujinx",
        StoreKind.Azahar => "Azahar",
        StoreKind.Mgba => "mGBA",
        StoreKind.DuckStation => "DuckStation",
        StoreKind.Cemu => "Cemu",
        StoreKind.Xenia => "Xenia",
        StoreKind.MelonDs => "melonDS",
        StoreKind.ShadPs4 => "shadPS4",
        _ => "Game",
    };

    public string HistoryKey => $"{Store.ToString().ToLowerInvariant()}:{SourceId}";
}
