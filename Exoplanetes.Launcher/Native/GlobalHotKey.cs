using Windows.System;

namespace Exoplanetes.Launcher.Native;

/// <summary>
/// Registers one system-wide hotkey (default Ctrl+Alt+Space) that toggles the launcher window.
/// </summary>
internal sealed class GlobalHotKey : IDisposable
{
    private const int HotKeyId = 0x4558; // "EX"
    private readonly WindowMessages _messages;
    private readonly Action _pressed;
    private bool _registered;

    public GlobalHotKey(WindowMessages messages, Action pressed)
    {
        _messages = messages;
        _pressed = pressed;
        _messages.Add(OnMessage);
    }

    /// <summary>Parses strings like "Ctrl+Alt+Space" or "Win+Shift+G" and registers them.</summary>
    public bool TryRegister(string? gesture)
    {
        Unregister();
        if (!TryParse(gesture, out var modifiers, out var vk))
        {
            return false;
        }

        _registered = NativeMethods.RegisterHotKey(_messages.Handle, HotKeyId, modifiers | NativeMethods.MOD_NOREPEAT, vk);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered)
        {
            NativeMethods.UnregisterHotKey(_messages.Handle, HotKeyId);
            _registered = false;
        }
    }

    public void Dispose() => Unregister();

    private bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam == HotKeyId)
        {
            _pressed();
            return true;
        }

        return false;
    }

    internal static bool TryParse(string? gesture, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return false;
        }

        foreach (var raw in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= NativeMethods.MOD_WIN;
                    break;
                default:
                    var key = ParseKey(raw);
                    if (key == 0)
                    {
                        return false;
                    }

                    vk = key;
                    break;
            }
        }

        return vk != 0;
    }

    private static uint ParseKey(string text)
    {
        if (text.Length == 1 && char.IsAsciiLetterOrDigit(text[0]))
        {
            return char.ToUpperInvariant(text[0]);
        }

        var normalized = text.ToUpperInvariant() switch
        {
            "ENTER" or "RETURN" => nameof(VirtualKey.Enter),
            "ESC" => nameof(VirtualKey.Escape),
            "DEL" => nameof(VirtualKey.Delete),
            "INS" => nameof(VirtualKey.Insert),
            "PGUP" => nameof(VirtualKey.PageUp),
            "PGDN" => nameof(VirtualKey.PageDown),
            _ => text,
        };

        return Enum.TryParse<VirtualKey>(normalized, ignoreCase: true, out var parsed) ? (uint)parsed : 0;
    }
}
