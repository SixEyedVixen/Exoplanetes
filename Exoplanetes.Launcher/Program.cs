using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Exoplanetes.Launcher;

/// <summary>
/// Custom entry point so a second launch just asks the running copy to show itself
/// before any UI starts.
/// </summary>
public static class Program
{
    internal const string MutexName = @"Local\Exoplanetes.Launcher";
    internal const string ShowEventName = @"Local\Exoplanetes.Launcher.Show";

    [STAThread]
    public static int Main(string[] args)
    {
        using var singleInstance = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }

            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(args);
        });

        GC.KeepAlive(singleInstance);
        return 0;
    }
}
