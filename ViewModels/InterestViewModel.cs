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

    [ObservableProperty] private PerformanceAxis[] _axes = Calculate([]);
    [ObservableProperty] private string _history = L("Loading");
    [ObservableProperty] private string _historyDetail = "";
    private int _historyRevision;
    [ObservableProperty] private bool _editing;
    [ObservableProperty] private bool _useReplays;
    public InterestValue[] Music => Active(0);
    public InterestValue[] Play => Active(1);
    public InterestValue[] Effects => Active(2);
    public InterestValue[] Options => _all.OrderBy(x => Group(x.Key)).ToArray();
    private InterestValue[] Active(int group) => _all.Where(x => x.Included && Group(x.Key) == group).ToArray();
    [RelayCommand] private void Customize() => Editing = !Editing;
    partial void OnUseReplaysChanged(bool value) => Refresh();

    private static PerformanceAxis[] Calculate(RatedSong[] all)
    {
        var played = all.Where(HasResult).ToArray();
        double? level = played.OrderByDescending(x => x.Constant).Take(10).Average(x => (double?)x.Constant);
        var accuracy = played.Average(x => x.Accuracy);
        var combo = played.Max(x => x.Combo);
        var graded = played.Where(x => x.Evaluate.HasValue).ToArray();
        static double? Fraction(int count, int total) => total > 0 ? (double)count / total : null;
        static PerformanceAxis Percent(string key, double? value) =>
            new(L(key), value, value.HasValue ? $"{value * 100:0.##}%" : "—", L(key + "Tip"));

        return [
            new(L("Level"), level / 12, level?.ToString("0.00") ?? "—", L("LevelTip")),
            Percent("Accuracy", accuracy),
            Percent("FullCombo", Fraction(played.Count(x => x.FC), played.Length)),
            new(L("Combo"), combo / 1000d, combo?.ToString("N0") ?? "—", L("ComboTip")),
            Percent("Gold", Fraction(graded.Count(x => x.Gold), graded.Length)),
            Percent("Coverage", Fraction(played.Length, all.Length))
        ];
    }

    private static bool HasResult(RatedSong song) => song.Score > 0 || song.Accuracy > 0 || song.Combo > 0;

    internal async Task LoadHistoryAsync(string? folder, string? uid)
    {
        int revision = ++_historyRevision;
        History = L("Loading");
        HistoryDetail = "";
        LocalB50 data;
        try
        {
            data = await Task.Run(() => LocalB50.ReadAsync(folder, uid ?? ""));
        }
        catch (Exception e)
        {
            RuntimeLog.Write("Interest", e.GetType().Name);
            data = new(new(ReadFailed: true), []);
        }

        if (revision != _historyRevision) return;
        Axes = Calculate(data.All);
        int count = data.All.Count(HasResult);
        History = count > 0 ? string.Format(L("History"), count) : L(data.Summary.ReadFailed ? "Failed" : "Empty");
        HistoryDetail = count > 0 ? L("Details") : L("RefreshHint");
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
        _useReplays = _saved.GetValueOrDefault("$replays") == 1;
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
        values["$replays"] = UseReplays ? 1 : 0;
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
