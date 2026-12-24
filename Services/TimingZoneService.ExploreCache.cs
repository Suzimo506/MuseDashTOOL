using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    // Store only the visible chart metadata. Never persist account feedback, grants or signed URLs.
    private static readonly JsonSerializerOptions CardJson = new(JsonSerializerDefaults.Web)
    {
        IgnoreReadOnlyProperties = true
    };
    private sealed record Cards<T>(T Content, bool Transfers, bool Community);
    private static readonly object ExploreGate = new();
    private static int _exploreRevision;
    private const int CachedPicks = 16;
    private sealed record Deck(int Session, string Path, DateTime Time, ExploreRanking.Pick[] Picks);
    private static Deck? _deck;

    private static string BoardPath => Path.Combine(CacheDir, "weekly-v2.json");
    private static string PicksPath(string? account)
    {
        var scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (MailSessionPath() ?? "") + "/" + (account ?? "guest"))));
        return Path.Combine(CacheDir, $"picks-v3-{scope}.json");
    }

    internal static void InvalidateExplorePicks(bool catalog = false)
    {
        if (catalog) InvalidatePackCatalog();
        lock (ExploreGate)
        {
            ++_exploreRevision;
            _deck = null;
            if (catalog) ExploreCache.Clear();
            try
            {
                if (catalog) File.Delete(BoardPath);
                File.Delete(PicksPath(TimingUploadPage.AvatarKey));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Snapshot? ReadCards(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file is { Exists: true, Length: > 0 and <= 524288 } &&
                (DateTime.UtcNow - file.LastWriteTimeUtc).TotalHours is >= 0 and < 24)
                return new(File.ReadAllBytes(path), file.LastWriteTimeUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static T DecodeCards<T>(byte[] bytes)
    {
        var data = JsonSerializer.Deserialize<Cards<T>>(bytes, CardJson) ?? throw new InvalidDataException();
        IEnumerable<TimingZoneChart> charts = data.Content switch
        {
            ExploreRanking.Board { Weekly: not null, Latest: not null } board when
                board.Weekly.Length + board.Latest.Length <= 3 => board.Weekly.Concat(board.Latest),
            ExploreRanking.Pick[] { Length: <= CachedPicks } picks => picks.Select(p => p.Chart),
            _ => throw new InvalidDataException()
        };
        foreach (var chart in charts)
            PrepareChart(chart, data.Transfers, data.Community);
        return data.Content;
    }

    internal static async Task ExploreAsync(Action<ExploreRanking.Board> showBoard,
        Action<ExploreRanking.Pick[]> showPicks, CancellationToken ct)
    {
        var session = TimingUploadPage.SessionVersion;
        var account = TimingUploadPage.AvatarKey;
        var interests = LocalAccountPreferences.InterestPath;
        var picksPath = PicksPath(account);
        var revision = Volatile.Read(ref _exploreRevision);
        bool Current() => !ct.IsCancellationRequested && revision == Volatile.Read(ref _exploreRevision)
            && session == TimingUploadPage.SessionVersion;

        async Task<Snapshot?> Restore<T>(string path, Action<T> show)
        {
            var snap = await Task.Run(() => ReadCards(path), ct);
            if (snap == null || !Current()) return null;
            try
            {
                show(DecodeCards<T>(snap.Bytes));
                return snap;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or NullReferenceException)
            {
                return null;
            }
        }

        ExploreRanking.Board? previousBoard = null;
        var cachedBoard = await Restore<ExploreRanking.Board>(BoardPath, board =>
        {
            previousBoard = board;
            if (board.NextAt == 0 || board.NextAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) showBoard(board);
        });
        if (!Current()) return;
        var cutoff = DateTime.UtcNow.AddMinutes(-2);
        Deck? deck;
        lock (ExploreGate) deck = _deck;
        if (deck != null && deck.Session == session && deck.Path == picksPath &&
            deck.Time > cutoff && cachedBoard?.Time > cutoff &&
            (previousBoard?.NextAt == 0 || previousBoard?.NextAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            showPicks(deck.Picks);
            return;
        }
        var cachedPicks = await Restore(picksPath, showPicks);
        if (!Current()) return;

        async Task Publish<T>(string file, Snapshot? old, T value, Index page, Action<T>? show = null)
        {
            if (!Current()) return;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Cards<T>(value, page.TransfersEnabled, page.CommunityEnabled), CardJson);
            // Recreate view models so likes, playback and UI state never mutate the ranking input.
            if (show != null && (old == null || !old.Bytes.AsSpan().SequenceEqual(bytes)))
                show(DecodeCards<T>(bytes));
            await Task.Run(() =>
            {
                lock (ExploreGate)
                    if (Current()) CacheWrite(file, bytes);
            }, ct);
        }

        Index page;
        try { page = await FetchExploreIndexAsync(ct); }
        catch
        {
            if (Current() && previousBoard is { NextAt: > 0 } &&
                previousBoard.NextAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) showBoard(previousBoard);
            throw;
        }
        if (!Current()) return;
        var board = ExploreRanking.GetBoard(page.Charts, page.Weekly, page.WeeklyLatest, page.WeeklyNext);
        await Publish(BoardPath, cachedBoard, board, page, showBoard);
        if (!Current()) return;

        ExploreRanking.Feedback feedback = new([], [], [], []);
        if (account != null)
        {
            try
            {
                feedback = await TimingUploadPage.SocialAsync<ExploreRanking.Feedback>(
                    new { assets = "explore" }, ct, binding: true, expectedAccount: account);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                RuntimeLog.Write("Explore", e.GetType().Name);
                if (cachedPicks != null) return;
            }
        }
        if (!Current()) return;
        var picks = await RankAsync(page, board, feedback, account, interests, ct);
        if (!Current()) return;
        // The index is already in memory. Keep the full ranking for navigation, but
        // cache just a small opening on disk and load artwork only for the active card.
        lock (ExploreGate)
        {
            if (!Current()) return;
            _deck = new(session, picksPath, DateTime.UtcNow, picks);
        }
        showPicks(picks);
        var preview = picks.Take(CachedPicks).ToArray();
        await Publish(picksPath, cachedPicks, preview, page);
    }
}
