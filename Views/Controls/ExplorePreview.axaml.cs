using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Interactivity;
using MdModManager.Services;
using MdModManager.Models;
using Avalonia.Threading;

namespace MdModManager.Views.Controls;

public partial class ExplorePreview : UserControl
{
    private readonly DispatcherTimer _rotation = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMinutes(15) };
    private long _weeklyNext;

    private void ScheduleRefresh()
    {
        var remaining = _weeklyNext - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _refresh.Interval = TimeSpan.FromSeconds(_weeklyNext == 0 ? 900 : remaining <= 0 ? 60 : Math.Min(900, remaining + 1));
    }

    private int _index;
    private ExploreRanking.Pick[] Picks = [];
    private long _wheelReady;
    private CancellationTokenSource? _load;
    public event Action<TimingZoneChart>? ChartSelected;
    public event Action? LobbyRequested;

    internal Task<TimingZoneService.ChartListing>? FirstPage { get; private set; }

    public ExplorePreview()
    {
        InitializeComponent();
        Weekly.SizeChanged += (_, e) => Weekly.Classes.Set("compact", e.NewSize.Height < 310);
        _hoverTimer.Tick += UpdateHover;
        Slide.PageTransition = SponsorMotion.MotionEnabled ? new CrossFade(TimeSpan.FromMilliseconds(280)) : null;
        _rotation.Tick += (_, _) =>
        {
            if (Picks.Length > 1 && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsActive: true })
                ShowPick((_index + 1) % Picks.Length);
        };
        _refresh.Tick += (_, _) =>
        {
            ScheduleRefresh();
            if (_load != null && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsActive: true })
                _ = LoadZoneAsync(_load.Token);
        };
        Loaded += (_, _) =>
        {
            _refresh.Start();
            TimingUploadPage.AccountChanged += RefreshPicks;
            ExploreRanking.Changed += RefreshPicks;
            BeginLoading();
        };
        Unloaded += (_, _) =>
        {
            _refresh.Stop();
            TimingUploadPage.AccountChanged -= RefreshPicks;
            Picks = [];
            ShowPick(0);
            ExploreRanking.Changed -= RefreshPicks;
            CancelHover();
            _rotation.Stop();
            _load?.Cancel();
            _load?.Dispose();
            _load = null;
            FirstPage = null;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (!IsVisible)
            {
                CancelHover();
                _rotation.Stop();
                _load?.Cancel();
                _load?.Dispose();
                _load = null;
            }
            else BeginLoading();
        };
        Recommendations.PointerEntered += (_, _) => _rotation.Stop();
        Recommendations.PointerExited += (_, _) => UpdateRotation();
        Recommendations.PointerWheelChanged += (_, e) =>
        {
            if (Picks.Length < 2) return;
            var delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
            if (delta == 0) return;
            e.Handled = true;
            var now = Environment.TickCount64;
            if (now < _wheelReady) return;
            _wheelReady = now + 220;
            MovePick(delta < 0 ? 1 : -1);
        };
    }

    private void UpdateRotation()
    {
        _rotation.Stop();
        if (IsLoaded && IsVisible && Picks.Length > 1 && !Recommendations.IsPointerOver)
            _rotation.Start();
    }

    private void TurnPick(object? sender, RoutedEventArgs e) => MovePick(sender == PreviousPick ? -1 : 1);

    private void MovePick(int step)
    {
        if (Picks.Length < 2) return;
        ShowPick((_index + step + Picks.Length) % Picks.Length);
        UpdateRotation();
    }

    private void ShowPick(int index)
    {
        if (_card?.DataContext == Slide.Content) CancelHover();
        _index = index;
        Slide.Content = Picks.Length == 0 ? null : ExploreEntry.FromPick(Picks[index]);
        PreviousPick.IsVisible = NextPick.IsVisible = Picks.Length > 1;
    }

    private void BeginLoading()
    {
        UpdateRotation();
        if (!IsLoaded || !IsVisible || _load != null) return;
        _load = new CancellationTokenSource();
        _ = LoadLobbyAsync(_load.Token);
        _ = LoadZoneAsync(_load.Token);
    }

    private async Task LoadLobbyAsync(CancellationToken ct)
    {
        if (Lobby.ItemsSource == null) LobbyState.Text = I18nService.Instance["Detail_Loading"];
        try
        {
            FirstPage = TimingZoneService.PreviewAsync(true, ShowPage, ct);
            await FirstPage;
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception) { LobbyState.Text = I18nService.Instance["Detail_Failed"]; }

        void ShowPage(TimingZoneService.ChartListing page)
        {
            Lobby.ItemsSource = page.Charts.Take(3).Select(c => new ExploreEntry(c)).ToArray();
            LobbyState.Text = page.Charts.Count > 0 ? "" : I18nService.Instance["Detail_None"];
        }
    }

    private int _generation;
    private void RefreshPicks() => Dispatcher.UIThread.Post(() =>
    {
        Picks = [];
        ShowPick(0);
        if (_load != null && IsLoaded && IsVisible) _ = LoadZoneAsync(_load.Token);
    });

    private async Task LoadZoneAsync(CancellationToken ct)
    {
        var generation = ++_generation;
        var session = TimingUploadPage.SessionVersion;
        bool Current() => !ct.IsCancellationRequested && session == TimingUploadPage.SessionVersion && generation == _generation;
        bool boardShown = false, picksShown = false;
        void ShowBoard(ExploreRanking.Board board)
        {
            if (!Current()) return;
            boardShown = true;
            _weeklyNext = board.NextAt;
            ScheduleRefresh();
            if (_card?.DataContext is WeeklyEntry)
            {
                _afterHover = () => ShowBoard(board);
                return;
            }
            var rows = board.Weekly.Select((c, i) => new WeeklyEntry(c, i + 1))
                .Concat(board.Latest.Select(c => new WeeklyEntry(c, 0)))
                .Take(ExploreRanking.BoardSize).ToArray(); // Older cached boards contain three rows.
            Weekly.ItemsSource = rows;
            ZoneState.Text = rows.Length > 0 ? "" : I18nService.Instance["Detail_None"];
        }
        void ShowPicks(ExploreRanking.Pick[] picks)
        {
            if (!Current()) return;
            picksShown = true;
            if (_card?.DataContext is ExploreEntry entry && ReferenceEquals(entry, Slide.Content))
            {
                _afterHover = () => ShowPicks(picks);
                return;
            }
            var previous = (Slide.Content as ExploreEntry)?.Chart.Id;
            Picks = picks;
            PickState.Text = Picks.Length > 0 ? "" : I18nService.Instance["Detail_None"];
            ShowPick(Math.Max(0, Array.FindIndex(Picks, p => p.Chart.Id == previous)));
            UpdateRotation();
        }
        try
        {
            await TimingZoneService.ExploreAsync(ShowBoard, ShowPicks, ct);
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            RuntimeLog.Write("Explore", ex.GetType().Name);
            if (boardShown && picksShown) return;
            // Older servers have no timed events. Fill only missing sections, without inventing ranks.
            try
            {
                await TimingZoneService.PreviewAsync(false, page =>
                {
                    if (!Current()) return;
                    var latest = ExploreRanking.Latest(page.Charts, []);
                    if (!boardShown) ShowBoard(new([], latest));
                    if (!picksShown) ShowPicks(page.Charts.Except(latest).Concat(latest).DistinctBy(c => c.Id)
                        .Select(c => new ExploreRanking.Pick(c, "Discover")).ToArray());
                }, ct);
            }
            catch (Exception)
            {
                if (!Current()) return;
                if (!picksShown) PickState.Text = I18nService.Instance["Detail_Failed"];
                if (!boardShown) ZoneState.Text = I18nService.Instance["Detail_Failed"];
            }
        }
    }

    private void ShowLobby(object? sender, RoutedEventArgs e)
    {
        CancelHover();
        LobbyRequested?.Invoke();
    }

    private void Open(object? sender, RoutedEventArgs e)
    {
        CancelHover();
        if ((sender as Button)?.DataContext is ExploreEntry entry)
            ChartSelected?.Invoke(entry.Chart);
        else if ((sender as Button)?.DataContext is WeeklyEntry weekly)
            ChartSelected?.Invoke(weekly.Chart);
    }
}

