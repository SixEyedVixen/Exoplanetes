using Exoplanetes.Helpers;
using Exoplanetes.Launcher.Host;
using Exoplanetes.Launcher.Native;
using Exoplanetes.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace Exoplanetes.Launcher;

/// <summary>What the settings window needs from the app (hotkey registration, update actions).</summary>
internal interface ILauncherSettingsHost
{
    LauncherSettings Settings { get; }

    SettingsManager? SharedSettings { get; }

    /// <summary>Registers <paramref name="gesture"/>; on failure the previous hotkey stays active.</summary>
    bool TryApplyHotkey(string gesture);

    void SuspendHotkey();

    void ResumeHotkey();

    void StartUpdate(UpdateInfo info);
}

/// <summary>
/// The launcher's own settings (hotkey, hide when focus is lost, start with Windows, update check), applied at
/// once without a restart. Built in code so it needs no extra XAML. Game settings stay on Exoplanetes' Settings page.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly ILauncherSettingsHost _host;
    private readonly TextBox _hotkeyBox = new() { IsReadOnly = true, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _hotkeyStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBlock _updateStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly HyperlinkButton _releaseLink = new() { Content = "Open the release page", Visibility = Visibility.Collapsed, Padding = new Thickness(0) };
    private readonly Button _updateNow = new() { Content = "Update now", Visibility = Visibility.Collapsed };
    private readonly Button _checkNow = new() { Content = "Check for updates" };
    private readonly Grid _root = new();
    private UpdateInfo? _found;

    public SettingsWindow(ILauncherSettingsHost host)
    {
        _host = host;
        Title = "Exoplanetes Launcher settings";
        SystemBackdrop = new MicaBackdrop();
        Content = _root;
        BuildContent();
        ApplyTheme(IconLoaderTheme.IsDark);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = NativeMethods.GetDpiForWindow(hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(520 * scale), (int)(640 * scale)));
        Closed += (_, _) => _host.ResumeHotkey();

        if (UpdateChecker.LatestFound is { } latest && UpdateChecker.IsNewer(latest.Version, UpdateChecker.CurrentVersion))
        {
            ShowUpdate(latest, $"Exoplanetes {UpdateChecker.FormatVersion(latest.Version)} is available (you have {UpdateChecker.FormatVersion(UpdateChecker.CurrentVersion)}).");
        }
    }

    public void ApplyTheme(bool dark) => _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;

    private void BuildContent()
    {
        var settings = _host.Settings;
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(24) };

        panel.Children.Add(Header("Shortcut"));
        _hotkeyBox.Text = settings.Hotkey;
        _hotkeyBox.PlaceholderText = "Press a key combination";
        _hotkeyBox.GotFocus += (_, _) =>
        {
            // While recording, the current hotkey must not open the launcher.
            _host.SuspendHotkey();
            _hotkeyStatus.Text = "Press the new shortcut (Ctrl, Alt, Shift or Win plus a key).";
        };
        _hotkeyBox.LostFocus += (_, _) =>
        {
            _host.ResumeHotkey();
            _hotkeyBox.Text = _host.Settings.Hotkey;
        };
        _hotkeyBox.PreviewKeyDown += OnHotkeyKeyDown;
        panel.Children.Add(_hotkeyBox);
        _hotkeyStatus.Text = $"Opens Exoplanetes from anywhere. Click the box and press a new shortcut to change it.";
        panel.Children.Add(_hotkeyStatus);

        panel.Children.Add(Header("Window"));
        var hide = new ToggleSwitch
        {
            Header = "Hide when Exoplanetes loses focus",
            IsOn = settings.HideWhenFocusLost,
        };
        hide.Toggled += (_, _) =>
        {
            _host.Settings.HideWhenFocusLost = hide.IsOn;
            _host.Settings.Save();
        };
        panel.Children.Add(hide);

        var startup = new ToggleSwitch { Header = "Start with Windows (in the tray)" };
        try
        {
            startup.IsOn = LauncherSettings.StartsWithWindows;
        }
        catch (Exception)
        {
        }

        startup.Toggled += (_, _) =>
        {
            try
            {
                LauncherSettings.StartsWithWindows = startup.IsOn;
            }
            catch (Exception)
            {
            }
        };
        panel.Children.Add(startup);

        panel.Children.Add(Header("Updates"));
        var mode = new ComboBox { Header = "Check for updates", MinWidth = 260 };
        mode.Items.Add("Manual (Check for updates)");
        mode.Items.Add("Once when opened (at most daily)");
        mode.Items.Add("Off");
        var current = _host.SharedSettings?.UpdateCheckMode ?? UpdateCheckMode.Manual;
        mode.SelectedIndex = current switch
        {
            UpdateCheckMode.OnceWhenOpened => 1,
            UpdateCheckMode.Off => 2,
            _ => 0,
        };
        _checkNow.IsEnabled = current != UpdateCheckMode.Off;
        mode.SelectionChanged += (_, _) =>
        {
            var selected = mode.SelectedIndex switch
            {
                1 => UpdateCheckMode.OnceWhenOpened,
                2 => UpdateCheckMode.Off,
                _ => UpdateCheckMode.Manual,
            };
            _host.SharedSettings?.SetUpdateCheckMode(selected);
            _checkNow.IsEnabled = selected != UpdateCheckMode.Off;
        };
        panel.Children.Add(mode);
        panel.Children.Add(new TextBlock
        {
            Text = "One request to GitHub's latest release, nothing in the background. Shared with the Command Palette extension.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
        });

        _checkNow.Click += async (_, _) =>
        {
            _checkNow.IsEnabled = false;
            _updateStatus.Text = "Checking...";
            var result = await UpdateChecker.CheckAsync();
            _checkNow.IsEnabled = true;
            if (result.Latest is { } latest)
            {
                ShowUpdate(latest, result.Message);
            }
            else
            {
                _updateStatus.Text = result.Message;
            }
        };
        _updateNow.Click += (_, _) =>
        {
            if (_found is not null)
            {
                _updateNow.IsEnabled = false;
                _updateStatus.Text = "Downloading the installer...";
                _host.StartUpdate(_found);
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_checkNow);
        buttons.Children.Add(_updateNow);
        panel.Children.Add(buttons);
        panel.Children.Add(_updateStatus);
        panel.Children.Add(_releaseLink);

        panel.Children.Add(new TextBlock
        {
            Text = $"Exoplanetes Launcher {UpdateChecker.FormatVersion(UpdateChecker.CurrentVersion)}. The window follows Windows' light or dark mode.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.6,
            Margin = new Thickness(0, 12, 0, 0),
        });

        _root.Children.Add(new ScrollViewer { Content = panel });
    }

    /// <summary>Shown by the app when a download fails, so the button can be used again.</summary>
    public void ShowUpdateError(string message)
    {
        _updateStatus.Text = message;
        _updateNow.IsEnabled = true;
    }

    private void ShowUpdate(UpdateInfo info, string message)
    {
        _found = info;
        _releaseLink.NavigateUri = new Uri(info.ReleaseUrl);
        _releaseLink.Visibility = Visibility.Visible;
        if (LauncherUpdater.CanInstall(info))
        {
            _updateNow.Visibility = Visibility.Visible;
            _updateStatus.Text = message + " Update now downloads the installer and restarts the launcher.";
        }
        else
        {
            _updateNow.Visibility = Visibility.Collapsed;
            _updateStatus.Text = LauncherUpdater.IsInstalledCopy
                ? message + " Get it from the release page."
                : message + " This is a portable copy: download the new zip from the release page.";
        }
    }

    private void OnHotkeyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;
        var key = e.Key;
        if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return;
        }

        if (key == VirtualKey.Tab)
        {
            e.Handled = false;
            return;
        }

        var parts = new List<string>(4);
        if (IsDown(VirtualKey.Control))
        {
            parts.Add("Ctrl");
        }

        if (IsDown(VirtualKey.Menu))
        {
            parts.Add("Alt");
        }

        if (IsDown(VirtualKey.Shift))
        {
            parts.Add("Shift");
        }

        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
        {
            parts.Add("Win");
        }

        bool hasModifier = parts.Count > 0 && !(parts.Count == 1 && parts[0] == "Shift");
        var keyName = key is >= VirtualKey.Number0 and <= VirtualKey.Number9 or >= VirtualKey.A and <= VirtualKey.Z
            ? ((char)key).ToString()
            : key.ToString();
        if (!hasModifier)
        {
            _hotkeyStatus.Text = "Use Ctrl, Alt or Win with the key, so it doesn't clash with typing.";
            return;
        }

        parts.Add(keyName);
        var gesture = string.Join("+", parts);
        _hotkeyBox.Text = gesture;
        if (!GlobalHotKey.TryParse(gesture, out _, out _))
        {
            _hotkeyStatus.Text = $"{gesture} can't be used as a shortcut.";
            return;
        }

        if (_host.TryApplyHotkey(gesture))
        {
            _hotkeyStatus.Text = $"{gesture} now opens Exoplanetes.";
            _host.SuspendHotkey(); // still recording until the box loses focus
        }
        else
        {
            _hotkeyStatus.Text = $"{gesture} is already used by another app. Still using {_host.Settings.Hotkey}.";
            _host.SuspendHotkey();
        }
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontSize = 18,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 8, 0, 0),
    };
}

/// <summary>Current light/dark state for windows created after startup.</summary>
internal static class IconLoaderTheme
{
    public static bool IsDark => Rendering.IconLoader.IsDarkTheme;
}
