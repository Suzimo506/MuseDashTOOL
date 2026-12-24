using System.Text.Json;

namespace MdModManager.Services;

// Rank, targets and gains come from BetterMD, not the online leaderboard.
public sealed record RatedSong(string Uid, int Difficulty, double Constant, bool Excluded, string? Song,
    int? Score, double? Accuracy, int? Evaluate, bool FC, int? Combo, int? Rank, double? Rate,
    int? TargetPercent, double? MaximumGain)
{
    public int Level => Math.Clamp((int)Math.Floor(Constant), 1, 12);
    public bool Gold => Evaluate >= 6;
    public string Position => Rank is > 0 ? $"#{Rank}" : "—";
    public bool Counted => Rank is > 0 and <= 50 && !Excluded;
    public string Points => Score?.ToString("N0") ?? "—";
    public string Precision => Accuracy is double a ? $"{a * 100:F2}%" : "—";
    public string Value => Rate?.ToString("F3") ?? "—";
    public string Contribution => Counted ? (Rate / Rank / 4.5)?.ToString("F4") ?? "—" : "—";
    public string Goal => $"{TargetPercent}%";
    public string Gain => $"+{MaximumGain:F4}";
    public string Detail => (Difficulty switch
    {
        1 => "Easy", 2 => "Hard", 3 => "Master", 4 => "Hidden", 5 => "Extra", _ => $"Lv.{Difficulty}"
    }) + (Combo is > 0 ? $"    ·    {Combo} Combo" : "");
}

public sealed record CompletionGroup(int Level, int Gold, int Count)
{
    public double Percent => 100d * Gold / Count;
}

internal sealed record LocalB50(GameB50History Summary, RatedSong[] All)
{
    internal RatedSong[]? Unrated { get; init; }
    private sealed record Snapshot(int Version, DateTime At, double Total, int? GoldS, RatedSong[] Charts, RatedSong[]? Unrated);

    internal static async Task<LocalB50> ReadAsync(string? gamePath, string uid)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || string.IsNullOrWhiteSpace(uid)) return new(new(), []);
        var file = Path.Combine(gamePath, "UserData", "BetterMD", "B50", GameB50History.AccountKey(uid) + ".json");
        try
        {
            if (File.Exists(file))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException();
                var data = JsonSerializer.Deserialize<Snapshot>(stream);
                if (data is not { Version: 1, Charts.Length: > 0 } || data.At == default || data.Total < 0)
                    throw new InvalidDataException();

                var library = await OfficialSongLibrary.OpenAsync(gamePath).ConfigureAwait(false);
                var songs = new List<RatedSong>();
                foreach (var item in data.Charts)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Uid) || item.Constant is <= 0 or > 100 ||
                        item.Accuracy is < 0 or > 1) continue;
                    var info = library.Find(item.Uid);
                    if (info == null && item.Score == null && string.IsNullOrEmpty(item.Song)) continue;
                    var name = string.IsNullOrWhiteSpace(item.Song) ? info?.Name ?? item.Uid : item.Song;
                    songs.Add(item with { Song = name });
                }
                return new(new(data.Total, data.At, GoldS: data.GoldS), songs.ToArray())
                {
                    Unrated = data.Unrated?.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Uid) &&
                        x.Accuracy is >= 0 and <= 1 && library.Find(x.Uid) != null).ToArray()
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new(GameB50History.Read(gamePath, uid) with { ReadFailed = true }, []);
        }
        return new(GameB50History.Read(gamePath, uid), []);
    }

    public RatedSong[] Suggestions()
    {
        var ordered = All.Where(x => !x.Excluded && x.TargetPercent != null && x.MaximumGain != null)
            .OrderByDescending(x => x.MaximumGain).ThenByDescending(x => x.Constant).ToArray();
        var high = (int)Math.Ceiling(ordered.Length * 0.2);
        // Match BetterMD: near target + high gain, near target, high gain, remaining.
        return ordered.Select((song, index) => new
            {
                Song = song, High = index < high,
                Distance = song.TargetPercent!.Value / 100d - (song.Accuracy ?? 0)
            })
            .OrderByDescending(x => x.Distance <= 0.01).ThenByDescending(x => x.High)
            .ThenByDescending(x => x.Song.MaximumGain).ThenBy(x => x.Distance)
            .ThenByDescending(x => x.Song.Constant).Take(100).Select(x => x.Song).ToArray();
    }
}
