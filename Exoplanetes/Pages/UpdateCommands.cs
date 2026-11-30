using Exoplanetes.Helpers;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace Exoplanetes.Pages;

/// <summary>
/// "Check for Updates": one request to GitHub's latest release, result shown as a toast. The extension only
/// tells you about a new version (Command Palette extensions are updated by reinstalling the package).
/// </summary>
internal sealed partial class CheckForUpdatesCommand : InvokableCommand
{
    private readonly Action? _onFound;

    public override string Name => "Check for Updates";

    public override IconInfo Icon => new("");

    public CheckForUpdatesCommand(Action? onFound = null)
    {
        _onFound = onFound;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage("Checking GitHub for a newer Exoplanetes release...").Show();
        _ = Task.Run(async () =>
        {
            var result = await UpdateChecker.CheckAsync().ConfigureAwait(false);
            var text = result.Latest is { } latest
                ? $"{result.Message} Open \"Exoplanetes {UpdateChecker.FormatVersion(latest.Version)} is available\" in More options for the release page."
                : result.Message;
            new ToastStatusMessage(new StatusMessage
            {
                Message = text,
                State = result.Ok ? Microsoft.CommandPalette.Extensions.MessageState.Info : Microsoft.CommandPalette.Extensions.MessageState.Warning,
            }).Show();

            if (result.Latest is not null)
            {
                _onFound?.Invoke();
            }
        });

        return CommandResult.KeepOpen();
    }
}

/// <summary>Switches the update check between Manual, Once when opened and Off.</summary>
internal sealed partial class CycleUpdateCheckModeCommand : InvokableCommand
{
    private readonly SettingsManager _settings;

    public override string Name => $"Update Check: switch to {_settings.UpdateCheckMode.Next().ToDisplayLabel()}";

    public override IconInfo Icon => new("");

    public CycleUpdateCheckModeCommand(SettingsManager settings)
    {
        _settings = settings;
    }

    public override CommandResult Invoke()
    {
        var next = _settings.UpdateCheckMode.Next();
        _settings.SetUpdateCheckMode(next);
        new ToastStatusMessage(next switch
        {
            UpdateCheckMode.Off => "Update check: Off. Exoplanetes never contacts GitHub (turn it back on in Settings).",
            UpdateCheckMode.OnceWhenOpened => "Update check: once when opened, at most once a day.",
            _ => "Update check: Manual. Only when you choose Check for Updates.",
        }).Show();
        return CommandResult.KeepOpen();
    }
}
