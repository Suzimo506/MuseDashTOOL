using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views.Controls;

public partial class ExplorePreview
{
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Stopwatch _dwell = new();
    private bool _dwellFramePending;
    private Button? _card;
    private TimingZoneChart? _track;
    private DemoVisualizer? _visualizer;
    private RotateTransform? _spin;
    private PreviewSpectrum? _spectrum;
    private Action? _afterHover;
    private ChartDownloadViewModel? _player;

    private static TimingZoneChart? TrackOf(Button card) => card.DataContext switch
    {
        ExploreEntry pick => pick.Chart,
        WeeklyEntry weekly => weekly.Chart,
        _ => null
    };

    private void CardEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Button { Tag: Image { Tag: DemoVisualizer fx } } card ||
            e.Pointer.Type != PointerType.Mouse || _card == card) return;
        CancelHover();
        var track = TrackOf(card);
        if (track is not { HasPreview: true, TransfersEnabled: true } ||
            Ioc.Default.GetRequiredService<IConfigService>().Config.ChartPreviewVolume <= 0) return;

        _card = card;
        _track = track;
        _visualizer = fx;
        _dwell.Restart();
        RequestDwellFrame();
    }

    // Coalesce rapid exits/re-entries: only one frame may drive the current dwell.
    private void RequestDwellFrame()
    {
        if (_dwellFramePending || TopLevel.GetTopLevel(this) is not { } root) return;
        _dwellFramePending = true;
        root.RequestAnimationFrame(OnDwellFrame);
    }

    private void OnDwellFrame(TimeSpan timestamp)
    {
        _dwellFramePending = false;
        if (_card != null && _spectrum == null) UpdateHover(this, EventArgs.Empty);
    }

    private async void UpdateHover(object? sender, EventArgs e)
    {
        // Check the entire button on the next frame, not transient child exit events.
        if (_card is not { IsEffectivelyVisible: true, IsPointerOver: true, Tag: Image image } card ||
            _track == null || TrackOf(card) != _track || _visualizer == null ||
            TopLevel.GetTopLevel(this) is not Window { IsActive: true })
        {
            CancelHover();
            return;
        }

        if (_spectrum == null)
        {
            double progress = Math.Min(1, _dwell.Elapsed.TotalMilliseconds / 800);
            _visualizer.DrawProgress(progress);
            if (progress < 1)
            {
                RequestDwellFrame();
                return;
            }
            // Only polling playback and sampling the FFT need the slower timer.
            _hoverTimer.Start();
            if (DataContext is GlobalChartSearchViewModel search) search.StopPlayback();
            _player = Ioc.Default.GetRequiredService<ChartDownloadViewModel>();
            var request = _spectrum = new PreviewSpectrum();
            await _player.StartHoverAsync(_track, request);
            if (_spectrum != request) return;
            _dwell.Stop();
            if (!request.Playing) CancelHover();
            else if (SponsorMotion.MotionEnabled)
                image.RenderTransform = _spin = new RotateTransform();
            return;
        }

        // While loading, keep the full progress bar and the record still.
        if (!_spectrum.Playing)
        {
            if (!_dwell.IsRunning) CancelHover();
            return;
        }
        if (_spin == null) return;
        _spin.Angle = _spectrum.Seconds * 30;
        _spectrum.Update();
        _visualizer.DrawLevels(_spectrum.Levels);
    }

    private void CancelHover()
    {
        _hoverTimer.Stop();
        _dwell.Reset();
        if (_spectrum != null) _player?.StopHover(_spectrum);
        if (_spin != null && _card?.Tag is Image image) image.RenderTransform = null;
        _visualizer?.Clear();
        _player = null;
        _spectrum = null;
        _spin = null;
        _visualizer = null;
        _card = null;
        _track = null;
        // Apply the newest pending card refresh only after playback/dwell has ended.
        if (_afterHover is { } refresh)
        {
            _afterHover = null;
            Dispatcher.UIThread.Post(refresh);
        }
    }
}
