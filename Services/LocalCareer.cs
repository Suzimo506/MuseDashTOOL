using System.Text.Json;
using Avalonia.Media;
using MDEN.Protocol.Messages.Lobby;
using MdModManager.Models;

namespace MdModManager.Services;

public sealed record MatchPlayer(int Rank, string Name, string Score, string Accuracy, bool IsSelf, bool FC,
    ushort Perfects, ushort Greats, ushort Earlies, ushort Lates, ushort Misses, AvatarRef? Portrait, int? GirlIndex)
{
    public bool First => Rank == 1;
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : System.Globalization.StringInfo.GetNextTextElement(Name.TrimStart());
    public IImage? Character => GameArtwork.Character(GirlIndex ?? -1);
    public string Judgements => $"Perfect {Perfects} / Great {Greats} / Early {Earlies} / Late {Lates} / Miss {Misses}";
}
public sealed record LocalMatch(string Song, string Room, string Date, string Level, string Rank, string Accuracy,
    string Score, bool First, bool FC, IReadOnlyList<MatchPlayer> Players);

internal static class LocalCareer
{
    private sealed record FileData(string? SelfUid, string? RoomName, RoomHistorySummary Summary, RoomHistoryPlayer[] Players);
    public static List<LocalMatch> Read(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return [];
        var folder = Path.Combine(gamePath, "UserData", "BetterMD", "Career");
        if (!Directory.Exists(folder)) return [];
        var list = new List<(long At, LocalMatch Item)>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                using var stream = File.OpenRead(file);
                if (stream.Length > 16 * 1024 * 1024) continue;
                var row = JsonSerializer.Deserialize<FileData>(stream);
                if (row?.Summary is not { } s || row.Players is not { Length: > 0 } players ||
                    players.Any(p => p?.Result == null) || s.FinishedAt is < 0 or > 253402300799L) continue;
                var mine = players.FirstOrDefault(p => string.IsNullOrEmpty(row.SelfUid)
                    ? p.Rank == s.MyRank && p.Rank > 0 : p.Result.Uid == row.SelfUid);
                var details = players.OrderBy(p => p.Rank).Select(p =>
                {
                    var r = p.Result;
                    return new MatchPlayer(p.Rank, p.Name ?? "?", r.Score.ToString("N0"), $"{r.Accuracy:0.00}%",
                        p == mine, r.FC, r.Perfects, r.Greats, r.Earlies, r.Lates, r.Misses,
                        LobbyAvatarLoader.ForHistory(r.Uid, p.AvatarName), p.GirlIndex);
                }).ToArray();
                var self = details.FirstOrDefault(p => p.IsSelf);
                var at = DateTimeOffset.FromUnixTimeSeconds(s.FinishedAt).LocalDateTime;
                list.Add((s.FinishedAt, new LocalMatch(s.ChartName ?? s.ChartKey ?? "—", row.RoomName ?? "—",
                    at.ToString("yyyy-MM-dd HH:mm"), $"Lv. {s.Level ?? "?"}", self == null ? "—" : $"#{self.Rank} / {details.Length}",
                    self?.Accuracy ?? "—", self?.Score ?? "—", self?.Rank == 1, self?.FC == true, details)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return list.OrderByDescending(x => x.At).Select(x => x.Item).ToList();
    }
}
