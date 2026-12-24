using Avalonia.Threading;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public partial class MainWindowViewModel
{
    private CancellationTokenSource? _badgeLifetime, _retryWait;
    private bool _badgesStarted;
    private long _lastConnect;
    private int _badgeSession = -1;

    internal void StartBadgeUpdates()
    {
        if (_badgesStarted) return;
        _badgesStarted = true;
        TimingUploadPage.AccountChanged += BadgeAccountChanged;
        RestartBadges();
    }

    internal void StopBadgeUpdates()
    {
        _badgesStarted = false;
        TimingUploadPage.AccountChanged -= BadgeAccountChanged;
        _badgeLifetime?.Cancel();
        _badgeSession = -1;
        Social.Close();
        ManagementPage?.Dispose();
    }

    internal void ResumeBadgeUpdates()
    {
        if (Environment.TickCount64 - _lastConnect > 20_000) _retryWait?.Cancel();
    }

    private void BadgeAccountChanged() => Dispatcher.UIThread.Post(RestartBadges);

    private void RestartBadges()
    {
        var session = TimingUploadPage.SessionVersion;
        if (!_badgesStarted || session == _badgeSession) return;
        _badgeSession = session;
        _badgeLifetime?.Cancel();
        Social.ResetAccount();
        ApplyManagementState([], []);
        if (TimingUploadPage.Username == null) return;
        _badgeLifetime = new();
        _ = TimingDevice.RegisterGameAsync(session, _badgeLifetime.Token);
        _ = RunBadgeUpdatesAsync(session, _badgeLifetime);
    }

    private async Task RunBadgeUpdatesAsync(int session, CancellationTokenSource lifetime)
    {
        var ct = lifetime.Token;
        var failures = 0;
        long nextPoll = 0;
        try
        {
            while (!ct.IsCancellationRequested && session == TimingUploadPage.SessionVersion)
            {
                _lastConnect = Environment.TickCount64;
                try
                {
                    await TimingZoneService.WatchBadgesAsync(session, snapshot =>
                    {
                        if (ct.IsCancellationRequested || session != _badgeSession) return;
                        ApplyManagementState(snapshot.Roles, snapshot.Pending);
                        Social.ApplyUnread(snapshot.Unread);
                    }, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    if (failures == 0) RuntimeLog.Write("Notifications", ex.GetType().Name);
                }
                if (ct.IsCancellationRequested || session != TimingUploadPage.SessionVersion) return;
                if (Environment.TickCount64 - _lastConnect >= 60_000) failures = 0;
                if (Environment.TickCount64 >= nextPoll)
                {
                    nextPoll = Environment.TickCount64 + 45_000;
                    await Task.WhenAll(Social.PollAsync(ct), RefreshManagementAsync(ct));
                }
                var seconds = Math.Min(60, 5 << Math.Min(failures++, 4));
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _retryWait = wait;
                try { await Task.Delay(TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble() * 4), wait.Token); }
                catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
                finally { if (_retryWait == wait) _retryWait = null; }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (_badgeLifetime == lifetime) _badgeLifetime = null;
            lifetime.Dispose();
        }
    }
}
