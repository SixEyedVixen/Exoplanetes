using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed class EditGameFormPayload
{
    public string? CustomTitle { get; set; }
    public string? CustomIconPath { get; set; }
    public string? LaunchArguments { get; set; }
    public string? CompletionStatus { get; set; }
    public string? SaveFolderPath { get; set; }
    public string? ManualPlaytimeHours { get; set; }
    public string? RunAsAdmin { get; set; }
    public string? Pinned { get; set; }
    public string? Hidden { get; set; }
}

internal sealed class EditGameFormData
{
    public string OriginalTitle { get; set; } = string.Empty;
    public string StoreLabel { get; set; } = string.Empty;
    public string LaunchTarget { get; set; } = string.Empty;
    public string CustomTitle { get; set; } = string.Empty;
    public string CustomIconPath { get; set; } = string.Empty;
    public string LaunchArguments { get; set; } = string.Empty;
    public string CompletionStatus { get; set; } = "none";
    public string SaveFolderPath { get; set; } = string.Empty;
    public string ManualPlaytimeHours { get; set; } = string.Empty;
    public string RunAsAdmin { get; set; } = "false";
    public string Pinned { get; set; } = "false";
    public string Hidden { get; set; } = "false";
}

[JsonSerializable(typeof(EditGameFormPayload))]
[JsonSerializable(typeof(EditGameFormData))]
internal sealed partial class EditGameFormJsonContext : JsonSerializerContext;

internal sealed partial class EditGamePage : ContentPage
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly string _originalTitle;
    private readonly Action _onSaved;
    private readonly EditGameForm _form;

    public EditGamePage(GameEntry game, SettingsManager settings, Action onSaved, string? originalTitle = null)
    {
        _game = game;
        _settings = settings;
        var existing = GameOverridesStore.Get(game.HistoryKey);
        _originalTitle = GameOverridesStore.NormalizeOptionalText(existing?.OriginalTitle)
            ?? GameOverridesStore.NormalizeOptionalText(originalTitle)
            ?? game.Title;
        _onSaved = onSaved;
        _form = new EditGameForm(game, _originalTitle, onSaved);

        Icon = new IconInfo("\uE70F");
        Title = string.Format(CultureInfo.InvariantCulture, "Edit: {0}", _originalTitle);
        Name = "Edit / Configure Game...";
        RefreshCommands();
    }

    public override IContent[] GetContent()
    {
        _form.RefreshData();
        RefreshCommands();
        return [_form];
    }

    private void RefreshForm()
    {
        _form.RefreshData();
        RefreshCommands();
        RaiseItemsChanged();
    }

    private void RefreshCommands()
    {
        var existing = GameOverridesStore.Get(_game.HistoryKey);
        var isHidden = existing?.Hidden == true;
        var currentGame = _game with
        {
            SaveFolderPath = existing?.SaveFolderPath ?? _game.SaveFolderPath,
        };

        var commands = new List<IContextItem>
        {
            new CommandContextItem(new BrowseCustomIconCommand(_game, _originalTitle, RefreshForm, _onSaved))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.B),
            },
            new CommandContextItem(new BrowseSaveFolderCommand(_game, _originalTitle, RefreshForm, _onSaved))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.S),
            },
            new CommandContextItem(new BackupSaveCommand(currentGame, _settings))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.B),
            },
            new CommandContextItem(new ToggleHideGameCommand(_game, _originalTitle, isHidden, _onSaved)),
            new CommandContextItem(new ResetGameOverrideCommand(_game.HistoryKey, _originalTitle, _onSaved)),
        };

        if (_game.Store == StoreKind.Manual)
        {
            commands.Add(new CommandContextItem(new RemoveManualGameCommand(_game, _onSaved)));
        }

        Commands = [.. commands];
    }
}

internal sealed partial class EditGameForm : FormContent
{
    private readonly GameEntry _game;
    private readonly string _originalTitle;
    private readonly Action _onSaved;

