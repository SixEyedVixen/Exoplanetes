using System.Text.Json.Serialization;

namespace Exoplanetes.Models;

internal sealed class GameOverride
{
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
    public string? CustomTitle { get; set; }
    public string? CustomIconPath { get; set; }
    public string? CustomHeroPath { get; set; }
    public string? LaunchArguments { get; set; }
    public bool RunAsAdmin { get; set; }

    /// <summary>Steam games: start Steam with -nojoy (no Steam Input) when Exoplanetes cold-starts it.</summary>
    public bool SteamNoJoy { get; set; }
    public string? SaveFolderPath { get; set; }
    public string? ScreenshotFolderPath { get; set; }
    public string? GameNote { get; set; }
    public string? EmulatorCorePath { get; set; }
    public string? SteamAppIdOverride { get; set; }
    public int? RetroAchievementsGameId { get; set; }
    public long? ManualPlaytimeOffsetMinutes { get; set; }
    public string? OriginalTitle { get; set; }
    public string? StoreLabel { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        !Hidden
        && !Pinned
        && !RunAsAdmin
        && !SteamNoJoy
        && (ManualPlaytimeOffsetMinutes is null || ManualPlaytimeOffsetMinutes <= 0)
        && (RetroAchievementsGameId is null || RetroAchievementsGameId <= 0)
        && string.IsNullOrWhiteSpace(CustomTitle)
        && string.IsNullOrWhiteSpace(CustomIconPath)
        && string.IsNullOrWhiteSpace(CustomHeroPath)
        && string.IsNullOrWhiteSpace(LaunchArguments)
        && string.IsNullOrWhiteSpace(SaveFolderPath)
        && string.IsNullOrWhiteSpace(ScreenshotFolderPath)
        && string.IsNullOrWhiteSpace(GameNote)
        && string.IsNullOrWhiteSpace(EmulatorCorePath)
        && string.IsNullOrWhiteSpace(SteamAppIdOverride);

    [JsonIgnore]
    public bool HasCustomizations =>
        Pinned
        || RunAsAdmin
        || SteamNoJoy
        || (ManualPlaytimeOffsetMinutes is > 0)
        || (RetroAchievementsGameId is > 0)
        || !string.IsNullOrWhiteSpace(CustomTitle)
        || !string.IsNullOrWhiteSpace(CustomIconPath)
        || !string.IsNullOrWhiteSpace(CustomHeroPath)
        || !string.IsNullOrWhiteSpace(LaunchArguments)
        || !string.IsNullOrWhiteSpace(SaveFolderPath)
        || !string.IsNullOrWhiteSpace(ScreenshotFolderPath)
        || !string.IsNullOrWhiteSpace(GameNote)
        || !string.IsNullOrWhiteSpace(EmulatorCorePath)
        || !string.IsNullOrWhiteSpace(SteamAppIdOverride);
}
