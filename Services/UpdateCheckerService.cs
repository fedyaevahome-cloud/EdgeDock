using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace EdgeDock.Services;

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool HasUpdate { get; init; }
    public string LatestVersion { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = "https://github.com/fedyaevahome-cloud/EdgeDock/releases";
    public string? DownloadUrl { get; init; }
    public string? AssetName { get; init; }
    public long AssetSizeBytes { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}

public readonly record struct UpdateDownloadProgress(long BytesReceived, long TotalBytes, int Percent);

public static class UpdateCheckerService
{
    private static readonly HttpClient ApiClient = CreateApiClient();
    private static readonly HttpClient DownloadClient = CreateDownloadClient();

    private static HttpClient CreateApiClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EdgeDock-Updater/3.7");
        return c;
    }

    private static HttpClient CreateDownloadClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EdgeDock-Updater/3.7");
        return c;
    }

    public static async Task<UpdateCheckResult> CheckLatestReleaseAsync()
    {
        try
        {
            string json = await ApiClient.GetStringAsync(
                "https://api.github.com/repos/fedyaevahome-cloud/EdgeDock/releases/latest");

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty) : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl)
                ? (urlEl.GetString() ?? "https://github.com/fedyaevahome-cloud/EdgeDock/releases")
                : "https://github.com/fedyaevahome-cloud/EdgeDock/releases";

            string? downloadUrl = null;
            string? assetName = null;
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                    string dl = asset.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? string.Empty) : string.Empty;
                    long sz = asset.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out long parsedSz) ? parsedSz : 0;

                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(dl))
                        continue;

                    bool isPreferred = name.Contains("Setup", StringComparison.OrdinalIgnoreCase)
                                    || name.Contains("EdgeDock", StringComparison.OrdinalIgnoreCase);

                    if (downloadUrl is null || isPreferred)
                    {
                        downloadUrl = dl;
                        assetName = name;
                        assetSize = sz;
                        if (isPreferred) break;
                    }
                }
            }

            string cleanTag = tag.TrimStart('v', 'V').Trim();
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(3, 7, 0);

            bool hasUpdate = false;
            if (Version.TryParse(cleanTag, out var latest))
            {
                var cur3 = new Version(current.Major, Math.Max(0, current.Minor), Math.Max(0, current.Build));
                var lat3 = new Version(latest.Major, Math.Max(0, latest.Minor), Math.Max(0, latest.Build));
                hasUpdate = lat3 > cur3;
            }

            return new UpdateCheckResult
            {
                Success = true,
                HasUpdate = hasUpdate,
                LatestVersion = string.IsNullOrWhiteSpace(cleanTag) ? tag : cleanTag,
                ReleaseUrl = htmlUrl,
                DownloadUrl = downloadUrl,
                AssetName = assetName,
                AssetSizeBytes = assetSize
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public static async Task<string> DownloadInstallerAsync(
        string downloadUrl,
        string? assetName,
        long fallbackTotalBytes,
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        string safeName = string.IsNullOrWhiteSpace(assetName)
            ? "EdgeDock-Setup-Update.exe"
            : Path.GetFileName(assetName);

        foreach (char c in Path.GetInvalidFileNameChars())
            safeName = safeName.Replace(c, '_');

        string tempDir = Path.Combine(Path.GetTempPath(), "EdgeDock-Updates");
        Directory.CreateDirectory(tempDir);
        string targetPath = Path.Combine(tempDir, safeName);
        string partPath = targetPath + ".part";

        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }

        using var response = await DownloadClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? fallbackTotalBytes;
        long received = 0;

        await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct))
        await using (var localStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            int lastPercent = -1;
            int read;

            while ((read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                await localStream.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                int pct = totalBytes > 0
                    ? (int)Math.Clamp(Math.Round((double)received * 100.0 / totalBytes), 0, 100)
                    : 0;

                if (pct != lastPercent || totalBytes <= 0)
                {
                    lastPercent = pct;
                    progress.Report(new UpdateDownloadProgress(received, totalBytes, pct));
                }
            }
        }

        File.Move(partPath, targetPath, overwrite: true);
        progress.Report(new UpdateDownloadProgress(received, Math.Max(totalBytes, received), 100));
        return targetPath;
    }

    public static bool LaunchInstallerSilently(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            return false;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = "/VERYSILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /NORESTART",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
