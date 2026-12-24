using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MdModManager.Views.Controls;

public sealed class LoadingHint : TextBlock
{
    private IDisposable? _delay;

    public LoadingHint()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        Loaded += (_, _) => UpdateDelay();
        Unloaded += (_, _) => Reset();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsLoaded) UpdateDelay();
    }

    private void UpdateDelay()
    {
        Reset();
        if (IsVisible)
            _delay = DispatcherTimer.RunOnce(() => Opacity = 1, TimeSpan.FromMilliseconds(350));
    }

    private void Reset()
    {
        _delay?.Dispose();
        _delay = null;
        Opacity = 0;
    }
}
