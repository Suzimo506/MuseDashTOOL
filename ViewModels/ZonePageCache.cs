using MdModManager.Services;
using Listing = MdModManager.Services.TimingZoneService.ChartListing;

namespace MdModManager.ViewModels;

// Owned by the zone view model on the UI thread. Never share mutable chart state
// with search, favorites, profile pages or a different login.
internal sealed class ZonePageCache
{
    internal readonly record struct Key(int Page, string Query, string Filter, long Pack = 0);
    private sealed record Entry(Listing Page, long Expires, long Used);
    private readonly Dictionary<Key, Entry> _pages = [];
    private readonly Dictionary<Key, (Task<Listing> Task, CancellationTokenSource Stop, long Started)> _pending = [];
    private (int Session, int Revision, string Language) _scope;
    private long _clock;

    internal Task<Listing> GetAsync(Key key, Func<CancellationToken, Task<Listing>> load,
        CancellationToken ct, bool refresh = false)
    {
        ct.ThrowIfCancellationRequested();
        var scope = (TimingUploadPage.SessionVersion, TimingZoneService.CatalogRevision, I18nService.Instance.CurrentLanguage);
        if (_scope != scope)
        {
            _scope = scope;
            _pages.Clear();
            foreach (var request in _pending.Values.ToArray()) request.Stop.Cancel();
            _pending.Clear();
        }
        if (!refresh && _pages.TryGetValue(key, out var hit) && hit.Expires > Environment.TickCount64)
        {
            _pages[key] = hit with { Used = ++_clock };
            return Task.FromResult(hit.Page);
        }
        _pages.Remove(key);
        // Leaving a page only cancels this waiter. A quick return joins the same request.
        if (_pending.TryGetValue(key, out var current)) return current.Task.WaitAsync(ct);
        if (_pending.Count >= 3)
        {
            var oldest = _pending.MinBy(p => p.Value.Started);
            _pending.Remove(oldest.Key);
            oldest.Value.Stop.Cancel();
        }
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var task = FetchAsync(key, load, stop);
        if (!task.IsCompleted) _pending[key] = (task, stop, ++_clock);
        return task.WaitAsync(ct);
    }

    private async Task<Listing> FetchAsync(Key key, Func<CancellationToken, Task<Listing>> load, CancellationTokenSource stop)
    {
        try
        {
            var result = await load(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (result.Charts.Count <= 128 && key.Page <= result.TotalPages)
            {
                _pages[key] = new(result, Environment.TickCount64 + 90_000, ++_clock);
                while (_pages.Count > 8 || _pages.Values.Sum(p => p.Page.Charts.Count) > 128)
                    _pages.Remove(_pages.MinBy(p => p.Value.Used).Key);
            }
            return result;
        }
        finally
        {
            if (_pending.TryGetValue(key, out var current) && current.Stop == stop) _pending.Remove(key);
            stop.Dispose();
        }
    }
}
