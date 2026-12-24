using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace EdgeDock.Services;

public static class Win11Interop
{
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_ROUND = 2;
    public const int DWMSBT_AUTO = 0;
    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;      // Mica
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    /// <summary>
    /// Возвращает true, если сейчас активно полноэкранное приложение или игра (D3D fullscreen / presentation / busy).
    /// </summary>
    public static bool IsFullscreenAppActive()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0)
            {
                return state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                       state == QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY ||
                       state == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
            }
        }
        catch { }

        return false;
    }

    public static void ApplyWindows11Style(Window window, bool isDark, bool useAcrylic = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int darkVal = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

            int cornerVal = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerVal, sizeof(int));

            if (useAcrylic)
            {
                int backdropVal = DWMSBT_TRANSIENTWINDOW;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropVal, sizeof(int));
            }
        }
        catch { }
    }

    public static void HideFromAltTab(Window window, bool noActivate = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW;
        if (noActivate)
            exStyle |= WS_EX_NOACTIVATE;

        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
    }

    public static (Color BaseColor, bool IsDark) GetWindowsTaskbarColor()
    {
        bool isDark = true;
        bool useAccentOnTaskbar = false;

        try
        {
            using var personalize = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            if (personalize is not null)
            {
                if (personalize.GetValue("SystemUsesLightTheme") is int lightTheme)
                    isDark = lightTheme == 0;

                if (personalize.GetValue("ColorPrevalence") is int colorPrev)
                    useAccentOnTaskbar = colorPrev == 1;
            }

            if (useAccentOnTaskbar)
            {
                using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (dwm?.GetValue("AccentColor") is int abgr)
                {
                    byte r = (byte)(abgr & 0xFF);
                    byte g = (byte)((abgr >> 8) & 0xFF);
                    byte b = (byte)((abgr >> 16) & 0xFF);
                    bool accentDark = (0.299 * r + 0.587 * g + 0.114 * b) < 145;
                    return (Color.FromRgb(r, g, b), accentDark);
                }
            }
        }
        catch { }

        return isDark
            ? (Color.FromRgb(0x1E, 0x1E, 0x20), true)
            : (Color.FromRgb(0xF3, 0xF3, 0xF5), false);
    }

    public static Color ParseHexColor(string hex, Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            return obj is Color c ? c : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    public static bool TryParseHexColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string trimmed = hex.Trim();
        if (!trimmed.StartsWith('#')) return false;
        if (trimmed.Length is not (4 or 7 or 9)) return false;

        try
        {
            var obj = ColorConverter.ConvertFromString(trimmed);
            if (obj is Color c)
            {
                color = c;
                return true;
            }
        }
        catch { }
        return false;
    }

    public static bool IsColorDark(Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) < 145;

    private enum AccentState
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_GRADIENT = 1,
        ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor; // AABBGGRR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    private static void SetAccentPolicy(IntPtr hwnd, AccentPolicy accent)
    {
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = 19, // WCA_ACCENT_POLICY
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static void ApplyGlassBackdrop(Window window, EdgeDock.Models.GlassStyle style, Color tintColor, double opacity, bool isDark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            // Гарантируем полностью прозрачный композитный буфер WPF,
            // чтобы DWM Mica / Acrylic / Blur корректно просвечивали.
            if (PresentationSource.FromVisual(window) is HwndSource source && source.CompositionTarget is not null)
                source.CompositionTarget.BackgroundColor = Colors.Transparent;

            var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int darkVal = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

            int cornerVal = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerVal, sizeof(int));

            // Важно: НЕ смешивать DWMWA_SYSTEMBACKDROP_TYPE и SetWindowCompositionAttribute —
            // на Windows 11 они конфликтуют, из-за чего переключение режимов перестаёт работать.
            switch (style)
            {
                case EdgeDock.Models.GlassStyle.FrostedBlur:
                {
                    // Классическое глубокое размытие DWM BlurBehind (работает даже когда окно не в фокусе).
                    int noneBackdrop = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref noneBackdrop, sizeof(int));

                    SetAccentPolicy(hwnd, new AccentPolicy
                    {
                        AccentState = AccentState.ACCENT_ENABLE_BLURBEHIND,
                        AccentFlags = 2,
                        GradientColor = 0
                    });
                    break;
                }

                case EdgeDock.Models.GlassStyle.Acrylic:
                {
                    // Нативный Windows 11 Acrylic (DWMSBT_TRANSIENTWINDOW) с отключённым AccentPolicy.
                    SetAccentPolicy(hwnd, new AccentPolicy
                    {
                        AccentState = AccentState.ACCENT_DISABLED
                    });

                    int acrylicBackdrop = DWMSBT_TRANSIENTWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref acrylicBackdrop, sizeof(int));
                    break;
                }

                case EdgeDock.Models.GlassStyle.Mica:
                {
                    // Нативный Windows 11 Mica (DWMSBT_MAINWINDOW) — мягко берёт оттенок обоев.
                    SetAccentPolicy(hwnd, new AccentPolicy
                    {
                        AccentState = AccentState.ACCENT_DISABLED
                    });

                    int micaBackdrop = DWMSBT_MAINWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref micaBackdrop, sizeof(int));
                    break;
                }

                case EdgeDock.Models.GlassStyle.SimpleAlpha:
                default:
                {
                    // Чистая полупрозрачность без размытия и без системного материала.
                    SetAccentPolicy(hwnd, new AccentPolicy
                    {
                        AccentState = AccentState.ACCENT_DISABLED
                    });

                    int noneBackdrop = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref noneBackdrop, sizeof(int));
                    break;
                }
            }

            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch { }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_SILENT = 0x0004;
    private const uint SHERB_NOCONFIRMATION = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    /// <summary>
    /// Безопасно перемещает файл или папку в корзину Windows (с возможностью восстановления).
    /// </summary>
    public static bool SendToRecycleBin(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Очищает корзину Windows.
    /// </summary>
    public static void EmptyRecycleBin(IntPtr hwnd)
    {
        try
        {
            SHEmptyRecycleBin(hwnd, null, 0);
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VK_LBUTTON = 0x01;

    /// <summary>
    /// Возвращает true, если реальный курсор мыши находится внутри экранного прямоугольника окна (с небольшим запасом).
    /// </summary>
    public static bool IsCursorInsideWindow(Window window, int marginPx = 0)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;
            if (!GetCursorPos(out var pt) || !GetWindowRect(hwnd, out var rc))
                return false;

            return pt.X >= rc.Left - marginPx &&
                   pt.X <= rc.Right + marginPx &&
                   pt.Y >= rc.Top - marginPx &&
                   pt.Y <= rc.Bottom + marginPx;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Возвращает true, если левая кнопка мыши сейчас зажата (например, идёт перетаскивание).
    /// </summary>
    public static bool IsLeftMouseButtonDown()
    {
        try { return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0; }
        catch { return false; }
    }

    /// <summary>
    /// Возвращает контрастный цвет текста (тёмный или белый) для заданного фонового цвета.
    /// </summary>
    public static Color GetContrastTextColor(Color bg)
    {
        double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        return luminance > 0.56 ? Color.FromRgb(0x11, 0x11, 0x13) : Colors.White;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    /// <summary>
    /// Возвращает количество элементов в корзине Windows.
    /// </summary>
    public static long GetRecycleBinItemCount()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
                return Math.Max(0, info.i64NumItems);
        }
        catch { }
        return 0;
    }

    public sealed class MonitorInfoDto
    {
        public string DeviceName { get; init; } = string.Empty;
        public string FriendlyName { get; init; } = string.Empty;
        public bool IsPrimary { get; init; }
        public Rect WorkAreaDip { get; init; }
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    private const uint MONITORINFOF_PRIMARY = 1;

    /// <summary>
    /// Возвращает список всех подключённых мониторов с рабочей областью в логических единицах WPF (DIP).
    /// </summary>
    public static List<MonitorInfoDto> GetAllMonitors()
    {
        var list = new List<MonitorInfoDto>();
        try
        {
            int idx = 1;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    double scaleX = 1.0, scaleY = 1.0;
                    try
                    {
                        if (GetDpiForMonitor(hMon, 0, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                        {
                            scaleX = dx / 96.0;
                            scaleY = dy / 96.0;
                        }
                    }
                    catch { }

                    bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                    var rect = new Rect(
                        mi.rcWork.Left / scaleX,
                        mi.rcWork.Top / scaleY,
                        Math.Max(200, (mi.rcWork.Right - mi.rcWork.Left) / scaleX),
                        Math.Max(200, (mi.rcWork.Bottom - mi.rcWork.Top) / scaleY));

                    string label = isPrimary
                        ? LocalizationService.T($"Монитор {idx} (Основной)", $"Monitor {idx} (Primary)")
                        : LocalizationService.T($"Монитор {idx}", $"Monitor {idx}");

                    list.Add(new MonitorInfoDto
                    {
                        DeviceName = mi.szDevice,
                        FriendlyName = label,
                        IsPrimary = isPrimary,
                        WorkAreaDip = rect
                    });
                    idx++;
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        if (list.Count == 0)
        {
            list.Add(new MonitorInfoDto
            {
                DeviceName = string.Empty,
                FriendlyName = LocalizationService.T("Основной монитор", "Primary Monitor"),
                IsPrimary = true,
                WorkAreaDip = SystemParameters.WorkArea
            });
        }
        return list;
    }

    public static Rect GetMonitorWorkArea(string? deviceName)
    {
        var monitors = GetAllMonitors();
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var found = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found.WorkAreaDip;
        }
        return monitors.FirstOrDefault(m => m.IsPrimary)?.WorkAreaDip ?? SystemParameters.WorkArea;
    }

    // ---- Лёгкий мониторинг CPU и RAM (Win32 без WMI) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static ulong _prevIdle, _prevKernel, _prevUser;
    private static bool _hasPrevCpu;

    public static (int CpuPercent, int RamPercent) GetSystemCpuAndRamUsage()
    {
        int cpu = 0;
        int ram = 0;
        try
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                ulong curIdle = idle.ToUInt64();
                ulong curKernel = kernel.ToUInt64();
                ulong curUser = user.ToUInt64();
                if (_hasPrevCpu)
                {
                    ulong idleDiff = curIdle - _prevIdle;
                    ulong totalDiff = (curKernel - _prevKernel) + (curUser - _prevUser);
                    if (totalDiff > 0)
                        cpu = (int)Math.Clamp(Math.Round((totalDiff - idleDiff) * 100.0 / totalDiff), 0, 100);
                }
                _prevIdle = curIdle;
                _prevKernel = curKernel;
                _prevUser = curUser;
                _hasPrevCpu = true;
            }
        }
        catch { }

        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
                ram = (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
        }
        catch { }

        return (cpu, ram);
    }

    /// <summary>
    /// Безопасно извлекает съёмный USB-накопитель через системную команду Windows Shell.
    /// </summary>
    public static bool TryEjectDrive(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return false;
        try
        {
            string letter = rootPath.TrimEnd('\\');
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return false;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null) return false;
            dynamic? folder = shell.Namespace(17); // ssfDRIVES (Этот компьютер)
            dynamic? item = folder?.ParseName(letter);
            if (item is null) return false;
            item.InvokeVerb("Eject");
            return true;
        }
        catch
        {
            return false;
        }
    }
}
