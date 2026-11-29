namespace Exoplanetes.Launcher.Native;

/// <summary>
/// Hooks the launcher window's HWND so the global hotkey and the tray icon can receive
/// their Win32 messages. The window keeps existing while it is hidden, so this works
/// whether or not the launcher is on screen.
/// </summary>
internal sealed class WindowMessages : IDisposable
{
    private readonly nint _hwnd;
    private readonly NativeMethods.SubclassProc _proc; // kept alive for the native side
    private readonly List<Func<uint, nint, nint, bool>> _handlers = [];

    public WindowMessages(nint hwnd)
    {
        _hwnd = hwnd;
        _proc = WndProc;
        NativeMethods.SetWindowSubclass(hwnd, _proc, 1, 0);
    }

    public nint Handle => _hwnd;

    /// <summary>Adds a handler that returns true when it consumed the message.</summary>
    public void Add(Func<uint, nint, nint, bool> handler) => _handlers.Add(handler);

    public void Dispose() => NativeMethods.RemoveWindowSubclass(_hwnd, _proc, 1);

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        foreach (var handler in _handlers)
        {
            try
            {
                if (handler(msg, wParam, lParam))
                {
                    return 0;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[Exoplanetes] " + ex);
            }
        }

        return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
    }
}
