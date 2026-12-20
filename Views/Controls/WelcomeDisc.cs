using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MdModManager.Views.Controls;

// 固定尺寸的唱片底纹随封面一起裁切
public sealed class WelcomeDisc : Control
{
    private static readonly Point Center = new(340, 170);
    private static readonly Pen Groove = new(SolidColorBrush.Parse("#72490337"), 1.35);
    private static readonly Pen Highlight = new(SolidColorBrush.Parse("#2BFFD4EC"), 0.65);
    private static readonly Pen Tick = new(SolidColorBrush.Parse("#75FFBDD7"), 1.25);
    private static readonly Pen MajorTick = new(SolidColorBrush.Parse("#DEFFD1E7"), 1.8);
    private static readonly Pen Rim = new(SolidColorBrush.Parse("#E4FFBBD4"), 1.4);
    private static readonly SolidColorBrush HotPink = SolidColorBrush.Parse("#F57CB0");
    private static readonly SolidColorBrush SoftPink = SolidColorBrush.Parse("#7BEF8CBB");
    private static readonly LinearGradientBrush Vinyl = new()
    {
        StartPoint = new RelativePoint(0.08, 0.18, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.92, 0.82, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#A24379"), 0),
            new GradientStop(Color.Parse("#351933"), 0.16),
            new GradientStop(Color.Parse("#1C1326"), 0.28),
            new GradientStop(Color.Parse("#371C3B"), 0.41),
            new GradientStop(Color.Parse("#A06397"), 0.51),
            new GradientStop(Color.Parse("#48234C"), 0.58),
            new GradientStop(Color.Parse("#1D152A"), 0.74),
            new GradientStop(Color.Parse("#30162B"), 0.88),
            new GradientStop(Color.Parse("#7F305D"), 1)
        }
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        for (var i = 0; i < 100; i++)
        {
            double x = 6 * i;
            var distance = Math.Abs(x - Center.X);
            if (distance < 145) continue;
            var height = (5 + 36 * Math.Pow(Math.Sin(i * 0.17), 2) + 9 * Math.Sin(i * 0.49))
                * (0.4 + 0.6 * Math.Abs(Math.Sin(i * 2.05))) * Math.Min(1, i / 23d);
            height = Math.Max(1.5, height);
            context.DrawRectangle(i % 3 == 0 ? HotPink : SoftPink, null,
                new Rect(x, Center.Y - height, 2.5, height * 2), 1.25, 1.25);
        }
        context.DrawEllipse(Vinyl, Rim, Center, 151, 151);
        for (var radius = 66; radius < 148; radius += 3)
        {
            context.DrawEllipse(null, Groove, Center, radius, radius);
            context.DrawEllipse(null, Highlight, Center, radius + 1, radius + 1);
        }
        for (var i = 0; i < 144; i++)
        {
            var angle = i * Math.PI / 72;
            var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
            var major = i % 6 == 0;
            context.DrawLine(major ? MajorTick : Tick, Center + direction * 159, Center + direction * (major ? 166 : 162));
        }
        context.DrawEllipse(HotPink, Rim, Center, 60, 60);
        context.DrawEllipse(null, Tick, Center, 64, 64);
    }
}
