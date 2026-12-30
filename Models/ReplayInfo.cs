using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MDEN.Protocol.Rules;
using MdModManager.Services;

namespace MdModManager.Models;

public sealed record ReplayFilter(int[] Levels, string Badge)
{
    public static readonly ReplayFilter Empty = new([], "");
    public bool Active => Levels.Length != 0 || Badge.Length != 0;
    public string Label => I18nService.Instance[Active ? "Zone_Filtered" : "Zone_Filter"];

    internal bool Matches(ReplayInfo replay)
    {
        if (Badge.Length != 0 && replay.ResultBadge != Badge) return false;
        if (Levels.Length == 0) return true;
        var label = replay.Level.Trim();
        if (label is "" or "0" or "-" or "—") return false;
        // Match the leading integer used by the server, including 11+, 10.5 and 12+.
        var level = 0;
        foreach (var c in label.AsSpan(label[0] == '+' ? 1 : 0))
        {
            if (!char.IsAsciiDigit(c) || level >= 12) break;
            level = level * 10 + c - '0';
        }
        return Levels.Contains(Math.Min(level, 12));
    }
}

internal sealed record ReplayCardInfo(int FormatVersion, string InputEncoding, DateTimeOffset RecordedAtUtc,
    string ChartUid, int Difficulty, int CharacterIndex, int ElfinIndex, ReplayResult Result,
    string PlayerName, ReplayChartInfo? Chart)
{
    public bool Cleared { get; init; } = true;
    public string Description { get; init; } = "";
}

internal sealed record ReplayChartInfo(string Title, string Composer, string Charter, string Level, string Bpm, float DurationSeconds)
{
    public bool IsCustom { get; init; }
    public string CustomChartMd5 { get; init; } = "";
}

internal readonly record struct ReplayResult(int Score, float AccuracyPercent, int Perfect, int Great,
    int Early, int Late, int Miss, int MaxCombo, long EndTimeMicroseconds);

