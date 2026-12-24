using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdgeDock.Models;

public enum DockEdge
{
    Left,
    Right
}

public enum LayoutTheme
{
    Grid,
    List,
    Compact,
    Tiles
}

public enum ColorMode
{
    SystemTaskbar,
    Custom
}

public enum GlassStyle
{
    FrostedBlur,
    Acrylic,
    Mica,
    SimpleAlpha
}

public enum AppLanguage
{
    System,
    Russian,
    English
}

public sealed class ShortcutItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public bool IsFolder { get; set; }
    public bool IsUrl { get; set; }
    public string? CustomIconPath { get; set; }
    public string IconKey { get; set; } = "default";
}

public sealed class ShortcutGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Новая группа";
    public string IconKey { get; set; } = "folder";
    /// <summary>Если задано, содержимое группы синхронизируется с реальной папкой Windows в реальном времени.</summary>
    public string? LinkedFolderPath { get; set; }
    public bool IsExpanded { get; set; } = true;
    public List<ShortcutItem> Items { get; set; } = new();
}

public sealed class DockProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Основной";
    public List<ShortcutGroup> Groups { get; set; } = new();
}

public sealed class AppConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DockEdge Edge { get; set; } = DockEdge.Right;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LayoutTheme Layout { get; set; } = LayoutTheme.Grid;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ColorMode ColorMode { get; set; } = ColorMode.SystemTaskbar;

    public string CustomColorHex { get; set; } = "#202020";
    public string AccentColorHex { get; set; } = "#60CDFF";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public GlassStyle GlassStyle { get; set; } = GlassStyle.FrostedBlur;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppLanguage Language { get; set; } = AppLanguage.System;

    public double Opacity { get; set; } = 0.55;
    public int PanelWidth { get; set; } = 330;
    public int IconSize { get; set; } = 32;
    public bool StartWithWindows { get; set; }
    public bool ShowEdgeIndicator { get; set; } = true;
    public bool EnableGlobalHotkey { get; set; } = true;
    public bool ShowSearchBar { get; set; } = true;
    public bool ShowStatusBar { get; set; } = true;
    public bool ShowDrivesSection { get; set; } = true;
    public bool IgnoreFullscreenApps { get; set; } = true;
    public bool IsPinned { get; set; }
    public int AutoHideDelayMs { get; set; } = 450;
    public int TriggerOpenDelayMs { get; set; } = 120;
    public int TriggerWidthPx { get; set; } = 5;
    public int TriggerHeightPercent { get; set; } = 65;
    public int TriggerOffsetPercent { get; set; } = 50;
    /// <summary>Пусто или "PRIMARY" — основной монитор.</summary>
    public string SelectedMonitorDevice { get; set; } = string.Empty;

    public string ActiveProfileId { get; set; } = string.Empty;
    public List<DockProfile> Profiles { get; set; } = new();
    /// <summary>Зеркало активного профиля для обратной совместимости со старыми версиями config.json.</summary>
    public List<ShortcutGroup> Groups { get; set; } = new();

    public void EnsureProfiles()
    {
        Profiles ??= new();
        Groups ??= new();

        if (Profiles.Count == 0)
        {
            var defaultProfile = new DockProfile
            {
                Id = "default",
                Name = Services.LocalizationService.T("Основной", "Main"),
                Groups = Groups
            };
            Profiles.Add(defaultProfile);
            ActiveProfileId = defaultProfile.Id;
        }

        var active = Profiles.FirstOrDefault(p => p.Id == ActiveProfileId) ?? Profiles[0];
        ActiveProfileId = active.Id;
        active.Groups ??= new();
        Groups = active.Groups;
    }

    public DockProfile GetActiveProfile()
    {
        EnsureProfiles();
        return Profiles.First(p => p.Id == ActiveProfileId);
    }

    public void SwitchProfile(string profileId)
    {
        EnsureProfiles();
        var target = Profiles.FirstOrDefault(p => p.Id == profileId);
        if (target is null) return;
        ActiveProfileId = target.Id;
        target.Groups ??= new();
        Groups = target.Groups;
    }

    public AppConfig Clone()
    {
        var json = JsonSerializer.Serialize(this);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json) ?? CreateDefault();
        cfg.EnsureProfiles();
        return cfg;
    }

    public static AppConfig CreateDefault()
    {
        var groups = new List<ShortcutGroup>
        {
            new()
            {
                Name = Services.LocalizationService.T("Игры", "Games"),
                IconKey = "gamepad",
                IsExpanded = true,
                Items = new List<ShortcutItem>()
            },
            new()
            {
                Name = Services.LocalizationService.T("Работа", "Work"),
                IconKey = "briefcase",
                IsExpanded = true,
                Items = new List<ShortcutItem>()
            },
            new()
            {
                Name = Services.LocalizationService.T("Папки", "Folders"),
                IconKey = "folder",
                IsExpanded = true,
                Items = new List<ShortcutItem>
                {
                    new()
                    {
                        Name = Services.LocalizationService.T("Загрузки", "Downloads"),
                        TargetPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads",
                        IsFolder = true,
                        IconKey = "folder"
                    }
                }
            }
        };

        var cfg = new AppConfig
        {
            Edge = DockEdge.Right,
            Layout = LayoutTheme.Grid,
            ColorMode = ColorMode.SystemTaskbar,
            CustomColorHex = "#202020",
            AccentColorHex = "#60CDFF",
            GlassStyle = GlassStyle.FrostedBlur,
            Language = AppLanguage.System,
            Opacity = 0.55,
            PanelWidth = 330,
            IconSize = 32,
            StartWithWindows = false,
            ShowEdgeIndicator = true,
            EnableGlobalHotkey = true,
            ShowSearchBar = true,
            ShowStatusBar = true,
            ShowDrivesSection = true,
            IgnoreFullscreenApps = true,
            IsPinned = false,
            AutoHideDelayMs = 450,
            TriggerOpenDelayMs = 120,
            TriggerWidthPx = 5,
            TriggerHeightPercent = 65,
            TriggerOffsetPercent = 50,
            SelectedMonitorDevice = string.Empty,
            ActiveProfileId = "default",
            Profiles = new List<DockProfile>
            {
                new() { Id = "default", Name = Services.LocalizationService.T("Основной", "Main"), Groups = groups },
                new() { Id = "dev", Name = "Dev", Groups = new() { new() { Name = Services.LocalizationService.T("Проекты", "Projects"), IconKey = "code", IsExpanded = true } } },
                new() { Id = "gaming", Name = "Gaming", Groups = new() { new() { Name = Services.LocalizationService.T("Лаунчеры", "Launchers"), IconKey = "gamepad", IsExpanded = true } } }
            },
            Groups = groups
        };
        cfg.EnsureProfiles();
        return cfg;
    }
}
