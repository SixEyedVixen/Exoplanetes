using System.Globalization;
using System.Text;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

/// <summary>
/// Zero-RAM Random Backlog Picker that rolls a random game from your cached Backlog
/// (falling back to Unplayed games, or any cached game), with optional store/emulator search filtering.
/// </summary>
internal sealed partial class BacklogRoulettePage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private readonly IconInfo _fallbackIcon;
    private string _currentSearch = string.Empty;
    private string? _pickedHistoryKey;
    private string _lastFilterSignature = string.Empty;

    public BacklogRoulettePage(SettingsManager settings, Action onChanged)
    {
        _settings = settings;
        _onChanged = onChanged;
        _fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        Icon = new IconInfo("\uE8B1");
        Title = "Random Backlog Picker";
        Name = "Pick Random Backlog Game";
        PlaceholderText = "Optional filter (e.g. steam:, emu:, dolphin:, gog:) — Ctrl+R to reroll...";
        ShowDetails = true;

        EmptyContent = new CommandItem(new GoBackFromRouletteCommand())
        {
            Title = "No cached games available to pick",
            Subtitle = "Run Scan / Refresh Game Library (Ctrl+R) first or clear your filter.",
            Icon = new IconInfo("\uE8B1"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var allGames = GameScanner.LoadCached(_settings);
        if (allGames.Count == 0)
        {
            return [];
        }

        var parsed = FuzzySearch.ParseQuery(_currentSearch);
        var hasFilter = FuzzySearch.HasActiveFilters(in parsed);
        var matching = hasFilter
            ? allGames.Where(g => FuzzySearch.Score(g, new SearchableGameMetadata(g), in parsed) > 0).ToList()
            : allGames.ToList();

        if (matching.Count == 0)
        {
            return [];
        }

        var (pool, poolLabel) = SelectCandidatePool(matching);
        var filterSig = _currentSearch.Trim();

        GameEntry? picked = null;
        if (string.Equals(filterSig, _lastFilterSignature, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(_pickedHistoryKey))
        {
            picked = pool.FirstOrDefault(g =>
                string.Equals(g.HistoryKey, _pickedHistoryKey, StringComparison.OrdinalIgnoreCase));
        }

        if (picked is null)
        {
            picked = pool[Random.Shared.Next(pool.Count)];
            _pickedHistoryKey = picked.HistoryKey;
            _lastFilterSignature = filterSig;
        }

        var icon = !string.IsNullOrEmpty(picked.IconPath) && File.Exists(picked.IconPath)
            ? new IconInfo(picked.IconPath)
            : _fallbackIcon;

        var subtitleParts = new List<string>(4)
        {
            picked.StoreLabel,
            string.Format(CultureInfo.InvariantCulture, "Picked from {0} ({1} eligible)", poolLabel, pool.Count),
        };
        if (picked.PlaytimeMinutes is > 0)
        {
            subtitleParts.Add(PlayHistoryPage.FormatDurationMinutes(picked.PlaytimeMinutes.Value));
        }
        if (picked.AchievementsTotal is > 0)
        {
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "Achievements {0}/{1}",
                picked.AchievementsUnlocked ?? 0,
                picked.AchievementsTotal.Value));
        }

        var tags = new List<Tag>(3)
        {
            new("Tonight's Pick"),
            new(picked.StoreLabel),
        };
        var statusLabel = picked.Status.ToDisplayLabel();
        if (!string.IsNullOrEmpty(statusLabel))
        {
            tags.Add(new Tag(statusLabel));
        }

        return
        [
            new ListItem(new LaunchGameCommand(picked, _settings, OnLaunched, OnSessionRecorded))
            {
                Title = picked.Title,
                Subtitle = string.Join("  •  ", subtitleParts),
                Icon = icon,
                Section = "Selected Game",
                Tags = [.. tags],
                Details = BuildPickDetails(picked, icon, poolLabel, pool.Count),
                MoreCommands = [
                    new CommandContextItem(new RerollBacklogCommand(this))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                    },
                    new CommandContextItem(new SetGameStatusCommand(picked, GameCompletionStatus.Playing, OnStatusChanged)),
                    new CommandContextItem(new EditGamePage(picked, _settings, OnEdited))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.E),
                    },
                    new CommandContextItem(new OpenPcGamingWikiCommand(picked)),
                    new CommandContextItem(new OpenInstallFolderCommand(picked))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.O),
                    },
                ],
            },
            new ListItem(new RerollBacklogCommand(this))
            {
                Title = "Roll Another Random Game",
                Subtitle = string.Format(
                    CultureInfo.InvariantCulture,
                    "Pick another game from {0} ({1} eligible) — Ctrl+R",
                    poolLabel,
                    pool.Count),
                Icon = new IconInfo("\uE8B1"),
                Section = "Actions",
                Tags = [new Tag("Reroll")],
            },
            new ListItem(new SetGameStatusCommand(picked, GameCompletionStatus.Playing, OnStatusChanged))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Mark \"{0}\" as Playing", picked.Title),
                Subtitle = "Move this pick out of your Backlog and into Currently Playing",
                Icon = new IconInfo("\uE73E"),
                Section = "Actions",
                Tags = [new Tag("Playing")],
            },
            new ListItem(new EditGamePage(picked, _settings, OnEdited))
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Edit \"{0}\" / View Notes...", picked.Title),
                Subtitle = string.IsNullOrWhiteSpace(picked.GameNote)
                    ? "Add notes, tweak launch args, or customize artwork"
                    : picked.GameNote.Replace("\n", "  •  ", StringComparison.Ordinal),
                Icon = new IconInfo("\uE70F"),
                Section = "Actions",
                Tags = [new Tag("Edit")],
            },
        ];
    }

    internal void Reroll()
    {
        var allGames = GameScanner.LoadCached(_settings);
        var parsed = FuzzySearch.ParseQuery(_currentSearch);
        var hasFilter = FuzzySearch.HasActiveFilters(in parsed);
        var matching = hasFilter
            ? allGames.Where(g => FuzzySearch.Score(g, new SearchableGameMetadata(g), in parsed) > 0).ToList()
            : allGames.ToList();

        if (matching.Count == 0)
        {
            _pickedHistoryKey = null;
            RaiseItemsChanged();
            return;
        }

        var (pool, _) = SelectCandidatePool(matching);
        if (pool.Count == 1)
        {
            _pickedHistoryKey = pool[0].HistoryKey;
        }
        else
        {
            var others = pool.Where(g => !string.Equals(g.HistoryKey, _pickedHistoryKey, StringComparison.OrdinalIgnoreCase)).ToList();
            var next = others.Count > 0
                ? others[Random.Shared.Next(others.Count)]
                : pool[Random.Shared.Next(pool.Count)];
            _pickedHistoryKey = next.HistoryKey;
        }

        _lastFilterSignature = _currentSearch.Trim();
        RaiseItemsChanged();
    }

    private void OnLaunched(GameEntry _, long __)
    {
        _onChanged();
        RaiseItemsChanged();
    }

    private void OnSessionRecorded(GameEntry _, long __, long ___)
    {
        _onChanged();
    }

    private void OnStatusChanged(string _, GameCompletionStatus __, long? ___)
    {
        _onChanged();
        RaiseItemsChanged();
    }

    private void OnEdited()
    {
        _onChanged();
        RaiseItemsChanged();
    }

    private static (List<GameEntry> Pool, string Label) SelectCandidatePool(List<GameEntry> matching)
    {
        var backlog = matching.Where(g => g.Status == GameCompletionStatus.Backlog).ToList();
        if (backlog.Count > 0)
        {
            return (backlog, "Backlog");
        }

        var unplayed = matching
            .Where(g => (g.LastPlayedUnix is null or <= 0)
                && g.Status is not GameCompletionStatus.Completed and not GameCompletionStatus.Dropped)
            .ToList();
        if (unplayed.Count > 0)
        {
            return (unplayed, "Unplayed Games");
        }

        return (matching, "Cached Library");
    }

    private static Details BuildPickDetails(GameEntry game, IconInfo fallbackIcon, string poolLabel, int poolCount)
    {
        var sb = new StringBuilder();
        sb.Append("**Pool:** ").Append(poolLabel).Append(" (").Append(poolCount.ToString(CultureInfo.InvariantCulture)).AppendLine(" eligible)");
        sb.AppendLine();
        sb.Append("**Store / Platform:** ").AppendLine(game.StoreLabel);

        if (!string.IsNullOrWhiteSpace(game.RomPath))
        {
            sb.AppendLine();
            sb.Append("**ROM:** `").Append(Path.GetFileName(game.RomPath)).AppendLine("`");
        }

        if (game.AchievementsTotal is > 0)
        {
            sb.AppendLine();
            sb.Append("**Achievements:** ")
                .Append((game.AchievementsUnlocked ?? 0).ToString(CultureInfo.InvariantCulture))
                .Append('/')
                .Append(game.AchievementsTotal.Value.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(game.AchievementsSource))
            {
                sb.Append(" (").Append(game.AchievementsSource).Append(')');
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(game.GameNote))
        {
            sb.AppendLine();
            sb.AppendLine("**Notes:**");
            sb.AppendLine(game.GameNote);
        }

        IconInfo? hero = null;
        if (!string.IsNullOrEmpty(game.HeroPath) && File.Exists(game.HeroPath))
        {
            hero = new IconInfo(game.HeroPath);
        }
        else if (!string.IsNullOrEmpty(game.HeroUrl))
        {
            hero = new IconInfo(game.HeroUrl);
        }

        return new Details
        {
            Title = game.Title,
            HeroImage = hero ?? fallbackIcon,
            Body = sb.ToString(),
        };
    }
}

internal sealed partial class RerollBacklogCommand : InvokableCommand
{
    private readonly BacklogRoulettePage _page;

    public override string Name => "Roll Another Random Game";
    public override IconInfo Icon => new("\uE8B1");

    public RerollBacklogCommand(BacklogRoulettePage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        _page.Reroll();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class GoBackFromRouletteCommand : InvokableCommand
{
    public override string Name => "Back to Games";
    public override IconInfo Icon => new("\uE72B");

    public override CommandResult Invoke() => CommandResult.GoBack();
}
