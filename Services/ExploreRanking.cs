using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.ViewModels;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    private sealed record ExplorePayload(byte[] Response, byte[]? Catalog);
    private static readonly PublicCache<ExplorePayload> ExploreCache = new(TimeSpan.FromMinutes(5));
    private static long _boardExpires;
    private sealed record Index(int Version, List<TimingZoneChart> Charts, long[] Weekly, bool TransfersEnabled,
        bool CommunityEnabled, long[]? WeeklyLatest = null, long WeeklyNext = 0, long[][]? Stats = null);

    // Persist only the ordered public chart metadata. Its exact UTF-8 digest identifies the base.
    private static async Task<ExplorePayload> DownloadExploreAsync()
    {
        var path = Path.Combine(CacheDir, "explore-v2.json");
        byte[]? prior = null;
        try
        {
            if (new FileInfo(path) is { Exists:true, Length: > 0 and < 33554432 })
                prior = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var tag = prior == null ? "-" : Convert.ToHexStringLower(SHA256.HashData(prior));
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + "charts?delivery=cdn-v1&explore=1");
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        request.Headers.Add("X-Explore-Base",tag);
        using var response = await Http.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        using var raw = new MemoryStream(bytes, writable:false);
        using Stream stream = bytes is [0x1f,0x8b,..] ? new GZipStream(raw, CompressionMode.Decompress) : raw;
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (!root.TryGetProperty("catalog",out var digest)) return new(bytes,null); // legacy server
        var from = root.GetProperty("base").GetString();
        if (from != "" && (prior == null || from != tag)) throw new InvalidDataException();
        if (prior != null && digest.GetString() == tag) return new(bytes,prior);
        using var previous = from == "" ? null : JsonDocument.Parse(prior!);
        var cards = previous?.RootElement.EnumerateArray().ToDictionary(c => c.GetProperty("chartUid").GetInt64()) ?? [];
        foreach (var card in root.GetProperty("charts").EnumerateArray())
            cards[card.GetProperty("chartUid").GetInt64()] = card;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var row in root.GetProperty("stats").EnumerateArray())
            {
                if (!cards.Remove(row[0].GetInt64(), out var card)) throw new InvalidDataException();
                writer.WriteRawValue(card.GetRawText(), skipInputValidation:true);
            }
            writer.WriteEndArray();
        }
        var catalog = buffer.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(catalog)) != digest.GetString())
            throw new InvalidDataException("Explore catalog mismatch");
        CacheWrite(path, catalog);
        return new(bytes,catalog);
    }

    private static async Task<Index> FetchExploreIndexAsync(CancellationToken ct)
    {
        // 跨期时跳过五分钟的目录缓存，盲盒与探索页仍共用请求
        var expires = Volatile.Read(ref _boardExpires);
        var refresh = expires > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expires;
        var payload = await ExploreCache.GetAsync(DownloadExploreAsync, ct, refresh);
        var bytes = payload.Response;
        return await Task.Run(() =>
        {
            using var raw = new MemoryStream(bytes, writable: false);
            using Stream stream = bytes is [0x1f, 0x8b, ..] ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            var page = JsonSerializer.Deserialize<Index>(stream, JsonSerializerOptions.Web);
            if (page is not { Version: 1, Charts: not null, Weekly: not null })
                throw new InvalidDataException("Missing explore index");
            if (payload.Catalog != null)
            {
                var charts = JsonSerializer.Deserialize<List<TimingZoneChart>>(payload.Catalog,JsonSerializerOptions.Web);
                if (charts == null || page.Stats == null || charts.Count != page.Stats.Length) throw new InvalidDataException();
                for (int i = 0; i < charts.Count; i++)
                {
                    var row = page.Stats[i];
                    if (row.Length != 3 || row[0] != charts[i].Uid) throw new InvalidDataException();
                    charts[i].DownloadCount = row[1];
                    charts[i].LikesCount = checked((int)row[2]);
                }
                page = page with { Charts = charts, Stats = null };
            }
            Volatile.Write(ref _boardExpires, page.WeeklyNext);
            return page;
        }, ct);
    }

    internal static async Task<TimingZoneChart?> DrawBlindBoxAsync(string? previousId, CancellationToken ct)
    {
        var page = await FetchExploreIndexAsync(ct).ConfigureAwait(false);
        if (!page.TransfersEnabled) return null;
        var pool = page.Charts.Where(c => c.Id != previousId && c.HasPreview && c.Sheets.Any(s => s.HasDifficulty)).ToArray();
        if (pool.Length == 0) return null;
        var chart = pool[Random.Shared.Next(pool.Length)];
        PrepareChart(chart, page.TransfersEnabled, page.CommunityEnabled);
        return chart;
    }

    private static Task<ExploreRanking.Pick[]> RankAsync(Index page, ExploreRanking.Board board,
        ExploreRanking.Feedback feedback, string? account, string? path, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var manual = new Dictionary<string,int>();
            try
            {
                if (path != null && File.Exists(path))
                    manual = JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllBytes(path)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            ct.ThrowIfCancellationRequested();
            var picks = ExploreRanking.Select(page.Charts, board, feedback, manual,
                Ioc.Default.GetRequiredService<IChartIndexService>().InstalledCharts(), DateTimeOffset.UtcNow, account ?? "");
            foreach (var pick in picks)
            {
                ct.ThrowIfCancellationRequested();
                PrepareChart(pick.Chart, page.TransfersEnabled, page.CommunityEnabled);
            }
            return picks;
        }, ct);
    }
}

