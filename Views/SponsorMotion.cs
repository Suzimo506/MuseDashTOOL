using System;
using System.Runtime.InteropServices;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace MdModManager.Views;

internal static class SponsorMotion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);

    internal static bool MotionEnabled => !OperatingSystem.IsWindows() ||
        !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    public static void Highlight(Button button)
    {
        Style? accent = null;
        void ApplyPalette()
        {
            if (accent != null)
                button.Styles.Remove(accent);

            string[] colors = button.ActualThemeVariant == ThemeVariant.Light
                ? ["#B7195C", "#A63D16", "#00716D", "#6042AB"]
                : ["#FF76AF", "#FFBE78", "#62E6D0", "#C5A1FF"];
            button.Foreground = SolidColorBrush.Parse(colors[0]);
            if (!MotionEnabled) return;

            var cycle = new Animation
            {
                Duration = TimeSpan.FromSeconds(7),
                IterationCount = IterationCount.Infinite
            };
            for (var i = 0; i <= colors.Length; i++)
            {
                cycle.Children.Add(new KeyFrame
                {
                    Cue = new Cue((double)i / colors.Length),
                    Setters = { new Setter(Button.ForegroundProperty, SolidColorBrush.Parse(colors[i % colors.Length])) }
                });
            }
            accent = new Style(selector => selector.OfType<Button>()) { Animations = { cycle } };
            button.Styles.Add(accent);
        }

        button.ActualThemeVariantChanged += (_, _) => ApplyPalette();
        ApplyPalette();
    }

    public static void DropBanner(Button button, int delayMs, string middleColor, string endColor)
    {
        if (!MotionEnabled) return;
        var drop = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(620),
            Delay = TimeSpan.FromMilliseconds(delayMs),
            Easing = new QuinticEaseOut(),
            FillMode = FillMode.Backward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.YProperty, -160d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.YProperty, 0d) } }
            }
        };
        var colors = new Animation
        {
            Duration = TimeSpan.FromSeconds(5),
            PlaybackDirection = PlaybackDirection.Alternate,
            IterationCount = IterationCount.Infinite,
            Easing = new SineEaseInOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Button.BackgroundProperty, button.Background) } },
                new KeyFrame { Cue = new Cue(0.5), Setters = { new Setter(Button.BackgroundProperty, SolidColorBrush.Parse(middleColor)) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Button.BackgroundProperty, SolidColorBrush.Parse(endColor)) } }
            }
        };
        button.Styles.Add(new Style(selector => selector.OfType<Button>()) { Animations = { drop, colors } });
    }
}
