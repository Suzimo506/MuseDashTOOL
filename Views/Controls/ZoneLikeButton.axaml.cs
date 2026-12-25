using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public partial class ZoneLikeButton : UserControl
{
    // Coalesce cards materialized together into one account request per server page.
    private static readonly HashSet<TimingZoneChart> Pending = [];
    private static readonly HashSet<ZoneLikeButton> VisibleButtons = [];
    private static readonly Dictionary<long, long> Changes = [];
    internal static event Action? FavoritesChanged;

    public ZoneLikeButton()
    {
        InitializeComponent();
        Loaded += (_, _) => { VisibleButtons.Add(this); TimingUploadPage.AccountChanged += AccountChanged; Queue(); };
        Unloaded += (_, _) => { VisibleButtons.Remove(this); TimingUploadPage.AccountChanged -= AccountChanged; };
        DataContextChanged += (_, _) => Queue();
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(Queue);

    internal static void GameLikeChanged(long number) => NotifyLikeChanged(number);

    private static void NotifyLikeChanged(long number, TimingZoneChart? updated = null)
    {
        ZoneListCache.Clear(ZoneList.Favorites,ZoneList.Assets,ZoneList.Authors,ZoneList.Tracks,ZoneList.Lobby);
        var revision = Changes[number] = Changes.GetValueOrDefault(number) + 1;
        if (updated != null) updated.LikeRevision = revision;
        foreach (var button in VisibleButtons)
            if (button.DataContext is TimingZoneChart chart && chart.LikeUid == number) button.Queue();
        ExploreRanking.NotifyChanged();
        FavoritesChanged?.Invoke();
    }

    private static bool Changed(TimingZoneChart chart) =>
        Changes.TryGetValue(chart.LikeUid, out var version) &&
        chart.LikeRevision != version;

    private void Queue()
    {
        if (!IsLoaded || DataContext is not TimingZoneChart { LikeId.Length: 64 } chart ||
            chart.LikesSession == TimingUploadPage.SessionVersion && !Changed(chart)) return;
        if (chart.LikesSession != TimingUploadPage.SessionVersion) chart.Liked = false;
        if (TimingUploadPage.Username == null || !Pending.Add(chart) || Pending.Count > 1) return;
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
    }

    private static async void Flush()
    {
        var charts = Pending.ToArray();
        Pending.Clear();
        var session = TimingUploadPage.SessionVersion;
        foreach (var batch in charts.Chunk(12))
        {
            try { await ReadAsync(batch, session); }
            catch (Exception) { return; } // Retry on click; never guess whether to like or unlike.
        }
    }

    private static async Task ReadAsync(TimingZoneChart[] charts, int session)
    {
        var versions = charts.Select(c => Changes.GetValueOrDefault(c.LikeUid)).ToArray();
        var data = await TimingUploadPage.LikesAsync(new { ids = charts.Select(c => c.LikeId).Distinct() }, session);
        var liked = data.GetProperty("likedIds").EnumerateArray().Select(i => i.GetString()).ToHashSet();
        for (var i = 0; i < charts.Length; i++)
        {
            var chart = charts[i];
            if (versions[i] != Changes.GetValueOrDefault(chart.LikeUid)) continue;
            var current = liked.Contains(chart.LikeId);
            if (Changed(chart) && chart.LikesSession == session && current != chart.Liked)
                chart.LikesCount = Math.Max(0, chart.LikesCount + (current ? 1 : -1));
            chart.Liked = current;
            chart.LikesSession = session;
            chart.LikeRevision = versions[i];
        }
    }

    private async void OnLike(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (DataContext is not TimingZoneChart { IsLobby: false } chart || chart.Liking) return;
        var session = TimingUploadPage.SessionVersion;
        chart.Liking = true;
        try
        {
            if (chart.LikesSession != session || Changed(chart)) await ReadAsync([chart], session);
            if (Changed(chart)) return;
            var data = await TimingUploadPage.LikesAsync(new { id = chart.Id, liked = !chart.Liked }, session);
            chart.Liked = data.GetProperty("liked").GetBoolean();
            chart.LikesCount = data.GetProperty("likesCount").GetInt32();
            NotifyLikeChanged(chart.Uid, chart);
        }
        catch (Exception ex)
        {
            chart.LikesSession = null;
            if (session == TimingUploadPage.SessionVersion && TopLevel.GetTopLevel(this) is MainWindow window)
                await window.ShowMessageBoxAsync(ex is InvalidOperationException ? ex.Message : I18nService.Instance["Zone_LikeFailed"]);
        }
        finally { chart.Liking = false; }
    }
}