    public EditGameForm(GameEntry game, string originalTitle, Action onSaved)
    {
        _game = game;
        _originalTitle = originalTitle;
        _onSaved = onSaved;

        TemplateJson = """
        {
            "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
            "type": "AdaptiveCard",
            "version": "1.6",
            "body": [
                {
                    "type": "TextBlock",
                    "text": "Edit / Configure Game",
                    "weight": "Bolder",
                    "size": "Medium"
                },
                {
                    "type": "TextBlock",
                    "text": "Customize title, icon, launch arguments, completion status, save backup folder, prior playtime, UAC elevation, favorite pin, or visibility. Use Actions for 'Browse Custom Icon...' (Ctrl+B), 'Browse Save Folder...' (Ctrl+Shift+S), or 'Backup Save Game' (Ctrl+Shift+B).",
                    "wrap": true,
                    "isSubtle": true
                },
                {
                    "type": "TextBlock",
                    "text": "${StoreLabel}  •  ${OriginalTitle}\n${LaunchTarget}",
                    "wrap": true,
                    "isSubtle": true,
                    "size": "Small"
                },
                {
                    "type": "Input.Text",
                    "id": "CustomTitle",
                    "label": "Custom display name (leave blank for default)",
                    "placeholder": "${OriginalTitle}",
                    "value": "${CustomTitle}"
                },
                {
                    "type": "Input.ChoiceSet",
                    "id": "CompletionStatus",
                    "label": "Play / Completion status",
                    "value": "${CompletionStatus}",
                    "choices": [
                        { "title": "None", "value": "none" },
                        { "title": "Playing", "value": "playing" },
                        { "title": "Completed", "value": "completed" },
                        { "title": "Backlog", "value": "backlog" },
                        { "title": "On Hold", "value": "onhold" },
                        { "title": "Dropped", "value": "dropped" }
                    ]
                },
                {
                    "type": "Input.Text",
                    "id": "SaveFolderPath",
                    "label": "Save game folder path (for built-in ZIP backup — leave blank to use Ludusavi)",
                    "placeholder": "e.g. %APPDATA%\\MyGame\\Saves or use 'Browse Save Folder...' (Ctrl+Shift+S)",
                    "value": "${SaveFolderPath}"
                },
                {
                    "type": "Input.Text",
                    "id": "ManualPlaytimeHours",
                    "label": "Additional / prior playtime in hours (optional, e.g. 12.5)",
                    "placeholder": "0",
                    "value": "${ManualPlaytimeHours}"
                },
                {
                    "type": "Input.Text",
                    "id": "CustomIconPath",
                    "label": "Custom icon path (.ico, .png, .jpg, .exe — leave blank for default)",
                    "placeholder": "Paste a file path or use 'Browse Custom Icon...' in Actions",
                    "value": "${CustomIconPath}"
                },
                {
                    "type": "Input.Text",
                    "id": "LaunchArguments",
                    "label": "Launch arguments (e.g. -dx11 -novid --windowed)",
                    "placeholder": "Optional command-line flags passed when launching",
                    "value": "${LaunchArguments}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "RunAsAdmin",
                    "title": "Run as Administrator (UAC prompt for executables)",
                    "value": "${RunAsAdmin}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "Pinned",
                    "title": "Pin to top as Favorite",
                    "value": "${Pinned}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "Hidden",
                    "title": "Hide / Remove from Exoplanetes",
                    "value": "${Hidden}"
                }
            ],
            "actions": [
                {
                    "type": "Action.Submit",
                    "title": "Save Changes"
                }
            ]
        }
        """;

        RefreshData();
    }

    public void RefreshData()
    {
        var existing = GameOverridesStore.Get(_game.HistoryKey);
        var stats = LaunchHistory.GetStats(_game.HistoryKey);
        var currentStatus = stats is not null
            ? GameCompletionStatusExtensions.ParseOrDefault(stats.Status)
            : _game.Status;

        var manualHours = existing?.ManualPlaytimeOffsetMinutes is > 0
            ? (existing.ManualPlaytimeOffsetMinutes.Value / 60.0).ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

        var data = new EditGameFormData
        {
            OriginalTitle = existing?.OriginalTitle ?? _originalTitle,
            StoreLabel = existing?.StoreLabel ?? _game.StoreLabel,
            LaunchTarget = _game.LaunchTarget,
            CustomTitle = existing?.CustomTitle ?? string.Empty,
            CustomIconPath = existing?.CustomIconPath ?? string.Empty,
            LaunchArguments = existing?.LaunchArguments ?? _game.LaunchArguments ?? string.Empty,
            CompletionStatus = currentStatus.ToStorageValue(),
            SaveFolderPath = existing?.SaveFolderPath ?? _game.SaveFolderPath ?? string.Empty,
            ManualPlaytimeHours = manualHours,
            RunAsAdmin = (existing?.RunAsAdmin ?? _game.RunAsAdmin) ? "true" : "false",
            Pinned = (existing?.Pinned ?? _game.IsPinned) ? "true" : "false",
            Hidden = existing?.Hidden == true ? "true" : "false",
        };

        DataJson = JsonSerializer.Serialize(data, EditGameFormJsonContext.Default.EditGameFormData);
    }

