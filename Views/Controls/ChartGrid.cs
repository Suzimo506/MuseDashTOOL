using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;

namespace MdModManager.Views.Controls;

// 侧栏和字体缩放都会改变实际可用宽度。换列或收放侧栏时移动现有容器，不重建卡片。
public sealed class ChartGrid : UniformGrid
{
    // 按缩放后的可用宽度分列；给封面、难度行和紧凑操作区预留空间。
    private const double MinColumnWidth = 350;
    // 连续拖动窗口时跟随鼠标，避免每帧重新启动动画。
    private const double WidthJump = 64;
    internal static int ColumnsForWidth(double width) => Math.Clamp((int)(width / MinColumnWidth), 1, 3);
    private int _arrangedColumns;
    private double _arrangedWidth;
    private Rect _viewport;
    private static readonly CubicEaseOut Ease = new();

    public ChartGrid()
    {
        EffectiveViewportChanged += (_, e) => _viewport = e.EffectiveViewport;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _arrangedColumns = 0;
        _viewport = default;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // 先确定列数，避免按旧列宽排完整页后再排一遍。
        if (double.IsFinite(availableSize.Width))
            Columns = ColumnsForWidth(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!e.WidthChanged) return;
        Columns = ColumnsForWidth(e.NewSize.Width);
        this.FindAncestorOfType<ItemsControl>()?.Classes.Set("compactCharts", e.NewSize.Width / Columns < 448);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool move = _arrangedColumns != 0 && (_arrangedColumns != Columns ||
            Math.Abs(_arrangedWidth - finalSize.Width) >= WidthJump) && IsEffectivelyVisible && SponsorMotion.MotionEnabled;
        _arrangedColumns = Columns;
        _arrangedWidth = finalSize.Width;
        if (!move || Children.Count == 0) return base.ArrangeOverride(finalSize);

        // 只在目标视口内做短距离归位，避免换列时整张卡跨越几行、相互覆盖。
        Span<Rect> old = Children.Count <= 64 ? stackalloc Rect[Children.Count] : new Rect[Children.Count];
        for (int i = 0; i < old.Length; i++) old[i] = Children[i].Bounds;
        var size = base.ArrangeOverride(finalSize);
        var top = Math.Clamp(_viewport.Y, 0, Math.Max(0, size.Height - _viewport.Height));
        for (int i = 0; i < old.Length; i++)
        {
            var child = Children[i];
            var target = child.Bounds;
            if (old[i].Width <= 0 || old[i].Position == target.Position || !child.IsVisible ||
                (_viewport.Height > 0 && (target.Bottom < top || target.Top > top + _viewport.Height)) ||
                ElementComposition.GetElementVisual(child) is not { } visual) continue;

            var delta = old[i].Position - target.Position;
            var scale = Math.Min(1, 32 / double.Hypot(delta.X, delta.Y));
            var end = new Vector3D(target.X, target.Y, 0);
            var slide = visual.Compositor.CreateVector3DKeyFrameAnimation();
            slide.Duration = TimeSpan.FromMilliseconds(210);
            slide.InsertKeyFrame(0, new Vector3D(target.X + delta.X * scale, target.Y + delta.Y * scale, 0));
            slide.InsertKeyFrame(1, end, Ease);
            // 预先同步最终坐标，保留布局和命中测试的真实位置。
            visual.Offset = end;
            visual.StartAnimation(nameof(visual.Offset), slide);
        }
        return size;
    }
}