public sealed record ExploreEntry(TimingZoneChart Chart, string Reason = "", IBrush? Accent = null)
{
    internal static ExploreEntry FromPick(ExploreRanking.Pick pick)
    {
        var label = I18nService.Instance["Explore_Reason" + pick.Reason];
        if (pick.Tag != null) label = string.Format(label, new ChartTag(pick.Tag).Label);
        var color = pick.Reason switch
        {
            "Music" => "#83DCFF",
            "Style" => "#FFA1C5",
            "Similar" => "#C8ABFF",
            "Level" => "#84EACD",
            "Artist" or "Creator" or "Author" or "Followed" => "#FFCB71",
            "Hot" => "#FFAB89",
            "Fresh" => "#7DE8BE",
            _ => "#B6C4FF"
        };
        return new(pick.Chart, label, Brush.Parse(color));
    }
}
public sealed record WeeklyEntry(TimingZoneChart Chart, int Rank)
{
    public bool IsLatest => Rank == 0;
    public string? Description { get; } = string.IsNullOrWhiteSpace(Chart.Description) ? null
        : "「" + string.Join(" ", Chart.Description.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) + "」";
    public string Downloads => IsLatest ? Chart.DownloadCountText : Chart.WeeklyDownloads.ToString("N0");
    public string DownloadHint => I18nService.Instance[IsLatest ? "Zone_Count" : "Explore_WeeklyDownloads"];
}
