using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MdModManager.Views.Controls;

// 未下载封面时，按曲包名生成稳定的唱片配色和声波。
public sealed class AlbumSleeve : Control
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<AlbumSleeve, string>(nameof(Title), string.Empty);

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    static AlbumSleeve() => AffectsRender<AlbumSleeve>(TitleProperty);

    private static readonly (string Base, string Accent)[] Palette =
    [
        ("#5E264B", "#FF96C6"), ("#3F356C", "#B8A2FF"), ("#633A43", "#FFB49B"),
        ("#294D62", "#91DAF1"), ("#512F63", "#EA9AFF"), ("#304D51", "#8ADCBD")
    ];

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        uint seed = 17;
        foreach (var c in Title) seed = unchecked(seed * 31 + c);
        var colors = Palette[seed % Palette.Length];
        var accent = SolidColorBrush.Parse(colors.Accent);
        var size = Bounds.Height;
        var center = new Point(Bounds.Width * 0.76, size * 0.57);
        var groove = new Pen(SolidColorBrush.Parse("#36FFFFFF"), 0.8);
        context.FillRectangle(SolidColorBrush.Parse(colors.Base), new Rect(Bounds.Size));
        for (int x = 5; x < Bounds.Width; x += 5)
        {
            seed = unchecked(seed * 1664525 + 1013904223);
            var bar = size * (0.08 + 0.42 * (seed % 100) / 100);
            context.DrawRectangle(accent, null, new Rect(x, (size - bar) / 2, 2, bar), 1, 1);
        }
        context.DrawEllipse(SolidColorBrush.Parse("#EF1A1526"), new Pen(accent, 1), center, size * 0.65, size * 0.65);
        for (double r = size * 0.27; r < size * 0.65; r += 4)
            context.DrawEllipse(null, groove, center, r, r);
        context.DrawEllipse(accent, null, center, size * 0.23, size * 0.23);
        context.DrawEllipse(SolidColorBrush.Parse("#291D31"), null, center, size * 0.045, size * 0.045);
    }
}
