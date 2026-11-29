using System.Diagnostics;
using Exoplanetes.Launcher.Host;
using Exoplanetes.Launcher.Native;
using Exoplanetes.Launcher.Rendering;
using Microsoft.CommandPalette.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Exoplanetes.Launcher;

/// <summary>
/// Standalone Exoplanetes: a tray app with a global hotkey that opens a Command Palette-style
/// WinUI window hosting the same pages as the PowerToys extension, in-process.
/// </summary>
#pragma warning disable CA1001 // App lifetime == process lifetime; everything is disposed in ExitApp.
public partial class App : Application
#pragma warning restore CA1001
{
    private readonly string[] _args;
    private EventWaitHandle? _showEvent;
    private ExoplanetesExtension? _extension;
    private MainWindow? _window;
    private WindowMessages? _messages;
    private GlobalHotKey? _hotKey;
    private TrayIcon? _tray;
    private LauncherSettings _settings = new();

    public App(string[] args)
    {
        _args = args;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Debug.WriteLine("[Exoplanetes] " + e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _settings = LauncherSettings.Load();
        IconLoader.IsDarkTheme = IsSystemDarkTheme();

        var host = new LauncherHost();
        _extension = new ExoplanetesExtension(new ManualResetEvent(false));
        var provider = _extension.GetProvider(ProviderType.Commands) as ICommandProvider;
        if (provider is null)
        {
            NativeMethods.MessageBox(0, "Exoplanetes could not start.", "Exoplanetes", NativeMethods.MB_OK | NativeMethods.MB_ICONERROR);
            Exit();
            return;
        }

        provider.InitializeWithHost(host);
        var topLevel = provider.TopLevelCommands().FirstOrDefault();
        if (topLevel is null)
        {
            Exit();
            return;
        }

        _window = new MainWindow(provider, topLevel, host, _settings);
        _messages = new WindowMessages(_window.Hwnd);
        _hotKey = new GlobalHotKey(_messages, () => _window.DispatcherQueue.TryEnqueue(_window.ToggleLauncher));
        var hotKeyOk = _hotKey.TryRegister(_settings.Hotkey);

        CreateTray(hotKeyOk);
        ListenForShowRequests();

        var startHidden = _args.Any(a => string.Equals(a, "--hidden", StringComparison.OrdinalIgnoreCase));
        if (!startHidden)
        {
            _window.ShowLauncher();
        }

        if (!hotKeyOk)
        {
            _tray?.ShowBalloon(
                "Exoplanetes",
                $"The shortcut {_settings.Hotkey} is already in use. Open Exoplanetes from the tray icon, or change \"Hotkey\" in launcher.json.");
        }
    }

    private void ExitApp()
    {
        _hotKey?.Dispose();
        _tray?.Dispose();
        _messages?.Dispose();
        try
        {
            _extension?.Dispose(); // stops the achievement watcher and session tracking cleanly
        }
        catch (Exception)
        {
        }

        _showEvent?.Dispose();
        _window?.CloseForExit();
        Exit();
    }

    private void CreateTray(bool hotKeyOk)
    {
        var hotkeyLabel = hotKeyOk ? $"\t{_settings.Hotkey}" : string.Empty;
        _tray = new TrayIcon(_messages!, "Exoplanetes");
        _tray.Invoked += () => _window?.ShowLauncher();
        _tray.AddItem("Open Exoplanetes" + hotkeyLabel, () => _window?.ShowLauncher(), isDefault: true);
        _tray.AddSeparator();
        _tray.AddItem(
            "Start with Windows",
            () =>
            {
                try
                {
                    LauncherSettings.StartsWithWindows = !LauncherSettings.StartsWithWindows;
                }
                catch (Exception)
                {
                }
            },
            () =>
            {
                try
                {
                    return LauncherSettings.StartsWithWindows;
                }
                catch (Exception)
                {
                    return false;
                }
            });
        _tray.AddItem("Launcher settings (hotkey)...", OpenLauncherSettingsFile);
        _tray.AddSeparator();
        _tray.AddItem("Exit", ExitApp);
    }

    private void ListenForShowRequests()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    _showEvent.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                _window?.DispatcherQueue.TryEnqueue(() => _window.ShowLauncher());
            }
        })
        {
            IsBackground = true,
            Name = "Exoplanetes show listener",
        };
        thread.Start();
    }

    private static void OpenLauncherSettingsFile()
    {
        try
        {
            if (!File.Exists(LauncherSettings.FilePath))
            {
                new LauncherSettings().Save();
            }

            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LauncherSettings.FilePath}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
