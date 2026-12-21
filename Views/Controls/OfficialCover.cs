using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

// 仅在列表项进入可视树时读取封面。回收列表项、切歌或离开页面时取消旧请求。
public sealed class OfficialCover : Image
{
    public static readonly StyledProperty<string?> ChartUidProperty =
        AvaloniaProperty.Register<OfficialCover, string?>(nameof(ChartUid));

    public string? ChartUid
    {
        get => GetValue(ChartUidProperty);
        set => SetValue(ChartUidProperty, value);
    }

    private CancellationTokenSource? _pending;
    private bool _attached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Reload();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChartUidProperty && _attached) Reload();
    }

    private void Reload()
    {
        _pending?.Cancel();
        _pending = null;
        Source = null;
        if (!_attached || string.IsNullOrWhiteSpace(ChartUid)) return;
        _pending = new CancellationTokenSource();
        _ = LoadAsync(ChartUid, _pending);
    }

    private async Task LoadAsync(string uid, CancellationTokenSource request)
    {
        try
        {
            var config = Ioc.Default.GetService<IConfigService>();
            var gamePath = config?.Config.GamePath;
            var library = await OfficialSongLibrary.OpenAsync(gamePath);
            var image = await library.CoverAsync(uid, request.Token);
            if (request == _pending && config?.Config.GamePath == gamePath) Source = image;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) { RuntimeLog.Write("OfficialCover", $"封面加载失败：{e.GetType().Name}"); }
        finally
        {
            if (request == _pending) _pending = null;
            request.Dispose();
        }
    }
}
