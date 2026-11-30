using System.Diagnostics;
using System.Runtime.InteropServices;
using Exoplanetes.Helpers;
using Exoplanetes.Launcher.Host;
using Exoplanetes.Launcher.Native;
using Exoplanetes.Launcher.Rendering;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Exoplanetes.Launcher;

/// <summary>
/// Standalone Exoplanetes: a tray app with a global hotkey that opens a Command Palette-style
/// WinUI window hosting the same pages as the PowerToys extension, in-process.
/// </summary>
#pragma warning disable CA1001 // App lifetime == process lifetime; everything is disposed in ExitApp.
public partial class App : Application, ILauncherSettingsHost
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
    private SettingsWindow? _settingsWindow;
    private bool _hotKeyOk;
    private bool _updating;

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

        // The launcher does its own "once when opened" update check (it can install the update).
        UpdateChecker.HostedByLauncher = true;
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
        _hotKeyOk = hotKeyOk;
        _messages.Add(OnWindowMessage);

        CreateTray();
        ListenForShowRequests();

        UpdateChecker.UpdateFound += info => _window?.DispatcherQueue.TryEnqueue(() => OnUpdateFound(info));
        UpdateChecker.CheckOnceWhenOpened("launcher", SharedSettings?.UpdateCheckMode ?? UpdateCheckMode.Manual);

        var startHidden = _args.Any(a => string.Equals(a, "--hidden", StringComparison.OrdinalIgnoreCase));
        if (!startHidden)
        {
            _window.ShowLauncher();
        }

        if (!hotKeyOk)
        {
            _tray?.ShowBalloon(
                "Exoplanetes",
                $"The shortcut {_settings.Hotkey} is already in use. Open Exoplanetes from the tray icon, or pick another one in Settings.");
        }
    }

    private void ExitApp()
    {
        _settingsWindow?.Close();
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

    private void CreateTray()
    {
        _tray = new TrayIcon(_messages!, "Exoplanetes");
        _tray.Invoked += () => _window?.ShowLauncher();
        _tray.AddItem(() => "Open Exoplanetes" + (_hotKeyOk ? $"\t{_settings.Hotkey}" : string.Empty), () => _window?.ShowLauncher(), isDefault: true);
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
        _tray.AddItem("Settings...", OpenSettingsWindow);
        _tray.AddItem(
            () => (SharedSettings?.UpdateCheckMode ?? UpdateCheckMode.Manual) == UpdateCheckMode.Off ? null : "Check for updates",
            CheckForUpdatesFromTray);
        _tray.AddItem(
            () => UpdateChecker.LatestFound is { } u && UpdateChecker.IsNewer(u.Version, UpdateChecker.CurrentVersion)
                ? (LauncherUpdater.CanInstall(u) ? $"Update now to {UpdateChecker.FormatVersion(u.Version)}" : $"Get {UpdateChecker.FormatVersion(u.Version)} from the release page")
                : null,
            () =>
            {
                if (UpdateChecker.LatestFound is { } u)
                {
                    if (LauncherUpdater.CanInstall(u))
                    {
                        StartUpdate(u);
                    }
                    else
                    {
                        OpenUrl(u.ReleaseUrl);
                    }
                }
            });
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

    // ---------------------------------------------------------------- ILauncherSettingsHost

    LauncherSettings ILauncherSettingsHost.Settings => _settings;

    SettingsManager? ILauncherSettingsHost.SharedSettings => SharedSettings;

    void ILauncherSettingsHost.StartUpdate(UpdateInfo info) => StartUpdate(info);

    private SettingsManager? SharedSettings => (_window is null ? null : _extension?.GetProvider(ProviderType.Commands)) is ExoplanetesCommandsProvider provider
        ? provider.SettingsManager
        : null;

    public bool TryApplyHotkey(string gesture)
    {
        if (_hotKey is null)
        {
            return false;
        }

        if (_hotKey.TryRegister(gesture))
        {
            _settings.Hotkey = gesture;
            _settings.Save();
            _hotKeyOk = true;
            return true;
        }

        // Taken by another app: keep the previous shortcut.
        _hotKeyOk = _hotKey.TryRegister(_settings.Hotkey);
        return false;
    }

    public void SuspendHotkey() => _hotKey?.Unregister();

    public void ResumeHotkey()
    {
        if (_hotKey is not null)
        {
            _hotKeyOk = _hotKey.TryRegister(_settings.Hotkey);
        }
    }

    private async void StartUpdate(UpdateInfo info)
    {
        if (_updating)
        {
            return;
        }

        _updating = true;
        _tray?.ShowBalloon("Exoplanetes", $"Downloading Exoplanetes {UpdateChecker.FormatVersion(info.Version)}...", warning: false);
        var error = await LauncherUpdater.DownloadAndStartInstallerAsync(info);
        _updating = false;
        if (error is null)
        {
            // The installer replaces the files and starts the new version.
            ExitApp();
            return;
        }

        _tray?.ShowBalloon("Exoplanetes", error);
        _settingsWindow?.ShowUpdateError(error);
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Activate();
    }

    private async void CheckForUpdatesFromTray()
    {
        var result = await UpdateChecker.CheckAsync();
        if (result.Latest is null)
        {
            _tray?.ShowBalloon("Exoplanetes", result.Message, warning: !result.Ok);
        }
    }

    private void OnUpdateFound(UpdateInfo info)
    {
        var how = LauncherUpdater.CanInstall(info)
            ? "Right-click the tray icon and choose Update now."
            : "Right-click the tray icon to open the release page.";
        _tray?.ShowBalloon("Exoplanetes", $"Exoplanetes {UpdateChecker.FormatVersion(info.Version)} is available. {how}", warning: false);
    }

    /// <summary>Windows switched light/dark: follow it without a restart.</summary>
    private bool OnWindowMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == NativeMethods.WM_SETTINGCHANGE && lParam != 0
            && string.Equals(Marshal.PtrToStringUni(lParam), "ImmersiveColorSet", StringComparison.Ordinal))
        {
            var dark = IsSystemDarkTheme();
            if (dark != IconLoader.IsDarkTheme)
            {
                _window?.ApplyTheme(dark);
                _settingsWindow?.ApplyTheme(dark);
            }
        }

        return false; // let others see it too
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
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
