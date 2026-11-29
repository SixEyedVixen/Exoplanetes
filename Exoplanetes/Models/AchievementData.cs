namespace Exoplanetes.Models;

internal sealed class AchievementItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Unlocked { get; set; }
    public long? UnlockedUnix { get; set; }
    public int Progress { get; set; }
    public int MaxProgress { get; set; }
    public bool Hidden { get; set; }
    public int Points { get; set; }
    public string? IconPath { get; set; }

    /// <summary>RetroAchievements badge image name (media.retroachievements.org/Badge/&lt;name&gt;.png).</summary>
    public string? BadgeName { get; set; }

    /// <summary>Share of players who have unlocked this achievement (0-100), when the source reports it.</summary>
    public double? RarityPercent { get; set; }
}

internal readonly record struct AchievementUnlockState(
    bool Unlocked,
    long? UnlockedUnix,
    int Progress = 0,
    int MaxProgress = 0);

internal sealed class GameAchievementSnapshot
{
    public string Source { get; set; } = string.Empty;
    public int UnlockedCount { get; set; }
    public int TotalCount { get; set; }
    public int? RetroAchievementsGameId { get; set; }
    public List<AchievementItem> Items { get; set; } = [];
}

internal sealed class AchievementSummaryEntry
{
    public string Source { get; set; } = string.Empty;
    public int Unlocked { get; set; }
    public int Total { get; set; }
    public int? RetroAchievementsGameId { get; set; }
    public long LastUpdatedUnix { get; set; }
}

internal sealed class AchievementsSummaryCacheFile
{
    public Dictionary<string, AchievementSummaryEntry> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