public sealed class ReplayInfo : ObservableObject
{
    public string FilePath { get; init; } = "";
    public long FileSize { get; init; }
    private long _downloadCount;
    public long DownloadCount
    {
        get => _downloadCount;
        internal set
        {
            if (SetProperty(ref _downloadCount, Math.Max(0, value)))
                OnPropertyChanged(nameof(DownloadCountText));
        }
    }
    public string DownloadCountText => DownloadCount.ToString("N0");
    internal ReplayCardInfo? Card { get; init; }
    public bool CanWithdraw { get; init; }
    public string Uploader { get; init; } = "";
    public long UploadedAt { get; init; }
    public string? UploaderProfile { get; init; }
    public AvatarRef? UploaderPortrait { get; init; }
    public bool HasUploader => Uploader.Length > 0;
    public bool HasProfile => UploaderProfile is { Length: 32 or 64 } && UploaderProfile.All(char.IsAsciiHexDigit);
    public string Level => string.IsNullOrWhiteSpace(Card?.Chart?.Level) ? "—" : Card.Chart.Level;
    public string DifficultyLabel => Card?.Difficulty switch
    {
        1 => "Easy", 2 => "Hard", 3 => "Master", 4 => "Hidden", 5 => "Extra", _ => ""
    };
    public string Composer => Card?.Chart?.Composer ?? "";
    public string RecordedMinute => Card?.RecordedAtUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm") ?? "";
    public string FileDetails => $"{Recorded}  ·  {SizeText}";
    public string Error { get; init; } = "";
    public bool IsValid => Card != null;
    public IImage? Avatar => Card == null ? null : GameArtwork.Character(Card.CharacterIndex);
    public IImage? Elfin => Card == null ? null : GameArtwork.Elfin(Card.ElfinIndex);
    public bool CanUpload => OfficialUid != null && string.IsNullOrEmpty(Card?.Chart?.CustomChartMd5);
    public string? OfficialUid => Card is { } card && card.Chart?.IsCustom != true &&
        ChartSelectionRules.IsRecommendableOfficialUid(card.ChartUid) ? card.ChartUid : null;
    internal string? PublicReplayId { get; init; }
    public bool CloudReplay => PublicReplayId != null;
    public string Description => Card?.Description ?? "";
    public bool ShowDescription => CloudReplay && !string.IsNullOrWhiteSpace(Description);
    public bool CanReport => CloudReplay && !CanWithdraw;
    public string Title => string.IsNullOrWhiteSpace(Card?.Chart?.Title) ? Path.GetFileNameWithoutExtension(FilePath) : Card.Chart.Title;
    public string Player => string.IsNullOrWhiteSpace(Card?.PlayerName) ? L("Replay_UnknownPlayer") : Card.PlayerName;
    public string Recorded => Card?.RecordedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "";
    public string Accuracy => Card == null ? "—" : Card.Result.AccuracyPercent == 100f
        ? "100.00%" : $"{Math.Min(Card.Result.AccuracyPercent, 99.99f):F2}%";
    public string Score => Card == null ? "—" : Card.Result.Score.ToString("N0");
    public string SheetCredit => string.Join("   ·   ", new[] {
        string.IsNullOrWhiteSpace(Card?.Chart?.Bpm) ? "" : $"BPM {Card.Chart.Bpm}",
        Card?.Chart?.Charter ?? ""
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string ChartDetails => Card == null ? "" : string.Join(" · ", new[]
    {
        $"{L("Replay_Difficulty")} {Card.Difficulty}",
        string.IsNullOrWhiteSpace(Card.Chart?.Level) ? "" : $"{L("Replay_Level")} {Card.Chart.Level}",
        string.IsNullOrWhiteSpace(Card.Chart?.Bpm) ? "" : $"BPM {Card.Chart.Bpm}",
        Card.Chart?.Charter ?? ""
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Character => Card == null ? "" : $"{EnsembleLobbyPlayer.ResolveGirlName(Card.CharacterIndex)} / {EnsembleLobbyPlayer.ResolveElfinName(Card.ElfinIndex)}";
    internal void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Character));
        OnPropertyChanged(nameof(ChartDetails));
        OnPropertyChanged(nameof(Player));
    }

    public int Perfect => Card?.Result.Perfect ?? 0;
    public int Great => Card?.Result.Great ?? 0;
    public int Early => Card?.Result.Early ?? 0;
    public int Late => Card?.Result.Late ?? 0;
    public int Miss => Card?.Result.Miss ?? 0;
    public int MaxCombo => Card?.Result.MaxCombo ?? 0;
    public string HitBreakdown => Card == null ? "" : $"Perfect {Perfect} · Great {Great} · Miss {Miss} · Early {Early} · Late {Late}";
    public string Judgements => Card == null ? "" : $"{HitBreakdown} · Max Combo {MaxCombo}";
    public string ResultBadge => Card == null || !Card.Cleared ? "" :
        Card.Result.AccuracyPercent == 100f ? (Card.Result.Early == 0 && Card.Result.Late == 0 ? "TP" : "AP") :
        Card.Result.Miss == 0 ? "FC" : "";
    private static readonly IBrush GoldBadge = Brush.Parse("#FFD45C");
    private static readonly IBrush RedBadge = Brush.Parse("#FF626E");
    private static readonly IBrush ComboBadge = Brush.Parse("#FF96C1");
    public IBrush ResultBadgeBrush => ResultBadge switch
    {
        "TP" => RedBadge,
        "AP" => GoldBadge,
        _ => ComboBadge
    };
    public bool HasResultBadge => ResultBadge.Length > 0;
    public string SizeText => $"{FileSize / 1048576d:F2} MB";
    public string SearchText => $"{Title} {Player} {Card?.ChartUid} {Card?.Chart?.Composer} {Card?.Chart?.Charter} {Path.GetFileName(FilePath)}";
    private static string L(string key) => I18nService.Instance[key];
}
