using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EdgeDock.Services;

public static class FaviconService
{
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EdgeDock", "favicons");

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static string? GetCachedPath(string url)
    {
        if (!TryGetHost(url, out string host)) return null;
        string path = GetFilePathForHost(host);
        return File.Exists(path) ? path : null;
    }

    public static async Task<string?> DownloadAndCacheAsync(string url)
    {
        if (!TryGetHost(url, out string host)) return null;
        try
        {
            Directory.CreateDirectory(CacheDir);
            string dest = GetFilePathForHost(host);
            if (File.Exists(dest)) return dest;

            byte[] bytes = await Client.GetByteArrayAsync(
                $"https://www.google.com/s2/favicons?sz=64&domain={Uri.EscapeDataString(host)}");
            if (bytes.Length == 0) return null;

            await File.WriteAllBytesAsync(dest, bytes);
            return dest;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? LoadImage(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(filePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetHost(string url, out string host)
    {
        host = string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return false;
        string normalized = url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;
        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            host = uri.Host.ToLowerInvariant();
            return true;
        }
        return false;
    }

    private static string GetFilePathForHost(string host)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(host));
        string name = Convert.ToHexString(hash)[..12].ToLowerInvariant();
        return Path.Combine(CacheDir, $"{name}.png");
    }
}
