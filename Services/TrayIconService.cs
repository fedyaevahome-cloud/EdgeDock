using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace EdgeDock.Services;

/// <summary>
/// Нативная иконка в системном трее Windows без подключения WinForms (минимум ОЗУ).
/// Использует встроенную иконку EdgeDock.ico из exe и корректно освобождает HICON.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 42;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const int CMD_OPEN = 1;
    private const int CMD_SETTINGS = 2;
    private const int CMD_EXIT = 3;

    private static readonly IntPtr IDI_APPLICATION = new(32512);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, int uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly Action _onOpen;
    private readonly Action _onSettings;
    private readonly Action _onExit;
    private HwndSource? _hwndSource;
    private NOTIFYICONDATA _nid;
    private IntPtr _ownedIconHandle;
    private bool _disposed;

    public TrayIconService(Action onOpen, Action onSettings, Action onExit)
    {
        _onOpen = onOpen;
        _onSettings = onSettings;
        _onExit = onExit;

        var parameters = new HwndSourceParameters("EdgeDockTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        IntPtr iconHandle = LoadOwnTrayIcon();

        _nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwndSource.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = iconHandle,
            szTip = LocalizationService.T("EdgeDock — Панель быстрого доступа", "EdgeDock — Quick Access Panel")
        };

        Shell_NotifyIcon(NIM_ADD, ref _nid);
    }

    public void UpdateLanguage()
    {
        if (_disposed) return;
        _nid.uFlags = NIF_TIP;
        _nid.szTip = LocalizationService.T("EdgeDock — Панель быстрого доступа", "EdgeDock — Quick Access Panel");
        Shell_NotifyIcon(NIM_MODIFY, ref _nid);
    }

    private IntPtr LoadOwnTrayIcon()
    {
        try
        {
            string? exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                uint count = ExtractIconEx(exePath, 0, out IntPtr largeIcon, out IntPtr smallIcon, 1);
                if (count > 0)
                {
                    if (largeIcon != IntPtr.Zero && smallIcon != IntPtr.Zero)
                    {
                        DestroyIcon(largeIcon);
                        _ownedIconHandle = smallIcon;
                        return smallIcon;
                    }
                    if (smallIcon != IntPtr.Zero)
                    {
                        _ownedIconHandle = smallIcon;
                        return smallIcon;
                    }
                    if (largeIcon != IntPtr.Zero)
                    {
                        _ownedIconHandle = largeIcon;
                        return largeIcon;
                    }
                }
            }
        }
        catch { }

        return LoadIcon(IntPtr.Zero, IDI_APPLICATION);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int eventCode = lParam.ToInt32();
            if (eventCode == WM_LBUTTONUP)
            {
                _onOpen();
                handled = true;
            }
            else if (eventCode == WM_RBUTTONUP)
            {
                ShowContextMenu(hwnd);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenu(menu, MF_STRING, CMD_OPEN, LocalizationService.T("Открыть панель", "Open Panel"));
            AppendMenu(menu, MF_STRING, CMD_SETTINGS, LocalizationService.T("Настройки...", "Settings..."));
            AppendMenu(menu, MF_SEPARATOR, 0, string.Empty);
            AppendMenu(menu, MF_STRING, CMD_EXIT, LocalizationService.T("Выход", "Exit"));

            GetCursorPos(out POINT pt);
            SetForegroundWindow(hwnd);
            int selected = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);

            switch (selected)
            {
                case CMD_OPEN: _onOpen(); break;
                case CMD_SETTINGS: _onSettings(); break;
                case CMD_EXIT: _onExit(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { Shell_NotifyIcon(NIM_DELETE, ref _nid); } catch { }

        if (_ownedIconHandle != IntPtr.Zero)
        {
            try { DestroyIcon(_ownedIconHandle); } catch { }
            _ownedIconHandle = IntPtr.Zero;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