internal static partial class ExploreRanking
{
    public static event Action? Changed;
    internal static void NotifyChanged(bool catalog = false)
    {
        TimingZoneService.InvalidateExplorePicks(catalog);
        Changed?.Invoke();
    }
    internal sealed record Feedback(HashSet<long> Own, HashSet<long> Liked, HashSet<long> Followed, HashSet<long> Downloaded,
        Clear[]? Clears = null);
    internal sealed record Clear(long Number, string Hash, long Last, int Count, int Days);
    internal sealed record Pick(TimingZoneChart Chart, string Reason, string? Tag = null);
    internal const int BoardSize = 2;
    internal sealed record Board(TimingZoneChart[] Weekly, TimingZoneChart[] Latest, long NextAt = 0);

    internal static TimingZoneChart[] Latest(IEnumerable<TimingZoneChart> charts, TimingZoneChart[] weekly)
    {
        if (weekly.Length >= BoardSize) return [];
        // Archive import timestamps and file replacement dates aren't original release dates.
        return charts.Where(c => !weekly.Contains(c) && c.Sheets.Any(s => s.HasDifficulty))
            .OrderByDescending(c => c.FirstPublished > 0 ? c.FirstPublished
                : !c.Library && c.UploadedAt is DateTime time ? new DateTimeOffset(time).ToUnixTimeSeconds() : 0)
            .ThenByDescending(c => c.Uid)
            .DistinctBy(c => c.Id)
            .Take(BoardSize - weekly.Length).ToArray();
    }
    private sealed record Candidate(Pick Pick, double Score, bool Explore, bool LowRated, uint Tie)
    {
        public TimingZoneChart Chart => Pick.Chart;
    }
    internal static string Key(string title, string? artist, string? charter) =>
        $"{title.Trim()}\n{artist?.Trim()}\n{charter?.Trim()}";
    private static string Song(TimingZoneChart c) => $"{c.Title.Trim()}\n{c.Artist.Trim()}";
    private static string Author(TimingZoneChart c) =>
        Named(c.Charter) ? c.Charter.Trim() : $"unknown:{c.Uid}";

    private static double? Level(MdmcSheet s) => double.TryParse(s.Difficulty.Trim().TrimEnd('+'),
        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var x) && x is > 0 and < 30 ? x : null;

