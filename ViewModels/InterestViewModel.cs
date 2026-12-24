using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;
using MdModManager.Models;
using System.IO;
using System.Text.Json;

namespace MdModManager.ViewModels;

public sealed partial class InterestScore(InterestValue item, int points) : ObservableObject
{
    public int Points => points;
    public string Caption => $"{item.Label}  {Points} / 5";
    public bool Filled => Points <= item.Value;
    public bool Selected => Points == item.Value;

    [RelayCommand] private void Choose() => item.Value = Selected ? 0 : Points;
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Filled));
        OnPropertyChanged(nameof(Selected));
    }
}

public sealed partial class InterestValue : ObservableObject
{
    public InterestValue(string key)
    {
        Key = key;
        Scores = Enumerable.Range(1, 5).Select(n => new InterestScore(this, n)).ToArray();
    }

    public string Key { get; }
    public string Label => Key switch
    {
        "Flow" or "Technical" or "Stamina" or "Trick" or "Casual" or "Timing" or "Video" => I18nService.Instance["Interest_" + Key],
        _ => new ChartTag(Key).Label
    };
    [ObservableProperty] private bool _included;
    [RelayCommand] private void Toggle() => Included = !Included;
    public InterestScore[] Scores { get; }
    private int _value;
    public int Value
    {
        get => _value;
        internal set
        {
            if (SetProperty(ref _value, value is >= 1 and <= 5 ? value : 0))
                foreach (var score in Scores) score.Refresh();
        }
    }
}

public sealed record PerformanceAxis(string Label, double? Ratio, string Display, string Hint);

public sealed partial class InterestViewModel : ObservableObject
{
    private static string L(string key) => I18nService.Instance["Interest_" + key];
    internal static readonly string[] Defaults =
        ["Electronic", "Anime", "Touhou", "Vocaloid", "RhythmGame", "Casual", "Flow", "Technical", "Stamina", "Trick", "Timing", "Story", "Video"];
    private static readonly HashSet<string> MusicKeys = ChartTags.Presets.TakeWhile(x => x != "Alternating").ToHashSet();
    internal static bool IsMusic(string key) => MusicKeys.Contains(key) || key is
        "~舞曲" or "~原声" or "~重音テト" or "~说唱" or "~另类" or "~Techno" or "~节日音乐" or "~氛围音乐" or "~R&B";
    private static int Group(string key) => IsMusic(key) ? 0 : key is "Timing" or "Story" or "Video" or "Visual" or "Talk" ? 2 : 1;

    [ObservableProperty] private PerformanceAxis[] _axes = Calculate(null, [], 0);
    [ObservableProperty] private string _history = L("Loading");
    [ObservableProperty] private string _historyDetail = "";
    private int _historyRevision;
    [ObservableProperty] private bool _editing;
    public InterestValue[] Music => Active(0);
    public InterestValue[] Play => Active(1);
    public InterestValue[] Effects => Active(2);
    public InterestValue[] Options => _all.OrderBy(x => Group(x.Key)).ToArray();
    private InterestValue[] Active(int group) => _all.Where(x => x.Included && Group(x.Key) == group).ToArray();
    [RelayCommand] private void Customize() => Editing = !Editing;

    private static PerformanceAxis[] Calculate(double? level, RatedSong[] played, int total)
    {
        var accuracy = played.Average(x => x.Accuracy);
        var combo = played.Max(x => x.Combo);
        static PerformanceAxis Percent(string key, double? value, string hint) =>
            new(L(key), value, value.HasValue ? $"{value * 100:0.##}%" : "—", hint);
        PerformanceAxis Progress(string key, int count) => Percent(key, total > 0 ? (double)count / total : null,
            total > 0 ? string.Format(L(key + "Tip"), count, total) : L("Empty"));

        return [
            new(L("Level"), level / 12, level is double b50
                ? Math.Round(b50, 3, MidpointRounding.AwayFromZero).ToString("F3") : "—", L("LevelTip")),
            Percent("Accuracy", accuracy, L("AccuracyTip")),
            Progress("FullCombo", played.Count(x => x.FC)),
            new(L("Combo"), combo / 1000d, combo?.ToString("N0") ?? "—", L("ComboTip")),
            Progress("Gold", played.Count(x => x.Gold)),
            Progress("Coverage", played.Length)
        ];
    }

