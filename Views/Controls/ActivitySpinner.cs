using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace MdModManager.Views.Controls;

public sealed class ActivitySpinner : Control
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private static readonly Pen Stroke = new(Brushes.White, 2.1, lineCap: PenLineCap.Round);
    private int _tick;

    public ActivitySpinner()
    {
        _timer.Tick += (_, _) => { _tick = (_tick + 1) % 12; InvalidateVisual(); };
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsLoaded) UpdateTimer();
    }

    private void UpdateTimer() => _timer.IsEnabled = IsVisible && SponsorMotion.MotionEnabled;

    public override void Render(DrawingContext context)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Math.Min(center.X, center.Y) - 1.2;
        for (int i = 0; i < 12; i++)
        {
            double angle = (_tick - i) * Math.PI / 6;
            var spoke = new Vector(Math.Cos(angle), Math.Sin(angle)) * radius;
            using (context.PushOpacity(1 - i * 0.075))
                context.DrawLine(Stroke, center + spoke * 0.56, center + spoke);
        }
    }
}
