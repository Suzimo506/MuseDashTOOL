using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace MdModManager.Views.Controls;

// One drawing layer per card. Only the hovered card invalidates its drawing.
public sealed class DemoVisualizer : Control
{
    private static readonly IBrush Track = new ImmutableSolidColorBrush(0x42FFFFFF);
    public static readonly StyledProperty<IBrush?> ProgressBrushProperty =
        AvaloniaProperty.Register<DemoVisualizer, IBrush?>(nameof(ProgressBrush));

    public IBrush? ProgressBrush
    {
        get => GetValue(ProgressBrushProperty);
        set => SetValue(ProgressBrushProperty, value);
    }

    static DemoVisualizer() => AffectsRender<DemoVisualizer>(ProgressBrushProperty);

    private static readonly uint[] Colors = [0xFF8DBC, 0xFFA5D9, 0xD3ACFF, 0xA6BFFF, 0x8FE9FF];
    private static readonly IBrush[] Dim = Palette(0x30);
    private static readonly IBrush[] Body = Palette(0x70);
    private static readonly IBrush[] Peak = Palette(0xCF);
    private static readonly IBrush[][] WeeklyShades = Enumerable.Range(0, 33)
        .Select(i => Palette((uint)(i * 3))).ToArray();
    private static IBrush[] Palette(uint alpha) =>
        Colors.Select(rgb => new ImmutableSolidColorBrush((alpha << 24) | rgb)).ToArray();

    public bool IsWeekly { get; set; }
    public bool IsCompact { get; set; }
    private double _progress;
    private float[]? _levels;

    public DemoVisualizer() => IsHitTestVisible = false;

    internal void DrawProgress(double progress)
    {
        _progress = progress;
        InvalidateVisual();
    }

    internal void DrawLevels(float[] levels)
    {
        _levels = levels;
        InvalidateVisual();
    }

    internal void Clear()
    {
        _progress = 0;
        _levels = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 40 || h < 32) return;
        if (_levels == null)
        {
            if (_progress <= 0) return;
            var bar = new Rect(0, h - 3, w, 3);
            context.DrawRectangle(Track, null, bar);
            context.DrawRectangle(ProgressBrush, null, bar.WithWidth(w * _progress));
            return;
        }

        if (IsWeekly)
        {
            DrawWeeklyBackground(context, w, h, _levels);
            return;
        }

        double radius = Math.Max(0, Math.Min(w - (IsCompact ? 16 : 32), h - (IsCompact ? 60 : 90)) / 2);
        double centerY = h / 2 - (IsCompact ? 20 : 31);
        double span = w / 2 - radius - (IsCompact ? 4 : 10);
        int columns = Math.Clamp((int)(span / (IsCompact ? 5 : 9)), 3, 32);
        double step = Math.Clamp(span / columns, 4, 11);
        double size = step * .68;
        int height = Math.Clamp((int)(radius * .65 / step), 2, 10);
        for (int i = 0; i < columns; i++)
        {
            double t = i / (double)(columns - 1);
            int band = (int)Math.Round(t * (_levels.Length - 1));
            int count = (int)Math.Round(_levels[band] * height);
            int index = (int)Math.Round(t * (Colors.Length - 1));
            double x = radius + (i + .5) * step;
            for (int row = -count; row <= count; row++)
            {
                bool peak = count > 0 && Math.Abs(row) == count;
                var color = (peak ? Peak : count == 0 ? Dim : Body)[index];
                double y = centerY - row * step - size / 2;
                context.DrawRectangle(color, null, new Rect(w / 2 - x - size / 2, y, size, size), 1.4, 1.4);
                context.DrawRectangle(color, null, new Rect(w / 2 + x - size / 2, y, size, size), 1.4, 1.4);
            }
        }
    }

    private static void DrawWeeklyBackground(DrawingContext context, double w, double h, float[] levels)
    {
        // Blend in a little of the whole spectrum so a quiet band doesn't split
        // the background in two. Silence still clears the card completely.
        double energy = 0;
        foreach (float value in levels) energy += value * value;
        if (energy == 0) return;
        double rms = Math.Sqrt(energy / levels.Length);
        int columns = Math.Clamp((int)((w - 16) / 7), 3, 112);
        double step = (w - 16) / columns;
        double size = step * .63;
        double rows = Math.Min(24, (h - 12) * .78 / step);
        for (int i = 0; i < columns; i++)
        {
            double t = i / (double)(columns - 1);
            double band = (1 - t) * (levels.Length - 1);
            int left = (int)band;
            float next = levels[Math.Min(left + 1, levels.Length - 1)];
            double level = levels[left] + (next - levels[left]) * (band - left);
            double edge = Math.Abs(2 * t - 1);
            double height = rows * (.38 * rms + .62 * Math.Sqrt(level)) * (.73 + .27 * edge);
            int index = (int)Math.Round(edge * (Colors.Length - 1));
            double x = 8 + (i + .5) * step - size / 2;
            for (int row = 0; row < height; row++)
            {
                // Keep the strongest color below the metadata. Crossfade the
                // crest between adjacent cells rather than snapping whole rows.
                double y = h - 6 - size - row * step;
                double fade = Math.Clamp((y - h / 2 - 34) / Math.Clamp(h / 2 - 46, 8, 24), 0, 1);
                double depth = height - row;
                double crest = Math.Max(0, 1 - Math.Abs(depth - 1));
                double intensity = (.11 + .49 * fade) * (Math.Min(depth, 1) + .65 * crest);
                int shade = (int)Math.Round(intensity * (WeeklyShades.Length - 1));
                if (shade > 0)
                    context.DrawRectangle(WeeklyShades[shade][index], null, new Rect(x, y, size, size), 1, 1);
            }
        }
    }
}
