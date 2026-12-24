using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public sealed class CommunityAvatar : Image
{
    public static readonly StyledProperty<AvatarRef?> PortraitProperty =
        AvaloniaProperty.Register<CommunityAvatar, AvatarRef?>(nameof(Portrait));
    public AvatarRef? Portrait
    {
        get => GetValue(PortraitProperty);
        set => SetValue(PortraitProperty, value);
    }

    // All cache access runs on the UI thread. Identical names share a lane.
    private static readonly Dictionary<string, Bitmap> Cache = new();
    private static readonly SemaphoreSlim[] Lanes = [new(1, 1), new(1, 1)];
    private CancellationTokenSource? _pending;
    private bool _visible;

    public CommunityAvatar()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            bool visible = IsEffectivelyVisible && e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (_visible == visible) return;
            _visible = visible;
            Reload();
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _visible = false;
        Reload();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PortraitProperty) Reload();
    }

    private void Reload()
    {
        _pending?.Cancel();
        _pending = null;
        Source = null;
        if (!_visible || Portrait is not { Name: { Length: > 0 } name } avatar) return;
        if (Cache.TryGetValue(name, out var cached)) { Source = cached; return; }
        _pending = new CancellationTokenSource();
        _ = LoadAsync(avatar, name, _pending);
    }

    private async Task LoadAsync(AvatarRef avatar, string name, CancellationTokenSource pending)
    {
        var ct = pending.Token;
        try
        {
            await Task.Delay(110, ct);
            Bitmap? image;
            const string native = "native_head_";
            if (name.StartsWith(native, StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(native.Length), out var index) && index is >= 0 and <= 4095)
            {
                var game = Ioc.Default.GetService<IConfigService>()?.Config.GamePath;
                var library = await OfficialSongLibrary.OpenAsync(game).WaitAsync(ct);
                image = await library.NativeAvatarAsync(index, ct);
            }
            else
            {
                var lane = Lanes[name.GetHashCode() & 1];
                await lane.WaitAsync(ct);
                try
                {
                    if (!Cache.TryGetValue(name, out image))
                    {
                        pending.CancelAfter(TimeSpan.FromSeconds(6));
                        image = await TimingZoneService.LoadAvatarAsync(avatar, ct);
                        if (image == null) return;
                        if (Cache.Count >= 128) Cache.Remove(Cache.Keys.First());
                        Cache[name] = image;
                    }
                }
                finally { lane.Release(); }
            }
            if (_pending == pending) Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { RuntimeLog.Write("CommunityAvatar", e.GetType().Name); }
        finally
        {
            if (_pending == pending) _pending = null;
            pending.Dispose();
        }
    }
}
