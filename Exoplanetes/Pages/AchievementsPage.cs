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
/// Lazily loads and displays achievements for a single game on demand (0 MB idle RAM):
/// - PC games: Local Steam appcache Binary VDF + Steam Emulators (Goldberg, GSE, Nemirtingas, RUNE, CODEX, EMPRESS) + Achievement Watcher.
/// - Emulated console/handheld games ONLY: RetroAchievements Web API (when toggled ON).
/// </summary>
internal sealed partial class AchievementsPage : DynamicListPage
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly Action _onUpdated;
    private readonly Lock _stateLock = new();
    private GameAchievementSnapshot? _snapshot;
    private string? _notice;
    private bool _loadStarted;
    private bool _loading;
    private string _currentSearch = string.Empty;

    public AchievementsPage(GameEntry game, SettingsManager settings, Action onUpdated)
    {
        _game = game;
        _settings = settings;
        _onUpdated = onUpdated;

        Icon = new IconInfo("\uE734");
        Title = string.Format(CultureInfo.InvariantCulture, "Achievements: {0}", game.Title);
        Name = "View Achievements...";
        PlaceholderText = "Filter achievements by title, description, unlocked, or locked...";
        ShowDetails = true;

        EmptyContent = new CommandItem(new RefreshAchievementsCommand(this))
        {
            Title = "No achievements found yet",
            Subtitle = game.Store.IsEmulator()
                ? "Enable RetroAchievements (Emulators Only) in Integrations Settings or set a RetroAchievements Game ID in Edit Game."
                : "No local Steam stats or SteamEmu/Achievement Watcher data found. You can also set a Steam AppID override in Edit Game.",
            Icon = new IconInfo("\uE734"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        GameAchievementSnapshot? snapshot;
        string? notice;
        bool loading;

        lock (_stateLock)
        {
            if (!_loadStarted)
            {
                _loadStarted = true;
                if (_game.Store.IsEmulator())
                {
                    _loading = true;
                    IsLoading = true;
                    StartBackgroundLoad(forceRefresh: false);
                }
                else
                {
                    // Local PC achievement reads are purely offline file reads (< 5 ms).
                    var (loadedSnapshot, loadedNotice) = Task.Run(() =>
                        AchievementService.LoadGameAchievementsAsync(_game, _settings, forceRefresh: false))
                        .GetAwaiter()
                        .GetResult();
                    _snapshot = loadedSnapshot;
                    _notice = loadedNotice;
                    if (loadedSnapshot is not null && loadedSnapshot.TotalCount > 0)
                    {
                        AchievementService.SaveSummary(_game.HistoryKey, loadedSnapshot);
                    }
                }
            }

            snapshot = _snapshot;
            notice = _notice;
            loading = _loading;
        }

        if (loading)
        {
            return
            [
                new ListItem(new AchievementsNoOpCommand("Loading..."))
                {
                    Title = string.Format(CultureInfo.InvariantCulture, "Loading achievements for {0}...", _game.Title),
                    Subtitle = _game.Store.IsEmulator()
                        ? "Checking RetroAchievements cache and API for this emulator ROM..."
                        : "Reading local achievement data...",
                    Icon = new IconInfo("\uE734"),
                    Section = "Status",
                },
            ];
        }

        var items = new List<IListItem>();

        var summarySubtitle = snapshot is not null && snapshot.TotalCount > 0
            ? string.Format(
                CultureInfo.InvariantCulture,
                "{0} / {1} unlocked ({2:0}%)  •  Source: {3}  •  Press Enter or Ctrl+R to refresh",
                snapshot.UnlockedCount,
                snapshot.TotalCount,
                (snapshot.UnlockedCount * 100.0) / snapshot.TotalCount,
                snapshot.Source)
            : notice ?? "No achievement data detected for this game.";

        var headerTags = new List<Tag>();
        if (snapshot is not null && snapshot.TotalCount > 0)
        {
            headerTags.Add(new Tag(string.Format(
                CultureInfo.InvariantCulture,
                "{0}/{1}",
                snapshot.UnlockedCount,
                snapshot.TotalCount)));
            if (!string.IsNullOrWhiteSpace(snapshot.Source))
            {
                headerTags.Add(new Tag(snapshot.Source));
            }
        }
        else if (_game.Store.IsEmulator())
        {
            headerTags.Add(new Tag("RetroAchievements"));
        }

        items.Add(new ListItem(new RefreshAchievementsCommand(this))
        {
            Title = snapshot is not null && snapshot.TotalCount > 0
                ? "Refresh Achievements"
                : "Retry / Refresh Achievements",
            Subtitle = summarySubtitle,
            Icon = new IconInfo("\uE72C"),
            Section = "Summary",
            Tags = [.. headerTags],
            MoreCommands = [
                new CommandContextItem(new RefreshAchievementsCommand(this))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                },
                new CommandContextItem(new EditGamePage(_game, _settings, _onUpdated))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.E),
                },
                new CommandContextItem(new ConfigureIntegrationsPage(_settings, _onUpdated, null)),
            ],
        });

        if (snapshot is null || snapshot.Items.Count == 0)
        {
            items.Add(new ListItem(new EditGamePage(_game, _settings, _onUpdated))
            {
                Title = _game.Store.IsEmulator()
                    ? "Set RetroAchievements Game ID (Edit Game)..."
                    : "Set Steam AppID Override (Edit Game)...",
                Subtitle = _game.Store.IsEmulator()
                    ? "If your ROM hash or title did not auto-match, enter the RetroAchievements Game ID in Edit Game."
                    : "For Steam Emulator or local games without steam_appid.txt, set the Steam AppID in Edit Game.",
                Icon = new IconInfo("\uE70F"),
                Section = "Setup",
                Tags = [new Tag("Configure")],
            });

            items.Add(new ListItem(new ConfigureIntegrationsPage(_settings, _onUpdated, null))
            {
                Title = "Configure Achievements & Integrations...",
                Subtitle = _game.Store.IsEmulator()
                    ? "Toggle RetroAchievements (Emulators Only) and enter your RetroAchievements username & Web API key."
                    : "Verify local achievements are enabled for Steam, Goldberg, GSE, Nemirtingas, RUNE & Achievement Watcher.",
                Icon = new IconInfo("\uE713"),
                Section = "Setup",
                Tags = [new Tag("Settings")],
            });

            return [.. items];
        }

        var query = _currentSearch.Trim();
        foreach (var ach in snapshot.Items)
        {
            var isHiddenLocked = ach.Hidden && !ach.Unlocked;
            var displayName = isHiddenLocked ? "Hidden Achievement" : ach.Name;
            var displayDesc = isHiddenLocked
                ? "Unlock this achievement to reveal its description."
                : (string.IsNullOrWhiteSpace(ach.Description) ? "No description available." : ach.Description);

            if (!string.IsNullOrEmpty(query) && !MatchesQuery(ach, displayName, displayDesc, query))
            {
                continue;
            }

            var subParts = new List<string>(3) { displayDesc };
            if (ach.Unlocked && ach.UnlockedUnix is > 0)
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(ach.UnlockedUnix.Value).ToLocalTime();
                subParts.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Unlocked {0}",
                    dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
            }
            if (ach.Points > 0)
            {
                subParts.Add(string.Format(CultureInfo.InvariantCulture, "{0} pts", ach.Points));
            }

            var tags = new List<Tag>(2)
            {
                new(ach.Unlocked ? "Unlocked" : "Locked"),
            };
            if (ach.Points > 0)
            {
                tags.Add(new Tag(string.Format(CultureInfo.InvariantCulture, "{0} pts", ach.Points)));
            }

            var icon = !string.IsNullOrWhiteSpace(ach.IconPath) && File.Exists(ach.IconPath)
                ? new IconInfo(ach.IconPath)
                : new IconInfo(ach.Unlocked ? "\uE735" : "\uE72E");

            items.Add(new ListItem(new AchievementsNoOpCommand(displayName))
            {
                Title = displayName,
                Subtitle = string.Join("  •  ", subParts),
                Icon = icon,
                Section = ach.Unlocked ? "Unlocked" : "Locked",
                Tags = [.. tags],
                Details = BuildAchievementDetails(ach, displayName, displayDesc, snapshot.Source, icon),
                MoreCommands = [
                    new CommandContextItem(new RefreshAchievementsCommand(this))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                    },
                    new CommandContextItem(new OpenPcGamingWikiCommand(_game)),
                ],
            });
        }

        return [.. items];
    }

    internal void TriggerRefresh(bool forceRefresh)
    {
        lock (_stateLock)
        {
            if (_loading)
            {
                return;
            }
            _loadStarted = true;
            _loading = true;
            IsLoading = true;
        }

        RaiseItemsChanged();
        StartBackgroundLoad(forceRefresh);
    }

    private void StartBackgroundLoad(bool forceRefresh)
    {
        var game = _game;
        var settings = _settings;

        _ = Task.Run(async () =>
        {
            GameAchievementSnapshot? loadedSnapshot = null;
            string? loadedNotice = null;
            try
            {
                (loadedSnapshot, loadedNotice) = await AchievementService
                    .LoadGameAchievementsAsync(game, settings, forceRefresh)
                    .ConfigureAwait(false);

                if (loadedSnapshot is not null && loadedSnapshot.TotalCount > 0)
                {
                    AchievementService.SaveSummary(game.HistoryKey, loadedSnapshot);
                }
            }
            catch (Exception ex)
            {
                loadedNotice = $"Could not load achievements: {ex.Message}";
            }

            lock (_stateLock)
            {
                _snapshot = loadedSnapshot;
                _notice = loadedNotice;
                _loading = false;
                IsLoading = false;
            }

            if (loadedSnapshot is not null && loadedSnapshot.TotalCount > 0)
            {
                _onUpdated();
            }

            if (forceRefresh)
            {
                var toastText = loadedSnapshot is not null && loadedSnapshot.TotalCount > 0
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}: {1}/{2} achievements unlocked ({3}).",
                        game.Title,
                        loadedSnapshot.UnlockedCount,
                        loadedSnapshot.TotalCount,
                        loadedSnapshot.Source)
                    : loadedNotice ?? $"No achievements found for \"{game.Title}\".";
                new ToastStatusMessage(toastText).Show();
            }

            RaiseItemsChanged();
        });
    }

    private static bool MatchesQuery(AchievementItem ach, string displayName, string displayDesc, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool matched = displayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || displayDesc.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (ach.Unlocked && "unlocked".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (!ach.Unlocked && "locked".Contains(term, StringComparison.OrdinalIgnoreCase))
                || (ach.Hidden && "hidden".Contains(term, StringComparison.OrdinalIgnoreCase));

            if (!matched)
            {
                return false;
            }
        }
        return true;
    }

    private static Details BuildAchievementDetails(
        AchievementItem ach,
        string displayName,
        string displayDesc,
        string source,
        IconInfo icon)
    {
        var sb = new StringBuilder();
        sb.Append("**Status:** ").AppendLine(ach.Unlocked ? "Unlocked" : "Locked");
        sb.AppendLine();
        sb.AppendLine(displayDesc);

        if (ach.Unlocked && ach.UnlockedUnix is > 0)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(ach.UnlockedUnix.Value).ToLocalTime();
            sb.AppendLine();
            sb.Append("**Unlocked:** ").AppendLine(dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        if (ach.Points > 0)
        {
            sb.AppendLine();
            sb.Append("**Points:** ").AppendLine(ach.Points.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(source))
        {
            sb.AppendLine();
            sb.Append("**Source:** ").AppendLine(source);
        }

        return new Details
        {
            Title = displayName,
            HeroImage = icon,
            Body = sb.ToString(),
        };
    }
}

internal sealed partial class RefreshAchievementsCommand : InvokableCommand
{
    private readonly AchievementsPage _page;

    public override string Name => "Refresh Achievements";
    public override IconInfo Icon => new("\uE72C");

    public RefreshAchievementsCommand(AchievementsPage page)
    {
        _page = page;
    }

    public override CommandResult Invoke()
    {
        _page.TriggerRefresh(forceRefresh: true);
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class AchievementsNoOpCommand : InvokableCommand
{
    private readonly string _name;

    public override string Name => _name;
    public override IconInfo Icon => new("\uE734");

    public AchievementsNoOpCommand(string name)
    {
        _name = name;
    }

    public override CommandResult Invoke() => CommandResult.KeepOpen();
}
