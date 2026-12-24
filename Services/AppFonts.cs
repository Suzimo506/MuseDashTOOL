using Avalonia.Media;

namespace MdModManager.Services;

internal static class AppFonts
{
    public static string DefaultLabel => I18nService.Instance.CurrentLanguage == "en-US"
        ? "MDT (Default)" : "MDT（默认）";

    public static FontManagerOptions CreateOptions() => new()
    {
        DefaultFamilyName = "avares://MuseDashTOOL/Assets/Fonts#Nunito Sans",
        FontFallbacks =
        [
            new FontFallback
            {
                FontFamily = new FontFamily("avares://MuseDashTOOL/Assets/Fonts#Source Han Sans CN Heavy"),
                UnicodeRange = UnicodeRange.Parse(
                    "U+2E80-2FFF, U+3000-303F, U+3040-30FF, U+3100-312F, " +
                    "U+31A0-31EF, U+3400-4DBF, U+4E00-9FFF, U+F900-FAFF, " +
                    "U+FE10-FE1F, U+FE30-FE4F, U+FF00-FFEF, U+20000-2FA1F, U+30000-323AF")
            }
        ]
    };

    public static FontFamily Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == DefaultLabel || name is "（默认字体）" or "默认(系统字体)")
            return FontFamily.Default;

        try
        {
            return FontFamily.Parse(name);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"无法加载字体: {ex.Message}");
            return FontFamily.Default;
        }
    }
}
