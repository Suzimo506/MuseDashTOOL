using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class ExploreRanking
{
    private readonly record struct Activity(DateTimeOffset Last, int Count, int Days)
    {
        public double Weight(DateTimeOffset now) =>
            (2 + .4 * Math.Min(3, Math.Log2(Count)) + .6 * Math.Min(3, Math.Log2(Days))) *
            Math.Pow(.5, (now - Last).TotalDays / 30);
    }

    private static Dictionary<(long, string), Activity> History(Feedback feedback, DateTimeOffset now)
    {
        var result = new Dictionary<(long, string), Activity>();
        var cutoff = now.AddDays(-90);
        foreach (var clear in feedback.Clears ?? [])
        {
            if (clear.Hash is not { Length: 32 } || clear.Count < 1 ||
                clear.Last < cutoff.ToUnixTimeSeconds() || clear.Last > now.ToUnixTimeSeconds()) continue;
            var key = (clear.Number, clear.Hash.ToLowerInvariant());
            result[key] = new Activity(DateTimeOffset.FromUnixTimeSeconds(clear.Last), clear.Count,
                Math.Clamp(clear.Days, 1, clear.Count));
        }
        return result;
    }

    private static bool Named(string? value) => value?.Trim() is { Length: > 0 } name &&
        name is not ("?" or "-" or "未知" or "佚名") && !name.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

    private sealed class Preferences
    {
        public readonly HashSet<long> Played = [];
        public readonly Dictionary<string,double> TagsLearned = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,double> Artists = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string,double> Authors = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> FamiliarHashes = new(StringComparer.OrdinalIgnoreCase);
        public readonly double? Center;
        private readonly (int[] Vector,double Weight)[] _examples;

        public Preferences(List<TimingZoneChart> charts, Feedback feedback, DateTimeOffset now)
        {
            var history = History(feedback, now);
            var vectors = new List<(int[] Vector,double Weight)>();
            var levels = new List<(double Level, double Weight)>();
            var recentCharts = 0;
            foreach (var c in charts)
            {
                var liked = feedback.Liked.Contains(c.Uid);
                var downloaded = feedback.Downloaded.Contains(c.Uid);
                var played = new List<(MdmcSheet Sheet, double Weight, bool Recent)>();
                foreach (var s in c.Sheets)
                {
                    if (!s.HasDifficulty || s.ChartHash is not { Length: 32 } hash) continue;
                    if (liked || downloaded) FamiliarHashes.Add(hash);
                    if (!history.TryGetValue((c.Uid,hash.ToLowerInvariant()), out var activity)) continue;
                    Played.Add(c.Uid);
                    FamiliarHashes.Add(hash);
                    played.Add((s,activity.Weight(now),(now-activity.Last).TotalDays <= 30));
                }
                if (!liked && !downloaded && played.Count == 0) continue;
                double total = played.Sum(x => x.Weight);
                // 点赞与通关合并计分，限制单曲影响
                double strength = Math.Min(6, (liked ? 4 : 0) + Math.Min(4, total));
                if (downloaded) strength = Math.Max(strength, .6);
                if (Named(c.Artist)) Add(Artists,c.Artist.Trim(),strength);
                if (Named(c.Charter)) Add(Authors,c.Charter.Trim(),strength);
                foreach (var tag in Tags(c,0)) Add(TagsLearned,tag,strength);

                if (played.Count == 0)
                {
                    var playable = c.Sheets.Where(s => s.HasDifficulty).Take(2).ToArray();
                    if (playable.Length != 1) continue;
                    played.Add((playable[0],1,false));
                    total = 1;
                }
                var recentWeight = played.Where(x => x.Recent && Level(x.Sheet).HasValue).Sum(x => x.Weight);
                if (recentWeight > 0) recentCharts++;
                foreach (var (sheet,weight,recent) in played)
                {
                    var share = strength * weight / total;
                    foreach (var tag in Tags(c,sheet.Slot).Except(Tags(c,0),StringComparer.OrdinalIgnoreCase))
                        Add(TagsLearned,tag,share);
                    if (c.Vectors?.GetValueOrDefault(sheet.Slot) is { Length: 10 } v)
                        vectors.Add((v,share));
                    if (recent && Level(sheet) is double level) levels.Add((level,weight/recentWeight));
                }
            }
            if (recentCharts >= 3)
            {
                double halfway = recentCharts * .5;
                foreach (var item in levels.OrderBy(x => x.Level))
                    if ((halfway -= item.Weight) <= 0) { Center = item.Level; break; }
            }
            // 保留不同手感的代表样本并限制匹配开销
            _examples = vectors.OrderByDescending(x => x.Weight).Take(64).ToArray();
        }

        private static void Add(Dictionary<string,double> values, string key, double weight) =>
            values[key] = values.GetValueOrDefault(key) + weight;

        public double Similarity(int[]? candidate)
        {
            if (candidate is not { Length: 10 }) return 0;
            double best = 0, second = 0;
            foreach (var (v,weight) in _examples)
            {
                double squared = 0;
                for (int i = 0; i < 10; ++i)
                {
                    double delta = v[i] - candidate[i];
                    squared += delta * delta;
                }
                var match = Math.Min(1,weight/4) * Math.Exp(-squared/(2*10*20*20));
                if (match > best) { second = best; best = match; }
                else if (match > second) second = match;
            }
            return .8*best + .2*second;
        }
    }
}
