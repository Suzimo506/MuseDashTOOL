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
        if (_lobbyLifetime != null || _currentVm?.HasSearched == true) return;
        var vm = Ioc.Default.GetRequiredService<TimingZoneViewModel>().CreateLobby();
        var view = new TimingZoneView { DataContext = vm };
        view.Back += CloseLobby;
        _lobbyLifetime = new();
        SearchList.IsVisible = false;
        LobbyHost.Content = view;
        LobbyHost.IsVisible = true;
        await vm.StartLobbyAsync(Explore.FirstPage, _lobbyLifetime.Token);
    }

    private void CloseLobby()
    {
        if (_lobbyLifetime == null) return;
        _lobbyLifetime.Cancel();
        _lobbyLifetime.Dispose();
        _lobbyLifetime = null;
        if (LobbyHost.Content is TimingZoneView view)
        {
            view.Back -= CloseLobby;
            (view.DataContext as TimingZoneViewModel)?.StopLobbyPreview();
        }
        LobbyHost.Content = null;
        LobbyHost.IsVisible = false;
        SearchList.IsVisible = true;
    }

    private void OpenChart(Models.TimingZoneChart chart) => Details.Open(chart, SearchList);

    public GlobalChartSearchView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => CloseLobby();
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        CloseLobby();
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
            CloseLobby();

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

        if (e.PropertyName == nameof(GlobalChartSearchViewModel.IsEditingPageNumber) && _currentVm.IsEditingPageNumber)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var tb = this.FindControl<TextBox>("PageJumpTextBox");
                if (tb != null)
                {
                    tb.Focus();
                    tb.SelectAll();
                }
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private async void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is GlobalChartSearchViewModel vm)
        {
            e.Handled = true;
            await vm.SearchCommand.ExecuteAsync(null);
        }
    }

    private void OnPageNumberClick(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is GlobalChartSearchViewModel vm)
            vm.StartEditPageCommand.Execute(null);
    }

    private void OnPageJumpLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GlobalChartSearchViewModel vm)
            vm.JumpPageCommand.Execute(null);
    }

    private void OnBackgroundPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        topLevel?.FocusManager?.ClearFocus();
    }
}
