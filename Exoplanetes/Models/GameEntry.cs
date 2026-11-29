namespace Exoplanetes.Models;

internal enum StoreKind
{
    Steam,
    Epic,
    Gog,
    Xbox,
    Local,
    Manual,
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
    bool RunAsAdmin = false)
{
    public string StoreLabel => Store switch
    {
        StoreKind.Steam => "Steam",
        StoreKind.Epic => "Epic Games",
        StoreKind.Gog => "GOG",
        StoreKind.Xbox => "Xbox",
        StoreKind.Local => "Local",
        StoreKind.Manual => "Manual",
        _ => "Game",
    };

    public string HistoryKey => $"{Store.ToString().ToLowerInvariant()}:{SourceId}";
}
