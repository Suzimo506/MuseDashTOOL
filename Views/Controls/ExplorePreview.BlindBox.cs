using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public partial class ExplorePreview
{
    private bool _drawing;

    private async void DrawBlindBox(object? sender, RoutedEventArgs e)
    {
        if (_drawing || _load == null) return;
        _drawing = true;
        var token = _load.Token;
        var previous = BoxResult.DataContext as ExploreEntry;
        var restoreFocus = sender is Button { IsKeyboardFocusWithin: true };
        CancelHover();
        BlindBoxButton.IsEnabled = BoxAgain.IsEnabled = BoxResult.IsEnabled = false;
        BoxResult.IsHitTestVisible = false;
        BoxError.IsVisible = false;
        try
        {
            var chart = await TimingZoneService.DrawBlindBoxAsync(previous?.Chart.Id, token);
            token.ThrowIfCancellationRequested();
            if (chart == null)
            {
                BoxError.IsVisible = true;
                return;
            }

            BoxResult.DataContext = new ExploreEntry(chart);
            BlindBoxButton.IsVisible = false;
            BlindBox.IsVisible = true;
            if (SponsorMotion.MotionEnabled)
                await RollCoversAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RuntimeLog.Write("BlindBox", ex.GetType().Name);
            BoxError.IsVisible = true;
        }
        finally
        {
            Reel.Opacity = 1;
            ReelCovers.Clear();
            BoxResult.IsHitTestVisible = true;
            BoxInfo.IsVisible = BoxAgain.IsVisible = true;
            BlindBoxButton.IsEnabled = BoxAgain.IsEnabled = BoxResult.IsEnabled = true;
            _drawing = false;
            if (restoreFocus && IsEffectivelyVisible && BlindBox.IsVisible)
                BoxAgain.Focus();
        }
    }

    private async Task RollCoversAsync(CancellationToken token)
    {
        const int steps = 8;
        var stride = ReelSlot.Height + Reel.Spacing;
        var count = steps + (int)Math.Ceiling(Weekly.Bounds.Width / stride);
        ReelCovers.Prepare(count, ReelSlot.Height, Reel.Spacing);
        BoxInfo.IsVisible = BoxAgain.IsVisible = false;

        // 首次抽取时，等按钮模板挂载并完成首轮布局
        if (!Reel.IsLoaded)
        {
            Reel.Opacity = 0;
            await Dispatcher.UIThread.InvokeAsync(() => Reel.Opacity = 1, DispatcherPriority.Loaded, token);
        }
        var reel = ElementComposition.GetElementVisual(Reel);
        var strip = ElementComposition.GetElementVisual(ReelCovers);
        if (reel == null || strip == null) return;

        // 两段动画在同一批次交给合成线程，图片加载不再影响位移
        var compositor = reel.Compositor;
        var roll = compositor.CreateVector3DKeyFrameAnimation();
        roll.Duration = TimeSpan.FromMilliseconds(850);
        roll.InsertKeyFrame(0, new Vector3D(-steps * stride, 0, 0));
        roll.InsertKeyFrame(1, default, new QuadraticEaseOut());
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = roll.Duration;
        fade.InsertKeyFrame(0, 1);
        fade.InsertKeyFrame(.68f, 1);
        fade.InsertKeyFrame(1, 0);
        reel.StartAnimation(nameof(reel.Offset), roll);
        strip.StartAnimation(nameof(strip.Opacity), fade);
        try
        {
            await compositor.RequestCommitAsync().WaitAsync(token);
            await Task.Delay(roll.Duration, token);
        }
        finally
        {
            reel.StopAnimation(nameof(reel.Offset));
            strip.StopAnimation(nameof(strip.Opacity));
        }
    }
}

// 滚动条只绘制已解码的封面，实际抽中的封面由独立控件加载
public sealed class BlindBoxStrip : Control
{
    private Bitmap[] _images = [];
    private int _count;
    private double _stride;

    internal void Prepare(int count, double diameter, double spacing)
    {
        _images = ZoneImageLoader.Instance.CachedCovers();
        Random.Shared.Shuffle(_images);
        _count = count;
        _stride = diameter + spacing;
        Width = count * _stride - spacing;
        Height = diameter;
        InvalidateVisual();
    }

    internal void Clear()
    {
        _images = [];
        _count = 0;
        Width = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_count == 0) return;
        var radius = Height / 2;
        var question = _images.Length == 0 ? new FormattedText("?", System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 38, Brushes.White) : null;
        for (var i = 0; i < _count; i++)
        {
            var bounds = new Rect(i * _stride, 0, Height, Height);
            if (question != null)
            {
                var fill = (i % 3) switch { 0 => Brushes.PaleVioletRed, 1 => Brushes.SteelBlue, _ => Brushes.DarkOrange };
                context.DrawEllipse(fill, null, bounds);
                context.DrawText(question, new Point(bounds.Center.X - question.Width / 2, radius - question.Height / 2));
                continue;
            }

            var image = _images[i % _images.Length];
            var side = Math.Min(image.Size.Width, image.Size.Height);
            var crop = new Rect((image.Size.Width - side) / 2, (image.Size.Height - side) / 2, side, side);
            using (context.PushClip(new RoundedRect(bounds, radius)))
                context.DrawImage(image, crop, bounds);
        }
    }
}
