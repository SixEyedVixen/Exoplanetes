namespace Exoplanetes.Models;

internal sealed class GamePlayStats
{
    public long LastPlayedUnix { get; set; }
    public long TrackedPlaytimeMinutes { get; set; }
    public int LaunchCount { get; set; }
    public string Status { get; set; } = "none";
    public long? CompletedUnix { get; set; }
    public string? LastTitle { get; set; }
    public string? StoreLabel { get; set; }
}

internal sealed class PlaySessionRecord
{
    public string HistoryKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string StoreLabel { get; set; } = string.Empty;
    public long StartedUnix { get; set; }
    public long EndedUnix { get; set; }
    public long DurationMinutes { get; set; }
}

internal sealed class PlayHistoryFile
{
    public Dictionary<string, GamePlayStats> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PlaySessionRecord> Sessions { get; set; } = [];
}
