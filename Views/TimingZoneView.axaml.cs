using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MdModManager.Models;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class TimingZoneView : UserControl
{
    private CancellationTokenSource? _transition;
    private static readonly StyledProperty<double> RevealProperty =
        AvaloniaProperty.Register<TimingZoneView, double>("Reveal", 1d);

    public TimingZoneView()
    {
        InitializeComponent();
        SinglesList.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty && e.NewValue is IList<TimingZoneChart> { Count: > 0 })
                SinglesScroll.ScrollToHome();
        };
        var artwork = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        artwork.Tick += (_, _) =>
        {
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsActive: true } &&
                DataContext is TimingZoneViewModel { IsPacks: true } vm)
                _ = vm.CheckArtworkAsync();
        };
        Loaded += (_, _) => artwork.Start();
        Unloaded += (_, _) => { artwork.Stop(); _transition?.Cancel(); };
        PackHeader.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !PackHeader.IsVisible) _transition?.Cancel();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != RevealProperty) return;
        var progress = GetValue(RevealProperty);
        // Reveal the fully laid out text without stretching glyphs or wrapping them again.
        if (progress >= 1) PackText.Clip = null;
        else
        {
            var clip = (RectangleGeometry)(PackText.Clip ??= new RectangleGeometry());
            clip.Rect = new Rect(0, 0, PackText.Bounds.Width * progress, PackText.Bounds.Height);
        }
    }
    public event Action? Back;
    private void GoBack(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Back?.Invoke();

    private void OpenChart(TimingZoneChart chart) => Details.Open(chart, ChartList);

    private async void OpenFilters(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TimingZoneViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (vm.IsLobby) { vm.ToggleLobbyFilters(); return; }
        var dialog = new ZoneFilterDialog(vm.Filter);
        var result = await dialog.ShowDialog<ZoneFilter?>(owner);
        if (result != null && IsLoaded && DataContext == vm) await vm.ApplyZoneFilterAsync(result);
    }

    private async void OpenPack(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ZonePackCard card } button ||
            DataContext is not TimingZoneViewModel vm) return;

        _transition?.Cancel();
        using var motion = new CancellationTokenSource();
        _transition = motion;
        try
        {
            var start = button.GetVisualDescendants().OfType<ContentControl>()
                .FirstOrDefault(c => c.Name == "CardSleeve")?.TranslatePoint(default, this);
            var loading = vm.OpenPackAsync(card);
            TrackScroll.Offset = default;
            UpdateLayout();
            if (SponsorMotion.MotionEnabled && start is { } from && PackArtwork.TranslatePoint(default, this) is { } to)
            {
                // Keep the tracks independent of the header animation; suppress brief loading hints.
                PackStatus.Opacity = 0;
                SetValue(RevealProperty, 0d);
                var move = new Animation
                {
                    Duration = TimeSpan.FromMilliseconds(Math.Clamp(double.Hypot(from.X - to.X, from.Y - to.Y) * 0.32, 120, 280)),
                    Easing = new CubicEaseOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = {
                            new Setter(TranslateTransform.XProperty, from.X - to.X),
                            new Setter(TranslateTransform.YProperty, from.Y - to.Y) } },
                        new KeyFrame { Cue = new Cue(1), Setters = {
                            new Setter(TranslateTransform.XProperty, 0d),
                            new Setter(TranslateTransform.YProperty, 0d) } }
                    }
                };
                await move.RunAsync(PackArtwork, motion.Token);
                motion.Token.ThrowIfCancellationRequested();
                var reveal = new Animation
                {
                    Duration = TimeSpan.FromMilliseconds(210), Easing = new CubicEaseOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RevealProperty, 0d) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RevealProperty, 1d) } }
                    }
                };
                await reveal.RunAsync(this, motion.Token);
                motion.Token.ThrowIfCancellationRequested();
                SetValue(RevealProperty, 1d);
                PackStatus.Opacity = 1;
            }
            await loading;
        }
        catch (OperationCanceledException) when (motion.IsCancellationRequested) { }
        finally
        {
            if (_transition == motion)
            {
                SetValue(RevealProperty, 1d);
                PackStatus.Opacity = 1;
                _transition = null;
            }
        }
    }
}
