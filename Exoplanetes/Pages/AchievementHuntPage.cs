using System.Globalization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

/// <summary>
/// "Close to 100%" view: every cached game that has achievements but isn't finished,
/// sorted by completion so the easiest 100% runs come first. Reads only the cached
/// library and achievement counts (no scans, no network).
/// </summary>
internal sealed partial class AchievementHuntPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private readonly IconInfo _fallbackIcon;
    private string _currentSearch = string.Empty;

    public AchievementHuntPage(SettingsManager settings, Action onChanged)
    {
        _settings = settings;
        _onChanged = onChanged;
        _fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        Icon = new IconInfo("");
        Title = "Close to 100% — Achievement Hunting";
        Name = "Close to 100%...";
        PlaceholderText = "Filter games (e.g. steam:, emu:, playing:) — sorted by % complete...";

        EmptyContent = new CommandItem(new NoOpHuntCommand())
        {
            Title = "No unfinished games with achievements yet",
            Subtitle = "Open a game's achievements (Ctrl+Shift+T) or run a library scan (Ctrl+R) to record its progress.",
            Icon = new IconInfo(""),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var parsed = FuzzySearch.ParseQuery(_currentSearch);
        var hasFilter = FuzzySearch.HasActiveFilters(in parsed);

        var games = GameScanner.LoadCached(_settings)
            .Where(static g => g.AchievementsTotal > 0 && g.AchievementsUnlocked < g.AchievementsTotal)
            .Where(g => !hasFilter || FuzzySearch.Score(g, new SearchableGameMetadata(g), in parsed) > 0)
            .OrderByDescending(static g => (double)g.AchievementsUnlocked / g.AchievementsTotal)
            .ThenBy(static g => g.AchievementsTotal - g.AchievementsUnlocked)
            .ThenBy(static g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var items = new List<IListItem>(games.Count);
        foreach (var game in games)
        {
            double ratio = (double)game.AchievementsUnlocked / game.AchievementsTotal;
            int remaining = game.AchievementsTotal - game.AchievementsUnlocked;
            string section = ratio >= FuzzySearch.NearCompletionThreshold
                ? "Almost there (75%+)"
                : game.AchievementsUnlocked > 0 ? "In progress" : "Not started";

            var icon = GameIcons.Get(game.IconPath, _fallbackIcon);
            items.Add(new ListItem(new AchievementsPage(game, _settings, OnChanged))
            {
                Title = game.Title,
                Subtitle = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}  •  {1}/{2} unlocked  •  {3} to go",
                    game.StoreLabel,
                    game.AchievementsUnlocked,
                    game.AchievementsTotal,
                    remaining),
                Icon = icon,
                Section = section,
                Tags = [new Tag(string.Format(CultureInfo.InvariantCulture, "{0:0}%", Math.Floor(ratio * 100)))],
                MoreCommands = [
                    new CommandContextItem(new LaunchGameCommand(game, _settings, OnLaunched, OnSessionRecorded))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.Enter),
                    },
                ],
            });
        }

        return [.. items];
    }

    private void OnChanged()
    {
        _onChanged();
        RaiseItemsChanged();
    }

    private void OnLaunched(GameEntry _, long __) => _onChanged();

    private void OnSessionRecorded(GameEntry _, long __, long ___)
    {
        _onChanged();
        RaiseItemsChanged();
    }
}

internal sealed partial class NoOpHuntCommand : InvokableCommand
{
    public override string Name => "OK";

    public override CommandResult Invoke() => CommandResult.KeepOpen();
}
