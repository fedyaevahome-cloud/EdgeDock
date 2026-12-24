using System.Globalization;
using EdgeDock.Models;

namespace EdgeDock.Services;

/// <summary>
/// Лёгкая встроенная локализация без внешних библиотек и файлов ресурсов.
/// Поддерживает русский (ru) и английский (en), по умолчанию определяется по языку Windows.
/// </summary>
public static class LocalizationService
{
    public static string CurrentCode { get; private set; } = DetectSystemLanguageCode();

    public static bool IsRussian => string.Equals(CurrentCode, "ru", StringComparison.OrdinalIgnoreCase);

    public static string DetectSystemLanguageCode()
    {
        try
        {
            string twoLetter = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return string.Equals(twoLetter, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
        }
        catch
        {
            return "en";
        }
    }

    public static void Apply(AppLanguage language)
    {
        CurrentCode = language switch
        {
            AppLanguage.Russian => "ru",
            AppLanguage.English => "en",
            _ => DetectSystemLanguageCode()
        };
    }

    public static string T(string ru, string en) => IsRussian ? ru : en;

    public static string F(string ruFormat, string enFormat, params object[] args)
        => string.Format(IsRussian ? ruFormat : enFormat, args);
}
