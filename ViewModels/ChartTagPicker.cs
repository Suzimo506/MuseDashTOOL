using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.Text;

namespace MdModManager.ViewModels;

public sealed partial class TagChoice(ChartTag tag, ChartTagPicker picker) : ObservableObject
{
    public ChartTag Tag => tag;
    [ObservableProperty] private bool _selected;
    public bool Available => Selected || picker.Count < ChartTags.Limit;
    [RelayCommand] private void Toggle() => picker.Toggle(this);
    internal void Refresh() => OnPropertyChanged(nameof(Available));
}

public sealed partial class ChartTagPicker : ObservableObject
{
    private readonly List<TagChoice> _pool = [];
    private readonly List<TagChoice> _selected = [];
    [ObservableProperty] private TagChoice[] _choices = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand))] private int _count;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand))] private string? _input;
    private string Clean
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Input)) return "";
            try { return string.Join(" ", Input.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); }
            catch (ArgumentException) { return ""; }
        }
    }
    [ObservableProperty] private bool _expanded;
    [ObservableProperty] private bool _canExpand;
    [RelayCommand] private void Expand() { Expanded = !Expanded; Refresh(); }

    internal ChartTagPicker() : this([]) { }

    internal ChartTagPicker(string[] selected)
    {
        _pool.AddRange(ChartTags.Presets.Select(id => new TagChoice(new(id), this)));
        foreach (var id in selected)
        {
            var choice = _pool.FirstOrDefault(c => c.Tag.Id == id);
            if (choice == null) _pool.Add(choice = new(new(id), this));
            choice.Selected = true;
            _selected.Add(choice);
        }
        Refresh();
    }

    internal async Task LoadAsync(CancellationToken ct, bool all = false)
    {
        try
        {
            var tags = await TimingZoneService.TagSuggestionsAsync(ct, all);
            ct.ThrowIfCancellationRequested();
            var seen = _pool.SelectMany(t => new[] { t.Tag.Id, t.Tag.Label }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _pool.InsertRange(0, tags.Where(id => id is { Length: > 1 and <= 33 } && id.StartsWith('~') && seen.Add(id[1..]))
                .Select(id => new TagChoice(new(id), this)));
            Refresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private TagChoice? Find(string text) => _pool.FirstOrDefault(t =>
        t.Tag.Label.Equals(text, StringComparison.OrdinalIgnoreCase) || t.Tag.Id.Equals(text, StringComparison.OrdinalIgnoreCase));

    private bool CanAdd => Count < ChartTags.Limit && Clean is { Length: > 0 and <= 16 } value &&
        !value.EnumerateRunes().Any(r => r.Value is '<' or '>' || Rune.GetUnicodeCategory(r) is
            System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        if (!CanAdd) return;
        var choice = Find(Clean);
        if (choice == null)
        {
            choice = new(new("~" + Clean), this);
            _pool.Insert(0, choice);
        }
        if (!choice.Selected) Toggle(choice);
        Input = "";
    }

    internal void Toggle(TagChoice choice)
    {
        if (!choice.Available) return;
        choice.Selected = !choice.Selected;
        if (choice.Selected) _selected.Add(choice);
        else _selected.Remove(choice);
        Refresh();
    }

    [RelayCommand]
    private void Clear()
    {
        foreach (var item in _selected) item.Selected = false;
        _selected.Clear();
        Refresh();
    }

    partial void OnInputChanged(string? value) => Refresh();

    [RelayCommand]
    private void Refresh()
    {
        Count = _selected.Count;
        var query = Clean;
        var matches = _pool.Where(t => !t.Selected && (t.Tag.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
            || t.Tag.Id.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        CanExpand = query.Length == 0 && matches.Length > 24;
        Choices = _selected.Concat(CanExpand && !Expanded ? matches.Take(24) : matches).ToArray();
        foreach (var item in Choices) item.Refresh();
    }

    internal Dictionary<int, string[]> Collect() => Count == 0 ? [] :
        new() { [0] = _selected.Select(t => t.Tag.Id).ToArray() };
}
