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
    public string ErrorMessage { get; init; } = string.Empty;
}

public static class UpdateCheckerService
{
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EdgeDock-UpdateChecker/3.4");
        return c;
    }

    public static async Task<UpdateCheckResult> CheckLatestReleaseAsync()
    {
        try
        {
            string json = await Client.GetStringAsync(
                "https://api.github.com/repos/fedyaevahome-cloud/EdgeDock/releases/latest");

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty) : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl)
                ? (urlEl.GetString() ?? "https://github.com/fedyaevahome-cloud/EdgeDock/releases")
                : "https://github.com/fedyaevahome-cloud/EdgeDock/releases";

            string cleanTag = tag.TrimStart('v', 'V').Trim();
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(3, 4, 0);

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
                ReleaseUrl = htmlUrl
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
}
