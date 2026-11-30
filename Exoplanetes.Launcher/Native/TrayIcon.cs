using System.Runtime.InteropServices;

namespace Exoplanetes.Launcher.Native;

/// <summary>
/// A plain Win32 notification-area icon (Shell_NotifyIcon) with a native context menu.
/// Left click opens the launcher; right click shows the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = NativeMethods.WM_APP + 0x45;
    private readonly WindowMessages _messages;
    private readonly List<MenuEntry> _menu = [];
    private NativeMethods.NOTIFYICONDATAW _data;
    private nint _icon;
    private bool _added;

    public TrayIcon(WindowMessages messages, string tooltip)
    {
        _messages = messages;
        _icon = LoadAppIcon();
        _data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = messages.Handle,
            uID = 1,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
        _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref _data);
        _data.uVersion = NativeMethods.NOTIFYICON_VERSION_4;
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_SETVERSION, ref _data);
        _messages.Add(OnMessage);
    }

    public event Action? Invoked;

    public void AddItem(string text, Action action, Func<bool>? isChecked = null, bool isDefault = false)
        => _menu.Add(new MenuEntry(() => text, action, isChecked, isDefault));

    /// <summary>An item whose text is read each time the menu opens; null text hides it.</summary>
    public void AddItem(Func<string?> text, Action action, Func<bool>? isChecked = null, bool isDefault = false)
        => _menu.Add(new MenuEntry(text, action, isChecked, isDefault));

    public void AddSeparator() => _menu.Add(new MenuEntry(null, null, null, false));

    public void ShowBalloon(string title, string text, bool warning = true)
    {
        if (!_added)
        {
            return;
        }

        _data.uFlags = NativeMethods.NIF_INFO;
        _data.szInfoTitle = title;
        _data.szInfo = text;
        _data.dwInfoFlags = warning ? NativeMethods.NIIF_WARNING : NativeMethods.NIIF_INFO;
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref _data);
        _data.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP;
    }

    public void Dispose()
    {
        if (_added)
        {
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref _data);
            _added = false;
        }

        if (_icon != 0)
        {
            NativeMethods.DestroyIcon(_icon);
            _icon = 0;
        }
    }

    private bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg != CallbackMessage)
        {
            return false;
        }

        // NOTIFYICON_VERSION_4: the event is in the low word of lParam.
        var evt = (int)(lParam & 0xFFFF);
        switch (evt)
        {
            case NativeMethods.NIN_SELECT:
            case NativeMethods.NIN_KEYSELECT:
            case NativeMethods.WM_LBUTTONUP:
                Invoked?.Invoke();
                break;
            case NativeMethods.WM_CONTEXTMENU:
            case NativeMethods.WM_RBUTTONUP:
                ShowMenu();
                break;
        }

        return true;
    }

    private void ShowMenu()
    {
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            for (var i = 0; i < _menu.Count; i++)
            {
                var entry = _menu[i];
                if (entry.Text is null)
                {
                    NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
                    continue;
                }

                var text = entry.Text();
                if (text is null)
                {
                    continue;
                }

                var flags = NativeMethods.MF_STRING;
                if (entry.IsChecked?.Invoke() == true)
                {
                    flags |= NativeMethods.MF_CHECKED;
                }

                if (entry.IsDefault)
                {
                    flags |= NativeMethods.MF_DEFAULT;
                }

                NativeMethods.AppendMenu(menu, flags, (nuint)(i + 1), text);
            }

            NativeMethods.GetCursorPos(out var point);
            NativeMethods.SetForegroundWindow(_messages.Handle); // so the menu closes when clicking elsewhere
            var chosen = NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_BOTTOMALIGN | NativeMethods.TPM_RETURNCMD,
                point.X,
                point.Y,
                _messages.Handle,
                0);
            if (chosen > 0 && chosen <= _menu.Count)
            {
                _menu[chosen - 1].Action?.Invoke();
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    private static nint LoadAppIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && NativeMethods.ExtractIconEx(exe, 0, out var large, out var small, 1) > 0)
            {
                if (large != 0)
                {
                    NativeMethods.DestroyIcon(large);
                }

                if (small != 0)
                {
                    return small;
                }
            }
        }
        catch (Exception)
        {
        }

        return 0;
    }

    private sealed record MenuEntry(Func<string?>? Text, Action? Action, Func<bool>? IsChecked, bool IsDefault);
}
