using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public partial class ReplayManagerViewModel : ObservableObject, IDisposable
{
    private const int PageSize = 16;
    private const int PreviewBatchSize = 4;
    private readonly ReplayService _service;
    private readonly IConfigService _config;
    private readonly IGamePathService _gamePath;
    private readonly CancellationTokenSource _lifetime = new();
    private List<ReplayInfo> _all = new();
    private List<ReplayInfo> _filtered = new();
    private string _loadedGamePath = "";
    private bool _disposed;
    public ObservableCollection<ReplayInfo> Replays { get; } = new();
    public event EventHandler? PageChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPrevious))]
    [NotifyPropertyChangedFor(nameof(CanNext))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isBusy;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private ReplayBadgeFilter _badgeFilter = ReplayBadgeFilter.Choices[0];
    [ObservableProperty] private string _status = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPrevious))]
    [NotifyPropertyChangedFor(nameof(CanNext))]
    private int _currentPage = 1;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanNext))]
    [NotifyPropertyChangedFor(nameof(ShowPageBar))]
    private int _totalPages = 1;
    public bool ShowPageBar => TotalPages > 1;
    [ObservableProperty] private bool _isEmpty = true;
    public bool CanPrevious => !IsBusy && CurrentPage > 1;
    public bool CanNext => !IsBusy && CurrentPage < TotalPages;
    public bool CanEdit => !IsBusy;
    private static string L(string key) => I18nService.Instance[key];

    public ReplayManagerViewModel(ReplayService service, IConfigService config, IGamePathService gamePath)
    {
        _service = service;
        _config = config;
        _gamePath = gamePath;
        I18nService.Instance.PropertyChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        foreach (var replay in Replays) replay.RefreshLocalizedText();
        if (!IsBusy && _loadedGamePath.Length > 0)
            Status = string.Format(L("Replay_Count"), _all.Count, _all.Count(r => !r.IsValid));
    }

    public async Task InitializeAsync(CancellationToken cancellation = default)
    {
        await RefreshCoreAsync(cancellation);
    }

    private bool TryGetGamePath(out string path)
    {
        path = _config.Config.GamePath;
        if (!string.IsNullOrWhiteSpace(path) && _gamePath.IsValidGamePath(path)) return true;
        Status = L("Replay_NoGame");
        return false;
    }

    [RelayCommand]
    private Task RefreshAsync() => RefreshCoreAsync(_lifetime.Token);

    [RelayCommand]
    private void OpenFolder()
    {
        if (_disposed || IsBusy || !TryGetGamePath(out var gamePath)) return;
        try
        {
            var directory = ReplayService.GetDirectory(gamePath);
            Directory.CreateDirectory(directory);
            Helpers.ProcessHelper.OpenFolder(directory);
        }
        catch (Exception ex) { Status = L("Replay_OpenFolderFailed") + ex.Message; }
    }

    private async Task RefreshCoreAsync(CancellationToken cancellation)
    {
        if (IsBusy || _disposed) return;
        if (!TryGetGamePath(out var path)) return;
        IsBusy = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _lifetime.Token);
        try { await LoadCoreAsync(path, linked.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status = L("Replay_LoadFailed") + ex.Message; }
        finally { if (!_disposed) IsBusy = false; }
    }

    private async Task LoadCoreAsync(string path, CancellationToken cancellation)
    {
        // Keep existing cards during refresh/import. On first entry publish small
        // batches in file order while the worker reads and sorts the full library.
        var preview = _all.Count == 0;
        var batch = new List<ReplayInfo>(PreviewBatchSize);
        int published = 0;
        void OnRead(ReplayInfo replay)
        {
            if (published >= PageSize) return;
            batch.Add(replay);
            if (batch.Count < PreviewBatchSize) return;
            var cards = batch.ToArray();
            batch.Clear();
            published += cards.Length;
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || cancellation.IsCancellationRequested) return;
                _all.AddRange(cards);
                ApplyFilter(resetScroll: false);
            }, DispatcherPriority.Background);
        }

        if (preview) Status = "";
        var result = await Task.Run(() => _service.Load(path, cancellation, preview ? OnRead : null), cancellation);
        // Same queue priority as the batches: a fast cache hit must not overtake them.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed || cancellation.IsCancellationRequested) return;
            _all = result.ToList();
            _loadedGamePath = path;
            ApplyFilter(resetScroll: false);
            Status = string.Format(L("Replay_Count"), _all.Count, _all.Count(r => !r.IsValid));
        }, DispatcherPriority.Background);
    }

    partial void OnIsBusyChanged(bool value) => IsEmpty = !value && Replays.Count == 0;

    partial void OnSearchTextChanged(string value) => ResetResults();
    partial void OnBadgeFilterChanged(ReplayBadgeFilter value) => ResetResults();

    private void ResetResults()
    {
        CurrentPage = 1;
        ApplyFilter();
    }

    private void ApplyFilter(bool resetScroll = true)
    {
        var search = SearchText.Trim();
        _filtered = search.Length == 0 && !BadgeFilter.Active ? _all
            : _all.Where(r => (!BadgeFilter.Active || r.ResultBadge == BadgeFilter.Badge) &&
                (search.Length == 0 || Helpers.SearchHelper.IsMatch(r.SearchText, search, true))).ToList();
        TotalPages = Math.Max(1, (_filtered.Count + PageSize - 1) / PageSize);
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);
        ShowPage(resetScroll);
    }

    private void ShowPage(bool resetScroll = true)
    {
        int start = (CurrentPage - 1) * PageSize;
        int count = Math.Min(PageSize, _filtered.Count - start);
        while (Replays.Count > count) Replays.RemoveAt(Replays.Count - 1);
        for (int i = 0; i < count; i++)
        {
            var card = _filtered[start + i];
            if (i == Replays.Count) Replays.Add(card);
            else if (Replays[i] != card) Replays[i] = card;
        }
        IsEmpty = !IsBusy && count == 0;
        if (resetScroll) PageChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand] private void Previous() { if (CanPrevious) { CurrentPage--; ShowPage(); } }
    [RelayCommand] private void Next() { if (CanNext) { CurrentPage++; ShowPage(); } }
    [RelayCommand] private void First() { if (CanPrevious) { CurrentPage = 1; ShowPage(); } }
    [RelayCommand] private void Last() { if (CanNext) { CurrentPage = TotalPages; ShowPage(); } }
    [RelayCommand] private void JumpPage(int page) { if (!IsBusy) { CurrentPage = page; ShowPage(); } }

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        if (IsBusy || _disposed || !TryGetGamePath(out var path)) return;
        var files = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) return;
        IsBusy = true;
        var imported = 0;
        var skipped = 0;
        var failures = new List<string>();
        try
        {
            Status = L("Replay_Importing");
            await Task.Run(() =>
            {
                foreach (var file in files)
                {
                    _lifetime.Token.ThrowIfCancellationRequested();
                    try
                    {
                        if (_service.Import(file, path, _lifetime.Token)) imported++; else skipped++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { failures.Add(Path.GetFileName(file) + ": " + ex.Message); }
                }
            }, _lifetime.Token);
            await LoadCoreAsync(path, _lifetime.Token);
            if (!_disposed)
            {
                Status = string.Format(L("Replay_ImportResult"), imported, skipped, failures.Count);
                if (failures.Count > 0)
                {
                    RuntimeLog.Write("ReplayImport", string.Join("\n", failures));
                    Status += " · " + failures[0];
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_disposed) Status = L("Replay_ImportFailed") + ex.Message; }
        finally { if (!_disposed) IsBusy = false; }
    }

    public async Task DeleteAsync(ReplayInfo replay)
    {
        if (IsBusy || _disposed || !TryGetGamePath(out var path)) return;
        if (!string.Equals(path, _loadedGamePath, StringComparison.OrdinalIgnoreCase)) { await RefreshAsync(); return; }
        IsBusy = true;
        try
        {
            await Task.Run(() => _service.Delete(replay, path));
            if (_disposed) return;
            _all.Remove(replay);
            ApplyFilter();
            Status = L("Replay_Deleted");
        }
        catch (Exception ex) { if (!_disposed) Status = L("Replay_DeleteFailed") + ex.Message; }
        finally { if (!_disposed) IsBusy = false; }
    }

    public void Dispose()
    {
        I18nService.Instance.PropertyChanged -= OnLanguageChanged;
        _disposed = true;
        _lifetime.Cancel();
        _all.Clear();
        _filtered.Clear();
        Replays.Clear();
        // Keep the token source valid until in-flight imports/reads observe cancellation.
    }
}
