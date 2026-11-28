using Microsoft.CommandPalette.Extensions;
using Shmuelie.WinRTServer;
using Shmuelie.WinRTServer.CsWinRT;

namespace Exoplanetes;

public static class Program
{
    [MTAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "-RegisterProcessAsComServer")
        {
            ComServer server = new();
            using ManualResetEvent extensionDisposedEvent = new(false);

            var extensionInstance = new ExoplanetesExtension(extensionDisposedEvent);
            server.RegisterClass<ExoplanetesExtension, IExtension>(() => extensionInstance);
            server.Start();

            extensionDisposedEvent.WaitOne();
            server.Stop();
            server.UnsafeDispose();
        }
        else
        {
            Console.WriteLine("Exoplanetes is a PowerToys Command Palette extension and must be hosted via Command Palette.");
        }
    }
}
