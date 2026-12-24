using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace MdModManager.Views.Controls;

// 侧栏和字体缩放都会改变实际可用宽度。仅改变列数时移动现有容器，不重建卡片。
public sealed class ChartGrid : UniformGrid
{
    // 按缩放后的可用宽度分列；给封面、难度行和紧凑操作区预留空间。
    private const double MinColumnWidth = 350;
    internal static int ColumnsForWidth(double width) => Math.Clamp((int)(width / MinColumnWidth), 1, 3);
    private int _arrangedColumns;
    private CancellationTokenSource? _reflow;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _reflow?.Cancel();
        _reflow?.Dispose();
        _reflow = null;
        _arrangedColumns = 0;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Columns = ColumnsForWidth(e.NewSize.Width);
        // 项目容器的逻辑父级是 ItemsControl，样式需要挂在这里。
        this.FindAncestorOfType<ItemsControl>()?.Classes.Set("compactCharts", e.NewSize.Width / Columns < 448);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool move = _arrangedColumns != 0 && _arrangedColumns != Columns && SponsorMotion.MotionEnabled;
        _arrangedColumns = Columns;
        if (!move) return base.ArrangeOverride(finalSize);

        _reflow?.Cancel();
        _reflow?.Dispose();
        _reflow = new();
        var previous = Children.Select(c => c.Bounds).ToArray();
        var size = base.ArrangeOverride(finalSize);
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            var offset = previous[i].Position - child.Bounds.Position;
            if (previous[i].Width == 0 || offset == default) continue;
            child.RenderTransform ??= new TranslateTransform();
            var animation = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new CubicEaseOut(),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = {
                        new Setter(TranslateTransform.XProperty, offset.X),
                        new Setter(TranslateTransform.YProperty, offset.Y) } },
                    new KeyFrame { Cue = new Cue(1), Setters = {
                        new Setter(TranslateTransform.XProperty, 0d),
                        new Setter(TranslateTransform.YProperty, 0d) } }
                }
            };
            _ = animation.RunAsync(child, _reflow.Token);
        }
        return size;
    }
}
