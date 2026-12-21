using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace EdgeDock.Services;

/// <summary>
/// Лёгкая глобальная горячая клавиша (Ctrl + Alt + D) через RegisterHotKey — без хуков клавиатуры.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID = 0xED01;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_D = 0x44;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Action _onPressed;
    private HwndSource? _hwndSource;
    private bool _isRegistered;
    private bool _disposed;

    public GlobalHotkeyService(Action onPressed)
    {
        _onPressed = onPressed;
        var parameters = new HwndSourceParameters("EdgeDockHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public bool SetEnabled(bool enabled)
    {
        if (_disposed || _hwndSource is null) return false;

        if (enabled && !_isRegistered)
        {
            _isRegistered = RegisterHotKey(_hwndSource.Handle, HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_D);
            return _isRegistered;
        }

        if (!enabled && _isRegistered)
        {
            UnregisterHotKey(_hwndSource.Handle, HOTKEY_ID);
            _isRegistered = false;
        }

        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            _onPressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwndSource is not null)
        {
            if (_isRegistered)
            {
                try { UnregisterHotKey(_hwndSource.Handle, HOTKEY_ID); } catch { }
                _isRegistered = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
