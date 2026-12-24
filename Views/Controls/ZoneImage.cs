using AnimatedImage.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public sealed class ZoneImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty = AvaloniaProperty.Register<ZoneImage, string?>(nameof(Url));
    public string? Url { get => GetValue(UrlProperty); set => SetValue(UrlProperty, value); }
    public static readonly StyledProperty<MdmcChart?> MotionChartProperty =
        AvaloniaProperty.Register<ZoneImage, MdmcChart?>(nameof(MotionChart));
    public MdmcChart? MotionChart { get => GetValue(MotionChartProperty); set => SetValue(MotionChartProperty, value); }
    private Bitmap? _still;
    private CancellationTokenSource? _loading;
    private bool _inView, _playing;
    public bool ViewportOnly { get; set; }

    protected override Type StyleKeyOverride => typeof(Image);

    public ZoneImage()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            var visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (visible == _inView) return;
            _inView = visible;
            if (ViewportOnly) _ = LoadAsync(Url);
            ReloadMotion();
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _inView = false;
        if (ViewportOnly) _ = LoadAsync(null);
        ReloadMotion();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UrlProperty) _ = LoadAsync(Url);
        if (change.Property == MotionChartProperty || change.Property == IsVisibleProperty) ReloadMotion();
    }

    private async Task LoadAsync(string? url)
    {
        _still = null;
        if (!_playing) Source = null;
        if (string.IsNullOrEmpty(url) || ViewportOnly && !_inView) return;
        try
        {
            var bitmap = await ZoneImageLoader.Instance.ProvideImageAsync(url);
            if (Url != url || ViewportOnly && !_inView) return;
            _still = bitmap;
            if (!_playing) Source = bitmap;
        }
        catch (Exception) { /* Leave the placeholder visible when offline. */ }
    }

    private void ReloadMotion()
    {
        _loading?.Cancel();
        _loading = null;
        if (_playing)
        {
            ClearValue(ImageBehavior.AnimatedSourceProperty);
            _playing = false;
            Source = _still;
        }
        if (!_inView || !IsEffectivelyVisible || MotionChart is not TimingZoneChart { MotionSha: { Length: 64 } hash } chart) return;
        _loading = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        _ = PlayAsync(chart.Id, hash, _loading);
    }

    private async Task PlayAsync(string id, string hash, CancellationTokenSource job)
    {
        try
        {
            await Task.Delay(150, job.Token);
            var file = await Task.Run(() => TimingZoneService.MotionCoverAsync(id, hash, job.Token), job.Token);
            if (_loading != job || !IsEffectivelyVisible) return;
            ImageBehavior.SetAnimatedSource(this, file);
            _playing = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { RuntimeLog.Write("ZoneMotion", ex.GetType().Name); }
        finally
        {
            if (_loading == job) _loading = null;
            job.Dispose();
        }
    }
}