    public override CommandResult SubmitForm(string payload)
    {
        var parsed = JsonSerializer.Deserialize(payload, EditGameFormJsonContext.Default.EditGameFormPayload);
        if (parsed is null)
        {
            return CommandResult.KeepOpen();
        }

        var customTitle = GameOverridesStore.NormalizeOptionalText(parsed.CustomTitle);
        var customIconPath = GameOverridesStore.NormalizeIconPath(parsed.CustomIconPath);
        if (!string.IsNullOrEmpty(customIconPath) && !File.Exists(customIconPath))
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Custom icon file not found: {0}",
                customIconPath)).Show();
            return CommandResult.KeepOpen();
        }

        var saveFolderPath = GameOverridesStore.NormalizeIconPath(parsed.SaveFolderPath);
        if (!string.IsNullOrEmpty(saveFolderPath))
        {
            var expandedSaveFolder = Environment.ExpandEnvironmentVariables(saveFolderPath);
            if (!Directory.Exists(expandedSaveFolder))
            {
                new ToastStatusMessage(string.Format(
                    CultureInfo.InvariantCulture,
                    "Save folder not found: {0}",
                    expandedSaveFolder)).Show();
                return CommandResult.KeepOpen();
            }
        }

        long? manualPlaytimeOffsetMinutes = null;
        var rawHours = GameOverridesStore.NormalizeOptionalText(parsed.ManualPlaytimeHours);
        if (!string.IsNullOrEmpty(rawHours))
        {
            if (!double.TryParse(rawHours, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedHours)
                || double.IsNaN(parsedHours)
                || double.IsInfinity(parsedHours)
                || parsedHours < 0
                || parsedHours > 100_000)
            {
                new ToastStatusMessage("Additional playtime must be a valid non-negative number of hours (e.g. 12.5).").Show();
                return CommandResult.KeepOpen();
            }

            var minutes = (long)Math.Round(parsedHours * 60.0);
            if (minutes > 0)
            {
                manualPlaytimeOffsetMinutes = minutes;
            }
        }

        var launchArguments = GameOverridesStore.NormalizeOptionalText(parsed.LaunchArguments);
        var runAsAdmin = bool.TryParse(parsed.RunAsAdmin, out var parsedAdmin) && parsedAdmin;
        var isPinned = bool.TryParse(parsed.Pinned, out var parsedPinned) && parsedPinned;
        var isHidden = bool.TryParse(parsed.Hidden, out var parsedHidden) && parsedHidden;

        var nextStatus = GameCompletionStatusExtensions.ParseOrDefault(parsed.CompletionStatus);
        var currentStats = LaunchHistory.GetStats(_game.HistoryKey);
        var previousStatus = currentStats is not null
            ? GameCompletionStatusExtensions.ParseOrDefault(currentStats.Status)
            : _game.Status;

        if (nextStatus != previousStatus)
        {
            LaunchHistory.SetStatus(_game, nextStatus);
        }

        var updated = new GameOverride
        {
            Hidden = isHidden,
            Pinned = isPinned && !isHidden,
            CustomTitle = customTitle,
            CustomIconPath = customIconPath,
            LaunchArguments = launchArguments,
            RunAsAdmin = runAsAdmin,
            SaveFolderPath = saveFolderPath,
            ManualPlaytimeOffsetMinutes = manualPlaytimeOffsetMinutes,
            OriginalTitle = _originalTitle,
            StoreLabel = _game.StoreLabel,
        };

        GameOverridesStore.Save(_game.HistoryKey, updated);
        _onSaved();

        if (updated.IsEmpty && nextStatus == GameCompletionStatus.None)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Reset \"{0}\" to default.",
                _originalTitle)).Show();
        }
        else if (isHidden)
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Hid \"{0}\" from Exoplanetes.",
                customTitle ?? _originalTitle)).Show();
        }
        else
        {
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Saved changes for \"{0}\".",
                customTitle ?? _originalTitle)).Show();
        }

        return CommandResult.GoBack();
    }
}