    internal static (RatedSong[] Played, int Total) OfficialResults(LocalB50 data, OfficialSongLibrary library)
    {
        if (data.All.Length == 0 && data.Unrated is not { Length: > 0 }) return ([], 0);
        var catalog = library.OfficialDifficulties();
        // 以当前官谱曲库为准，重复游玩同一难度只计一次
        var played = data.All.Concat(data.Unrated ?? [])
            .Where(x => catalog.Contains((x.Uid, x.Difficulty)) &&
                (x.Score > 0 || x.Accuracy > 0 || x.Combo > 0 || x.FC || x.Gold))
            .GroupBy(x => (x.Uid, x.Difficulty))
            .Select(g => g.Count() == 1 ? g.First() : g.First() with
            {
                Accuracy = g.Max(x => x.Accuracy), Combo = g.Max(x => x.Combo),
                Evaluate = g.Max(x => x.Evaluate), FC = g.Any(x => x.FC)
            }).ToArray();
        return (played, catalog.Count);
    }

    internal async Task LoadHistoryAsync(string? folder, string? uid)
    {
        int revision = ++_historyRevision;
        History = L("Loading");
        HistoryDetail = "";
        LocalB50 data;
        RatedSong[] played = [];
        int total = 0;
        try
        {
            data = await Task.Run(() => LocalB50.ReadAsync(folder, uid ?? ""));
            if (data.All.Length > 0 || data.Unrated is { Length: > 0 })
                (played, total) = OfficialResults(data, await OfficialSongLibrary.OpenAsync(folder));
        }
        catch (Exception e)
        {
            RuntimeLog.Write("Interest", e.GetType().Name);
            data = new(new(ReadFailed: true), []);
        }

        if (revision != _historyRevision) return;
        Axes = Calculate(data.Summary.Total, played, total);
        History = total > 0 ? string.Format(L("History"), played.Length, total)
            : L(data.Summary.ReadFailed || data.All.Length > 0 ? "Failed" : "Empty");
        HistoryDetail = total == 0 ? L("RefreshHint") : data.Unrated == null ? L("LegacyHint") : "";
    }

    private readonly List<InterestValue> _all = [];
    private readonly string? _path;
    private readonly Action _close;
    private Dictionary<string, int> _saved = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BackLabel))] private bool _dirty;
    public string BackLabel => I18nService.Instance[Dirty ? "Draft_Cancel" : "Detail_Back"];
    [ObservableProperty] private string _status = "";

    internal InterestViewModel(string? path, Action close)
    {
        _path = path;
        _close = close;
        try
        {
            if (path == null) Status = L("Unavailable");
            else if (File.Exists(path))
                _saved = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllBytes(path)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Status = L("ReadFailed");
        }
        var keys = Defaults.Concat(ChartTags.Presets).Append("Talk").Concat(_saved.Keys.Where(k => k.StartsWith('~')));
        foreach (var key in keys.Distinct()) AddOption(key);
        _saved = Snapshot();
    }

    internal async Task LoadOptionsAsync()
    {
        try
        {
            foreach (var key in await TimingZoneService.TagSuggestionsAsync(CancellationToken.None, true))
                if (key is {Length: > 1 and <= 33} && key.StartsWith('~') &&
                    !_all.Any(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    AddOption(key);
            OnPropertyChanged(nameof(Options));
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e.Message); }
    }

    private void AddOption(string key)
    {
        var item = new InterestValue(key)
        {
            Value = _saved.GetValueOrDefault(key),
            Included = _saved.ContainsKey(key) || !_saved.ContainsKey("$layout") && Defaults.Contains(key)
        };
        _all.Add(item);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(InterestValue.Included))
            {
                OnPropertyChanged(nameof(Music));
                OnPropertyChanged(nameof(Play));
                OnPropertyChanged(nameof(Effects));
            }
            Refresh();
        };
    }

    private Dictionary<string,int> Snapshot()
    {
        var values = _all.Where(x => x.Included).ToDictionary(x => x.Key, x => x.Value);
        values["$layout"] = 1;
        return values;
    }

    private void Refresh()
    {
        var values = Snapshot();
        Dirty = values.Count != _saved.Count || values.Any(x => _saved.GetValueOrDefault(x.Key, -1) != x.Value);
        if (Status == L("Saved")) Status = "";
    }

    [RelayCommand] private void Back() => _close();

    [RelayCommand]
    private void Reset()
    {
        foreach (var item in _all) item.Value = 0;
    }

    [RelayCommand]
    private void Save()
    {
        if (_path == null) { Status = L("Unavailable"); return; }
        var values = Snapshot();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(values));
            File.Move(temp, _path, true);
            _saved = values;
            foreach (var item in _all.Where(x => !x.Included)) item.Value = 0;
            Editing = false;
            ExploreRanking.NotifyChanged();
            Dirty = false;
            Status = L("Saved");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = L("SaveFailed");
        }
    }
}
