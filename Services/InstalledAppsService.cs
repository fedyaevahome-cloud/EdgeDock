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
    public string Category { get; init; } = "Программы";
}

public static class InstalledAppsService
{
    private static readonly string[] IgnoredFolderKeywords =
    {
        "administrative tools", "администрирование",
        "accessibility", "специальные возможности",
        "maintenance", "обслуживание",
        "system tools", "служебные",
        "windows accessories", "стандартные",
        "startup", "автозагрузка",
        "visual studio", "windows kits", "sdk"
    };

    private static readonly string[] NoiseNameKeywords =
    {
        "uninstall", "удалить", "деинсталл", "readme", "справка", "help", "documentation", "документация",
        "manual", "руководство", "release notes", "license", "лицензия", "changelog",
        "visual c++", "redistributable", "runtime", "webview2", "directx", "physx", "vulkan",
        "updater", "auto-update", "update service", "crash reporter", "bug report",
        "odbc", "iscsi", "component services", "event viewer", "task scheduler", "registry editor",
        "resource monitor", "performance monitor", "disk cleanup", "defragment", "recovery drive",
        "steps recorder", "character map", "narrator", "magnifier", "on-screen keyboard",
        "экранная клавиатура", "экранная лупа", "экранный диктор", "таблица символов",
        "очистка диска", "дефрагментация", "восстановление", "планировщик заданий",
        "монитор ресурсов", "системный монитор", "просмотр событий", "редактор реестра",
        "служба", "установщик", "инсталлятор", "драйвер", "driver", "sdk", "debug", "diagnostic",
        "python 3.", "module docs", "command prompt", "командная строка", "powershell ise",
        "windows fax", "xps viewer", "math input", "speech recognition", "wordpad"
    };

    public static Task<List<InstalledAppInfo>> ScanAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var results = new Dictionary<string, InstalledAppInfo>(StringComparer.OrdinalIgnoreCase);

            // 1. Ярлыки меню «Пуск» (приоритетный источник пользовательских программ)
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

                        string relDir = Path.GetDirectoryName(lnk) ?? string.Empty;
                        if (IsIgnoredFolder(relDir)) continue;

                        string name = Path.GetFileNameWithoutExtension(lnk).Trim();
                        if (string.IsNullOrWhiteSpace(name) || IsNoiseShortcut(name)) continue;

                        if (!results.ContainsKey(name))
                        {
                            results[name] = new InstalledAppInfo
                            {
                                Name = name,
                                TargetPath = lnk,
                                Category = DetectCategory(name, relDir)
                            };
                        }
                    }
                }
                catch { }
            }

            // 2. Реестр установленных программ (дополняем только чистые пользовательские приложения)
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);
            ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);
            ScanUninstallKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", results, ct);

            return results.Values
                .OrderBy(a => a.Category, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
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

                    // Пропускаем системные компоненты
                    if (appKey.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (!string.IsNullOrWhiteSpace(appKey.GetValue("ParentKeyName") as string)) continue;

                    string? displayName = appKey.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    displayName = displayName.Trim();
                    if (IsNoiseShortcut(displayName)) continue;
                    if (results.ContainsKey(displayName)) continue;

                    string? exePath = TryExtractExecutable(appKey);
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) continue;

                    results[displayName] = new InstalledAppInfo
                    {
                        Name = displayName,
                        TargetPath = exePath,
                        Category = DetectCategory(displayName, exePath)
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

    private static bool IsIgnoredFolder(string folderPath)
    {
        string lower = folderPath.ToLowerInvariant();
        return IgnoredFolderKeywords.Any(k => lower.Contains(k));
    }

    private static bool IsNoiseShortcut(string name)
    {
        string lower = name.ToLowerInvariant();
        return NoiseNameKeywords.Any(k => lower.Contains(k));
    }

    private static string DetectCategory(string name, string hint)
    {
        string s = (name + " " + hint).ToLowerInvariant();

        if (s.Contains("steam") || s.Contains("epic") || s.Contains("gog") || s.Contains("ubisoft") ||
            s.Contains("battle.net") || s.Contains("ea ") || s.Contains("game") || s.Contains("игр") ||
            s.Contains("riot") || s.Contains("minecraft") || s.Contains("xbox"))
            return LocalizationService.T("Игры", "Games");

        if (s.Contains("chrome") || s.Contains("firefox") || s.Contains("edge") || s.Contains("opera") ||
            s.Contains("brave") || s.Contains("yandex") || s.Contains("vivaldi") || s.Contains("browser") ||
            s.Contains("telegram") || s.Contains("discord") || s.Contains("whatsapp") || s.Contains("slack") ||
            s.Contains("zoom") || s.Contains("skype") || s.Contains("teams"))
            return LocalizationService.T("Сеть и общение", "Web & Chat");

        if (s.Contains("vlc") || s.Contains("spotify") || s.Contains("music") || s.Contains("obs") ||
            s.Contains("player") || s.Contains("video") || s.Contains("audio") || s.Contains("photoshop") ||
            s.Contains("blender") || s.Contains("gimp") || s.Contains("figma") || s.Contains("premiere") ||
            s.Contains("capcut") || s.Contains("audacity"))
            return LocalizationService.T("Медиа и дизайн", "Media & Design");

        if (s.Contains("code") || s.Contains("git") || s.Contains("docker") || s.Contains("rider") ||
            s.Contains("pycharm") || s.Contains("intellij") || s.Contains("postman") || s.Contains("notepad++") ||
            s.Contains("sublime") || s.Contains("terminal") || s.Contains("putty") || s.Contains("winscp"))
            return LocalizationService.T("Разработка", "Development");

        if (s.Contains("word") || s.Contains("excel") || s.Contains("powerpoint") || s.Contains("outlook") ||
            s.Contains("onenote") || s.Contains("libreoffice") || s.Contains("notion") || s.Contains("obsidian") ||
            s.Contains("adobe acrobat") || s.Contains("foxit") || s.Contains("pdf"))
            return LocalizationService.T("Офис", "Office");

        return LocalizationService.T("Программы", "Apps");
    }
}
