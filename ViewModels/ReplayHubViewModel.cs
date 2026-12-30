using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public sealed partial class ReplayHubViewModel : ViewModelBase, IDisposable
{
    public string? Author { get; init; }
    public bool Mine { get; init; }
    public bool Standalone { get; init; } = true;
    internal string? SharedId { get; init; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanManage)), NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _managing;
    public bool CanManage => Managing && Mine && !Standalone && Author == null && !_disposed;
    public int Page => _page;
    public int TotalPages => _pages;
    public bool CanPrevious => _page > 1;
    public bool CanNext => _page < _pages;
    public bool HasPages => _pages > 1;
    private int _page = 1, _pages = 1;
    private string _appliedSearch = "";
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private int _sortIndex;
    [ObservableProperty] private ReplayFilter _filter = ReplayFilter.Empty;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveCommand))] private IReadOnlyList<ReplayInfo> _entries = [];
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _published = "—";
    [ObservableProperty] private string _downloads = "—";
    [ObservableProperty] private bool _isEmpty;
    public string EmptyLabel => L(_appliedSearch.Length == 0 && !Filter.Active ? "Empty" : "NoResults");
    public string[] Options { get; } = [L("Recent"), L("Accuracy"), L("Score")];
    private static string L(string key) => I18nService.Instance["HubX_" + key];

    partial void OnSortIndexChanged(int value)
    {
        if (value >= 0 && !Busy) _ = OpenAsync();
    }

    partial void OnFilterChanged(ReplayFilter? oldValue, ReplayFilter newValue)
    {
        if (Busy || _disposed) return;
        _ = RunAsync(async ct =>
        {
            try { await LoadAsync(1, ct, SearchText.Trim()); }
            catch
            {
                Filter = oldValue ?? ReplayFilter.Empty;
                throw;
            }
        });
    }

    [RelayCommand]
    private Task SearchAsync() => RunAsync(ct => LoadAsync(1, ct, SearchText.Trim()));

    private async Task LoadAsync(int page, CancellationToken ct, string? query = null)
    {
        query ??= _appliedSearch;
        var result = await ReplayHubService.ListAsync(page, query, SortIndex, Filter, Author, Mine, ct);
        _appliedSearch = query;
        Entries = result.Entries;
        _page = result.Page;
        _pages = result.Pages;
        Summary = string.Format(L("Count"), result.Total);
        Published = result.Published?.ToString("N0") ?? "—";
        Downloads = result.Downloads?.ToString("N0") ?? "—";
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(TotalPages));
        IsEmpty = Entries.Count == 0;
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(EmptyLabel));
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_disposed || Busy) return;
        Busy = true;
        Status = "";
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (InvalidDataException) { Status = L("BadReplay"); }
        catch (InvalidOperationException e) { Status = e.Message; }
        catch (Exception) { Status = L("Error"); }
        finally
        {
            Busy = false;
        }
    }

    internal Task OpenAsync() => RunAsync(async ct =>
    {
        if (SharedId == null || Entries.Count > 0 || _appliedSearch.Length != 0)
        {
            await LoadAsync(1,ct);
            return;
        }
        await LoadAsync(1,ct,"id:" + SharedId);
        if (IsEmpty) Status = I18nService.Instance["Share_Unavailable"];
    });
    [RelayCommand]
    private Task RefreshAsync() => RunAsync(ct =>
    {
        ZoneListCache.Clear(ZoneList.Replays);
        return LoadAsync(1,ct);
    });
    [RelayCommand] private Task FirstAsync() => RunAsync(ct => LoadAsync(1, ct));
    [RelayCommand] private Task LastAsync() => RunAsync(ct => LoadAsync(_pages, ct));
    [RelayCommand] private Task PreviousAsync() => RunAsync(ct => LoadAsync(_page - 1, ct));
    [RelayCommand] private Task NextAsync() => RunAsync(ct => LoadAsync(_page + 1, ct));
    [RelayCommand] private Task JumpPageAsync(int page) => RunAsync(ct => LoadAsync(page, ct));

    [RelayCommand]
    private Task DownloadAsync(ReplayInfo entry) => RunAsync(async ct =>
    {
        var game = Ioc.Default.GetRequiredService<IConfigService>().Config.GamePath;
        if (string.IsNullOrWhiteSpace(game) || !Ioc.Default.GetRequiredService<IGamePathService>().IsValidGamePath(game))
        {
            Status = I18nService.Instance["Replay_NoGame"];
            return;
        }
        Status = I18nService.Instance["Replay_Importing"];
        Status = L(await ReplayHubService.DownloadAsync(entry, game, ct) ? "Imported" : "Exists");
    });

    private bool CanRemove(ReplayInfo? entry) => CanManage && entry is { CanWithdraw: true } && Entries.Contains(entry);

    [RelayCommand]
    private Task EditIntroAsync(ReplayInfo entry) => RunAsync(async ct =>
    {
        if (!CanRemove(entry) || entry.PublicReplayId == null ||
            (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                is not MainWindow window) return;
        var session = TimingUploadPage.SessionVersion;
        var description = await InputDialog.ShowDialogAsync(window, L("Intro"), entry.Title, entry.Description,
            maxLength: 30, watermark: L("IntroHint"), confirmLabel: I18nService.Instance["Draft_Save"]);
        if (description == null || description == entry.Description || !CanRemove(entry) ||
            session != TimingUploadPage.SessionVersion) return;
        var result = await TimingZoneService.CommunityAsync(new { replay = "editReplayIntro", id = entry.PublicReplayId, description }, ct);
        ZoneListCache.Clear(ZoneList.Replays);
        if (result.GetProperty("description").GetString() != description) throw new InvalidOperationException(L("Error"));
        if (CanRemove(entry) && session == TimingUploadPage.SessionVersion) await LoadAsync(_page, ct);
    });

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private Task RemoveAsync(ReplayInfo entry) => RunAsync(async ct =>
    {
        if (!CanRemove(entry) || (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
            is not MainWindow window) return;
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L("Ask"), entry.Title, entry.Player, entry.Recorded)) || !CanRemove(entry)) return;
        var result = await TimingZoneService.CommunityAsync(new { replay = "delete", id = Path.GetFileNameWithoutExtension(entry.FilePath) }, ct);
        ZoneListCache.Clear(ZoneList.Replays);
        if (!result.TryGetProperty("deleted", out var deleted) || !deleted.GetBoolean()) { Status = L("Error"); return; }
        await LoadAsync(_page, ct);
        Status = L("Removed");
    });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Managing = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
