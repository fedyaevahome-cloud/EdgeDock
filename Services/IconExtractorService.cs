using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EdgeDock.Services;

public static class IconExtractorService
{
    private const int MaxCacheEntries = 180;
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbSizeFileInfo,
        uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern uint ExtractIconEx(
        string lpszFile,
        int nIconIndex,
        out IntPtr phiconLarge,
        out IntPtr phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static ImageSource? GetIcon(string path, bool isFolder = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        string key = isFolder ? "__folder__" : path;
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        if (Cache.Count >= MaxCacheEntries)
            ClearCache();

        IntPtr hIcon = IntPtr.Zero;

        try
        {
            // 1. Основной способ: SHGetFileInfo
            hIcon = TryGetShellIcon(path, isFolder, useFileAttributes: isFolder);

            // 2. Если для реального файла вернуло пусто — пробуем по расширению (SHGFI_USEFILEATTRIBUTES)
            if (hIcon == IntPtr.Zero && !isFolder)
                hIcon = TryGetShellIcon(path, isFolder: false, useFileAttributes: true);

            // 3. Резервный способ: ExtractIconEx для .exe / .ico
            if (hIcon == IntPtr.Zero && !isFolder && File.Exists(path))
            {
                string ext = Path.GetExtension(path);
                if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".ico", StringComparison.OrdinalIgnoreCase))
                {
                    if (ExtractIconEx(path, 0, out IntPtr large, out IntPtr small, 1) > 0)
                    {
                        if (small != IntPtr.Zero) DestroyIcon(small);
                        hIcon = large;
                    }
                }
            }

            if (hIcon == IntPtr.Zero)
                return null;

            var rawSource = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(48, 48));

            // Приводим к Pbgra32 (преумноженная альфа) — гарантирует корректный рендер
            // поверх стекла Windows 11 DWM / WindowChrome и в прозрачных окнах.
            var converted = new FormatConvertedBitmap(rawSource, PixelFormats.Pbgra32, null, 0);
            converted.Freeze();

            Cache[key] = converted;
            return converted;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero)
                DestroyIcon(hIcon);
        }
    }

    private static IntPtr TryGetShellIcon(string path, bool isFolder, bool useFileAttributes)
    {
        var info = new SHFILEINFO();
        uint flags = SHGFI_ICON | SHGFI_LARGEICON;
        uint attrs = 0;

        if (isFolder)
        {
            flags |= SHGFI_USEFILEATTRIBUTES;
            attrs = FILE_ATTRIBUTE_DIRECTORY;
        }
        else if (useFileAttributes || (!File.Exists(path) && !Directory.Exists(path)))
        {
            flags |= SHGFI_USEFILEATTRIBUTES;
            attrs = FILE_ATTRIBUTE_NORMAL;
        }

        IntPtr result = SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        return result != IntPtr.Zero ? info.hIcon : IntPtr.Zero;
    }

    public static void ClearCache()
    {
        Cache.Clear();
    }
}
