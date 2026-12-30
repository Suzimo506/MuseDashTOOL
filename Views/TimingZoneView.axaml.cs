using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using MdModManager.Models;
using MdModManager.ViewModels;
using MdModManager.Views.Controls;

namespace MdModManager.Views;

public partial class TimingZoneView : UserControl
{
    private int _transition;

    public TimingZoneView()
    {
        InitializeComponent();
        TimingZoneViewModel? linked = null;
        void RevealShared()
        {
            Details.Dismiss();
            if (linked?.SharedChart is not { } chart) return;
            linked.SharedChart = null;
            OpenChart(chart);
        }
        Loaded += (_, _) =>
        {
            linked = DataContext as TimingZoneViewModel;
            if (linked == null) return;
            linked.SharedReady += RevealShared;
            if (linked.SharedChart != null) RevealShared();
        };
        Unloaded += (_, _) =>
        {
            if (linked != null) linked.SharedReady -= RevealShared;
            linked = null;
        };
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
        Unloaded += (_, _) => { artwork.Stop(); FinishIntro(); };
        PackHeader.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !PackHeader.IsVisible) FinishIntro();
        };
    }

    public event Action? Back;
    private void GoBack(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Back?.Invoke();

    private void OpenChart(TimingZoneChart chart) => Details.Open(chart, ChartList);

    private void OpenMaintainer(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TimingZoneViewModel { CurrentPack.Portrait: { } portrait } &&
            TopLevel.GetTopLevel(this) is MainWindow window)
            window.OpenProfile(portrait.ChartId);
    }

    private async void OpenFilters(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TimingZoneViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (vm.IsLobby) { vm.ToggleLobbyFilters(); return; }
        if (vm.IsPacks) { vm.NotifyNoPackFilters(); return; }
        var dialog = new ZoneFilterDialog(vm.Filter);
        var result = await dialog.ShowDialog<ZoneFilter?>(owner);
        if (result != null && IsLoaded && DataContext == vm) await vm.ApplyZoneFilterAsync(result);
    }

    private async void OpenPack(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ZonePackCard card } button ||
            DataContext is not TimingZoneViewModel vm) return;

        if (SponsorMotion.MotionEnabled &&
            button.FindDescendantOfType<PackStack>()?.TranslatePoint(default, this) is { } origin)
        {
            // 请求与转场并行，目标位置在正常布局完成后读取
            var revision = ++_transition;
            TrackRows.IsVisible = false;
            PackStatus.Opacity = 0;
            LayoutUpdated += BeginMove;

            async void BeginMove(object? sender, EventArgs e)
            {
                LayoutUpdated -= BeginMove;
                if (revision != _transition) return;
                try { await MoveArtworkAsync(origin); }
                catch (OperationCanceledException) { }
                finally
                {
                    if (revision == _transition) FinishIntro();
                }
            }
        }
        TrackScroll.Offset = default;
        await vm.OpenPackAsync(card);
    }

    private async Task MoveArtworkAsync(Point from)
    {
        if (ElementComposition.GetElementVisual(PackArtwork) is not { } visual ||
            PackArtwork.TranslatePoint(default, this) is not { } to) return;

        // 外层面板负责布局，封面在合成线程移回面板原点
        var offset = from - to;
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        move.Duration = TimeSpan.FromMilliseconds(Math.Clamp(double.Hypot(offset.X, offset.Y) * 0.32, 135, 285));
        move.InsertKeyFrame(0, new Vector3D(offset.X, offset.Y, 0));
        move.InsertKeyFrame(1, default, new CubicEaseOut());
        visual.StartAnimation(nameof(visual.Offset), move);
        await visual.Compositor.RequestCommitAsync();
        await Task.Delay(move.Duration);
    }

    private void FinishIntro()
    {
        _transition++;
        ElementComposition.GetElementVisual(PackArtwork)?.StopAnimation(nameof(CompositionVisual.Offset));
        PackStatus.Opacity = 1;
        TrackRows.IsVisible = true;
    }
}
