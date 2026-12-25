using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class ManagementViewModel
{
    // 跨页保存勾选时的归属，提交时由服务端再次核对
    private readonly OrderedDictionary<string, ManagementRow> _selection = new();
    private int _transferBatchSize = 1;
    [ObservableProperty] private bool _selecting;
    [ObservableProperty] private bool _batchTransfer;
    public bool CanTransfer => LivePacks ? CanAudit : Super && Group is "charts" or "mods" or "replays";
    public bool CanAssign => CanTransfer && Selecting && Recipient is { } target &&
        Recipients.Contains(target) && _selection.Values.Any(row => row.Owner != target.Id);
    public string SelectionLabel
    {
        get
        {
            var skipped = Recipient is { } target ? _selection.Values.Count(row => row.Owner == target.Id) : 0;
            if (skipped == 0) return string.Format(L("selectedCount"), _selection.Count);
            if (skipped == _selection.Count) return L("alreadyOwned");
            return string.Format(L("transferSkip"), _selection.Count, skipped, _selection.Count - skipped);
        }
    }
    public string SelectedTitles => string.Join("、", _selection.Values.Select(row => row.Title));
    public bool PageSelected => Items.Length > 0 && Items.All(entry => entry.Selected);

    [RelayCommand]
    private void BeginTransfer()
    {
        if (!CanTransfer || Busy) return;
        Status = "";
        Selecting = true;
        BatchTransfer = true;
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
        if (!CanTransfer || !BatchTransfer || Busy || Items.Length == 0) return;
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
        OnPropertyChanged(nameof(PageSelected));
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(SelectedTitles));
        OnPropertyChanged(nameof(CanAssign));
    }

    [RelayCommand]
    private void CancelTransfer()
    {
        BatchTransfer = false;
        Selecting = false;
        _selection.Clear();
        RecipientQuery = "";
        Recipients = [];
        Recipient = null;
        UpdateSelection();
    }

    partial void OnRecipientQueryChanged(string value)
    {
        Recipient = null;
        Recipients = [];
    }

    [RelayCommand]
    private Task LookupAsync() => RunAsync(async ct =>
    {
        if (!CanTransfer || !Selecting) return;
        Recipient = null;
        var users = await FetchAsync(LivePacks && !Super ? "packRecipients" : "users", RecipientQuery, 1, ct);
        // Older servers do not advertise batch support. Never probe with a write.
        _transferBatchSize = Math.Clamp(users.TransferBatchSize, 1, 10);
        Recipients = users.Items.Where(user => user.State != "banned").ToArray();
        if (Recipients.Length == 0) Status = L("empty");
    });

    [RelayCommand]
    private Task AssignAsync() => RunAsync(async ct =>
    {
        if (!CanAssign || Recipient is not { } target || Window is not { } window) return;
        var rows = _selection.Values.Where(row => row.Owner != target.Id).ToArray();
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
        // Ten [resource ID, owner UID] pairs fit the signed 1 KiB request.
        foreach (var batch in rows.Chunk(_transferBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            CheckSession();
            Status = string.Format(L("transferProgress"), completed, rows.Length);
            object payload = batch.Length == 1
                ? new { manage = "transfer", kind = Group, id = batch[0].Id, owner = batch[0].Owner, target = target.Id }
                : new { manage = "transferBatch", kind = Group, items = batch.Select(row => new[] { row.Id, row.Owner }).ToArray(), target = target.Id };
            try
            {
                JsonElement result;
                try { result = await submit(payload, ct); }
                catch (CommunityRateLimitException)
                {
                    // Only an explicit rejection is safe to retry. A timeout may have committed.
                    for (var seconds = 61; seconds > 0; seconds--)
                    {
                        Status = string.Format(L("transferWaiting"), completed, rows.Length, seconds);
                        await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    }
                    CheckSession();
                    result = await submit(payload, ct);
                }
                if (!result.GetProperty("ok").GetBoolean() ||
                    (batch.Length > 1 && result.GetProperty("transferred").GetInt32() != batch.Length))
                    throw new InvalidDataException();
                if (Group is "charts" or "packs") TimingZoneService.InvalidatePackCatalog();
                else ZoneListCache.Clear(ZoneList.Mods,ZoneList.Replays);
                if (rows.Length == 1 && result.TryGetProperty("result", out var message))
                    singleResult = message.GetString();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Status = string.Format(L("transferProgress"), completed, rows.Length) + " · " +
                    (ex is InvalidOperationException ? ex.Message : L("checkTransfer"));
                return;
            }
            foreach (var row in batch) _selection.Remove(row.Id);
            completed += batch.Length;
            UpdateSelection();
        }
        CancelTransfer();
        Status = singleResult ?? string.Format(L("transferDone"), completed, target.Choice);
    }
}
