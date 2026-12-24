using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace MdModManager.Views.Controls;

// One drawing layer per card. Only the hovered card invalidates its drawing.
public sealed class DemoVisualizer : Control
{
    private static readonly IBrush Track = new ImmutableSolidColorBrush(0x42FFFFFF);
    private static readonly IBrush Fill = new ImmutableSolidColorBrush(0xFFFF88B8);
    private static readonly uint[] Colors = [0xFF8DBC, 0xFFA5D9, 0xD3ACFF, 0xA6BFFF, 0x8FE9FF];
    private static readonly IBrush[] Dim = Palette(0x30);
    private static readonly IBrush[] Body = Palette(0x70);
    private static readonly IBrush[] Peak = Palette(0xCF);
    private static readonly IBrush[][] WeeklyRows = [Palette(0x39), Palette(0x2A), Palette(0x1D), Palette(0x12)];
    private static readonly IBrush[][] WeeklyTips = [Palette(0x5C), Palette(0x45), Palette(0x36), Palette(0x28)];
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
            context.DrawRectangle(Fill, null, bar.WithWidth(w * _progress));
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
        // Interpolate the real bands across the card, with bass in the middle.
        double span = w / 2 - 8;
        int columns = Math.Clamp((int)(span / 9), 3, 40);
        double step = span / columns;
        double size = step * .68;
        int rows = Math.Clamp((int)(h * .84 / step), 2, 24);
        for (int i = 0; i < columns; i++)
        {
            double t = i / (double)(columns - 1);
            double band = t * (levels.Length - 1);
            int left = (int)band;
            float next = levels[Math.Min(left + 1, levels.Length - 1)];
            double level = levels[left] + (next - levels[left]) * (band - left);
            int count = (int)Math.Round(Math.Sqrt(level) * rows);
            int index = (int)Math.Round(t * (Colors.Length - 1));
            double x = (i + .5) * step;
            for (int row = 0; row < count; row++)
            {
                int shade = row * WeeklyRows.Length / rows;
                var brush = (row == count - 1 ? WeeklyTips : WeeklyRows)[shade][index];
                double y = h - 4 - size - row * step;
                context.DrawRectangle(brush, null, new Rect(w / 2 - x - size / 2, y, size, size), 1.4, 1.4);
                context.DrawRectangle(brush, null, new Rect(w / 2 + x - size / 2, y, size, size), 1.4, 1.4);
            }
        }
    }
}