internal sealed partial class BrowseCustomIconCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _originalTitle;
    private readonly Action _refreshForm;
    private readonly Action _onChanged;

    public override string Name => "Browse Custom Icon...";
    public override IconInfo Icon => new("\uEB9F");

    public BrowseCustomIconCommand(GameEntry game, string originalTitle, Action refreshForm, Action onChanged)
    {
        _game = game;
        _originalTitle = originalTitle;
        _refreshForm = refreshForm;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        var chosen = FolderPicker.PickIconOrImageFile("Select a custom icon (.ico, .png, .jpg, .exe)");
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            GameOverridesStore.SetCustomIcon(_game, chosen, _originalTitle);
            _refreshForm();
            _onChanged();
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Updated custom icon: {0}",
                Path.GetFileName(chosen))).Show();
        }

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class BrowseSaveFolderCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _originalTitle;
    private readonly Action _refreshForm;
    private readonly Action _onChanged;

    public override string Name => "Browse Save Folder...";
    public override IconInfo Icon => new("\uE8DA");

    public BrowseSaveFolderCommand(GameEntry game, string originalTitle, Action refreshForm, Action onChanged)
    {
        _game = game;
        _originalTitle = originalTitle;
        _refreshForm = refreshForm;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        var chosen = FolderPicker.PickFolder("Select this game's save folder for built-in ZIP backups");
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            GameOverridesStore.SetSaveFolder(_game, chosen, _originalTitle);
            _refreshForm();
            _onChanged();
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Updated save folder: {0}",
                chosen)).Show();
        }

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ToggleHideGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _originalTitle;
    private readonly bool _isHidden;
    private readonly Action _onChanged;

    public override string Name => _isHidden ? "Restore to Exoplanetes" : "Hide / Remove from Exoplanetes";
    public override IconInfo Icon => new(_isHidden ? "\uE890" : "\uED1A");

    public ToggleHideGameCommand(GameEntry game, string originalTitle, bool isHidden, Action onChanged)
    {
        _game = game;
        _originalTitle = originalTitle;
        _isHidden = isHidden;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        var nextHidden = !_isHidden;
        GameOverridesStore.SetHidden(_game, nextHidden);
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            nextHidden ? "Hid \"{0}\" from Exoplanetes." : "Restored \"{0}\" to Exoplanetes.",
            _originalTitle)).Show();
        return CommandResult.GoBack();
    }
}

internal sealed partial class ResetGameOverrideCommand : InvokableCommand
{
    private readonly string _historyKey;
    private readonly string _displayTitle;
    private readonly Action _onChanged;

    public override string Name => "Reset to Default";
    public override IconInfo Icon => new("\uE7A7");

    public ResetGameOverrideCommand(string historyKey, string displayTitle, Action onChanged)
    {
        _historyKey = historyKey;
        _displayTitle = displayTitle;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.Remove(_historyKey);
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Reset \"{0}\" to default.",
            _displayTitle)).Show();
        return CommandResult.GoBack();
    }
}

internal sealed partial class RemoveManualGameCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly Action _onChanged;

    public override string Name => "Permanently Remove Manual Game";
    public override IconInfo Icon => new("\uE74D");

    public RemoveManualGameCommand(GameEntry game, Action onChanged)
    {
        _game = game;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        var removed = ManualGamesStore.RemoveBulk([_game.LaunchTarget]);
        GameOverridesStore.Remove(_game.HistoryKey);
        if (removed > 0)
        {
            _onChanged();
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Removed manually added game \"{0}\".",
                _game.Title)).Show();
        }
        return CommandResult.GoBack();
    }
}
