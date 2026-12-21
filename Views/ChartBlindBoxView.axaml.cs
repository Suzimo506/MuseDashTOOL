using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ChartBlindBoxView : UserControl
{
    public ChartBlindBoxView()
    {
        InitializeComponent();
    }

    private async void OnFilterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChartBlindBoxViewModel { IsLoading: false } vm ||
            sender is not Button { Tag: string tag } || !int.TryParse(tag, out var index) ||
            index == vm.SelectedFilterIndex || !vm.RefreshCommand.CanExecute(null))
            return;

        vm.SelectedFilterIndex = index;
        await vm.RefreshCommand.ExecuteAsync(null);
    }
}
