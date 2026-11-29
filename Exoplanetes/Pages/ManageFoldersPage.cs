using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Helpers;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

internal sealed class FolderFormPayload
{
    public string? LocalFolders { get; set; }
    public string? ScanSteam { get; set; }
    public string? ScanEpic { get; set; }
    public string? ScanGog { get; set; }
    public string? ScanXbox { get; set; }
    public string? ScanQuiver { get; set; }
    public string? QuiverFolder { get; set; }
    public string? ScanLocalFolders { get; set; }
    public string? ScanDepth { get; set; }
    public string? IncludeShortcuts { get; set; }
    public string? TrackPlaytimeSessions { get; set; }
    public string? SaveBackupFolder { get; set; }
    public string? LudusaviPath { get; set; }
}

internal sealed class FolderFormData
{
    public string LocalFolders { get; set; } = string.Empty;
    public string ScanSteam { get; set; } = "true";
    public string ScanEpic { get; set; } = "true";
    public string ScanGog { get; set; } = "true";
    public string ScanXbox { get; set; } = "true";
    public string ScanQuiver { get; set; } = "true";
    public string QuiverFolder { get; set; } = string.Empty;
    public string ScanLocalFolders { get; set; } = "true";
    public string ScanDepth { get; set; } = "2";
    public string IncludeShortcuts { get; set; } = "true";
    public string TrackPlaytimeSessions { get; set; } = "true";
    public string SaveBackupFolder { get; set; } = string.Empty;
    public string LudusaviPath { get; set; } = string.Empty;
}

[JsonSerializable(typeof(FolderFormPayload))]
[JsonSerializable(typeof(FolderFormData))]
internal sealed partial class FolderFormJsonContext : JsonSerializerContext;

internal sealed partial class ManageFoldersPage : ContentPage
{
    private readonly ManageFoldersForm _form;

    public ManageFoldersPage(SettingsManager settings, Action onSaved, Func<int> onScanNow)
    {
        _form = new ManageFoldersForm(settings, onSaved);

        Icon = new IconInfo("\uE8B7");
        Title = "Configure Game Scan Sources, Playtime & Backups";
        Name = "Configure Sources, Playtime & Backups";
        Commands = [
            new CommandContextItem(new ScanLibraryCommand(onScanNow))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, false, false, (int)VirtualKey.R),
            },
            new CommandContextItem(new MultiAddGamesCommand(onSaved))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
            },
            new CommandContextItem(new BrowseAndAddFolderCommand(settings, RefreshForm, onSaved)),
            new CommandContextItem(new OpenBackupsFolderCommand(settings)),
        ];
    }

    public override IContent[] GetContent()
    {
        _form.RefreshData();
        return [_form];
    }

    private void RefreshForm()
    {
        _form.RefreshData();
        RaiseItemsChanged();
    }
}

internal sealed partial class ManageFoldersForm : FormContent
{
    private readonly SettingsManager _settings;
    private readonly Action _onSaved;

