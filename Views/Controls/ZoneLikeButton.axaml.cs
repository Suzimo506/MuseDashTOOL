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

    public ZoneLikeButton()
    {
        InitializeComponent();
        Loaded += (_, _) => { TimingUploadPage.AccountChanged += AccountChanged; Queue(); };
        Unloaded += (_, _) => TimingUploadPage.AccountChanged -= AccountChanged;
        DataContextChanged += (_, _) => Queue();
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(Queue);

    private void Queue()
    {
        if (!IsLoaded || DataContext is not TimingZoneChart { Id.Length: 64, IsLobby: false } chart ||
            chart.LikesSession == TimingUploadPage.SessionVersion) return;
        chart.Liked = false;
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
        var data = await TimingUploadPage.LikesAsync(new { ids = charts.Select(c => c.Id).Distinct() }, session);
        var liked = data.GetProperty("likedIds").EnumerateArray().Select(i => i.GetString()).ToHashSet();
        foreach (var chart in charts.Where(c => c.LikesSession != session))
        {
            chart.Liked = liked.Contains(chart.Id);
            chart.LikesSession = session;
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
            if (chart.LikesSession != session) await ReadAsync([chart], session);
            var data = await TimingUploadPage.LikesAsync(new { id = chart.Id, liked = !chart.Liked }, session);
            chart.Liked = data.GetProperty("liked").GetBoolean();
            chart.LikesCount = data.GetProperty("likesCount").GetInt32();
            ExploreRanking.NotifyChanged();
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
