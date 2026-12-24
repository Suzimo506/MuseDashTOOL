using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ManagementChartDrawer : UserControl
{
    public ManagementChartDrawer()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) CloseDetails.Focus(); });
        };
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            DataContext is not ManagementViewModel vm) return;
        e.Handled = true;
        vm.CloseChartCommand.Execute(null);
    }
}
