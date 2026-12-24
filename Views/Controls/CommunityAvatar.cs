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
    private static readonly ZoneBitmapCache Cache = new(128, 12L * 1024 * 1024);
    private static readonly SemaphoreSlim[] Lanes = [new(1, 1), new(1, 1)];
    private static readonly SemaphoreSlim LobbyLane = new(1, 1);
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
        if (!_visible || !IsEffectivelyVisible || Portrait is not { Name: { Length: > 0 } name } avatar) return;
        if (Cache.Find(name) is { } cached) { Source = cached; return; }
        _pending = new CancellationTokenSource();
        _ = LoadAsync(avatar, name, _pending);
    }

    private async Task LoadAsync(AvatarRef avatar, string name, CancellationTokenSource pending)
    {
        var ct = pending.Token;
        try
        {
            await Task.Delay(avatar.Lobby == null ? 110 : Random.Shared.Next(220, 460), ct);
            if (!IsEffectivelyVisible) return;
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
                var lane = avatar.Lobby == null ? Lanes[name.GetHashCode() & 1] : LobbyLane;
                // A busy node may return the identifier without bytes. Give it one
                // delayed retry, without holding up the next card or polling.
                for (var attempt = 0; ; attempt++)
                {
                    await lane.WaitAsync(ct);
                    try
                    {
                        image = Cache.Find(name);
                        if (image != null) break;
                        if (!IsEffectivelyVisible) return;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(6));
                        image = await TimingZoneService.LoadAvatarAsync(avatar, timeout.Token);
                        if (image != null)
                        {
                            Cache.Store(name, image);
                            break;
                        }
                    }
                    finally { lane.Release(); }
                    if (avatar.Lobby == null || attempt != 0) return;
                    await Task.Delay(Random.Shared.Next(9000, 16000), ct);
                }
            }
            if (_pending == pending && IsEffectivelyVisible) Source = image;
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
