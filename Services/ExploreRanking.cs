using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.ViewModels;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    private static readonly PublicCache<byte[]> ExploreCache = new(TimeSpan.FromMinutes(5));
    private sealed record Index(int Version, List<TimingZoneChart> Charts, long[] Weekly, bool TransfersEnabled, bool CommunityEnabled);

    internal static async Task<ExploreRanking.Selection> ExploreAsync(CancellationToken ct)
    {
        var account = TimingUploadPage.AvatarKey;
        var path = LocalAccountPreferences.InterestPath;
        var bytes = await ExploreCache.GetAsync(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + "charts?delivery=cdn-v1&explore=1");
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }, ct);
        ExploreRanking.Feedback feedback = new([], [], [], []);
        if (account != null)
        {
            try
            {
                feedback = await TimingUploadPage.SocialAsync<ExploreRanking.Feedback>(
                    new { assets = "explore" }, ct, binding: true, expectedAccount: account);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        var game = Ioc.Default.GetRequiredService<IConfigService>().Config.GamePath;
        return await Task.Run(() =>
        {
            using var raw = new MemoryStream(bytes, writable: false);
            using Stream stream = bytes is [0x1f, 0x8b, ..] ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            var page = JsonSerializer.Deserialize<Index>(stream, JsonSerializerOptions.Web);
            if (page is not { Version: 1, Charts: not null, Weekly: not null })
                throw new InvalidDataException("Missing explore index");
            var manual = new Dictionary<string,int>();
            try
            {
                if (path != null && File.Exists(path))
                    manual = JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllBytes(path)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            var plays = new List<ExploreRanking.Play>();
            if (manual.GetValueOrDefault("$replays") == 1 && !string.IsNullOrWhiteSpace(game))
            {
                try
                {
                    foreach (var item in Ioc.Default.GetRequiredService<ReplayService>().Load(game, ct, recentLimit: 1000))
                        if (item.Card is { Cleared: true, Chart: { IsCustom: true, CustomChartMd5.Length: 32 } chart } card)
                            plays.Add(new(chart.CustomChartMd5, card.RecordedAtUtc));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var selection = ExploreRanking.Select(page.Charts, page.Weekly, feedback, manual, plays,
                Ioc.Default.GetRequiredService<IChartIndexService>().InstalledCharts(), DateTimeOffset.UtcNow, account ?? "");
            foreach (var chart in selection.Picks.Select(p => p.Chart).Concat(selection.Weekly).Concat(selection.Latest).Distinct())
                PrepareChart(chart, page.TransfersEnabled, page.CommunityEnabled);
            return selection;
        }, ct);
    }
}

internal static class ExploreRanking
{
    public static event Action? Changed;
    internal static void NotifyChanged() => Changed?.Invoke();
    internal sealed record Feedback(HashSet<long> Own, HashSet<long> Liked, HashSet<long> Followed, HashSet<long> Downloaded);
    internal sealed record Pick(TimingZoneChart Chart, string Reason, string? Tag = null);
    internal sealed record Selection(Pick[] Picks, TimingZoneChart[] Weekly, TimingZoneChart[] Latest);

    internal static TimingZoneChart[] Latest(IEnumerable<TimingZoneChart> charts, TimingZoneChart[] weekly)
    {
        if (weekly.Length >= 3) return [];
        // Archive import timestamps and file replacement dates aren't original release dates.
        return charts.Where(c => !weekly.Contains(c) && c.Sheets.Any(s => s.HasDifficulty))
            .OrderByDescending(c => c.FirstPublished > 0 ? c.FirstPublished
                : !c.Library && c.UploadedAt is DateTime time ? new DateTimeOffset(time).ToUnixTimeSeconds() : 0)
            .ThenByDescending(c => c.Uid)
            .DistinctBy(c => c.Id)
            .Take(3 - weekly.Length).ToArray();
    }
    internal sealed record Play(string Hash, DateTimeOffset When);
    private sealed record Candidate(Pick Pick, double Score, bool Explore, uint Tie)
    {
        public TimingZoneChart Chart => Pick.Chart;
    }
    internal static string Key(string title, string? artist, string? charter) =>
        $"{title.Trim()}\n{artist?.Trim()}\n{charter?.Trim()}";
    private static string Author(TimingZoneChart c) => c.Library ? "sheet:" + c.Charter.Trim() : "user:" + c.Uploader;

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

    internal static Selection Select(List<TimingZoneChart> charts, long[] weekly, Feedback feedback,
        Dictionary<string,int> manual, List<Play> plays, HashSet<string> installed, DateTimeOffset now, string account)
    {
        var byUid = charts.ToDictionary(c => c.Uid);
        var top = weekly.Where(byUid.ContainsKey).Distinct().Take(3).Select(uid => byUid[uid]).ToArray();
        var latest = Latest(charts, top);
        var sidebar = top.Concat(latest).ToHashSet();
        var scores = charts.Where(c => c.Heat > 0).Select(c => c.Heat).Order().ToArray();
        var heat = scores.Select((h,i) => (h,i)).GroupBy(x => x.h)
            .ToDictionary(g => g.Key, g => g.Average(x => x.i) / Math.Max(1, scores.Length-1));
        var history = plays.Where(p => (now-p.When).TotalDays is >= 0 and <= 90)
            .GroupBy(p => p.Hash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Latest: g.Max(p => p.When), Repeat: g.Select(p => p.When.UtcDateTime.Date).Distinct().Count()>1),
                StringComparer.OrdinalIgnoreCase);
        var learned = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        var authors = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var levels = new List<double>();
        var vectors = new List<(int[] V, double Weight)>();
        foreach (var chart in charts)
        {
            bool liked = feedback.Liked.Contains(chart.Uid);
            if (liked) authors[Author(chart)] = authors.GetValueOrDefault(Author(chart)) + 1;
            double weight = liked ? 4 : feedback.Downloaded.Contains(chart.Uid) ? 1 : 0;
            var sheet = chart.Sheets.Where(s => s.HasDifficulty && s.ChartHash != null && history.ContainsKey(s.ChartHash))
                .MaxBy(s => history[s.ChartHash!].Latest);
            if (sheet != null)
            {
                var play = history[sheet.ChartHash!];
                weight = Math.Max(weight, (play.Repeat ? 3 : 2) * Math.Pow(.5, (now-play.Latest).TotalDays/30));
                if ((now-play.Latest).TotalDays <= 30 && Level(sheet) is double level) levels.Add(level);
            }
            if (weight == 0) continue;
            foreach (var tag in Tags(chart,sheet?.Slot ?? 0))
                learned[tag] = learned.GetValueOrDefault(tag) + weight;
            // A song-level like/download cannot identify a specific difficulty on a multi-sheet chart.
            var playable = chart.Sheets.Where(s => s.HasDifficulty).ToArray();
            sheet ??= playable.Length == 1 ? playable[0] : null;
            if (sheet != null && chart.Vectors?.GetValueOrDefault(sheet.Slot) is { Length: 10 } v)
                vectors.Add((v,weight));
        }

        levels.Sort();
        double? center = levels.Count >= 5 ? (levels[(levels.Count-1)/2]+levels[levels.Count/2])/2 : null;
        var vectorWeight = vectors.Sum(x => x.Weight);
        var profile = Enumerable.Range(0,10).Select(i => vectors.Sum(x => x.Weight*x.V[i])/Math.Max(.001,vectorWeight)).ToArray();
        var cold = learned.Count == 0 && vectors.Count == 0 && feedback.Followed.Count == 0 &&
            !manual.Any(x => !x.Key.StartsWith('$') && x.Value is >= 1 and <= 5);
        var activeGroups = learned.Keys.Concat(manual.Where(x => x.Value > 0 && !x.Key.StartsWith('$')).Select(x => x.Key))
            .Select(InterestViewModel.IsMusic).Distinct().ToArray();
        var seed = account + "/" + now.ToUnixTimeSeconds()/21600;
        var candidates = new List<Candidate>();
        foreach (var c in charts)
        {
            if ((!c.Library && feedback.Own.Contains(c.Uid)) || feedback.Liked.Contains(c.Uid) || feedback.Downloaded.Contains(c.Uid) ||
                installed.Contains(Key(c.Title,c.Artist,c.Charter))) continue;
            var tie = Shuffle(seed,c.Uid);
            Candidate? best = null;
            foreach (var sheet in c.Sheets.Where(s => s.HasDifficulty))
            {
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
                double sum=0, weights=0;
                // Explain the strongest positive contribution on the same difficulty that won the ranking.
                double strongest = 0;
                string reason = "Discover";
                string? matchedTag = null;
                void Add(double value, double w, string why, string? tag = null)
                {
                    sum += value*w;
                    weights += w;
                    double lift = (value - .5) * w;
                    if (lift <= strongest) return;
                    strongest = lift;
                    reason = why;
                    matchedTag = tag;
                }
                var positive = false;
                var low = false;
                var penalize = false;
                foreach (bool music in activeGroups)
                {
                    double total = 0, bestValue = 0;
                    int count = 0;
                    string? match = null;
                    foreach (var tag in tags)
                    {
                        if (InterestViewModel.IsMusic(tag) != music) continue;
                        var stars = manual.GetValueOrDefault(tag);
                        var p = learned.GetValueOrDefault(tag);
                        if (stars == 0 && p == 0) continue;
                        var value = stars is >= 1 and <= 5 ? (stars-3)/2d : p/(p+4);
                        if (tag.StartsWith('~')) value *= .3;
                        total += (value+1)/2;
                        count++;
                        if (value > bestValue) { bestValue = value; match = tag; }
                        positive |= value > 0;
                        low |= stars is 1 or 2;
                        penalize |= stars == 1;
                    }
                    Add(count > 0 ? total/count : .5, music ? 25 : 10, music ? "Music" : "Style", match);
                }
                if (vectorWeight > 0 && v is { Length: 10 })
                {
                    var distance = profile.Select((x,i) => Math.Pow((x-v[i])/30,2)).Average();
                    Add(Math.Exp(-.5*distance),30 * Math.Min(1,vectorWeight/4), "Similar");
                    positive |= distance < .5;
                }
                if (center.HasValue && Level(sheet) is double level)
                    Add(Math.Exp(-.5*Math.Pow((level-center.Value)/1.5,2)),15, "Level");
                var followed = !c.Library && feedback.Followed.Contains(c.Uid);
                if (authors.Count > 0 || feedback.Followed.Count > 0)
                    Add(followed ? 1 : authors.GetValueOrDefault(Author(c)) >= 2 ? .85 : .5,10, followed ? "Followed" : "Author");
                if (scores.Length >= 2) Add(heat.GetValueOrDefault(c.Heat),5, "Hot");
                Add(c.FirstPublished > 0 ? Math.Pow(.5,Math.Max(0,now.ToUnixTimeSeconds()-c.FirstPublished)/1209600d) : .5,5, "Fresh");
                double score = weights == 0 ? .5 : sum/weights;
                if (penalize) score = Math.Min(.35,score);
                if (best == null || score > best.Score) best = new(new Pick(c,reason,matchedTag),score,!low && (positive || followed),tie);
            }
            if (best != null) candidates.Add(best);
        }

        var ranked = candidates.OrderByDescending(x => x.Score).ThenBy(x => x.Tie).ToList();
        var picks = new List<Pick>();
        bool Take(IEnumerable<Candidate> pool, int relax = 0, string? source = null)
        {
            foreach (var x in pool)
            {
                if (picks.Any(y => y.Chart.Uid == x.Chart.Uid || y.Chart.Title == x.Chart.Title && y.Chart.Artist == x.Chart.Artist)) continue;
                if (relax < 2 && picks.Any(y => Author(y.Chart) == Author(x.Chart))) continue;
                if (relax < 1 && sidebar.Contains(x.Chart) && picks.Any(y => sidebar.Contains(y.Chart))) continue;
                picks.Add(source == null ? x.Pick : new Pick(x.Chart,source));
                return true;
            }
            return false;
        }
        var recent = ranked.Where(x => x.Chart.FirstPublished > now.ToUnixTimeSeconds()-14*86400);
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
            while (picks.Count < 3 && Take(ranked)) { }
            if (!Take(recent.Where(x => x.Explore).Take(10).OrderBy(x => x.Tie)))
                Take(ranked.Where(x => x.Explore).Take(20).OrderBy(x => x.Tie));
            if (picks.Count == 3)
                Take(ranked.Where(x => x.Score >= .45 && !authors.ContainsKey(Author(x.Chart))).Take(100).OrderBy(x => x.Tie));
        }
        for (var relax=0; relax<=2 && picks.Count<4; relax++)
            while (picks.Count < 4 && Take(ranked,relax)) { }
        return new(picks.ToArray(), top, latest);
    }
}
