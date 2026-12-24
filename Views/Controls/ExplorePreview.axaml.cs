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
    private int _index;
    private ExploreEntry[] Picks = [];
    private CancellationTokenSource? _load;
    public event Action<TimingZoneChart>? ChartSelected;
    public event Action? LobbyRequested;
    internal Task<TimingZoneService.ChartListing>? FirstPage { get; private set; }

    public ExplorePreview()
    {
        InitializeComponent();
        _hoverTimer.Tick += UpdateHover;
        Slide.PageTransition = SponsorMotion.MotionEnabled ? new CrossFade(TimeSpan.FromMilliseconds(280)) : null;
        _rotation.Tick += (_, _) =>
        {
            if (Picks.Length > 1 && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsActive: true })
                ShowPick((_index + 1) % Picks.Length);
        };
        _refresh.Tick += (_, _) =>
        {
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
    }

    private void UpdateRotation()
    {
        _rotation.Stop();
        if (IsLoaded && IsVisible && Picks.Length > 1 && !Recommendations.IsPointerOver)
            _rotation.Start();
    }

    private void TurnPick(object? sender, RoutedEventArgs e)
    {
        if (Picks.Length < 2) return;
        int step = sender == PreviousPick ? -1 : 1;
        ShowPick((_index + step + Picks.Length) % Picks.Length);
        UpdateRotation();
    }

    private void ShowPick(int index)
    {
        if (_card?.DataContext == Slide.Content) CancelHover();
        _index = index;
        Slide.Content = Picks.Length == 0 ? null : Picks[index];
        PreviousPick.IsVisible = NextPick.IsVisible = Picks.Length > 1;
        Position.Text = Picks.Length > 1 ? $"{index + 1} / {Picks.Length}" : "";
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
        try
        {
            ExploreRanking.Selection result;
            try { result = await TimingZoneService.ExploreAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                RuntimeLog.Write("Explore", ex.GetType().Name);
                // Older servers have no timed events. Keep the chart preview usable without inventing ranks.
                TimingZoneService.ChartListing? page = null;
                await TimingZoneService.PreviewAsync(false, p => page = p, ct);
                var charts = page?.Charts.ToList() ?? [];
                var latest = ExploreRanking.Latest(charts, []);
                result = new(charts.Except(latest).Concat(latest).Take(4)
                    .Select(c => new ExploreRanking.Pick(c, "Discover")).ToArray(), [], latest);
            }
            if (ct.IsCancellationRequested || session != TimingUploadPage.SessionVersion || generation != _generation) return;
            CancelHover();
            Picks = result.Picks.Select(ExploreEntry.FromPick).ToArray();
            var rows = result.Weekly.Select((c,i) => new WeeklyEntry(c, i+1))
                .Concat(result.Latest.Select(c => new WeeklyEntry(c, 0))).ToArray();
            Weekly.ItemsSource = rows;
            WeeklyHint.Text = I18nService.Instance[result.Latest.Length == 0 ? "Explore_Window"
                : result.Weekly.Length == 0 ? "Explore_Latest" : "Explore_Mixed"];
            ZoneState.Text = rows.Length > 0 ? "" : I18nService.Instance["Detail_None"];
            PickState.Text = Picks.Length > 0 ? "" : I18nService.Instance["Detail_None"];
            ShowPick(0);
            UpdateRotation();
        }
        catch (Exception) when (ct.IsCancellationRequested || generation != _generation) { }
        catch (Exception) { PickState.Text = ZoneState.Text = I18nService.Instance["Detail_Failed"]; }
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
            "Author" or "Followed" => "#FFCB71",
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
    public string Downloads => IsLatest ? Chart.DownloadCountText : Chart.WeeklyDownloads.ToString("N0");
    public string DownloadHint => I18nService.Instance[IsLatest ? "Zone_Count" : "Explore_WeeklyDownloads"];
}
