using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MdModManager.ViewModels;

namespace MdModManager.Views.Controls;

public sealed class CacheUsageBar : Control
{
    public static readonly StyledProperty<CacheRow[]> RowsProperty =
        AvaloniaProperty.Register<CacheUsageBar, CacheRow[]>(nameof(Rows), []);
    public CacheRow[] Rows { get => GetValue(RowsProperty); set => SetValue(RowsProperty, value); }

    static CacheUsageBar() => AffectsRender<CacheUsageBar>(RowsProperty);

    public override void Render(DrawingContext context)
    {
        var total = Rows.Sum(r => r.Bytes);
        if (total == 0) return;
        double left = 0;
        foreach (var row in Rows)
        {
            var width = Bounds.Width * row.Bytes / total;
            if (width > 0) context.FillRectangle(row.Marker, new Rect(left, 0, width, Bounds.Height));
            left += width;
        }
    }
}
