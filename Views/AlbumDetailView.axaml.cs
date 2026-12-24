using Avalonia.Controls;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class AlbumDetailView : UserControl
{
    private AlbumDetailViewModel? _currentVm;

    public AlbumDetailView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (_currentVm != null)
            _currentVm.PropertyChanged -= OnVmPropertyChanged;

        _currentVm = DataContext as AlbumDetailViewModel;
        if (_currentVm != null)
            _currentVm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AlbumDetailViewModel.RequestedScrollY) ||
            e.PropertyName == nameof(AlbumDetailViewModel.CurrentPage))
        {
            var sv = this.FindControl<ScrollViewer>("ChartScrollViewer");
            if (sv != null)
                sv.Offset = new Avalonia.Vector(sv.Offset.X, 0); // 翻页后重置滚动位置
        }
    }

    private void OnBackgroundPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        topLevel?.FocusManager?.ClearFocus();
    }
}
