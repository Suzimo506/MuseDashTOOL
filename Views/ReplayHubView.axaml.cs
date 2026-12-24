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

    public ReplayHubView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            _active = DataContext as ReplayHubViewModel;
            if (_active != null)
            {
                _active.PropertyChanged += PageChanged;
                await _active.RefreshCommand.ExecuteAsync(null);
            }
        };
        Unloaded += (_, _) =>
        {
            if (_active != null) _active.PropertyChanged -= PageChanged;
            _active?.Dispose();
            _active = null;
        };
    }
}
