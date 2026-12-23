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
    private static readonly string BackupPath = Path.Combine(ConfigDir, "config.json.bak");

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
            try
            {
                if (File.Exists(BackupPath))
                {
                    string bakJson = File.ReadAllText(BackupPath);
                    var bakCfg = JsonSerializer.Deserialize<AppConfig>(bakJson, JsonOptions);
                    if (bakCfg is not null) return Normalize(bakCfg);
                }
            }
            catch { }

            return AppConfig.CreateDefault();
        }
    }

    public static void Save(AppConfig config)
    {
        try
        {
            config.EnsureProfiles();
            Directory.CreateDirectory(ConfigDir);
            if (File.Exists(ConfigPath))
            {
                try { File.Copy(ConfigPath, BackupPath, overwrite: true); } catch { }
            }

            string tempPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        catch { }
    }

    public static void ExportTo(AppConfig config, string destinationPath)
    {
        config.EnsureProfiles();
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
        cfg.TriggerOpenDelayMs = Math.Clamp(cfg.TriggerOpenDelayMs, 0, 1000);
        cfg.TriggerWidthPx = Math.Clamp(cfg.TriggerWidthPx, 2, 16);
        cfg.TriggerHeightPercent = Math.Clamp(cfg.TriggerHeightPercent, 20, 100);
        cfg.TriggerOffsetPercent = Math.Clamp(cfg.TriggerOffsetPercent, 0, 100);
        cfg.AccentColorHex = string.IsNullOrWhiteSpace(cfg.AccentColorHex) ? "#60CDFF" : cfg.AccentColorHex;
        cfg.SelectedMonitorDevice ??= string.Empty;
        cfg.EnsureProfiles();
        return cfg;
    }
}
