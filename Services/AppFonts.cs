using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;
using SkiaSharp;
using System.Diagnostics.CodeAnalysis;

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
                FontFamily = new FontFamily("fonts:mdt#Source Han Sans CN Heavy"),
                UnicodeRange = UnicodeRange.Parse(
                    "U+2E80-2FFF, U+3000-303F, U+3040-30FF, U+3100-312F, " +
                    "U+31A0-31EF, U+3400-4DBF, U+4E00-9FFF, U+F900-FAFF, " +
                    "U+FE10-FE1F, U+FE30-FE4F, U+FF00-FFEF, U+20000-2FA1F, U+30000-323AF")
            }
        ]
    };

    public static void Register() => FontManager.Current.AddFontCollection(new ChineseFonts());

    // Avalonia 11 的 Skia 后端通过托管流逐段读取内嵌 CFF 字形，每个新字都会反复跨托管边界。
    // 原字库不变，仅为内置中文字体创建一份由 Skia 直接读取的内存副本。
    private sealed class ChineseFonts() : EmbeddedFontCollection(
        new Uri("fonts:mdt"), new Uri("avares://MuseDashTOOL/Assets/Fonts"))
    {
        private readonly Lazy<IGlyphTypeface?> _face = new(LoadFace);

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight,
            FontStretch stretch, [NotNullWhen(true)] out IGlyphTypeface? glyphTypeface)
        {
            if (familyName == "Source Han Sans CN Heavy" && _face.Value is { } face)
            {
                glyphTypeface = face;
                return true;
            }
            return base.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
        }

        private static IGlyphTypeface? LoadFace()
        {
            // 11.3 没有公开的 SKTypeface 构造入口。后端变化时回退到标准的嵌入字体。
            SKTypeface? face = null;
            try
            {
                var constructor = typeof(Avalonia.Skia.SkiaPlatform).Assembly
                    .GetType("Avalonia.Skia.GlyphTypefaceImpl")
                    ?.GetConstructor([typeof(SKTypeface), typeof(FontSimulations)]);
                if (constructor == null) return null;
                using var stream = AssetLoader.Open(new Uri("avares://MuseDashTOOL/Assets/Fonts/SourceHanSansCN-Heavy.otf"));
                using var data = SKData.Create(stream);
                face = SKTypeface.FromData(data);
                if (face != null && constructor.Invoke([face, FontSimulations.None]) is IGlyphTypeface result)
                    return result;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            face?.Dispose();
            return null;
        }
    }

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
