using System.Text.Json.Serialization;

namespace Exoplanetes.Models;

internal sealed class GameOverride
{
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
    public string? CustomTitle { get; set; }
    public string? CustomIconPath { get; set; }
    public string? LaunchArguments { get; set; }
    public bool RunAsAdmin { get; set; }
    public string? SaveFolderPath { get; set; }
    public long? ManualPlaytimeOffsetMinutes { get; set; }
    public string? OriginalTitle { get; set; }
    public string? StoreLabel { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        !Hidden
        && !Pinned
        && !RunAsAdmin
        && (ManualPlaytimeOffsetMinutes is null || ManualPlaytimeOffsetMinutes <= 0)
        && string.IsNullOrWhiteSpace(CustomTitle)
        && string.IsNullOrWhiteSpace(CustomIconPath)
        && string.IsNullOrWhiteSpace(LaunchArguments)
        && string.IsNullOrWhiteSpace(SaveFolderPath);

    [JsonIgnore]
    public bool HasCustomizations =>
        Pinned
        || RunAsAdmin
        || (ManualPlaytimeOffsetMinutes is > 0)
        || !string.IsNullOrWhiteSpace(CustomTitle)
        || !string.IsNullOrWhiteSpace(CustomIconPath)
        || !string.IsNullOrWhiteSpace(LaunchArguments)
        || !string.IsNullOrWhiteSpace(SaveFolderPath);
}
