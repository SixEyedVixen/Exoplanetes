using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Pages;

internal sealed partial class ToggleEpicLaunchModeCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => $"Switch Epic Launch Mode to: {_settings.EpicLaunchMode.Toggle().ToDisplayLabel()}";
    public override IconInfo Icon => new("");

    public ToggleEpicLaunchModeCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = _settings.EpicLaunchMode.Toggle();
        _settings.SetEpicLaunchMode(next);
        new ToastStatusMessage(next == EpicLaunchMode.Normal
            ? "Epic launch mode: Normal. Epic games use the plain launch link, which can show the Epic window."
            : "Epic launch mode: Silent. Epic games start without the Epic window; the launcher stays in the tray.").Show();
        return CommandResult.KeepOpen();
    }
}
