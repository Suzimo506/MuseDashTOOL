using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.ViewModels;
using System.ComponentModel;

namespace MdModManager.Views;

public partial class GlobalChartSearchView : UserControl
{
    private GlobalChartSearchViewModel? _currentVm;
    private CancellationTokenSource? _lobbyLifetime;

    private async void OpenLobby()
    {
        if (ExploreHost.Content != null || _currentVm?.HasSearched == true) return;
        var vm = Ioc.Default.GetRequiredService<TimingZoneViewModel>().CreateLobby();
        var view = new TimingZoneView { DataContext = vm };
        view.Back += CloseSubpage;
        _lobbyLifetime = new();
        SearchList.IsVisible = false;
        ExploreHost.Content = view;
        ExploreHost.IsVisible = true;
        await vm.StartLobbyAsync(Explore.FirstPage, _lobbyLifetime.Token);
    }

    private void CloseSubpage()
    {
        if (ExploreHost.Content == null) return;
        _lobbyLifetime?.Cancel();
        _lobbyLifetime?.Dispose();
        _lobbyLifetime = null;
        if (ExploreHost.Content is TimingZoneView view)
        {
            view.Back -= CloseSubpage;
            (view.DataContext as TimingZoneViewModel)?.StopLobbyPreview();
        }
        ExploreHost.Content = null;
        ExploreHost.IsVisible = false;
        SearchList.IsVisible = true;
    }

    private void OpenChart(Models.TimingZoneChart chart) => Details.Open(chart, SearchList);

    private void OpenResult(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Models.GlobalChartSearchResult { ZoneChart: { } chart } }) return;
        _currentVm?.StopPlayback();
        OpenChart(chart);
    }

    public GlobalChartSearchView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => CloseSubpage();
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        CloseSubpage();
        if (_currentVm != null)
            _currentVm.PropertyChanged -= OnVmPropertyChanged;

        _currentVm = DataContext as GlobalChartSearchViewModel;
        if (_currentVm != null)
            _currentVm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_currentVm == null)
            return;
        if (e.PropertyName == nameof(GlobalChartSearchViewModel.HasSearched) && _currentVm.HasSearched)
            CloseSubpage();

        if (e.PropertyName == nameof(GlobalChartSearchViewModel.RequestedScrollY) ||
            e.PropertyName == nameof(GlobalChartSearchViewModel.CurrentPage))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var sv = this.FindControl<ScrollViewer>("ResultScrollViewer");
                if (sv != null)
                    sv.Offset = new Avalonia.Vector(sv.Offset.X, 0);
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private void OnBackgroundPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        topLevel?.FocusManager?.ClearFocus();
    }
}
