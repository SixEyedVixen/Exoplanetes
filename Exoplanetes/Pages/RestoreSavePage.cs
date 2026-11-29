using System.Globalization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

/// <summary>
/// Lists timestamped ZIP save backups for a game and safely restores any snapshot
/// (automatically creating a pre_restore_&lt;timestamp&gt;.zip rollback first),
/// or invokes Ludusavi CLI restore on demand.
/// </summary>
internal sealed partial class RestoreSavePage : DynamicListPage
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private string _currentSearch = string.Empty;

    public RestoreSavePage(GameEntry game, SettingsManager settings, Action onChanged)
    {
        _game = game;
        _settings = settings;
        _onChanged = onChanged;

        Icon = new IconInfo("\uE777");
        Title = string.Format(CultureInfo.InvariantCulture, "Restore Save: {0}", game.Title);
        Name = "Restore Save Backup...";
        PlaceholderText = "Filter backup snapshots by filename or date...";

        EmptyContent = new CommandItem(new BackupSaveCommand(game, settings))
        {
            Title = "No ZIP backups found for this game",
            Subtitle = "Press Enter to create a backup now, or use Actions to restore via Ludusavi CLI.",
            Icon = new IconInfo("\uE74E"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var effectiveGame = BuildEffectiveGame();
        var snapshots = SaveBackupService.ListGameBackups(effectiveGame, _settings);
        var query = _currentSearch.Trim();

        var items = new List<IListItem>(snapshots.Count + 4);

        foreach (var snap in snapshots)
        {
            if (!string.IsNullOrEmpty(query)
                && !snap.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !snap.CreatedLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    .Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tagLabel = snap.IsSafetyRollback ? "Pre-Restore Safety" : "ZIP Backup";
            var subtitle = string.Format(
                CultureInfo.InvariantCulture,
                "{0}  •  {1} file(s)  •  {2}  •  Creates pre-restore safety snapshot before overwriting",
                snap.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                snap.EntryCount,
                SaveBackupService.FormatBytes(snap.SizeBytes));

            items.Add(new ListItem(new RestoreZipSnapshotCommand(effectiveGame, snap.FilePath, _settings, () => RaiseItemsChanged()))
            {
                Title = snap.FileName,
                Subtitle = subtitle,
                Icon = new IconInfo(snap.IsSafetyRollback ? "\uE7A7" : "\uE777"),
                Section = snap.IsSafetyRollback ? "Pre-Restore Rollback Snapshots" : "Save Backups",
                Tags = [new Tag(tagLabel), new Tag(SaveBackupService.FormatBytes(snap.SizeBytes))],
                MoreCommands = [
                    new CommandContextItem(new OpenBackupsFolderCommand(_settings)),
                    new CommandContextItem(new BackupSaveCommand(effectiveGame, _settings))
                    {
                        RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.B),
                    },
                ],
            });
        }

        if (string.IsNullOrEmpty(query))
        {
            items.Add(new ListItem(new BackupSaveCommand(effectiveGame, _settings))
            {
                Title = "Create Fresh Save Backup Now",
                Subtitle = !string.IsNullOrWhiteSpace(effectiveGame.SaveFolderPath)
                    ? string.Format(CultureInfo.InvariantCulture, "Snapshot {0} into a new timestamped ZIP", effectiveGame.SaveFolderPath)
                    : "Back up using Ludusavi CLI (or configure a Save Folder in Edit Game)",
                Icon = new IconInfo("\uE74E"),
                Section = "Actions",
                Tags = [new Tag("Backup")],
            });

            var hasLudusavi = !string.IsNullOrEmpty(SaveBackupService.ResolveLudusaviPath(_settings.LudusaviPath));
            items.Add(new ListItem(new RestoreWithLudusaviCommand(effectiveGame, _settings))
            {
                Title = "Restore Latest Save via Ludusavi CLI",
                Subtitle = hasLudusavi
                    ? string.Format(CultureInfo.InvariantCulture, "Run ludusavi restore for \"{0}\" from {1}", effectiveGame.Title, SaveBackupService.ResolveBackupRoot(_settings))
                    : "Install Ludusavi CLI or set its executable path in Configure Sources to use automatic Ludusavi restore",
                Icon = new IconInfo("\uE777"),
                Section = "Actions",
                Tags = [new Tag("Ludusavi")],
            });

            if (string.IsNullOrWhiteSpace(effectiveGame.SaveFolderPath))
            {
                items.Add(new ListItem(new EditGamePage(effectiveGame, _settings, () =>
                {
                    _onChanged();
                    RaiseItemsChanged();
                }))
                {
                    Title = "Set Save Folder (Edit Game)...",
                    Subtitle = "Configure a per-game save folder to enable built-in ZIP backup & one-click rollback restore",
                    Icon = new IconInfo("\uE8DA"),
                    Section = "Actions",
                    Tags = [new Tag("Setup")],
                });
            }

            items.Add(new ListItem(new OpenBackupsFolderCommand(_settings))
            {
                Title = "Open Save Backups Folder",
                Subtitle = SaveBackupService.ResolveBackupRoot(_settings),
                Icon = new IconInfo("\uE838"),
                Section = "Actions",
                Tags = [new Tag("Folder")],
            });
        }

        return [.. items];
    }

    private GameEntry BuildEffectiveGame()
    {
        var ov = GameOverridesStore.Get(_game.HistoryKey);
        return _game with
        {
            SaveFolderPath = ov?.SaveFolderPath ?? _game.SaveFolderPath,
        };
    }
}

internal sealed partial class RestoreZipSnapshotCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _zipPath;
    private readonly SettingsManager _settings;
    private readonly Action _refreshPage;

    public override string Name => "Restore This Backup Snapshot";
    public override IconInfo Icon => new("\uE777");

    public RestoreZipSnapshotCommand(
        GameEntry game,
        string zipPath,
        SettingsManager settings,
        Action refreshPage)
    {
        _game = game;
        _zipPath = zipPath;
        _settings = settings;
        _refreshPage = refreshPage;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Restoring \"{0}\" from {1} (creating pre-restore safety backup first)...",
            _game.Title,
            Path.GetFileName(_zipPath))).Show();

        var game = _game;
        var zipPath = _zipPath;
        var settings = _settings;
        var refreshPage = _refreshPage;

        _ = Task.Run(() =>
        {
            var (_, message) = SaveBackupService.RestoreZipBackup(game, zipPath, settings);
            new ToastStatusMessage(message).Show();
            refreshPage();
        });

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class RestoreWithLudusaviCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;

    public override string Name => "Restore via Ludusavi CLI";
    public override IconInfo Icon => new("\uE777");

    public RestoreWithLudusaviCommand(GameEntry game, SettingsManager settings)
    {
        _game = game;
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Running Ludusavi restore for \"{0}\"...",
            _game.Title)).Show();

        var game = _game;
        var settings = _settings;

        _ = Task.Run(() =>
        {
            var (_, message) = SaveBackupService.RestoreWithLudusavi(game, settings);
            new ToastStatusMessage(message).Show();
        });

        return CommandResult.KeepOpen();
    }
}