    public ManageFoldersForm(SettingsManager settings, Action onSaved)
    {
        _settings = settings;
        _onSaved = onSaved;

        TemplateJson = """
        {
            "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
            "type": "AdaptiveCard",
            "version": "1.6",
            "body": [
                {
                    "type": "TextBlock",
                    "text": "Exoplanetes Sources, Playtime & Save Backups",
                    "weight": "Bolder",
                    "size": "Medium"
                },
                {
                    "type": "TextBlock",
                    "text": "Exoplanetes only scans drives when you explicitly run 'Scan / Refresh Game Library' (Ctrl+R). Enter one local folder per line or separate with semicolons (;). Use Actions to Scan Now (Ctrl+R), Multi-Add Game Files (Ctrl+Shift+A), or Browse & Add Folder.",
                    "wrap": true,
                    "isSubtle": true
                },
                {
                    "type": "Input.Text",
                    "id": "LocalFolders",
                    "label": "Local game folders to scan",
                    "isMultiline": true,
                    "placeholder": "D:\\Games\nC:\\Games",
                    "value": "${LocalFolders}"
                },
                {
                    "type": "Input.ChoiceSet",
                    "id": "ScanDepth",
                    "label": "Local folder scan depth",
                    "value": "${ScanDepth}",
                    "choices": [
                        { "title": "Top folder only (1 level)", "value": "1" },
                        { "title": "Game subfolders (2 levels - Recommended)", "value": "2" },
                        { "title": "Deep subfolders (3 levels)", "value": "3" }
                    ]
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanLocalFolders",
                    "title": "Scan custom local folders",
                    "value": "${ScanLocalFolders}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "IncludeShortcuts",
                    "title": "Include .lnk and .url shortcuts in local folders",
                    "value": "${IncludeShortcuts}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanSteam",
                    "title": "Scan Steam library",
                    "value": "${ScanSteam}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanEpic",
                    "title": "Scan Epic Games library",
                    "value": "${ScanEpic}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanGog",
                    "title": "Scan GOG Galaxy library",
                    "value": "${ScanGog}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanXbox",
                    "title": "Scan Xbox / PC Game Pass library",
                    "value": "${ScanXbox}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "ScanQuiver",
                    "title": "Scan Quiver / RecompLauncher library",
                    "value": "${ScanQuiver}"
                },
                {
                    "type": "Input.Text",
                    "id": "QuiverFolder",
                    "label": "Custom Quiver / RecompLauncher folder (optional — blank auto-detects %APPDATA%)",
                    "placeholder": "%APPDATA%\\com.quiverlauncher.app",
                    "value": "${QuiverFolder}"
                },
                {
                    "type": "Input.Toggle",
                    "id": "TrackPlaytimeSessions",
                    "title": "Track playtime sessions on launch (0% idle CPU)",
                    "value": "${TrackPlaytimeSessions}"
                },
                {
                    "type": "Input.Text",
                    "id": "SaveBackupFolder",
                    "label": "Save backup destination folder (blank defaults to Documents\\Exoplanetes Backups)",
                    "placeholder": "D:\\Backups\\GameSaves",
                    "value": "${SaveBackupFolder}"
                },
                {
                    "type": "Input.Text",
                    "id": "LudusaviPath",
                    "label": "Ludusavi CLI executable path (optional — blank auto-detects ludusavi.exe in PATH)",
                    "placeholder": "C:\\Tools\\ludusavi.exe",
                    "value": "${LudusaviPath}"
                }
            ],
            "actions": [
                {
                    "type": "Action.Submit",
                    "title": "Save Settings"
                }
            ]
        }
        """;

        RefreshData();
    }

    public void RefreshData()
    {
        var folders = LocalFolderScanner.ParseFolders(_settings.LocalFolders);
        var data = new FolderFormData
        {
            LocalFolders = string.Join("\n", folders),
            ScanSteam = _settings.ScanSteam ? "true" : "false",
            ScanEpic = _settings.ScanEpic ? "true" : "false",
            ScanGog = _settings.ScanGog ? "true" : "false",
            ScanXbox = _settings.ScanXbox ? "true" : "false",
            ScanQuiver = _settings.ScanQuiver ? "true" : "false",
            QuiverFolder = _settings.QuiverFolder,
            ScanLocalFolders = _settings.ScanLocalFolders ? "true" : "false",
            ScanDepth = _settings.ScanDepth.ToString(CultureInfo.InvariantCulture),
            IncludeShortcuts = _settings.IncludeShortcuts ? "true" : "false",
            TrackPlaytimeSessions = _settings.TrackPlaytimeSessions ? "true" : "false",
            SaveBackupFolder = _settings.SaveBackupFolder,
            LudusaviPath = _settings.LudusaviPath,
        };
        DataJson = JsonSerializer.Serialize(data, FolderFormJsonContext.Default.FolderFormData);
    }

