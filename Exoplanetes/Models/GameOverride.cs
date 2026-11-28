using System.Text.Json.Serialization;

namespace Exoplanetes.Models;

internal sealed class GameOverride
{
    public bool Hidden { get; set; }
    public string? CustomTitle { get; set; }
    public string? CustomIconPath { get; set; }
    public string? OriginalTitle { get; set; }
    public string? StoreLabel { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        !Hidden
        && string.IsNullOrWhiteSpace(CustomTitle)
        && string.IsNullOrWhiteSpace(CustomIconPath);
}
