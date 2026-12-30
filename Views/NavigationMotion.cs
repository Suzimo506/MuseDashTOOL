using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace MdModManager.Views;

internal static class NavigationMotion
{
    private static readonly CubicEaseOut Ease = new();

    internal static void Track(StackPanel tabs)
    {
        Control? previous = null;
        foreach (var tab in tabs.Children.OfType<Button>())
        {
            Border? highlight = null;
            tab.TemplateApplied += (_, args) => highlight = args.NameScope.Find<Border>("Highlight");
            tab.Classes.CollectionChanged += (_, change) =>
            {
                if (change.NewItems?.Contains("active") != true) return;
                var from = previous;
                previous = tab;
                if (from == null || !from.IsVisible || !tab.IsLoaded || !SponsorMotion.MotionEnabled) return;

                // Keep the travel local to the new tab, even when skipping several sections.
                int direction = Math.Sign(from.Bounds.X - tab.Bounds.X);
                if (direction != 0 && highlight != null)
                    Slide(highlight, direction);
            };
        }
    }

    internal static void Prime(Control empty) => Slide(empty, 1);

    private static void Slide(Control highlight, int direction) =>
        Enter(highlight, 14 * direction, 0, .72f, 180);

    internal static void EnterPage(Control page) => Enter(page, 0, 8, .48f, 230);

    internal static void ShiftContent(Control layout, double delta)
    {
        if (ElementComposition.GetElementVisual(layout) is not { } visual) return;
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        move.Duration = TimeSpan.FromMilliseconds(200);
        move.InsertKeyFrame(0, new Vector3D(layout.Bounds.X + Math.Clamp(delta, -24, 24), layout.Bounds.Y, 0));
        move.InsertKeyFrame(1, new Vector3D(layout.Bounds.X, layout.Bounds.Y, 0), Ease);
        visual.StartAnimation(nameof(visual.Offset), move);
    }

    private static void Enter(Control target, double dx, double dy, float opacity, int milliseconds)
    {
        if (ElementComposition.GetElementVisual(target) is not { } visual) return;
        var end = new Vector3D(target.Bounds.X, target.Bounds.Y, 0);
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        move.Duration = TimeSpan.FromMilliseconds(milliseconds);
        move.InsertKeyFrame(0, new Vector3D(end.X + dx, end.Y + dy, 0));
        move.InsertKeyFrame(1, end, Ease);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = move.Duration;
        fade.InsertKeyFrame(0, opacity);
        fade.InsertKeyFrame(1, 1, Ease);
        visual.StartAnimation(nameof(visual.Offset), move);
        visual.StartAnimation(nameof(visual.Opacity), fade);
    }
}