    private static IEnumerable<string> Tags(TimingZoneChart c, int slot)
    {
        IEnumerable<string> tags = c.ChartTags?.GetValueOrDefault(0) ?? [];
        if (slot != 0) tags = tags.Concat(c.ChartTags?.GetValueOrDefault(slot) ?? []);
        if (c.HasTiming) tags = tags.Append("Timing");
        if (c.Features.HasVideo) tags = tags.Append("Video");
        if (c.Features.HasTalk) tags = tags.Append("Talk");
        // A preference for electronic music includes its more specific styles.
        if (tags.Any(t => t is "Artcore" or "Hardcore" or "JCore" or "Speedcore" or "DnB" or "FutureBass" or "Trance" or "House" or "~Techno"))
            tags = tags.Append("Electronic");
        return tags.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static uint Shuffle(string seed, long uid)
    {
        uint h = 2166136261;
        foreach (var ch in seed) h = unchecked((h ^ ch) * 16777619);
        h ^= (uint)uid;
        h = unchecked((h ^ (h >> 16)) * 0x7feb352d);
        return h ^ (h >> 15);
    }

    internal static Board GetBoard(List<TimingZoneChart> charts, long[] weekly, long[]? latest = null, long nextAt = 0)
    {
        var byUid = charts.ToDictionary(c => c.Uid);
        var top = weekly.Where(byUid.ContainsKey).Distinct().Take(BoardSize).Select(uid => byUid[uid]).ToArray();
        var fixedLatest = (latest ?? []).Where(byUid.ContainsKey).Distinct().Select(uid => byUid[uid])
            .Where(c => !top.Contains(c) && c.Sheets.Any(s => s.HasDifficulty)).Take(BoardSize - top.Length).ToArray();
        var missing = Latest(charts, [..top, ..fixedLatest]);
        return new(top, [..fixedLatest, ..missing], nextAt);
    }

    internal static Pick[] Select(List<TimingZoneChart> charts, Board board, Feedback feedback,
        Dictionary<string,int> manual, HashSet<string> installed, DateTimeOffset now, string account)
    {
        var sidebar = board.Weekly.Concat(board.Latest).ToHashSet();
        var scores = charts.Where(c => c.Heat > 0).Select(c => c.Heat).Order().ToArray();
        var heat = scores.Select((h,i) => (h,i)).GroupBy(x => x.h)
            .ToDictionary(g => g.Key, g => g.Average(x => x.i) / Math.Max(1, scores.Length-1));
        var profile = new Preferences(charts, feedback, now);
        var cold = profile.TagsLearned.Count == 0 && profile.Played.Count == 0 && feedback.Liked.Count == 0 &&
            feedback.Downloaded.Count == 0 && feedback.Followed.Count == 0 &&
            !manual.Any(x => !x.Key.StartsWith('$') && x.Value is 1 or 2 or 4 or 5);
        var seed = account + "/" + now.ToUnixTimeSeconds()/21600;
        var candidates = new List<Candidate>();
        foreach (var c in charts)
        {
            if ((!c.Library && feedback.Own.Contains(c.Uid)) || feedback.Liked.Contains(c.Uid) || feedback.Downloaded.Contains(c.Uid) ||
                profile.Played.Contains(c.Uid) ||
                installed.Contains(Key(c.Title,c.Artist,c.Charter))) continue;
            var tie = Shuffle(seed,c.Uid);
            Candidate? best = null;
            foreach (var sheet in c.Sheets.Where(s => s.HasDifficulty))
            {
                if (sheet.ChartHash != null && profile.FamiliarHashes.Contains(sheet.ChartHash)) continue;
                var tags = Tags(c,sheet.Slot).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var v = c.Vectors?.GetValueOrDefault(sheet.Slot);
                if (v is { Length: 10 })
                {
                    // These estimates only match personal preferences for this difficulty.
                    if (v[3] >= 25) tags.Add("Jacks");
                    if (v[4] >= 17) tags.Add("Alternating");
                    if (v[5] >= 50) tags.Add("Chords");
                    if (v[6] >= 80) tags.Add("Holds");
                    if (v[7] >= 44) tags.Add("Mash");
                    if (v[0] >= 67) tags.Add("Dense");
                    if (v[2] >= 55) tags.Add("Sustain");
                    if (v[1] >= 65 && v[1] >= v[0] * 1.26) tags.Add("Burst");
                    if (v[0] >= 67 || v[2] >= 55) tags.Add("Stamina");
                    if (v[0] < 35 && v[1] < 45) tags.Add("Casual");
                    if (v[8] > 60 && v[1] > 55) tags.Add("Technical");
                    if (v[0] >= 45 && v[8] < 40 && v[3] < 25) tags.Add("Flow");
                }
                // 缺失的特征不参与加分
                double score = .5, strongest = 0;
                string reason = "Discover";
                string? matchedTag = null;
                void Add(double lift, string why, string? tag = null)
                {
                    score += lift;
                    if (lift <= strongest) return;
                    strongest = lift;
                    reason = why;
                    matchedTag = tag;
                }

                double music = 0, style = 0;
                string? musicTag = null, styleTag = null;
                int lowest = 3;
                foreach (var tag in tags)
                {
                    var stars = manual.GetValueOrDefault(tag);
                    if (stars is 1 or 2) lowest = Math.Min(lowest,stars);
                    var learned = profile.TagsLearned.GetValueOrDefault(tag);
                    // 手动评分时自定义标签与预设标签同权
                    double affinity = stars is >= 1 and <= 5 ? (stars-3)/2d :
                        learned/(learned+4) * (tag.StartsWith('~') ? .65 : 1);
                    if (InterestViewModel.IsMusic(tag))
                    {
                        if (affinity > music) { music = affinity; musicTag = tag; }
                    }
                    else if (affinity > style) { style = affinity; styleTag = tag; }
                }
                Add(.30*music, "Music", musicTag);
                Add(.20*style, "Style", styleTag);
                var similarity = profile.Similarity(v);
                if (similarity >= .25) Add(.16*similarity, "Similar");
                else score += .16*similarity; // 弱匹配只影响排序
                if (profile.Center is double center && Level(sheet) is double level)
                    Add(.12*(Math.Exp(-.5*Math.Pow((level-center)/1.5,2))-.5), "Level");
                var followed = !c.Library && feedback.Followed.Contains(c.Uid);
                var author = profile.Authors.GetValueOrDefault(Author(c));
                var artist = profile.Artists.GetValueOrDefault(c.Artist.Trim());
                if (followed) Add(.12, "Followed");
                else if (author >= 1.5) Add(.12*author/(author+5), "Creator");
                if (artist >= 1.5) Add(.15*artist/(artist+4), "Artist");
                var personal = strongest >= .035 && (music > 0 || style > 0 || similarity >= .25 ||
                    followed || author >= 1.5 || artist >= 1.5);
                if (c.Heat > 0) Add(.04*(scores.Length > 1 ? heat[c.Heat] : 1), "Hot");
                var age = now.ToUnixTimeSeconds() - c.FirstPublished;
                if (c.FirstPublished > 0 && age is >= 0 and <= 1209600) Add(.03*Math.Pow(.5,age/1209600d), "Fresh");
                if (lowest == 1) score = Math.Min(.35,score);
                if (lowest == 2) score -= .18;
                if (best == null || (best.LowRated && lowest == 3) || (best.LowRated == (lowest < 3) && score > best.Score))
                    best = new(new Pick(c,reason,matchedTag),score,lowest > 2 && personal,lowest < 3,tie);
            }
            if (best != null) candidates.Add(best);
        }

        var ranked = candidates.OrderByDescending(x => x.Score).ThenBy(x => x.Tie).ToList();
        var picks = new List<Pick>();
        bool Take(IEnumerable<Candidate> pool, int relax = 0, string? source = null)
        {
            foreach (var x in pool)
            {
                if (picks.Any(y => y.Chart.Uid == x.Chart.Uid || Song(y.Chart).Equals(Song(x.Chart),StringComparison.OrdinalIgnoreCase))) continue;
                if (relax < 2 && picks.Any(y => Author(y.Chart).Equals(Author(x.Chart),StringComparison.OrdinalIgnoreCase))) continue;
                if (relax < 1 && Named(x.Chart.Artist) && picks.Any(y =>
                        y.Chart.Artist.Trim().Equals(x.Chart.Artist.Trim(),StringComparison.OrdinalIgnoreCase))) continue;
                if (relax < 1 && sidebar.Contains(x.Chart) && picks.Any(y => sidebar.Contains(y.Chart))) continue;
                picks.Add(source == null ? x.Pick : new Pick(x.Chart,source));
                return true;
            }
            return false;
        }
        void Fill(List<Candidate> pool, int target)
        {
            for (var relax = 0; relax <= 2 && picks.Count < target; relax++)
                while (picks.Count < target && Take(pool,relax)) { }
        }
        var recent = ranked.Where(x => x.Chart.FirstPublished > 0 &&
            now.ToUnixTimeSeconds()-x.Chart.FirstPublished is >= 0 and <= 1209600);
        if (cold)
        {
            var popular = ranked.Where(x => x.Chart.Heat > 0).OrderByDescending(x => x.Chart.Heat).ToList();
            Take(popular, source: "Hot");
            Take(popular, source: "Hot");
            Take(recent.OrderBy(x => x.Tie), source: "Fresh");
            while (picks.Count < 3 && Take(ranked.OrderBy(x => x.Tie))) { }
            var seen = picks.SelectMany(p => Tags(p.Chart,0)).ToHashSet();
            Take(ranked.Where(x => Tags(x.Chart,0).Any(t => InterestViewModel.IsMusic(t) && !seen.Contains(t))).OrderBy(x => x.Tie), source: "Different");
        }
        else
        {
            // 前两首优先保留明确匹配，再考虑曲师多样性
            var matches = ranked.Where(x => x.Explore).ToList();
            var preferred = ranked.Where(x => !x.LowRated).ToList();
            Fill(matches,2);
            Fill(preferred,3);
            if (!Take(recent.Where(x => x.Explore).Take(10).OrderBy(x => x.Tie)))
                Take(ranked.Where(x => x.Explore).Take(20).OrderBy(x => x.Tie));
            if (picks.Count == 3)
                Take(preferred.Where(x => x.Score >= .45 && !profile.Authors.ContainsKey(Author(x.Chart))).Take(100).OrderBy(x => x.Tie));
            Fill(preferred,4);
        }
        Fill(ranked,4);
        // 首屏之后按推荐顺序追加其余候选并去重
        var ids = picks.Select(p => p.Chart.Uid).ToHashSet();
        var songs = picks.Select(p => Song(p.Chart)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ranked)
        {
            var chart = item.Chart;
            if (ids.Contains(chart.Uid) || !songs.Add(Song(chart))) continue;
            ids.Add(chart.Uid);
            picks.Add(item.Pick);
        }
        return picks.ToArray();
    }
}
