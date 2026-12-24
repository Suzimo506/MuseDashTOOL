using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.Globalization;

namespace MdModManager.ViewModels;

public sealed record SponsorRow(SponsorInfo Sponsor, int Rank)
{
    public bool IsGold => Rank == 1;
    public bool IsSilver => Rank == 2;
    public bool IsBronze => Rank == 3;
    public bool HasMedal => Rank is >= 1 and <= 3;
    public bool IsRecent => Rank == 0;
}

public partial class SponsorViewModel : ViewModelBase
{
    private readonly ISponsorService _sponsorService;
    private List<SponsorInfo> _entries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private SponsorRow[] _sponsors = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _loadFailed;

    [ObservableProperty]
    private bool _showRecent;

    [ObservableProperty]
    private bool _isBackButtonVisible = true;

    public bool IsEmpty => !IsLoading && !LoadFailed && Sponsors.Length == 0;

    public SponsorViewModel(ISponsorService sponsorService)
    {
        _sponsorService = sponsorService;
    }

    public Task InitializeAsync() => LoadSponsorsCommand.ExecuteAsync(null);

    [RelayCommand]
    private async Task LoadSponsorsAsync()
    {
        IsLoading = true;
        LoadFailed = false;
        try
        {
            var entries = await _sponsorService.GetSponsorsAsync();
            LoadFailed = entries == null;
            _entries = entries ?? [];
            RefreshList();
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnShowRecentChanged(bool value) => RefreshList();

    private void RefreshList()
    {
        // 记录精确到月，同月优先展示后追加的赞助
        var ordered = ShowRecent
            ? _entries.AsEnumerable().Reverse().OrderByDescending(x => x.Date, StringComparer.Ordinal)
            : _entries.OrderByDescending(x => decimal.TryParse(x.Amount, NumberStyles.Number,
                CultureInfo.InvariantCulture, out var amount) ? amount : 0m);
        Sponsors = ordered.Select((entry, i) => new SponsorRow(entry, ShowRecent ? 0 : i + 1)).ToArray();
    }

    // 返回欢迎页
    [RelayCommand]
    private async Task GoBackAsync()
    {
        var desktop = Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (desktop?.MainWindow?.DataContext is MainWindowViewModel mainVm)
        {
            mainVm.CleanupCurrentPage();
            var welcomeVm = Ioc.Default.GetRequiredService<WelcomeViewModel>();
            mainVm.CurrentPage = welcomeVm;
            await welcomeVm.InitializeAsync();
        }
    }
}
