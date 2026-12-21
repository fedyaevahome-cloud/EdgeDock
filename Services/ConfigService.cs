using System.IO;
using System.Text.Json;
using EdgeDock.Models;

namespace EdgeDock.Services;

public static class ConfigService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EdgeDock");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                var def = AppConfig.CreateDefault();
                Save(def);
                return def;
            }

            string json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            return Normalize(cfg ?? AppConfig.CreateDefault());
        }
        catch
        {
            return AppConfig.CreateDefault();
        }
    }

    public static void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            string tempPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        catch { }
    }

    public static void ExportTo(AppConfig config, string destinationPath)
    {
        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(destinationPath, json);
    }

    public static AppConfig? ImportFrom(string sourcePath)
    {
        string json = File.ReadAllText(sourcePath);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
        return cfg is null ? null : Normalize(cfg);
    }

    private static AppConfig Normalize(AppConfig cfg)
    {
        cfg.Opacity = Math.Clamp(cfg.Opacity, 0.2, 1.0);
        cfg.PanelWidth = Math.Clamp(cfg.PanelWidth, 240, 520);
        cfg.IconSize = Math.Clamp(cfg.IconSize, 16, 64);
        cfg.AutoHideDelayMs = Math.Clamp(cfg.AutoHideDelayMs, 100, 3000);
        cfg.TriggerWidthPx = Math.Clamp(cfg.TriggerWidthPx, 2, 16);
        cfg.AccentColorHex = string.IsNullOrWhiteSpace(cfg.AccentColorHex) ? "#60CDFF" : cfg.AccentColorHex;
        cfg.Groups ??= new();
        return cfg;
    }
}
