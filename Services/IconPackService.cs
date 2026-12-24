using System.Collections.Generic;
using System.Windows.Media;

namespace EdgeDock.Services;

public static class IconPackService
{
    public sealed record IconOption(string Key, string Label, string PathData);

    private static readonly List<IconOption> Icons = new()
    {
        new("folder", "Папка", "M2,6 C2,4.9 2.9,4 4,4 L9,4 L11,6 L20,6 C21.1,6 22,6.9 22,8 L22,18 C22,19.1 21.1,20 20,20 L4,20 C2.9,20 2,19.1 2,18 Z"),
        new("gamepad", "Игры", "M6,8 L18,8 C20.2,8 22,9.8 22,12 L22,15 C22,17.2 20.2,19 18,19 C16.6,19 15.3,18.2 14.6,17 L9.4,17 C8.7,18.2 7.4,19 6,19 C3.8,19 2,17.2 2,15 L2,12 C2,9.8 3.8,8 6,8 Z M7,11 L7,15 M5,13 L9,13 M16,12 A1,1 0 1 0 16,14 A1,1 0 1 0 16,12 M18.5,10.5 A1,1 0 1 0 18.5,12.5 A1,1 0 1 0 18.5,10.5"),
        new("briefcase", "Работа", "M8,6 L8,5 C8,3.9 8.9,3 10,3 L14,3 C15.1,3 16,3.9 16,5 L16,6 L20,6 C21.1,6 22,6.9 22,8 L22,18 C22,19.1 21.1,20 20,20 L4,20 C2.9,20 2,19.1 2,18 L2,8 C2,6.9 2.9,6 4,6 Z M10,6 L14,6 L14,5 L10,5 Z"),
        new("code", "Код", "M8,7 L3,12 L8,17 M16,7 L21,12 L16,17 M13.5,5 L10.5,19"),
        new("media", "Медиа", "M4,6 C4,4.9 4.9,4 6,4 L18,4 C19.1,4 20,4.9 20,6 L20,18 C20,19.1 19.1,20 18,20 L6,20 C4.9,20 4,19.1 4,18 Z M10,9 L16,12 L10,15 Z"),
        new("music", "Музыка", "M9,18 L9,6 L20,4 L20,16 M9,18 C9,19.7 7.7,21 6,21 C4.3,21 3,19.7 3,18 C3,16.3 4.3,15 6,15 C7.7,15 9,16.3 9,18 Z M20,16 C20,17.7 18.7,19 17,19 C15.3,19 14,17.7 14,16 C14,14.3 15.3,13 17,13 C18.7,13 20,14.3 20,16 Z"),
        new("globe", "Интернет", "M12,2 C17.5,2 22,6.5 22,12 C22,17.5 17.5,22 12,22 C6.5,22 2,17.5 2,12 C2,6.5 6.5,2 12,2 Z M2,12 L22,12 M12,2 C14.5,5 16,8.4 16,12 C16,15.6 14.5,19 12,22 C9.5,19 8,15.6 8,12 C8,8.4 9.5,5 12,2 Z"),
        new("tools", "Утилиты", "M14.7,6.3 C16.3,4.7 18.8,4.6 20.5,5.9 L17.3,9.1 L14.9,6.7 Z M4,18 L12.5,9.5 L14.5,11.5 L6,20 L4,20 Z"),
        new("terminal", "Терминал", "M4,5 L20,5 C21.1,5 22,5.9 22,7 L22,17 C22,18.1 21.1,19 20,19 L4,19 C2.9,19 2,18.1 2,17 L2,7 C2,5.9 2.9,5 4,5 Z M6,9 L10,12 L6,15 M11,15 L17,15"),
        new("star", "Избранное", "M12,2 L15.1,8.3 L22,9.3 L17,14.1 L18.2,21 L12,17.8 L5.8,21 L7,14.1 L2,9.3 L8.9,8.3 Z"),
        new("shield", "Защита", "M12,2 L20,5 L20,11 C20,16.5 16.6,20.7 12,22 C7.4,20.7 4,16.5 4,11 L4,5 Z"),
        new("rocket", "Быстро", "M12,2 C15,5 17,9 17,14 L12,18 L7,14 C7,9 9,5 12,2 Z M12,8 A1.5,1.5 0 1 0 12,11 A1.5,1.5 0 1 0 12,8"),
        new("camera", "Фото", "M4,8 L7,8 L9,5 L15,5 L17,8 L20,8 C21.1,8 22,8.9 22,10 L22,18 C22,19.1 21.1,20 20,20 L4,20 C2.9,20 2,19.1 2,18 L2,10 C2,8.9 2.9,8 4,8 Z M12,10.5 A3.5,3.5 0 1 0 12,17.5 A3.5,3.5 0 1 0 12,10.5"),
        new("chat", "Общение", "M4,4 L20,4 C21.1,4 22,4.9 22,6 L22,15 C22,16.1 21.1,17 20,17 L8,17 L3,21 L3,6 C3,4.9 3.4,4 4,4 Z"),
        new("palette", "Дизайн", "M12,2 C17.5,2 22,6 22,10.5 C22,13.5 19.8,15 17.5,15 L15.5,15 C14.7,15 14,15.7 14,16.5 C14,17.2 14.3,17.8 14.6,18.3 C15,18.9 14.7,19.8 14,20.2 C13.3,20.7 12.6,21 12,21 C6.5,21 2,16.8 2,11.5 C2,6.2 6.5,2 12,2 Z"),
        new("book", "Чтение", "M4,4 C7,4 10,5 12,6.5 C14,5 17,4 20,4 L20,19 C17,19 14,20 12,21.5 C10,20 7,19 4,19 Z M12,6.5 L12,21.5")
    };

    private static readonly Dictionary<string, Geometry> GeometryCache = new();

    public static IReadOnlyList<IconOption> All => Icons;

    public static string GetLocalizedLabel(string key) => key.ToLowerInvariant() switch
    {
        "folder" => LocalizationService.T("Папка", "Folder"),
        "gamepad" => LocalizationService.T("Игры", "Games"),
        "briefcase" => LocalizationService.T("Работа", "Work"),
        "code" => LocalizationService.T("Код", "Code"),
        "media" => LocalizationService.T("Медиа", "Media"),
        "music" => LocalizationService.T("Музыка", "Music"),
        "globe" => LocalizationService.T("Интернет", "Web"),
        "tools" => LocalizationService.T("Утилиты", "Tools"),
        "terminal" => LocalizationService.T("Терминал", "Terminal"),
        "star" => LocalizationService.T("Избранное", "Favorites"),
        "shield" => LocalizationService.T("Защита", "Security"),
        "rocket" => LocalizationService.T("Быстро", "Quick"),
        "camera" => LocalizationService.T("Фото", "Photo"),
        "chat" => LocalizationService.T("Общение", "Chat"),
        "palette" => LocalizationService.T("Дизайн", "Design"),
        "book" => LocalizationService.T("Чтение", "Reading"),
        _ => key
    };

    public static Geometry GetGeometry(string? key)
    {
        string safeKey = string.IsNullOrWhiteSpace(key) ? "folder" : key;
        if (GeometryCache.TryGetValue(safeKey, out var cached))
            return cached;

        var opt = Icons.Find(i => string.Equals(i.Key, safeKey, StringComparison.OrdinalIgnoreCase)) ?? Icons[0];
        var geom = Geometry.Parse(opt.PathData);
        geom.Freeze();
        GeometryCache[safeKey] = geom;
        return geom;
    }
}
