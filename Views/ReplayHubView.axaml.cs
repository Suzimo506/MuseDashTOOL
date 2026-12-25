using Avalonia.Interactivity;
using MdModManager.Models;
using Avalonia.Controls;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ReplayHubView : UserControl
{
    private ReplayHubViewModel? _active;

    private void PageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReplayHubViewModel.Entries)) Results.ScrollToHome();
    }

    private async void OpenFilters(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ReplayHubViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var filter = await new ReplayFilterDialog(vm.Filter).ShowDialog<ReplayFilter?>(owner);
        if (filter != null && IsLoaded && DataContext == vm) vm.Filter = filter;
    }

    public ReplayHubView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            _active = DataContext as ReplayHubViewModel;
            if (_active != null)
            {
                _active.PropertyChanged += PageChanged;
                await _active.OpenAsync();
            }
        };
        Unloaded += (_, _) =>
        {
            if (_active != null) _active.PropertyChanged -= PageChanged;
            // Asset tabs can be detached and restored. Their creator owns the view model.
            if (_active?.Standalone == true) _active.Dispose();
            _active = null;
        };
    }
}
