using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class ManagementViewModel
{
    // 跨页保存勾选时的归属，提交时由服务端再次核对
    private readonly OrderedDictionary<string, ManagementRow> _selection = new();
    private ManagementRow[] _candidates = [];
    [ObservableProperty] private bool _selecting;
    public bool CanTransfer => Super && Group is "charts" or "packs" or "mods" or "replays";
    public bool CanAssign => CanTransfer && Selecting && _selection.Count > 0 &&
        Recipient is { } target && Recipients.Contains(target);
    public string SelectionLabel => string.Format(L("selectedCount"), _selection.Count);
    public string SelectedTitles => string.Join("、", _selection.Values.Select(row => row.Title));
    public bool PageSelected => Items.Length > 0 && Items.All(entry => entry.Selected);

    [RelayCommand]
    private void BeginTransfer()
    {
        if (!CanTransfer || Busy) return;
        Status = "";
        Selecting = true;
    }

    [RelayCommand]
    private void ToggleSelection(ManagementEntry entry)
    {
        if (!CanTransfer || !Selecting || !Items.Contains(entry)) return;
        if (!_selection.Remove(entry.Row.Id)) _selection.Add(entry.Row.Id, entry.Row);
        UpdateSelection();
    }

    [RelayCommand]
    private void TogglePage()
    {
        if (!CanTransfer || !Selecting || Busy) return;
        bool clear = PageSelected;
        foreach (var entry in Items)
        {
            if (clear) _selection.Remove(entry.Row.Id);
            else _selection[entry.Row.Id] = entry.Row;
        }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        bool changed = false;
        foreach (var entry in Items)
        {
            if (_selection.TryGetValue(entry.Row.Id, out var saved) && saved.Owner != entry.Row.Owner)
            {
                _selection.Remove(entry.Row.Id);
                changed = true;
            }
            entry.Selected = _selection.ContainsKey(entry.Row.Id);
        }
        if (changed) Status = $"{Status} {L("ownerChanged")}".Trim();
        FilterRecipients();
        OnPropertyChanged(nameof(PageSelected));
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(SelectedTitles));
        OnPropertyChanged(nameof(CanAssign));
    }

    [RelayCommand]
    private void CancelTransfer()
    {
        Selecting = false;
        _selection.Clear();
        RecipientQuery = "";
        _candidates = [];
        Recipient = null;
        UpdateSelection();
    }

    partial void OnRecipientQueryChanged(string value)
    {
        Recipient = null;
        Recipients = _candidates = [];
    }

    private void FilterRecipients()
    {
        var owners = _selection.Values.Select(row => row.Owner).ToHashSet();
        var target = Recipient;
        var matches = _candidates.Where(user => !owners.Contains(user.Id)).ToArray();
        if (!Recipients.SequenceEqual(matches)) Recipients = matches;
        Recipient = target != null && matches.Contains(target) ? target : null;
    }

    [RelayCommand]
    private Task LookupAsync() => RunAsync(async ct =>
    {
        if (!CanTransfer || !Selecting) return;
        Recipient = null;
        var users = await FetchAsync("users", RecipientQuery, 1, ct);
        _candidates = users.Items.Where(user => user.State != "banned").ToArray();
        FilterRecipients();
        if (Recipients.Length == 0) Status = L("empty");
    });

    [RelayCommand]
    private Task AssignAsync() => RunAsync(async ct =>
    {
        if (!CanAssign || Recipient is not { } target || Window is not { } window) return;
        var rows = _selection.Values.ToArray();
        var titles = string.Join("\n", rows.Select((row, i) => $"{i + 1}. {row.Title}"));
        if (!await window.ShowConfirmMessageBoxAsync($"{L("transfer")} · {SelectionLabel} → {target.Choice}\n\n{titles}",
                L("confirm"), I18nService.Instance["Draft_Cancel"])) return;
        CheckSession();
        await SubmitTransfersAsync(rows, target, ct, (payload, token) => TimingZoneService.CommunityAsync(payload, token));
        var outcome = Status;
        try { await LoadAsync(Page, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { Status = outcome + " · " + L("reloadFailed"); }
    });

    private async Task SubmitTransfersAsync(ManagementRow[] rows, ManagementRow target, CancellationToken ct,
        Func<object, CancellationToken, Task<JsonElement>> submit)
    {
        int completed = 0;
        string? singleResult = null;
        foreach (var row in rows)
        {
            CheckSession();
            Status = string.Format(L("transferProgress"), completed, rows.Length);
            try
            {
                var result = await submit(new { manage = "transfer", kind = Group, id = row.Id,
                    owner = row.Owner, target = target.Id }, ct);
                if (!result.GetProperty("ok").GetBoolean()) throw new InvalidDataException();
                if (rows.Length == 1 && result.TryGetProperty("result", out var message))
                    singleResult = message.GetString();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Status += $" · {row.Title} · " + (ex is InvalidOperationException ? ex.Message : L("checkTransfer"));
                return;
            }
            _selection.Remove(row.Id);
            completed++;
            UpdateSelection();
        }
        CancelTransfer();
        Status = singleResult ?? string.Format(L("transferDone"), completed, target.Choice);
    }
}
