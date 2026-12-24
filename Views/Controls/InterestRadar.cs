using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MdModManager.ViewModels;

namespace MdModManager.Views.Controls;

public sealed class InterestLabels : Panel
{
    protected override Size ArrangeOverride(Size size)
    {
        var center = new Point(size.Width / 2, size.Height / 2);
        var radius = InterestRadar.Radius(size);
        for (int i = 0; i < Children.Count; i++)
        {
            var label = Children[i].DesiredSize;
            var dir = InterestRadar.Directions[i];
            var edge = center + dir * radius;
            double x = edge.X - label.Width / 2 + Math.Round(dir.X) * (label.Width / 2 + 9);
            double y = edge.Y - label.Height / 2 + dir.Y * (label.Height / 2 + 7);
            Children[i].Arrange(new Rect(x, y, label.Width, label.Height));
        }
        return size;
    }
}

public sealed class InterestRadar : Control
{
    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<InterestRadar, IBrush?>(nameof(Accent));
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    internal static readonly Vector[] Directions = Enumerable.Range(0, 6)
        .Select(i => new Vector(Math.Sin(i * Math.PI / 3), -Math.Cos(i * Math.PI / 3))).ToArray();
    public static readonly StyledProperty<PerformanceAxis[]?> AxesProperty =
        AvaloniaProperty.Register<InterestRadar, PerformanceAxis[]?>(nameof(Axes));
    public PerformanceAxis[]? Axes { get => GetValue(AxesProperty); set => SetValue(AxesProperty, value); }

    static InterestRadar() => AffectsRender<InterestRadar>(AccentProperty, AxesProperty);

    private double _progress = 1;
    private int _revision;

    public InterestRadar()
    {
        AttachedToVisualTree += (_, _) => Expand();
        DetachedFromVisualTree += (_, _) => _revision++;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AxesProperty) Expand();
    }

    private void Expand()
    {
        var revision = ++_revision;
        if (Axes?.Any(a => a.Ratio.HasValue) != true || TopLevel.GetTopLevel(this) is not { } root) return;
        _progress = 0;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        void Tick(TimeSpan _)
        {
            if (revision != _revision) return;
            var t = Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds / 550);
            _progress = 1 - Math.Pow(1 - t, 3);
            InvalidateVisual();
            if (t < 1) root.RequestAnimationFrame(Tick);
        }
        root.RequestAnimationFrame(Tick);
    }

    internal static double Radius(Size size)
    {
        var margin = Services.I18nService.Instance.CurrentLanguage == "zh-CN" ? 77 : 106;
        return Math.Max(1, Math.Min(size.Height / 2 - 55, (size.Width / 2 - margin) / Math.Cos(Math.PI / 6)));
    }

    private static StreamGeometry Polygon(Func<int, Point> point)
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        path.BeginFigure(point(0), true);
        for (int i = 1; i < 6; i++) path.LineTo(point(i));
        path.EndFigure(true);
        return shape;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Accent == null) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Radius(Bounds.Size);
        var line = new Pen(Accent, 1);
        using (context.PushOpacity(0.24))
        {
            for (int r = 1; r <= 5; r++)
                context.DrawGeometry(null, line, Polygon(i => center + Directions[i] * (radius * r / 5)));
            foreach (var dir in Directions) context.DrawLine(line, center, center + dir * radius);
        }

        if (Axes is not { Length: 6 } axes) return;
        Point Vertex(int i) => center + Directions[i] * (radius * _progress * Math.Clamp(axes[i].Ratio ?? 0, 0, 1));
        var stroke = new Pen(Accent, 2.5);
        var complete = axes.All(a => a.Ratio.HasValue);
        if (complete)
        {
            var shape = Polygon(Vertex);
            using (context.PushOpacity(0.22)) context.DrawGeometry(Accent, null, shape);
            context.DrawGeometry(null, stroke, shape);
        }
        for (int i = 0; i < 6; i++)
        {
            if (!axes[i].Ratio.HasValue) continue;
            if (!complete) context.DrawLine(stroke, center, Vertex(i));
            context.DrawEllipse(Brushes.White, stroke, Vertex(i), 4, 4);
        }
    }
}
