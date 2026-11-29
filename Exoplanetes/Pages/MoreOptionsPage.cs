using Exoplanetes.Helpers;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Pages;

/// <summary>
/// Second-level page that holds every non-game entry (scan, history, roulette, integrations, backups, settings),
/// so the main Exoplanetes page can show games first with a single "More options" entry at the end.
/// </summary>
internal sealed partial class MoreOptionsPage : ListPage
{
    private readonly Func<IListItem[]> _getItems;

    public MoreOptionsPage(Func<IListItem[]> getItems)
    {
        _getItems = getItems;
        Icon = new IconInfo("");
        Title = "Exoplanetes options";
        Name = "More options";
        PlaceholderText = "Scan library, play history, backlog roulette, integrations, backups, settings...";
    }

    public override IListItem[] GetItems() => _getItems();

    public void Refresh() => RaiseItemsChanged();
}

internal sealed partial class ToggleLaunchDirectlyCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => _settings.LaunchDirectly
        ? "Turn Off Direct Launch (use normal Steam launch)"
        : "Turn On Direct Launch (skip Steam window)";

    public override IconInfo Icon => new(_settings.LaunchDirectly ? "" : "");

    public ToggleLaunchDirectlyCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = !_settings.LaunchDirectly;
        _settings.SetLaunchDirectly(next);
        new ToastStatusMessage(next
            ? "Direct launch ON: Steam games start silently without opening the Steam window."
            : "Direct launch OFF: Steam games use the normal steam:// launch.").Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class ToggleAutoBackupOnExitCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => _settings.AutoBackupOnExit
        ? "Turn Off Auto-Backup on Game Exit"
        : "Turn On Auto-Backup on Game Exit";

    public override IconInfo Icon => new("\uE74E");

    public ToggleAutoBackupOnExitCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = !_settings.AutoBackupOnExit;
        _settings.SetAutoBackupOnExit(next);
        new ToastStatusMessage(next
            ? "Auto-backup ON: saves are backed up after each tracked play session (needs a Save Folder in Edit Game, or Ludusavi). Playtime tracking must be on."
            : "Auto-backup OFF: back up manually with Ctrl+Shift+B.").Show();
        return CommandResult.KeepOpen();
    }
}
