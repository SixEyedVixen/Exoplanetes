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
    public string? ScanLocalFolders { get; set; }
    public string? ScanDepth { get; set; }
    public string? IncludeShortcuts { get; set; }
}

internal sealed class FolderFormData
{
    public string LocalFolders { get; set; } = string.Empty;
    public string ScanSteam { get; set; } = "true";
    public string ScanEpic { get; set; } = "true";
    public string ScanGog { get; set; } = "true";
    public string ScanXbox { get; set; } = "true";
    public string ScanLocalFolders { get; set; } = "true";
    public string ScanDepth { get; set; } = "2";
    public string IncludeShortcuts { get; set; } = "true";
}

[JsonSerializable(typeof(FolderFormPayload))]
[JsonSerializable(typeof(FolderFormData))]
internal sealed partial class FolderFormJsonContext : JsonSerializerContext;

internal sealed partial class ManageFoldersPage : ContentPage
{
    private readonly ManageFoldersForm _form;

    public ManageFoldersPage(SettingsManager settings, Action onSaved)
    {
        _form = new ManageFoldersForm(settings, onSaved);

        Icon = new IconInfo("\uE8B7");
        Title = "Configure Game Scan Folders";
        Name = "Configure Folders & Sources";
        Commands = [
            new CommandContextItem(new MultiAddGamesCommand(onSaved))
            {
                RequestedShortcut = KeyChordHelpers.FromModifiers(true, false, true, false, (int)VirtualKey.A),
            },
            new CommandContextItem(new BrowseAndAddFolderCommand(settings, RefreshForm, onSaved)),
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
                    "text": "Exoplanetes Game Sources & Local Folders",
                    "weight": "Bolder",
                    "size": "Medium"
                },
                {
                    "type": "TextBlock",
                    "text": "Enter one folder per line or separate folders with semicolons (;). Use the bottom-right Actions menu to 'Multi-Add Game Files...' (Ctrl+Shift+A) or 'Browse & Add Folder...'.",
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
                }
            ],
            "actions": [
                {
                    "type": "Action.Submit",
                    "title": "Save & Rescan"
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
            ScanLocalFolders = _settings.ScanLocalFolders ? "true" : "false",
            ScanDepth = _settings.ScanDepth.ToString(CultureInfo.InvariantCulture),
            IncludeShortcuts = _settings.IncludeShortcuts ? "true" : "false",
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
            scanLocalFolders: ParseBool(parsed.ScanLocalFolders, true),
            localFolders: normalizedFolders,
            scanDepth: parsed.ScanDepth is "1" or "2" or "3" ? parsed.ScanDepth : "2",
            includeShortcuts: ParseBool(parsed.IncludeShortcuts, true));

        _onSaved();
        new ToastStatusMessage("Saved game scan sources and rescanned.").Show();
        return CommandResult.GoBack();
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var b) ? b : fallback;
}

internal sealed partial class BrowseAndAddFolderCommand : InvokableCommand
{
    private readonly SettingsManager _settings;
    private readonly Action _onFolderPicked;
    private readonly Action _onRescan;

    public override string Name => "Browse & Add Folder...";
    public override IconInfo Icon => new("\uE8DA");

    public BrowseAndAddFolderCommand(SettingsManager settings, Action onFolderPicked, Action onRescan)
    {
        _settings = settings;
        _onFolderPicked = onFolderPicked;
        _onRescan = onRescan;
    }

    public override CommandResult Invoke()
    {
        var chosen = FolderPicker.PickFolder("Select a local games folder to scan");
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            var added = _settings.AddLocalFolder(chosen);
            _onFolderPicked();
            _onRescan();
            new ToastStatusMessage(added ? $"Added folder: {chosen}" : $"Folder already added: {chosen}").Show();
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
