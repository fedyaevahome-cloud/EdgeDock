using System.Collections.Generic;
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

public sealed class ShortcutItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public bool IsFolder { get; set; }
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

    public double Opacity { get; set; } = 0.55;
    public int PanelWidth { get; set; } = 330;
    public int IconSize { get; set; } = 32;
    public bool StartWithWindows { get; set; }
    public bool ShowEdgeIndicator { get; set; } = true;
    public bool EnableGlobalHotkey { get; set; } = true;
    public bool ShowSearchBar { get; set; } = true;
    public bool IsPinned { get; set; }
    public int AutoHideDelayMs { get; set; } = 450;
    public int TriggerWidthPx { get; set; } = 5;
    public List<ShortcutGroup> Groups { get; set; } = new();

    public AppConfig Clone()
    {
        var json = JsonSerializer.Serialize(this);
        return JsonSerializer.Deserialize<AppConfig>(json) ?? CreateDefault();
    }

    public static AppConfig CreateDefault() => new()
    {
        Edge = DockEdge.Right,
        Layout = LayoutTheme.Grid,
        ColorMode = ColorMode.SystemTaskbar,
        CustomColorHex = "#202020",
        AccentColorHex = "#60CDFF",
        GlassStyle = GlassStyle.FrostedBlur,
        Opacity = 0.55,
        PanelWidth = 330,
        IconSize = 32,
        StartWithWindows = false,
        ShowEdgeIndicator = true,
        EnableGlobalHotkey = true,
        ShowSearchBar = true,
        IsPinned = false,
        AutoHideDelayMs = 450,
        TriggerWidthPx = 5,
        Groups = new List<ShortcutGroup>
        {
            new()
            {
                Name = "Игры",
                IconKey = "gamepad",
                IsExpanded = true,
                Items = new List<ShortcutItem>()
            },
            new()
            {
                Name = "Работа",
                IconKey = "briefcase",
                IsExpanded = true,
                Items = new List<ShortcutItem>()
            },
            new()
            {
                Name = "Папки",
                IconKey = "folder",
                IsExpanded = true,
                Items = new List<ShortcutItem>
                {
                    new()
                    {
                        Name = "Загрузки",
                        TargetPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads",
                        IsFolder = true,
                        IconKey = "folder"
                    }
                }
            }
        }
    };
}
