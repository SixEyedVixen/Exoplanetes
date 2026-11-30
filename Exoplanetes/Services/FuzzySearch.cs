using System.Text;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Precomputed per-game search metadata for sub-millisecond in-memory filtering and ranking.
/// </summary>
internal sealed class SearchableGameMetadata
{
    public string TitleLower { get; }
    public string StoreLower { get; }
    public string InstallDirLower { get; }
    public string Acronym { get; }

    public SearchableGameMetadata(GameEntry game)
    {
        TitleLower = game.Title.ToLowerInvariant();
        StoreLower = game.StoreLabel.ToLowerInvariant();
        InstallDirLower = game.InstallDir.ToLowerInvariant();
        Acronym = BuildAcronym(TitleLower);
    }

    private static string BuildAcronym(string titleLower)
    {
        if (string.IsNullOrEmpty(titleLower))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(16);
        bool expectInitial = true;

        for (int i = 0; i < titleLower.Length; i++)
        {
            char c = titleLower[i];
            if (char.IsLetter(c))
            {
                if (expectInitial)
                {
                    sb.Append(c);
                    expectInitial = false;
                }
            }
            else if (char.IsDigit(c))
            {
                sb.Append(c);
                expectInitial = false;
            }
            else
            {
                if (c != '\'' && c != '\u2019')
                {
                    expectInitial = true;
                }
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Lightweight span-based fuzzy and acronym matcher with store, emulator, pin, and completion-status prefixes
/// (steam:, epic:, gog:, xbox:, quiver:, emu:, retroarch:, dolphin:, pcsx2:, rpcs3:, ppsspp:, ryujinx:, azahar:, mgba:,
/// duckstation:, cemu:, xenia:, melonds:, shadps4:, local:, manual:, pinned:, playing:, completed:, backlog:, onhold:, dropped:, status:, installed:, uninstalled:)
/// and achievement-progress prefixes (ach:, near:, perfect: / 100%:).
/// </summary>
internal static class FuzzySearch
{
    internal enum AchievementFilter
    {
        None = 0,

        /// <summary>ach: — has achievements and not all unlocked yet.</summary>
        Incomplete,

        /// <summary>near: — 75% or more unlocked, but not 100%.</summary>
        Near,

        /// <summary>perfect: / 100%: — every achievement unlocked.</summary>
        Perfect,
    }

    internal const double NearCompletionThreshold = 0.75;

    internal readonly record struct ParsedQuery(
        StoreKind? StoreFilter,
        bool EmulatorsOnly,
        GameCompletionStatus? StatusFilter,
        bool PinnedOnly,
        string[] Terms,
        AchievementFilter Achievements = AchievementFilter.None,
        bool? Installed = null);

    public static bool HasActiveFilters(in ParsedQuery query) =>
        query.StoreFilter.HasValue
        || query.EmulatorsOnly
        || query.StatusFilter.HasValue
        || query.PinnedOnly
        || query.Achievements != AchievementFilter.None
        || query.Installed.HasValue
        || query.Terms.Length > 0;

    public static bool MatchesAchievementFilter(GameEntry game, AchievementFilter filter)
    {
        if (filter == AchievementFilter.None)
        {
            return true;
        }

        if (game.AchievementsTotal <= 0)
        {
            return false;
        }

        bool complete = game.AchievementsUnlocked >= game.AchievementsTotal;
        return filter switch
        {
            AchievementFilter.Incomplete => !complete,
            AchievementFilter.Near => !complete
                && (double)game.AchievementsUnlocked / game.AchievementsTotal >= NearCompletionThreshold,
            AchievementFilter.Perfect => complete,
            _ => true,
        };
    }

    public static ParsedQuery ParseQuery(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return new ParsedQuery(null, false, null, false, []);
        }

        StoreKind? storeFilter = null;
        bool emulatorsOnly = false;
        GameCompletionStatus? statusFilter = null;
        bool pinnedOnly = false;
        var achievementFilter = AchievementFilter.None;
        bool? installedFilter = null;
        var terms = new List<string>(4);

        foreach (var rawToken in rawQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = rawToken.ToLowerInvariant();
            if (TryConsumePrefix(token, "steam:", out var rest))
            {
                storeFilter = StoreKind.Steam;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "epic:", out rest))
            {
                storeFilter = StoreKind.Epic;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "gog:", out rest))
            {
                storeFilter = StoreKind.Gog;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "xbox:", out rest))
            {
                storeFilter = StoreKind.Xbox;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "quiver:", out rest) || TryConsumePrefix(token, "recomp:", out rest))
            {
                storeFilter = StoreKind.Quiver;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "emu:", out rest) || TryConsumePrefix(token, "rom:", out rest))
            {
                emulatorsOnly = true;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "retroarch:", out rest))
            {
                storeFilter = StoreKind.RetroArch;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "dolphin:", out rest))
            {
                storeFilter = StoreKind.Dolphin;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "pcsx2:", out rest) || TryConsumePrefix(token, "ps2:", out rest))
            {
                storeFilter = StoreKind.Pcsx2;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "rpcs3:", out rest) || TryConsumePrefix(token, "ps3:", out rest))
            {
                storeFilter = StoreKind.Rpcs3;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "ppsspp:", out rest) || TryConsumePrefix(token, "psp:", out rest))
            {
                storeFilter = StoreKind.Ppsspp;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "ryujinx:", out rest) || TryConsumePrefix(token, "switch:", out rest))
            {
                storeFilter = StoreKind.Ryujinx;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "azahar:", out rest) || TryConsumePrefix(token, "3ds:", out rest))
            {
                storeFilter = StoreKind.Azahar;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "mgba:", out rest) || TryConsumePrefix(token, "gba:", out rest))
            {
                storeFilter = StoreKind.Mgba;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "duckstation:", out rest) || TryConsumePrefix(token, "ps1:", out rest) || TryConsumePrefix(token, "psx:", out rest))
            {
                storeFilter = StoreKind.DuckStation;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "cemu:", out rest) || TryConsumePrefix(token, "wiiu:", out rest))
            {
                storeFilter = StoreKind.Cemu;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "xenia:", out rest) || TryConsumePrefix(token, "x360:", out rest))
            {
                storeFilter = StoreKind.Xenia;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "melonds:", out rest) || TryConsumePrefix(token, "nds:", out rest))
            {
                storeFilter = StoreKind.MelonDs;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "shadps4:", out rest) || TryConsumePrefix(token, "ps4:", out rest))
            {
                storeFilter = StoreKind.ShadPs4;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "local:", out rest))
            {
                storeFilter = StoreKind.Local;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "manual:", out rest))
            {
                storeFilter = StoreKind.Manual;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "pinned:", out rest) || TryConsumePrefix(token, "fav:", out rest))
            {
                pinnedOnly = true;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "ach:", out rest) || TryConsumePrefix(token, "hunt:", out rest))
            {
                achievementFilter = AchievementFilter.Incomplete;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "near:", out rest))
            {
                achievementFilter = AchievementFilter.Near;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "perfect:", out rest) || TryConsumePrefix(token, "100%:", out rest))
            {
                achievementFilter = AchievementFilter.Perfect;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "uninstalled:", out rest) || TryConsumePrefix(token, "notinstalled:", out rest))
            {
                installedFilter = false;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "installed:", out rest))
            {
                installedFilter = true;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "playing:", out rest))
            {
                statusFilter = GameCompletionStatus.Playing;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "completed:", out rest) || TryConsumePrefix(token, "done:", out rest))
            {
                statusFilter = GameCompletionStatus.Completed;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "backlog:", out rest))
            {
                statusFilter = GameCompletionStatus.Backlog;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "onhold:", out rest))
            {
                statusFilter = GameCompletionStatus.OnHold;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "dropped:", out rest))
            {
                statusFilter = GameCompletionStatus.Dropped;
                AddIfNotEmpty(terms, rest);
                continue;
            }
            if (TryConsumePrefix(token, "status:", out rest))
            {
                var parsedStatus = GameCompletionStatusExtensions.ParseOrDefault(rest);
                if (parsedStatus != GameCompletionStatus.None)
                {
                    statusFilter = parsedStatus;
                    continue;
                }
            }

            terms.Add(token);
        }

        return new ParsedQuery(storeFilter, emulatorsOnly, statusFilter, pinnedOnly, [.. terms], achievementFilter, installedFilter);
    }

    public static int Score(
        GameEntry game,
        SearchableGameMetadata meta,
        in ParsedQuery query,
        bool includeInstallDir = false)
    {
        if (query.StoreFilter.HasValue && game.Store != query.StoreFilter.Value)
        {
            return 0;
        }

        if (query.EmulatorsOnly && !game.Store.IsEmulator())
        {
            return 0;
        }

        if (query.StatusFilter.HasValue && game.Status != query.StatusFilter.Value)
        {
            return 0;
        }

        if (query.PinnedOnly && !game.IsPinned)
        {
            return 0;
        }

        if (query.Installed.HasValue && game.IsInstalled != query.Installed.Value)
        {
            return 0;
        }

        if (!MatchesAchievementFilter(game, query.Achievements))
        {
            return 0;
        }

        if (query.Terms.Length == 0)
        {
            return 1;
        }

        int totalScore = 0;
        foreach (var term in query.Terms)
        {
            int termScore = ScoreSingleTerm(meta, term.AsSpan(), includeInstallDir);
            if (termScore <= 0)
            {
                return 0;
            }
            totalScore += termScore;
        }

        return totalScore;
    }

    private static int ScoreSingleTerm(SearchableGameMetadata meta, ReadOnlySpan<char> term, bool includeInstallDir)
    {
        var title = meta.TitleLower.AsSpan();
        var acronym = meta.Acronym.AsSpan();

        if (title.Equals(term, StringComparison.Ordinal))
        {
            return 1000;
        }

        if (title.StartsWith(term, StringComparison.Ordinal))
        {
            return 850 + Math.Min(term.Length * 4, 80);
        }

        int titleIdx = title.IndexOf(term, StringComparison.Ordinal);
        if (titleIdx >= 0)
        {
            bool atBoundary = titleIdx == 0 || !char.IsLetterOrDigit(title[titleIdx - 1]);
            return atBoundary ? 720 - Math.Min(titleIdx, 60) : 560 - Math.Min(titleIdx, 80);
        }

        if (!acronym.IsEmpty)
        {
            if (acronym.Equals(term, StringComparison.Ordinal))
            {
                return 680;
            }

            if (acronym.StartsWith(term, StringComparison.Ordinal))
            {
                return 620;
            }

            if (term.Length >= 2 && acronym.IndexOf(term, StringComparison.Ordinal) >= 0)
            {
                return 500;
            }
        }

        if (meta.StoreLower.AsSpan().IndexOf(term, StringComparison.Ordinal) >= 0)
        {
            return 440;
        }

        if (includeInstallDir && meta.InstallDirLower.AsSpan().IndexOf(term, StringComparison.Ordinal) >= 0)
        {
            return 420;
        }

        if (term.Length >= 2)
        {
            int fuzzy = ScoreSubsequence(title, term);
            if (fuzzy > 0)
            {
                return fuzzy;
            }
        }

        return 0;
    }

    private static int ScoreSubsequence(ReadOnlySpan<char> haystack, ReadOnlySpan<char> needle)
    {
        int hIdx = 0;
        int nIdx = 0;
        int prevMatch = -2;
        int consecutive = 0;
        int boundaryHits = 0;
        int totalGap = 0;
        int firstMatch = -1;

        while (hIdx < haystack.Length && nIdx < needle.Length)
        {
            if (haystack[hIdx] == needle[nIdx])
            {
                if (firstMatch < 0)
                {
                    firstMatch = hIdx;
                }
                else
                {
                    int gap = hIdx - prevMatch - 1;
                    if (gap == 0)
                    {
                        consecutive++;
                    }
                    else
                    {
                        totalGap += gap;
                    }
                }

                if (hIdx == 0 || !char.IsLetterOrDigit(haystack[hIdx - 1]))
                {
                    boundaryHits++;
                }

                prevMatch = hIdx;
                nIdx++;
            }
            hIdx++;
        }

        if (nIdx < needle.Length)
        {
            return 0;
        }

        if (needle.Length == 2 && boundaryHits == 0 && consecutive == 0 && totalGap > 3)
        {
            return 0;
        }

        int score = 200
            + (boundaryHits * 45)
            + (consecutive * 30)
            - Math.Min(totalGap * 4, 120)
            - Math.Min(Math.Max(0, firstMatch) * 2, 40);

        return Math.Max(120, score);
    }

    private static bool TryConsumePrefix(string token, string prefix, out string remainder)
    {
        if (token.StartsWith(prefix, StringComparison.Ordinal))
        {
            remainder = token[prefix.Length..];
            return true;
        }

        remainder = string.Empty;
        return false;
    }

    private static void AddIfNotEmpty(List<string> terms, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            terms.Add(value);
        }
    }
}
