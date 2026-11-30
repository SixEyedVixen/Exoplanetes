using System.Diagnostics;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Pages;

/// <summary>Opens a steam:// link (downloads page, verify files, install dialog).</summary>
internal sealed partial class SteamUriCommand : InvokableCommand
{
    private readonly string _uri;

    private readonly string _name;
    private readonly IconInfo _icon;

    public override string Name => _name;
    public override IconInfo Icon => _icon;

    public SteamUriCommand(string name, string uri, string glyph)
    {
        _name = name;
        _uri = uri;
        _icon = new IconInfo(glyph);
    }

    public static SteamUriCommand OpenDownloads() =>
        new("Open Steam Downloads", "steam://open/downloads", "");

    public static SteamUriCommand VerifyFiles(GameEntry game) =>
        new("Verify Game Files (Steam)", $"steam://validate/{game.SourceId}", "");

    public static SteamUriCommand Install(GameEntry game) =>
        new("Install via Steam", $"steam://install/{game.SourceId}", "");

    public static (bool Ok, string? Error) Open(string uri)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public override CommandResult Invoke()
    {
        var (ok, error) = Open(_uri);
        if (!ok)
        {
            new ToastStatusMessage($"Could not open Steam: {error}").Show();
            return CommandResult.KeepOpen();
        }

        return CommandResult.Dismiss();
    }
}

internal sealed partial class CycleSteamLaunchModeCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => $"Switch Steam Launch Mode to: {_settings.SteamLaunchMode.Next().ToDisplayLabel()}";
    public override IconInfo Icon => new("");

    public CycleSteamLaunchModeCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = _settings.SteamLaunchMode.Next();
        _settings.SetSteamLaunchMode(next);
        new ToastStatusMessage(next switch
        {
            SteamLaunchMode.Normal => "Steam launch mode: Normal. Steam games use the steam:// link.",
            SteamLaunchMode.SilentCloseAfter => "Steam launch mode: Silent + close. If Exoplanetes starts Steam for a game, Steam closes again after you stop playing.",
            _ => "Steam launch mode: Silent. Steam games start without the Steam window; Steam stays in the tray.",
        }).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ApplySteamLowMemoryPresetCommand : InvokableCommand
{
    public override string Name => "Apply Steam Low-Memory Preset";
    public override IconInfo Icon => new("");

    public override CommandResult Invoke()
    {
        var (_, message) = SteamLowMemoryPreset.Apply();
        new ToastStatusMessage(message).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class RestoreSteamSettingsBackupCommand : InvokableCommand
{
    public override string Name => "Restore Steam Settings Backup";
    public override IconInfo Icon => new("");

    public override CommandResult Invoke()
    {
        var (_, message) = SteamLowMemoryPreset.RestoreBackup();
        new ToastStatusMessage(message).Show();
        return CommandResult.KeepOpen();
    }
}
