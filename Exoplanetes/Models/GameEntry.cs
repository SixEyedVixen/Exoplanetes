namespace Exoplanetes.Models;

internal enum StoreKind
{
    Steam,
    Epic,
    Local,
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
    long? PlaytimeMinutes = null)
{
    public string StoreLabel => Store switch
    {
        StoreKind.Steam => "Steam",
        StoreKind.Epic => "Epic Games",
        StoreKind.Local => "Local",
        _ => "Game",
    };

    public string HistoryKey => $"{Store.ToString().ToLowerInvariant()}:{SourceId}";
}
