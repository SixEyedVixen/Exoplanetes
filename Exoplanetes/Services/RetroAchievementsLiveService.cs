using System.Collections.Concurrent;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Live RetroAchievements unlock alerts for emulator games launched from Exoplanetes.
/// Emulator unlocks are recorded on retroachievements.org rather than in local files, so the
/// file watcher never sees them. While a tracked emulator session is running this re-checks the
/// game's progress about once a minute, diffs it against the session baseline and sends new
/// unlocks to live-alerts. Nothing runs outside an active session; one final check runs on exit.
/// </summary>
internal static class RetroAchievementsLiveService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxSessionLength = TimeSpan.FromHours(12);

    private static readonly ConcurrentDictionary<string, CancellationTokenSource> Sessions =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient BadgeHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(5),
    };

    private static string BadgeCacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "ra_cache",
        "badges");

    public static bool IsEligible(GameEntry game, SettingsManager? settings) =>
        settings is not null
        && game.Store.IsEmulator()
        && settings.EnableRetroAchievements
        && settings.RetroAchievementsLiveAlerts
        && settings.AchievementWatcherEnabled
        && !string.IsNullOrWhiteSpace(settings.RetroAchievementsUsername)
        && !string.IsNullOrWhiteSpace(settings.RetroAchievementsApiKey);

    /// <summary>Starts polling for this game's session. No-op when not eligible or already running.</summary>
    public static void Start(GameEntry game, SettingsManager? settings)
    {
        if (!IsEligible(game, settings))
        {
            return;
        }

        var cts = new CancellationTokenSource(MaxSessionLength);
        if (!Sessions.TryAdd(game.HistoryKey, cts))
        {
            cts.Dispose();
            return;
        }

        _ = Task.Run(() => RunAsync(game, settings!, cts));
    }

    /// <summary>Stops polling once the game has closed; the loop runs one last check first.</summary>
    public static void Stop(GameEntry game)
    {
        if (Sessions.TryRemove(game.HistoryKey, out var cts))
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished.
            }
        }
    }

    private static async Task RunAsync(GameEntry game, SettingsManager settings, CancellationTokenSource cts)
    {
        Dictionary<string, bool>? baseline = null;
        try
        {
            while (true)
            {
                bool stopping = cts.IsCancellationRequested;
                baseline = await CheckOnceAsync(game, settings, baseline, stopping).ConfigureAwait(false);
                if (stopping)
                {
                    return;
                }

                try
                {
                    await Task.Delay(PollInterval, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Game closed: loop once more for unlocks earned in its final minute.
                }
            }
        }
        catch
        {
            // Background polling must never crash the extension host.
        }
        finally
        {
            Sessions.TryRemove(new KeyValuePair<string, CancellationTokenSource>(game.HistoryKey, cts));
            cts.Dispose();
        }
    }

    /// <summary>
    /// Fetches current progress. The first successful fetch only records the baseline;
    /// later fetches emit every achievement that turned unlocked since the previous one.
    /// Returns the new baseline (or the old one if the fetch failed).
    /// </summary>
    private static async Task<Dictionary<string, bool>?> CheckOnceAsync(
        GameEntry game,
        SettingsManager settings,
        Dictionary<string, bool>? baseline,
        bool finalCheck)
    {
        if (finalCheck && baseline is null)
        {
            return null;
        }

        var (snapshot, _) = await AchievementService.LoadGameAchievementsAsync(game, settings, forceRefresh: true).ConfigureAwait(false);
        if (snapshot is null || snapshot.Items.Count == 0)
        {
            return baseline;
        }

        var next = new Dictionary<string, bool>(snapshot.Items.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot.Items)
        {
            next[item.Id] = item.Unlocked;
        }

        if (baseline is null || !settings.AchievementWatcherEnabled)
        {
            return next;
        }

        var newlyUnlocked = snapshot.Items
            .Where(i => i.Unlocked && !(baseline.TryGetValue(i.Id, out var was) && was))
            .OrderBy(static i => i.UnlockedUnix ?? long.MaxValue)
            .ToList();
        if (newlyUnlocked.Count == 0)
        {
            return next;
        }

        int total = snapshot.Items.Count;
        int unlockedBefore = baseline.Values.Count(static v => v);
        bool justCompleted = next.Values.All(static v => v) && unlockedBefore < total;

        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var coverPath = ArtworkService.ResolveAlertCoverPath(game, null);
        var fallbackIcon = !string.IsNullOrWhiteSpace(game.IconPath) && File.Exists(game.IconPath)
            ? game.IconPath
            : string.Empty;

        var pending = new List<LiveAlertAchievementPayload>(newlyUnlocked.Count);
        foreach (var item in newlyUnlocked)
        {
            var badge = await TryGetBadgePathAsync(item.BadgeName).ConfigureAwait(false);
            pending.Add(new LiveAlertAchievementPayload
            {
                Type = "achievement",
                Source = "exoplanetes",
                AppId = game.SourceId,
                Game = game.Title,
                AchievementId = item.Id,
                Title = string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name,
                Description = item.Description,
                IconPath = badge ?? fallbackIcon,
                Unlocked = true,
                Progress = 1,
                MaxProgress = 1,
                UnlockTime = item.UnlockedUnix is > 0 ? item.UnlockedUnix.Value : nowUnix,
                CoverPath = coverPath,
                Rarity = item.RarityPercent,
            });
        }

        await AchievementWatcherService.SendWithCompletionTierAsync(pending, justCompleted, settings, CancellationToken.None)
            .ConfigureAwait(false);
        return next;
    }

    /// <summary>Downloads an achievement badge once into ra_cache\badges so live-alerts can show it.</summary>
    private static async Task<string?> TryGetBadgePathAsync(string? badgeName)
    {
        if (string.IsNullOrWhiteSpace(badgeName) || badgeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        var path = Path.Combine(BadgeCacheDir, badgeName + ".png");
        if (File.Exists(path))
        {
            return path;
        }

        try
        {
            var bytes = await BadgeHttp
                .GetByteArrayAsync("https://media.retroachievements.org/Badge/" + Uri.EscapeDataString(badgeName) + ".png")
                .ConfigureAwait(false);
            Directory.CreateDirectory(BadgeCacheDir);
            var tmp = path + $".{Environment.ProcessId}.tmp";
            await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
            return path;
        }
        catch
        {
            return null;
        }
    }
}
