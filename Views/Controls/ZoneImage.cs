using Avalonia;
using Avalonia.Controls;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public sealed class ZoneImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty = AvaloniaProperty.Register<ZoneImage, string?>(nameof(Url));
    public string? Url { get => GetValue(UrlProperty); set => SetValue(UrlProperty, value); }

    protected override Type StyleKeyOverride => typeof(Image);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UrlProperty) _ = LoadAsync(Url);
    }

    private async Task LoadAsync(string? url)
    {
        Source = null;
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            var bitmap = await ZoneImageLoader.Instance.ProvideImageAsync(url);
            if (Url == url) Source = bitmap;
        }
        catch (Exception) { /* Leave the placeholder visible when offline. */ }
    }
}
