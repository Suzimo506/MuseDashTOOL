using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace MdModManager.Views;

public partial class TimingZoneView : UserControl
{
    public TimingZoneView() => InitializeComponent();

    private static Animation Turn(double from, double to, Easing easing) => new()
    {
        Duration = TimeSpan.FromMilliseconds(145),
        Easing = easing,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ScaleTransform.ScaleXProperty, from) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ScaleTransform.ScaleXProperty, to) } }
        }
    };

    private async void OnFlipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: Panel { Children: [Grid front, Grid back] } } button ||
            button.FindAncestorOfType<Border>() is not { Parent: Border surface } card ||
            card.Classes.Contains("Turning")) return;
        e.Handled = true;
        card.Classes.Add("Turning");
        var animate = SponsorMotion.MotionEnabled;
        try
        {
            if (animate) await Turn(1, 0.03, new CubicEaseIn()).RunAsync(surface);
            back.IsVisible = !back.IsVisible;
            // 保留正面布局，避免翻面改变行高。底部操作区始终可用。
            front.Opacity = back.IsVisible ? 0 : 1;
            front.IsHitTestVisible = !back.IsVisible;
            if (animate) await Turn(0.03, 1, new CubicEaseOut()).RunAsync(surface);
        }
        finally { card.Classes.Remove("Turning"); }
    }
}
