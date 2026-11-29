using Microsoft.CommandPalette.Extensions;
using Windows.Foundation;

namespace Exoplanetes.Launcher.Host;

/// <summary>
/// Stands in for Command Palette as the extension host, so the toolkit's
/// <c>ToastStatusMessage.Show()</c> and log calls reach the launcher window.
/// </summary>
internal sealed partial class LauncherHost : IExtensionHost
{
    public event Action<IStatusMessage>? StatusShown;

    public event Action<IStatusMessage>? StatusHidden;

    public IAsyncAction ShowStatus(IStatusMessage message, StatusContext context)
    {
        StatusShown?.Invoke(message);
        return Task.CompletedTask.AsAsyncAction();
    }

    public IAsyncAction HideStatus(IStatusMessage message)
    {
        StatusHidden?.Invoke(message);
        return Task.CompletedTask.AsAsyncAction();
    }

    public IAsyncAction LogMessage(ILogMessage message)
    {
        System.Diagnostics.Debug.WriteLine("[Exoplanetes] " + message?.Message);
        return Task.CompletedTask.AsAsyncAction();
    }
}
