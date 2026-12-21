using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace EdgeDock.Services;

public sealed class InstalledAppInfo
{
    public string Name { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
}

public static class InstalledAppsService
{
    public static Task<List<InstalledAppInfo>> ScanAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var results = new Dictionary<string, InstalledAppInfo>(StringComparer.OrdinalIgnoreCase);

            // 1. Ярлыки меню «Пуск» (самый точный источник запускаемых приложений)
            string[] startDirs =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            };

            foreach (string dir in startDirs)
            {
                if (ct.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

                try
                {
                    foreach (string lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                    {
                        if (ct.IsCancellationRequested) break;

                        string name = Path.GetFileNameWithoutExtension(lnk);
                        if (IsNoiseShortcut(name)) continue;

                        if (!results.ContainsKey(name))
                        {
                            results[name] = new InstalledAppInfo
                            {
                                Name = name,
                                TargetPath = lnk,
                                Source = "Меню Пуск"
                            };
                        }
                    }
                }
                catch { }
            }

            // 2. Реестр установленных программ (дополняем тем, чего нет в меню Пуск)
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);
            ScanUninstallKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);

            return results.Values
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }, ct);
    }

    private static void ScanUninstallKey(RegistryKey root, string subPath, Dictionary<string, InstalledAppInfo> results, CancellationToken ct)
    {
        try
        {
            using var key = root.OpenSubKey(subPath);
            if (key is null) return;

            foreach (string subName in key.GetSubKeyNames())
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    using var appKey = key.OpenSubKey(subName);
                    if (appKey is null) continue;

                    string? displayName = appKey.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName) || IsNoiseShortcut(displayName)) continue;
                    if (results.ContainsKey(displayName)) continue;

                    string? exePath = TryExtractExecutable(appKey);
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) continue;

                    results[displayName] = new InstalledAppInfo
                    {
                        Name = displayName.Trim(),
                        TargetPath = exePath,
                        Source = "Установлено"
                    };
                }
                catch { }
            }
        }
        catch { }
    }

    private static string? TryExtractExecutable(RegistryKey appKey)
    {
        if (appKey.GetValue("DisplayIcon") is string iconVal && !string.IsNullOrWhiteSpace(iconVal))
        {
            string cleaned = iconVal.Trim().Trim('"');
            int commaIdx = cleaned.IndexOf(',');
            if (commaIdx > 0) cleaned = cleaned[..commaIdx].Trim().Trim('"');
            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cleaned))
                return cleaned;
        }
        return null;
    }

    private static bool IsNoiseShortcut(string name)
    {
        string lower = name.ToLowerInvariant();
        return lower.Contains("uninstall") ||
               lower.Contains("удалить") ||
               lower.Contains("деинсталл") ||
               lower.Contains("readme") ||
               lower.Contains("справка") ||
               lower.Contains("documentation");
    }
}