    public override CommandResult SubmitForm(string payload)
    {
        var parsed = JsonSerializer.Deserialize(payload, FolderFormJsonContext.Default.FolderFormPayload);
        if (parsed is null)
        {
            return CommandResult.KeepOpen();
        }

        var normalizedFolders = string.Join("; ", LocalFolderScanner.ParseFolders(parsed.LocalFolders ?? string.Empty));
        _settings.UpdateScanConfiguration(
            scanSteam: ParseBool(parsed.ScanSteam, true),
            scanEpic: ParseBool(parsed.ScanEpic, true),
            scanGog: ParseBool(parsed.ScanGog, true),
            scanXbox: ParseBool(parsed.ScanXbox, true),
            scanQuiver: ParseBool(parsed.ScanQuiver, true),
            quiverFolder: (parsed.QuiverFolder ?? string.Empty).Trim().Trim('"'),
            scanLocalFolders: ParseBool(parsed.ScanLocalFolders, true),
            localFolders: normalizedFolders,
            scanDepth: parsed.ScanDepth is "1" or "2" or "3" ? parsed.ScanDepth : "2",
            includeShortcuts: ParseBool(parsed.IncludeShortcuts, true),
            trackPlaytimeSessions: ParseBool(parsed.TrackPlaytimeSessions, true),
            saveBackupFolder: (parsed.SaveBackupFolder ?? string.Empty).Trim().Trim('"'),
            ludusaviPath: (parsed.LudusaviPath ?? string.Empty).Trim().Trim('"'));

        _onSaved();
        new ToastStatusMessage("Saved settings. Press Ctrl+R or click 'Scan / Refresh Game Library' to scan drives.").Show();
        return CommandResult.GoBack();
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var b) ? b : fallback;
}

internal sealed partial class BrowseAndAddFolderCommand : InvokableCommand
{
    private readonly SettingsManager _settings;
    private readonly Action _onFolderPicked;
    private readonly Action _onSaved;

    public override string Name => "Browse & Add Folder...";
    public override IconInfo Icon => new("\uE8DA");

    public BrowseAndAddFolderCommand(SettingsManager settings, Action onFolderPicked, Action onSaved)
    {
        _settings = settings;
        _onFolderPicked = onFolderPicked;
        _onSaved = onSaved;
    }

    public override CommandResult Invoke()
    {
        var chosen = FolderPicker.PickFolder("Select a local games folder to scan");
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            var added = _settings.AddLocalFolder(chosen);
            _onFolderPicked();
            _onSaved();
            var message = added
                ? string.Format(CultureInfo.InvariantCulture, "Added folder: {0}. Press Ctrl+R to scan it.", chosen)
                : string.Format(CultureInfo.InvariantCulture, "Folder already added: {0}", chosen);
            new ToastStatusMessage(message).Show();
        }
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class MultiAddGamesCommand : InvokableCommand
{
    private readonly Action _onAdded;

    public override string Name => "Multi-Add Game Files...";
    public override IconInfo Icon => new("\uE710");

    public MultiAddGamesCommand(Action onAdded)
    {
        _onAdded = onAdded;
    }

    public override CommandResult Invoke()
    {
        var chosenFiles = FolderPicker.PickMultipleGameFiles();
        if (chosenFiles.Count == 0)
        {
            return CommandResult.KeepOpen();
        }

        var (added, duplicates, skipped) = ManualGamesStore.AddRange(chosenFiles);
        if (added > 0)
        {
            _onAdded();
        }

        string message;
        if (added > 0 && duplicates == 0 && skipped == 0)
        {
            message = string.Format(
                CultureInfo.InvariantCulture,
                "Added {0} game file(s) to Exoplanetes.",
                added);
        }
        else if (added > 0)
        {
            message = string.Format(
                CultureInfo.InvariantCulture,
                "Added {0} game file(s) ({1} already added, {2} skipped).",
                added,
                duplicates,
                skipped);
        }
        else if (duplicates > 0)
        {
            message = string.Format(
                CultureInfo.InvariantCulture,
                "All {0} selected game file(s) were already added.",
                duplicates);
        }
        else
        {
            message = "No supported game files (.exe, .lnk, .url, .bat, .cmd) were added.";
        }

        new ToastStatusMessage(message).Show();
        return CommandResult.KeepOpen();
    }
}
