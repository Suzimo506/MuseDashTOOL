using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public sealed class AccountBanner : Image
{
    public static readonly StyledProperty<ProfileBanner?> ArtworkProperty =
        AvaloniaProperty.Register<AccountBanner, ProfileBanner?>(nameof(Artwork));
    public ProfileBanner? Artwork
    {
        get => GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }
    private CancellationTokenSource? _loading;
    public event Action<ProfileBanner, string>? ReadFinished;
    private bool _visible;
    private Bitmap? _bitmap;

    public AccountBanner()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            bool visible = IsEffectivelyVisible && e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (visible == _visible) return;
            _visible = visible;
            Reload();
        };
    }

    // A background must never increase the height of the account header.
    protected override Size MeasureOverride(Size availableSize) => default;
    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _visible = false;
        Reload();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtworkProperty || change.Property == IsVisibleProperty) Reload();
    }

    private void Reload()
    {
        _loading?.Cancel();
        _loading = null;
        Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        if (!_visible || !IsEffectivelyVisible || Artwork is not { Banner.Length: > 0 } art) return;
        _loading = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = LoadAsync(art, _loading);
    }

    private async Task LoadAsync(ProfileBanner art, CancellationTokenSource job)
    {
        var ct = job.Token;
        try
        {
            await Task.Delay(125, ct);
            if (art.IsOwner && await Task.Run(() => TimingZoneService.OwnerPreview(art), ct) is { } preview)
            {
                if (_loading != job) return;
                using var local = new MemoryStream(preview, false);
                Source = _bitmap = new Bitmap(local);
            }
            var bitmap = await Task.Run(async () =>
            {
                if (art.Banner is "native_0" or "native_1" or "native_2" or "native_4")
                {
                    string file = art.Banner == "native_0" ? "EnsembleLobbyBanner" : "ProfileBanner" + art.Banner[^1];
                    using var stream = AssetLoader.Open(new Uri($"avares://MuseDashTOOL/Assets/Banners/{file}.jpg"));
                    return new Bitmap(stream);
                }
                var bytes = await TimingZoneService.FetchBannerAsync(art, ct);
                if (bytes == null) return null;
                using var source = new MemoryStream(bytes, false);
                return new Bitmap(source);
            }, ct);
            if (_loading != job || !IsEffectivelyVisible) { bitmap?.Dispose(); return; }
            if (bitmap == null) throw new InvalidDataException();
            var previous = _bitmap;
            Source = _bitmap = bitmap;
            previous?.Dispose();
            ReadFinished?.Invoke(art, "");
        }
        catch (Exception ex)
        {
            if (_loading != job) return;
            RuntimeLog.Write("AccountBanner", ex.GetType().Name);
            var message = ex is InvalidOperationException ? ex.Message : I18nService.Instance["Assets_BannerReadFailed"];
            if (_bitmap != null) message = string.Format(I18nService.Instance["Assets_BannerLocal"], message);
            ReadFinished?.Invoke(art, message);
        }
        finally
        {
            if (_loading == job) _loading = null;
            job.Dispose();
        }
    }
}
