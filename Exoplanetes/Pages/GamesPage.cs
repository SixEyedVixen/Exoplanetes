using System.Globalization;
using System.Text;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed partial class GamesPage : DynamicListPage
{
    private readonly SettingsManager _settings;
    private readonly Lock _scanLock = new();
    private readonly IconInfo _fallbackIcon;
    private IndexedGameItem[] _indexedGames = [];
    private IListItem[] _utilityItems = [];
    private string _currentSearch = string.Empty;
    private bool _hasLoaded;
    public const string StableCommandId = "Exoplanetes.CmdPal_hvbhpq793cfqa!App!Exoplanetes3707932629897225680";

    private readonly MoreOptionsPage _moreOptionsPage;
    private readonly ListItem _moreOptionsItem;

    public GamesPage(SettingsManager settings)
    {
        _settings = settings;
        _fallbackIcon = IconHelpers.FromRelativePath("Assets\\ExoplanetesLogo.png");

        _moreOptionsPage = new MoreOptionsPage(() =>
        {
            lock (_scanLock)
            {
                return _utilityItems;
            }
        });
        _moreOptionsItem = new ListItem(_moreOptionsPage)
        {
            Title = "More Exoplanetes options...",
            Subtitle = "Scan library, play history, backlog roulette, integrations & IGDB, direct launch, backups, settings",
            Icon = new IconInfo(""),
            Section = "Options",
            MoreCommands = [
                new CommandContextItem(new ScanLibraryCommand(ScanLibrary))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
                },
                new CommandContextItem(_settings.Settings.SettingsPage),
            ],
        };

        // Square, aspect-correct icons are generated in the background; refresh once they are on disk.
        GameIcons.IconsUpdated += ReloadFromCache;

        // Stable command id. Command Palette keys per-command hotkeys (e.g. Alt+G) and aliases by this id.
        // Without one it hashes the top-level title + subtitle, so any wording change silently drops the hotkey.
        // This value is the id Command Palette already generated for v2.0, so existing bindings keep working.
        Id = StableCommandId;
        Icon = _fallbackIcon;
        Title = "Exoplanetes";
        Name = "Open";
        PlaceholderText = "Search games, acronyms, or filters (bg3, steam:, emu:, playing:, pinned:, near:, perfect:)...";
        ShowDetails = _settings.ShowDetailsPane;

        _settings.Changed += (_, _) =>
        {
            ShowDetails = _settings.ShowDetailsPane;
            // Strictly respect manual-only scanning: changing settings refreshes the cached view without crawling drives.
            ReloadFromCache();
        };

        EmptyContent = new CommandItem(new ScanLibraryCommand(ScanLibrary))
        {
            Title = "No cached games — Scan Library Now",
            Subtitle = "Exoplanetes only scans drives when you ask. Press Enter (or Ctrl+R) to scan Steam, Epic, GOG, Xbox, Quiver, Emulators & local folders.",
            Icon = new IconInfo("\uE72C"),
            MoreCommands = [
                new CommandContextItem(new MultiAddGamesCommand(ReloadFromCache))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
                },
                new CommandContextItem(new ManageFoldersPage(_settings, ReloadFromCache, ScanLibrary)),
                new CommandContextItem(new ConfigureIntegrationsPage(_settings, ReloadFromCache, ScanLibrary)),
                new CommandContextItem(new PlayHistoryPage(_settings, ReloadFromCache))
                {
                    RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.L),
                },
            ],
        };
    }

    /// <summary>
    /// Reloads the UI from library_cache.json + live manual games, play_history.json, and overrides.json
    /// with ZERO filesystem or registry scanning.
    /// </summary>
    public void ReloadFromCache()
    {
        var cached = GameScanner.LoadCached(_settings);
        var built = BuildIndexedItems(cached);
        var utilities = BuildUtilityItems(built.Length);

        lock (_scanLock)
        {
            _indexedGames = built;
            _utilityItems = utilities;
            _hasLoaded = true;
        }

        NotifyItemsChanged();
    }

    /// <summary>
    /// Explicitly scans all enabled game sources on disk/registry, persists library_cache.json,
    /// and updates the UI. Only invoked when the user triggers Scan / Refresh Game Library or Ctrl+R.
    /// </summary>
    public int ScanLibrary()
    {
        var scanned = GameScanner.ScanAll(_settings, onThumbnailsUpdated: ReloadFromCache);
        var built = BuildIndexedItems(scanned);
        var utilities = BuildUtilityItems(built.Length);

        lock (_scanLock)
        {
            _indexedGames = built;
            _utilityItems = utilities;
            _hasLoaded = true;
        }

        NotifyItemsChanged();
        return built.Length;
    }

    private void NotifyItemsChanged()
    {
        RaiseItemsChanged();
        _moreOptionsPage.Refresh();
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        IndexedGameItem[] snapshot;
        IListItem[] utilities;

        lock (_scanLock)
        {
            if (!_hasLoaded)
            {
                // Startup strictly loads from cache with zero automatic disk/registry scanning.
                var cached = GameScanner.LoadCached(_settings);
                _indexedGames = BuildIndexedItems(cached);
                _utilityItems = BuildUtilityItems(_indexedGames.Length);
                _hasLoaded = true;
            }

            snapshot = _indexedGames;
            utilities = _utilityItems;
        }

        var parsedQuery = FuzzySearch.ParseQuery(_currentSearch);
        var hasQuery = FuzzySearch.HasActiveFilters(in parsedQuery);

        if (!hasQuery)
        {
            if (snapshot.Length == 0
                && !LibraryCacheStore.HasCache()
                && GameOverridesStore.CountNonEmpty() == 0
                && ManualGamesStore.Count() == 0)
            {
                return [];
            }

            // Games first, then one entry that leads to everything else.
            var items = new IListItem[snapshot.Length + 1];
            for (int i = 0; i < snapshot.Length; i++)
            {
                items[i] = snapshot[i].ListItem;
            }
            items[snapshot.Length] = _moreOptionsItem;
            return items;
        }

        var scored = new List<(int Score, IndexedGameItem Item)>(snapshot.Length);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entry = snapshot[i];
            int score = FuzzySearch.Score(entry.Game, entry.SearchMeta, in parsedQuery);
            if (score > 0)
            {
                scored.Add((score, entry));
            }
        }

        scored.Sort(static (a, b) =>
        {
            int scoreCmp = b.Score.CompareTo(a.Score);
            if (scoreCmp != 0)
            {
                return scoreCmp;
            }

            int pinCmp = b.Item.Game.IsPinned.CompareTo(a.Item.Game.IsPinned);
            if (pinCmp != 0)
            {
                return pinCmp;
            }

            int playedCmp = (b.Item.Game.LastPlayedUnix ?? 0).CompareTo(a.Item.Game.LastPlayedUnix ?? 0);
            if (playedCmp != 0)
            {
                return playedCmp;
            }

            return string.Compare(a.Item.Game.Title, b.Item.Game.Title, StringComparison.OrdinalIgnoreCase);
        });

        // While searching, plain text (no "store:" style filters) can also surface a matching option,
        // e.g. typing "scan" or "backup". The options entry always stays last.
        var term = _currentSearch.Trim();
        var result = new List<IListItem>(scored.Count + 4);
        for (int i = 0; i < scored.Count; i++)
        {
            result.Add(scored[i].Item.ListItem);
        }

        if (term.Length >= 3 && !term.Contains(':', StringComparison.Ordinal))
        {
            foreach (var utility in utilities)
            {
                if (utility is ListItem li && li.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(li);
                }
            }
        }

        result.Add(_moreOptionsItem);
        return [.. result];
    }

    private void OnGameLaunched(GameEntry game, long recordedUnix)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length == 0)
            {
                return;
            }

            var list = new List<IndexedGameItem>(_indexedGames);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Game.HistoryKey, game.HistoryKey, StringComparison.OrdinalIgnoreCase))
                {
                    var current = list[i].Game;
                    var nextStatus = current.Status is GameCompletionStatus.None or GameCompletionStatus.Backlog
                        ? GameCompletionStatus.Playing
                        : current.Status;

                    var updated = current with
                    {
                        LastPlayedUnix = Math.Max(current.LastPlayedUnix ?? 0, recordedUnix),
                        LaunchCount = current.LaunchCount + 1,
                        Status = nextStatus,
                    };
                    list[i] = BuildSingleIndexedItem(updated, list[i].Icon);
                    break;
                }
            }

            SortIndexedList(list);
            _indexedGames = [.. list];
            _utilityItems = BuildUtilityItems(_indexedGames.Length);
        }

        NotifyItemsChanged();
    }

    private void OnSessionRecorded(GameEntry _, long __, long ___)
    {
        // Reload from in-memory/write-through caches (zero disk scan) so playtime merges cleanly.
        ReloadFromCache();
    }

    private void OnGamePinToggled(string historyKey, bool isPinned)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length == 0)
            {
                return;
            }

            var list = new List<IndexedGameItem>(_indexedGames);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Game.HistoryKey, historyKey, StringComparison.OrdinalIgnoreCase))
                {
                    var updated = list[i].Game with { IsPinned = isPinned };
                    list[i] = BuildSingleIndexedItem(updated, list[i].Icon);
                    break;
                }
            }

            SortIndexedList(list);
            _indexedGames = [.. list];
            _utilityItems = BuildUtilityItems(_indexedGames.Length);
        }

        NotifyItemsChanged();
    }

    private void OnGameStatusChanged(string historyKey, GameCompletionStatus nextStatus, long? completedUnix)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length == 0)
            {
                return;
            }

            var list = new List<IndexedGameItem>(_indexedGames);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Game.HistoryKey, historyKey, StringComparison.OrdinalIgnoreCase))
                {
                    var updated = list[i].Game with
                    {
                        Status = nextStatus,
                        CompletedUnix = completedUnix,
                    };
                    list[i] = BuildSingleIndexedItem(updated, list[i].Icon);
                    break;
                }
            }

            _indexedGames = [.. list];
            _utilityItems = BuildUtilityItems(_indexedGames.Length);
        }

        NotifyItemsChanged();
    }

    private void OnGameHiddenInMemory(string historyKey)
    {
        lock (_scanLock)
        {
            if (_indexedGames.Length > 0)
            {
                _indexedGames = _indexedGames
                    .Where(item => !string.Equals(item.Game.HistoryKey, historyKey, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            _utilityItems = BuildUtilityItems(_indexedGames.Length);
        }

        NotifyItemsChanged();
    }

    private static void SortIndexedList(List<IndexedGameItem> list)
    {
        list.Sort(static (a, b) =>
        {
            int pinCmp = b.Game.IsPinned.CompareTo(a.Game.IsPinned);
            if (pinCmp != 0)
            {
                return pinCmp;
            }

            int installedCmp = b.Game.IsInstalled.CompareTo(a.Game.IsInstalled);
            if (installedCmp != 0)
            {
                return installedCmp;
            }

            int playedCmp = (b.Game.LastPlayedUnix ?? 0).CompareTo(a.Game.LastPlayedUnix ?? 0);
            if (playedCmp != 0)
            {
                return playedCmp;
            }

            int titleCmp = string.Compare(a.Game.Title, b.Game.Title, StringComparison.OrdinalIgnoreCase);
            return titleCmp != 0 ? titleCmp : a.Game.Store.CompareTo(b.Game.Store);
        });
    }

    private IndexedGameItem[] BuildIndexedItems(IReadOnlyList<GameEntry> games)
    {
        var result = new IndexedGameItem[games.Count];
        for (int i = 0; i < games.Count; i++)
        {
            var game = games[i];
            var icon = GameIcons.Get(game.IconPath, _fallbackIcon);
            result[i] = BuildSingleIndexedItem(game, icon);
        }
        return result;
    }

    private IndexedGameItem BuildSingleIndexedItem(GameEntry game, IconInfo icon)
    {
        var searchMeta = new SearchableGameMetadata(game);
        var listItem = BuildGameListItem(game, icon);
        return new IndexedGameItem(game, searchMeta, icon, listItem);
    }

    private IListItem[] BuildUtilityItems(int visibleGameCount)
    {
        var manualCount = ManualGamesStore.Count();
        var manualSubtitle = manualCount == 0
            ? "Pick multiple .exe, .lnk, .url, or .bat game files at once (Ctrl+Shift+A)"
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0} manually added game(s) — pick more executables or shortcuts (Ctrl+Shift+A)",
                manualCount);

        var items = new List<IListItem>(10)
        {
            new ListItem(new ScanLibraryCommand(ScanLibrary))
            {
                Title = "Scan / Refresh Game Library",
                Subtitle = BuildScanSummary(visibleGameCount),
                Icon = new IconInfo("\uE72C"),
                Section = "Manage",
                Tags = [new Tag("Manual Scan")],
            },
            new ListItem(new BacklogRoulettePage(_settings, ReloadFromCache))
            {
                Title = "Pick Random Backlog Game",
                Subtitle = "Roll a random game from your Backlog or unplayed library (zero idle RAM)",
                Icon = new IconInfo("\uE8B1"),
                Section = "Manage",
                Tags = [new Tag("Random")],
            },
            new ListItem(new AchievementHuntPage(_settings, ReloadFromCache))
            {
                Title = "Close to 100%...",
                Subtitle = "Unfinished games with achievements, sorted by completion (or type near:, ach:, perfect: in search)",
                Icon = new IconInfo("\uE734"),
                Section = "Manage",
                Tags = [new Tag("Achievements")],
            },
            new ListItem(new PlayHistoryPage(_settings, ReloadFromCache))
            {
                Title = "Play History & Completed Games...",
                Subtitle = BuildPlayHistorySummary(),
                Icon = new IconInfo("\uE81C"),
                Section = "Manage",
                Tags = [new Tag("History")],
            },
            new ListItem(new ConfigureIntegrationsPage(_settings, ReloadFromCache, ScanLibrary))
            {
                Title = "Configure Emulators, Achievements & IGDB Artwork...",
                Subtitle = BuildIntegrationsSummary(),
                Icon = new IconInfo("\uE7FC"),
                Section = "Manage",
                Tags = [new Tag("Integrations")],
            },
            new ListItem(new ToggleAchievementWatcherCommand(_settings))
            {
                Title = _settings.AchievementWatcherEnabled
                    ? "Live Achievement Alerts (live-alerts): ON"
                    : "Live Achievement Alerts (live-alerts): OFF",
                Subtitle = _settings.AchievementWatcherEnabled
                    ? "Watching Steam & emulator achievement files for real-time live-alerts (Enter to turn OFF)"
                    : "Paused with 0 MB overhead — press Enter to start watching for real-time live-alerts",
                Icon = new IconInfo(_settings.AchievementWatcherEnabled ? "\uE735" : "\uE734"),
                Section = "Manage",
                Tags = [new Tag(_settings.AchievementWatcherEnabled ? "ON" : "OFF")],
            },
            new ListItem(new CycleSteamLaunchModeCommand(_settings))
            {
                Title = "Steam Launch Mode: " + _settings.SteamLaunchMode.ToDisplayLabel(),
                Subtitle = _settings.SteamLaunchMode switch
                {
                    SteamLaunchMode.Normal => "steam:// link, which can open the Steam window (Enter to switch to Silent)",
                    SteamLaunchMode.SilentCloseAfter => "No Steam window; if Exoplanetes starts Steam, it closes again after you play (Enter to switch to Normal)",
                    _ => "steam -silent -applaunch, Steam stays in the tray (Enter to switch to Silent + close)",
                },
                Icon = new IconInfo(""),
                Section = "Manage",
                Tags = [new Tag(_settings.SteamLaunchMode switch
                {
                    SteamLaunchMode.Normal => "Normal",
                    SteamLaunchMode.SilentCloseAfter => "Silent + close",
                    _ => "Silent",
                })],
                MoreCommands = [
                    new CommandContextItem(SteamUriCommand.OpenFriendsSettings()),
                    new CommandContextItem(SteamUriCommand.OpenDownloads()),
                ],
            },
            new ListItem(SteamUriCommand.OpenFriendsSettings())
            {
                Title = "Open Steam Friends Settings",
                Subtitle = "To save memory, open the gear icon and turn off \"Sign in to Friends when Steam starts\" and \"Enable animated avatars\", and turn on \"Disable room effects\". Saved to your Steam account.",
                Icon = new IconInfo(""),
                Section = "Manage",
                Tags = [new Tag("Steam")],
            },
            new ListItem(new ToggleEpicLaunchModeCommand(_settings))
            {
                Title = "Epic Launch Mode: " + _settings.EpicLaunchMode.ToDisplayLabel(),
                Subtitle = _settings.EpicLaunchMode == EpicLaunchMode.Normal
                    ? "Plain launch link, which can show the Epic window (Enter to switch to Silent)"
                    : "Launch link with silent=true, the Epic Games Launcher stays in the tray (Enter to switch to Normal)",
                Icon = new IconInfo(""),
                Section = "Manage",
                Tags = [new Tag(_settings.EpicLaunchMode == EpicLaunchMode.Normal ? "Normal" : "Silent")],
            },
            new ListItem(new ToggleAutoBackupOnExitCommand(_settings))
            {
                Title = _settings.AutoBackupOnExit
                    ? "Auto-Backup Saves When a Game Closes: ON"
                    : "Auto-Backup Saves When a Game Closes: OFF",
                Subtitle = _settings.AutoBackupOnExit
                    ? "Backs up the save folder (or Ludusavi) after each tracked session of 2+ minutes (Enter to turn OFF)"
                    : "Press Enter to back up saves automatically after each tracked play session",
                Icon = new IconInfo("\uE74E"),
                Section = "Manage",
                Tags = [new Tag(_settings.AutoBackupOnExit ? "ON" : "OFF")],
            },
            new ListItem(new BulkManageGamesPage(ReloadFromCache))
            {
                Title = "Bulk Hide / Remove Games...",
                Subtitle = "Store-grouped multi-select with folder/store batch filters (Ctrl+Shift+H)",
                Icon = new IconInfo("\uE762"),
                Section = "Manage",
                Tags = [new Tag("Bulk")],
            },
            new ListItem(new MultiAddGamesCommand(ReloadFromCache))
            {
                Title = "Multi-Add Game Files...",
                Subtitle = manualSubtitle,
                Icon = new IconInfo("\uE710"),
                Section = "Manage",
                Tags = [new Tag("Add")],
            },
            new ListItem(new ManageFoldersPage(_settings, ReloadFromCache, ScanLibrary))
            {
                Title = "Configure Sources, Playtime & Backups...",
                Subtitle = BuildFoldersSummary(),
                Icon = new IconInfo("\uE8B7"),
                Section = "Manage",
                Tags = [new Tag("Settings")],
            },
            new ListItem(new ManageOverridesPage(_settings, ReloadFromCache))
            {
                Title = "Manage Hidden, Pinned & Customized Games",
                Subtitle = BuildOverridesSummary(),
                Icon = new IconInfo("\uE890"),
                Section = "Manage",
                Tags = [new Tag("Settings")],
            },
            new ListItem(new OpenBackupsFolderCommand(_settings))
            {
                Title = "Open Save Backups Folder",
                Subtitle = SaveBackupService.ResolveBackupRoot(_settings),
                Icon = new IconInfo("\uE74E"),
                Section = "Manage",
                Tags = [new Tag("Backups")],
                MoreCommands = [
                    new CommandContextItem(new BackupAllSavesCommand(_settings)),
                ],
            },
        };

        if (UpdateChecker.LatestFound is { } update && UpdateChecker.IsNewer(update.Version, UpdateChecker.CurrentVersion))
        {
            items.Insert(0, new ListItem(new OpenUrlCommand(update.ReleaseUrl) { Name = "Open release page" })
            {
                Title = $"Exoplanetes {UpdateChecker.FormatVersion(update.Version)} is available",
                Subtitle = $"You have {UpdateChecker.FormatVersion(UpdateChecker.CurrentVersion)}. Enter opens the release page on GitHub." + (UpdateChecker.HostedByLauncher ? " An installed launcher can also use Update now in its tray menu." : " Download the new .msixbundle or zip there."),
                Icon = new IconInfo(""),
                Section = "Manage",
                Tags = [new Tag("Update")],
            });
        }

        if (_settings.UpdateCheckMode != UpdateCheckMode.Off)
        {
            items.Add(new ListItem(new CheckForUpdatesCommand(ReloadFromCache))
            {
                Title = "Check for Updates",
                Subtitle = $"Ask GitHub for the latest release (you have {UpdateChecker.FormatVersion(UpdateChecker.CurrentVersion)}). Update check: {_settings.UpdateCheckMode.ToDisplayLabel()}.",
                Icon = new IconInfo(""),
                Section = "Manage",
                Tags = [new Tag(_settings.UpdateCheckMode.ToDisplayLabel())],
                MoreCommands = [
                    new CommandContextItem(new CycleUpdateCheckModeCommand(_settings)),
                ],
            });
        }

        if (_settings.EnableIgdbArtwork)
        {
            items.Insert(5, new ListItem(new FetchMissingIgdbArtworkCommand(_settings, ReloadFromCache))
            {
                Title = "Fetch Missing Artwork (IGDB)",
                Subtitle = "Download covers, hero banners & screenshots for cached games missing local art",
                Icon = new IconInfo("\uE896"),
                Section = "Manage",
                Tags = [new Tag("IGDB")],
            });
        }

        return [.. items];
    }

    private string BuildIntegrationsSummary()
    {
        var emu = _settings.ScanEmulators ? "Emulators ON" : "Emulators OFF";
        var ach = _settings.EnableAchievements ? "Local Achievements ON" : "Local Achievements OFF";
        var live = _settings.AchievementWatcherEnabled ? "Live Alerts ON" : "Live Alerts OFF";
        var ra = _settings.EnableRetroAchievements ? "RetroAchievements ON (Emulators Only)" : "RetroAchievements OFF";
        var igdb = _settings.EnableIgdbArtwork ? "IGDB Art ON" : "IGDB Art OFF";
        return string.Join("  •  ", emu, ach, live, ra, igdb);
    }

    private static string BuildScanSummary(int visibleGameCount)
    {
        var lastScanned = LibraryCacheStore.GetLastScannedUnix();
        if (lastScanned is null or <= 0)
        {
            return "Never scanned — press Enter or Ctrl+R to scan Steam, Epic, GOG, Xbox, Quiver, Emulators & local folders";
        }

        var dt = DateTimeOffset.FromUnixTimeSeconds(lastScanned.Value).ToLocalTime();
        return string.Format(
            CultureInfo.InvariantCulture,
            "Last scanned: {0}  •  {1} game(s) cached (Ctrl+R to rescan)",
            dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            visibleGameCount);
    }

    private static string BuildPlayHistorySummary()
    {
        var (playing, completed, backlog) = LaunchHistory.GetStatusCounts();
        if (playing == 0 && completed == 0 && backlog == 0)
        {
            return "Track currently playing, completed games, backlog & recent sessions (Ctrl+L)";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} playing, {1} completed, {2} backlog (Ctrl+L)",
            playing,
            completed,
            backlog);
    }

    private string BuildFoldersSummary()
    {
        var folders = LocalFolderScanner.ParseFolders(_settings.LocalFolders);
        return folders.Count == 0
            ? "Steam, Epic, GOG, Xbox, Quiver — no custom local folders configured yet"
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0} local folder(s): {1}",
                folders.Count,
                string.Join(", ", folders));
    }

    private static string BuildOverridesSummary()
    {
        var (hiddenCount, customizedCount, pinnedCount) = GameOverridesStore.GetSummaryCounts();
        if (hiddenCount == 0 && customizedCount == 0 && pinnedCount == 0)
        {
            return "No hidden, pinned, or customized games";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} hidden, {1} pinned, {2} customized",
            hiddenCount,
            pinnedCount,
            customizedCount);
    }

    private ListItem BuildGameListItem(GameEntry game, IconInfo icon)
    {
        var subtitleParts = new List<string>(6) { game.IsInstalled ? game.StoreLabel : game.StoreLabel + " (not installed)" };

        var statusLabel = game.Status.ToDisplayLabel();
        if (!string.IsNullOrEmpty(statusLabel))
        {
            subtitleParts.Add(statusLabel);
        }

        if (game.PlaytimeMinutes is > 0)
        {
            subtitleParts.Add(PlayHistoryPage.FormatDurationMinutes(game.PlaytimeMinutes.Value));
        }

        if (game.AchievementsTotal > 0)
        {
            subtitleParts.Add(string.Format(
                CultureInfo.InvariantCulture,
                "★ {0}/{1}",
                game.AchievementsUnlocked,
                game.AchievementsTotal));
        }

        if (game.RunAsAdmin)
        {
            subtitleParts.Add("Admin");
        }

        if (game.Store is StoreKind.Local or StoreKind.Manual or StoreKind.Quiver)
        {
            subtitleParts.Add(game.InstallDir);
        }

        var tags = new List<Tag>(5);
        if (game.IsPinned)
        {
            tags.Add(new Tag("Pinned"));
        }
        if (!string.IsNullOrEmpty(statusLabel))
        {
            tags.Add(new Tag(statusLabel));
        }
        tags.Add(new Tag(game.StoreLabel));
        if (!game.IsInstalled)
        {
            tags.Add(new Tag("Not installed"));
        }
        if (game.AchievementsTotal > 0)
        {
            tags.Add(new Tag(string.Format(
                CultureInfo.InvariantCulture,
                "{0}/{1}",
                game.AchievementsUnlocked,
                game.AchievementsTotal)));
        }
        if (!string.IsNullOrWhiteSpace(game.GameNote))
        {
            tags.Add(new Tag("Note"));
        }
        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            tags.Add(new Tag("Args"));
        }

        var details = _settings.ShowDetailsPane ? BuildDetails(game, icon, _settings.EnableIgdbArtwork) : null;

        var moreCommands = new List<IContextItem>(21);
        if (game.Store == StoreKind.Steam && game.IsInstalled)
        {
            // The other kind of launch (silent vs normal steam://) one keystroke away.
            var alternate = _settings.SteamLaunchMode.IsSilent() ? SteamLaunchMode.Normal : SteamLaunchMode.Silent;
            moreCommands.Add(new CommandContextItem(
                new LaunchGameCommand(game, _settings, OnGameLaunched, OnSessionRecorded, steamModeOverride: alternate)));
        }
        else if (game.Store == StoreKind.Epic)
        {
            // The other kind of Epic launch (silent vs showing the launcher) one keystroke away.
            moreCommands.Add(new CommandContextItem(
                new LaunchGameCommand(game, _settings, OnGameLaunched, OnSessionRecorded, epicModeOverride: _settings.EpicLaunchMode.Toggle())));
        }

        moreCommands.AddRange(new List<IContextItem>(20)
        {
            new CommandContextItem(new TogglePinGameCommand(game, OnGamePinToggled))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.P),
            },
            new CommandContextItem(new CycleGameStatusCommand(game, OnGameStatusChanged))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.D),
            },
            new CommandContextItem(new EditGamePage(game, _settings, ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.E),
            },
            new CommandContextItem(new AchievementsPage(game, _settings, ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.T),
            },
            new CommandContextItem(new ArtworkGalleryPage(game, _settings, ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.I),
            },
            new CommandContextItem(new BackupSaveCommand(game, _settings))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.B),
            },
            new CommandContextItem(new RestoreSavePage(game, _settings, ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.R),
            },
            new CommandContextItem(new OpenScreenshotsFolderCommand(game))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.G),
            },
            new CommandContextItem(new OpenPcGamingWikiCommand(game)),
            new CommandContextItem(new HideGameCommand(game, OnGameHiddenInMemory))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.H),
            },
            new CommandContextItem(new BulkManageGamesPage(ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.H),
            },
            new CommandContextItem(new MultiAddGamesCommand(ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
            },
            new CommandContextItem(new PlayHistoryPage(_settings, ReloadFromCache))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.L),
            },
            new CommandContextItem(new OpenInstallFolderCommand(game))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.O),
            },
        });

        if (game.Store == StoreKind.Manual)
        {
            moreCommands.Add(new CommandContextItem(new RemoveManualGameCommand(game, ReloadFromCache)));
        }

        if (game.Store == StoreKind.Steam && SteamLifecycle.IsNumericAppId(game.SourceId))
        {
            moreCommands.Add(new CommandContextItem(SteamUriCommand.OpenDownloads()));
            if (game.IsInstalled)
            {
                moreCommands.Add(new CommandContextItem(SteamUriCommand.VerifyFiles(game)));
            }
        }

        moreCommands.Add(new CommandContextItem(new ManageFoldersPage(_settings, ReloadFromCache, ScanLibrary)));
        moreCommands.Add(new CommandContextItem(new ConfigureIntegrationsPage(_settings, ReloadFromCache, ScanLibrary)));
        moreCommands.Add(new CommandContextItem(new ManageOverridesPage(_settings, ReloadFromCache)));
        moreCommands.Add(new CommandContextItem(new ScanLibraryCommand(ScanLibrary))
        {
            RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
        });
        moreCommands.Add(new CommandContextItem(_settings.Settings.SettingsPage));

        return new ListItem(new LaunchGameCommand(game, _settings, OnGameLaunched, OnSessionRecorded))
        {
            Title = game.Title,
            Subtitle = string.Join("  •  ", subtitleParts),
            Icon = icon,
            Section = game.IsPinned ? "Pinned" : game.IsInstalled ? "Games" : "Not installed",
            Tags = [.. tags],
            Details = details,
            MoreCommands = [.. moreCommands],
        };
    }

    private static Details BuildDetails(GameEntry game, IconInfo fallbackIcon, bool igdbEnabled)
    {
        var (igdbCover, igdbGallery) = igdbEnabled
            ? ArtworkService.GetCachedIgdbImages(game)
            : (null, []);
        var body = new StringBuilder();
        body.Append("**Store / Platform:** ").AppendLine(game.StoreLabel);

        var statusLabel = game.Status.ToDisplayLabel();
        if (!string.IsNullOrEmpty(statusLabel))
        {
            body.AppendLine();
            body.Append("**Status:** ").Append(statusLabel);
            if (game.Status == GameCompletionStatus.Completed && game.CompletedUnix is > 0)
            {
                var completedDt = DateTimeOffset.FromUnixTimeSeconds(game.CompletedUnix.Value).ToLocalTime();
                body.Append(" (").Append(completedDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(')');
            }
            body.AppendLine();
        }

        if (game.AchievementsTotal > 0)
        {
            var unlocked = game.AchievementsUnlocked;
            var pct = (unlocked * 100.0) / game.AchievementsTotal;
            body.AppendLine();
            body.Append("**Achievements:** ")
                .Append(unlocked.ToString(CultureInfo.InvariantCulture))
                .Append(" / ")
                .Append(game.AchievementsTotal.ToString(CultureInfo.InvariantCulture))
                .Append(" (")
                .Append(pct.ToString("0", CultureInfo.InvariantCulture))
                .Append("%)");
            if (!string.IsNullOrWhiteSpace(game.AchievementsSource))
            {
                body.Append(" — ").Append(game.AchievementsSource);
            }
            body.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(game.GameNote))
        {
            body.AppendLine();
            body.AppendLine("**Notes:**");
            body.AppendLine(game.GameNote);
        }

        if (!string.IsNullOrWhiteSpace(game.RomPath))
        {
            body.AppendLine();
            body.Append("**ROM:** `").Append(Path.GetFileName(game.RomPath)).AppendLine("`");
        }

        if (!string.IsNullOrWhiteSpace(game.EmulatorCorePath))
        {
            body.AppendLine();
            body.Append("**Core:** `").Append(Path.GetFileName(game.EmulatorCorePath)).AppendLine("`");
        }

        if (!string.IsNullOrWhiteSpace(game.InstallDir))
        {
            body.AppendLine();
            body.Append("**Folder:** `").Append(game.InstallDir).AppendLine("`");
        }

        if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
        {
            body.AppendLine();
            body.Append("**Launch args:** `").Append(game.LaunchArguments).AppendLine("`");
        }

        if (game.RunAsAdmin)
        {
            body.AppendLine();
            body.AppendLine("**Elevation:** Run as Administrator (UAC)");
        }

        if (game.PlaytimeMinutes is > 0)
        {
            var hours = game.PlaytimeMinutes.Value / 60.0;
            var formatted = hours >= 1.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.1} hours", hours)
                : string.Format(CultureInfo.InvariantCulture, "{0} minutes", game.PlaytimeMinutes.Value);
            body.AppendLine();
            body.Append("**Playtime:** ").AppendLine(formatted);
        }

        if (game.LaunchCount > 0)
        {
            body.AppendLine();
            body.Append("**Launches:** ").AppendLine(game.LaunchCount.ToString(CultureInfo.InvariantCulture));
        }

        if (game.LastPlayedUnix is > 0)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(game.LastPlayedUnix.Value).ToLocalTime();
            body.AppendLine();
            body.Append("**Last played:** ").AppendLine(dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(game.SaveFolderPath))
        {
            body.AppendLine();
            body.Append("**Save folder:** `").Append(game.SaveFolderPath).AppendLine("`");
        }

        if (!string.IsNullOrWhiteSpace(game.ScreenshotFolderPath))
        {
            body.AppendLine();
            body.Append("**Screenshots folder:** `").Append(game.ScreenshotFolderPath).AppendLine("`");
        }

        // IGDB artwork and screenshots (already cached on disk) below the facts, skipping the one used as hero.
        if (igdbGallery.Count > 0)
        {
            var shown = 0;
            foreach (var image in igdbGallery)
            {
                if (string.Equals(image, game.HeroPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (shown == 0)
                {
                    body.AppendLine();
                    body.AppendLine("**Artwork & screenshots (IGDB):**");
                }

                body.AppendLine();
                body.Append("![](").Append(new Uri(image).AbsoluteUri).AppendLine(")");
                if (++shown == 3)
                {
                    break;
                }
            }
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
        else if (igdbCover is not null)
        {
            // No wide art at all: the IGDB box cover beats the app logo.
            hero = new IconInfo(igdbCover);
        }

        return new Details
        {
            Title = game.Title,
            HeroImage = hero ?? fallbackIcon,
            Body = body.ToString(),
        };
    }

    private sealed record IndexedGameItem(
        GameEntry Game,
        SearchableGameMetadata SearchMeta,
        IconInfo Icon,
        ListItem ListItem);
}

internal sealed partial class LaunchGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly Action<GameEntry, long> _onLaunched;
    private readonly Action<GameEntry, long, long>? _onSessionRecorded;
    private readonly SteamLaunchMode? _steamModeOverride;
    private readonly EpicLaunchMode? _epicModeOverride;

    public override string Name => (_steamModeOverride, _epicModeOverride) switch
    {
        (SteamLaunchMode.Normal, _) => "Launch via Steam (normal)",
        (SteamLaunchMode.Silent, _) => "Launch Silently (skip Steam window)",
        (SteamLaunchMode.SilentCloseAfter, _) => "Launch Silently, close Steam after",
        (_, EpicLaunchMode.Normal) => "Launch via Epic (show launcher)",
        (_, EpicLaunchMode.Silent) => "Launch Silently (Epic stays in tray)",
        _ when _game.Store == StoreKind.Steam && !_game.IsInstalled => "Install via Steam",
        _ => _game.RunAsAdmin ? "Launch (Admin)" : "Launch",
    };

    public override IconInfo Icon => new("\uE768");

    public LaunchGameCommand(
        GameEntry game,
        SettingsManager settings,
        Action<GameEntry, long> onLaunched,
        Action<GameEntry, long, long>? onSessionRecorded = null,
        SteamLaunchMode? steamModeOverride = null,
        EpicLaunchMode? epicModeOverride = null)
    {
        _game = game;
        _settings = settings;
        _onLaunched = onLaunched;
        _onSessionRecorded = onSessionRecorded;
        _steamModeOverride = steamModeOverride;
        _epicModeOverride = epicModeOverride;
    }

    public override CommandResult Invoke()
    {
        if (_game.Store == StoreKind.Steam && !_game.IsInstalled)
        {
            // Owned but not installed: Steam's own install dialog (Steam opens visibly for this).
            var (installOk, installError) = SteamUriCommand.Open($"steam://install/{_game.SourceId}");
            if (!installOk)
            {
                new ToastStatusMessage($"Could not open Steam to install {_game.Title}: {installError}").Show();
                return CommandResult.KeepOpen();
            }

            return CommandResult.Dismiss();
        }

        var (ok, error, recordedUnix, notice) = GameScanner.Launch(
            _game,
            trackPlaytimeSession: _settings.TrackPlaytimeSessions,
            onSessionRecorded: _onSessionRecorded,
            steamLaunchMode: _steamModeOverride ?? _settings.SteamLaunchMode,
            epicLaunchMode: _epicModeOverride ?? _settings.EpicLaunchMode);

        if (!ok)
        {
            new ToastStatusMessage($"Could not launch {_game.Title}: {error}").Show();
            return CommandResult.KeepOpen();
        }

        _onLaunched(_game, recordedUnix);
        return string.IsNullOrEmpty(notice) ? CommandResult.Dismiss() : CommandResult.ShowToast(notice);
    }
}

internal sealed partial class TogglePinGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<string, bool> _onPinToggled;

    public override string Name => _game.IsPinned ? "Unpin Favorite" : "Pin to Top (Favorite)";
    public override IconInfo Icon => new(_game.IsPinned ? "\uE77A" : "\uE718");

    public TogglePinGameCommand(GameEntry game, Action<string, bool> onPinToggled)
    {
        _game = game;
        _onPinToggled = onPinToggled;
    }

    public override CommandResult Invoke()
    {
        var nextPinned = GameOverridesStore.TogglePinned(_game);
        _onPinToggled(_game.HistoryKey, nextPinned);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            nextPinned ? "Pinned \"{0}\" to top." : "Unpinned \"{0}\".",
            _game.Title)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class OpenInstallFolderCommand : InvokableCommand
{
    private readonly GameEntry _game;

    public override string Name => "Open Install Folder";
    public override IconInfo Icon => new("\uE838");

    public OpenInstallFolderCommand(GameEntry game)
    {
        _game = game;
    }

    public override CommandResult Invoke()
    {
        GameScanner.OpenInstallFolder(_game);
        return CommandResult.Dismiss();
    }
}

internal sealed partial class ScanLibraryCommand : InvokableCommand
{
    private readonly Func<int> _scanLibrary;

    public override string Name => "Scan / Refresh Game Library";
    public override IconInfo Icon => new("\uE72C");

    public ScanLibraryCommand(Func<int> scanLibrary)
    {
        _scanLibrary = scanLibrary;
    }

    public override CommandResult Invoke()
    {
        var count = _scanLibrary();
        var ownedProblem = string.Join(
            " ",
            new[] { SteamOwnedGamesService.LastProblem, SteamWebAchievementsService.LastProblem }.Where(p => !string.IsNullOrEmpty(p)));
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Scanned game library: {0} game(s) found.{1}",
            count,
            string.IsNullOrEmpty(ownedProblem) ? string.Empty : " " + ownedProblem)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class HideGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action<string> _onHidden;

    public override string Name => "Hide / Remove from Exoplanetes";
    public override IconInfo Icon => new("\uED1A");

    public HideGameCommand(GameEntry game, Action<string> onHidden)
    {
        _game = game;
        _onHidden = onHidden;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetHidden(_game, true);
        _onHidden(_game.HistoryKey);
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Hid \"{0}\" from Exoplanetes. Restore anytime via Manage Hidden & Customized Games.",
            _game.Title)).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class OpenScreenshotsFolderCommand : InvokableCommand
{
    private readonly GameEntry _game;

    public override string Name => "Open Screenshots Folder";
    public override IconInfo Icon => new("\uE722");

    public OpenScreenshotsFolderCommand(GameEntry game)
    {
        _game = game;
    }

    public override CommandResult Invoke()
    {
        var (ok, message) = GameUtilitiesService.OpenScreenshotsFolder(_game);
        if (!ok)
        {
            new ToastStatusMessage(message).Show();
            return CommandResult.KeepOpen();
        }
        return CommandResult.Dismiss();
    }
}

internal sealed partial class OpenPcGamingWikiCommand : InvokableCommand
{
    private readonly GameEntry _game;

    public override string Name => "Open on PCGamingWiki";
    public override IconInfo Icon => new("\uE774");

    public OpenPcGamingWikiCommand(GameEntry game)
    {
        _game = game;
    }

    public override CommandResult Invoke()
    {
        var (ok, error) = GameUtilitiesService.OpenPcGamingWiki(_game);
        if (!ok)
        {
            new ToastStatusMessage($"Could not open PCGamingWiki: {error}").Show();
            return CommandResult.KeepOpen();
        }
        return CommandResult.Dismiss();
    }
}

internal sealed partial class ToggleAchievementWatcherCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => _settings.AchievementWatcherEnabled
        ? "Turn Off Live Achievement Alerts (live-alerts)"
        : "Turn On Live Achievement Alerts (live-alerts)";

    public override IconInfo Icon => new(_settings.AchievementWatcherEnabled ? "\uE735" : "\uE734");

    public ToggleAchievementWatcherCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = !_settings.AchievementWatcherEnabled;
        _settings.SetAchievementWatcherEnabled(next);
        new ToastStatusMessage(next
            ? "Live Achievement Alerts (live-alerts) turned ON."
            : "Live Achievement Alerts turned OFF (0 MB overhead).").Show();
        return CommandResult.KeepOpen();
    }
}
