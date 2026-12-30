using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;

namespace MdModManager.Views.Controls;

public class MarqueeText : UserControl
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<MarqueeText, string>(nameof(Text));

    public static new readonly StyledProperty<double> FontSizeProperty =
        TextBlock.FontSizeProperty.AddOwner<MarqueeText>();

    public static new readonly StyledProperty<FontWeight> FontWeightProperty =
        TextBlock.FontWeightProperty.AddOwner<MarqueeText>();

    public static new readonly StyledProperty<IBrush?> ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner<MarqueeText>();

    public static readonly StyledProperty<bool> IsScrollingEnabledProperty =
        AvaloniaProperty.Register<MarqueeText, bool>(nameof(IsScrollingEnabled), defaultValue: true);

    public static readonly StyledProperty<string> SearchTextProperty =
        AvaloniaProperty.Register<MarqueeText, string>(nameof(SearchText));

    public static readonly StyledProperty<string> HighlightTextProperty =
        AvaloniaProperty.Register<MarqueeText, string>(nameof(HighlightText));

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public new double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public new FontWeight FontWeight
    {
        get => GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public new IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public bool IsScrollingEnabled
    {
        get => GetValue(IsScrollingEnabledProperty);
        set => SetValue(IsScrollingEnabledProperty, value);
    }

    public string SearchText
    {
        get => GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public string HighlightText
    {
        get => GetValue(HighlightTextProperty);
        set => SetValue(HighlightTextProperty, value);
    }

    private readonly Canvas _canvas;
    private readonly TextBlock _textBlock1;
    private readonly TextBlock _textBlock2;
    private bool _inView;
    private double _travel;
    private double _textWidth;
    private const double Speed = 25; // 每秒移动的逻辑像素
    private const double Spacing = 30.0; // 重复文本之间的间距

    public MarqueeText()
    {
        _textBlock1 = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        };
        _textBlock2 = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            IsVisible = false
        };

        // 视口固定，只有内部文字层在合成线程上移动。
        ClipToBounds = true;
        _canvas = new Canvas();
        _canvas.Children.Add(_textBlock1);
        _canvas.Children.Add(_textBlock2);

        Content = _canvas;
        EffectiveViewportChanged += (_, e) =>
        {
            var visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (visible == _inView) return;
            _inView = visible;
            CheckScrolling();
        };

        this.GetObservable(TextProperty).Subscribe(_ => UpdateText());
        this.GetObservable(FontSizeProperty).Subscribe(_ => UpdateStyle());
        this.GetObservable(FontWeightProperty).Subscribe(_ => UpdateStyle());
        this.GetObservable(ForegroundProperty).Subscribe(_ => UpdateStyle());
        this.GetObservable(IsScrollingEnabledProperty).Subscribe(_ => CheckScrolling());
        this.GetObservable(BoundsProperty).Subscribe(_ => CheckScrolling());
        this.GetObservable(SearchTextProperty).Subscribe(_ => UpdateHighlight());
        this.GetObservable(HighlightTextProperty).Subscribe(_ => UpdateHighlight());
    }

    private void UpdateHighlight()
    {
        // Forward to the helper on internal text blocks
        MdModManager.Helpers.TextBlockHelper.SetSearchText(_textBlock1, SearchText);
        MdModManager.Helpers.TextBlockHelper.SetHighlightText(_textBlock1, HighlightText);
        MdModManager.Helpers.TextBlockHelper.SetSearchText(_textBlock2, SearchText);
        MdModManager.Helpers.TextBlockHelper.SetHighlightText(_textBlock2, HighlightText);
    }

    private void UpdateStyle()
    {
        _textBlock1.FontSize = FontSize;
        _textBlock2.FontSize = FontSize;
        _textBlock1.FontWeight = FontWeight;
        _textBlock2.FontWeight = FontWeight;
        _textBlock1.Foreground = Foreground;
        _textBlock2.Foreground = Foreground;
        CheckScrolling();
    }

    private void UpdateText()
    {
        StopScrolling();
        _textBlock1.Text = Text;
        _textBlock2.Text = Text;
        UpdateHighlight();
        CheckScrolling();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _textBlock1.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _canvas.Measure(availableSize);
        return _textBlock1.DesiredSize;
    }

    private void CheckScrolling()
    {
        if (string.IsNullOrEmpty(Text))
        {
            StopScrolling();
            return;
        }

        // Measure text width
        _textBlock1.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _textWidth = _textBlock1.DesiredSize.Width;

        if (!IsScrollingEnabled)
        {
            StopScrolling();
            _textBlock1.TextTrimming = TextTrimming.CharacterEllipsis;
            Canvas.SetLeft(_textBlock1, RestingOffset);
            return;
        }

        _textBlock1.TextTrimming = TextTrimming.None;

        // If text is wider than control, start scrolling
        if (_inView && _textWidth > Bounds.Width && Bounds.Width > 0)
        {
            StartScrolling();
        }
        else
        {
            StopScrolling();
            Canvas.SetLeft(_textBlock1, RestingOffset);
        }
    }

    public bool AlignLeft { get; set; }

    private double RestingOffset => AlignLeft ? 0 : Math.Max(0, (Bounds.Width - _textWidth) / 2);

    private void StartScrolling()
    {
        var distance = _textWidth + Spacing;
        if (_travel == distance || ElementComposition.GetElementVisual(_canvas) is not { } visual) return;
        _travel = distance;
        Canvas.SetLeft(_textBlock1, 0);
        Canvas.SetLeft(_textBlock2, distance);
        _textBlock2.IsVisible = true;

        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        // 先让读者看清开头，也避免滚动和卡片刚出现时的动效争抢画面。
        const double pause = 1.2;
        move.Duration = TimeSpan.FromSeconds(pause + distance / Speed);
        move.IterationBehavior = AnimationIterationBehavior.Forever;
        move.StopBehavior = AnimationStopBehavior.SetToInitialValue;
        move.InsertKeyFrame(0, default);
        move.InsertKeyFrame((float)(pause / move.Duration.TotalSeconds), default);
        move.InsertKeyFrame(1, new Vector3D(-distance, 0, 0));
        visual.StartAnimation(nameof(visual.Offset), move);
    }

    private void StopScrolling()
    {
        if (_travel == 0) return;
        if (ElementComposition.GetElementVisual(_canvas) is { } visual)
        {
            // StopAnimation 会停在当前帧。显式写回原点，避免换列或关闭滚动后丢失标题开头。
            var reset = visual.Compositor.CreateVector3DKeyFrameAnimation();
            reset.Duration = TimeSpan.FromMilliseconds(1);
            reset.InsertKeyFrame(0, default);
            reset.InsertKeyFrame(1, default);
            visual.StartAnimation(nameof(visual.Offset), reset);
        }
        _travel = 0;
        _textBlock2.IsVisible = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _inView = false;
        StopScrolling();
        base.OnDetachedFromVisualTree(e);
    }
}
