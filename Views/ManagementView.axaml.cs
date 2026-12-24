using Avalonia.Controls;
using Avalonia.Threading;
using MdModManager.ViewModels;
namespace MdModManager.Views;

public partial class ManagementView : UserControl
{
    public ManagementView()
    {
        InitializeComponent();
        ReportHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !ReportHost.IsVisible) ReportDetails.Dismiss();
        };
    }

    private async void ViewReport(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ManagementEntry entry } ||
            DataContext is not ManagementViewModel vm || ReportDetails.IsVisible) return;
        var row = entry.Row;
        await vm.ViewReportAsync(row, chart =>
        {
            if (IsLoaded && DataContext == vm)
                ReportDetails.Open(chart, ManagementHost, row.Slot, row.CommentId);
        });
    }

    private void RevealPermissions(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Border { DataContext: ManagementEntry { RolesOpen: true } entry } card ||
            e.NewSize.Height <= e.PreviousSize.Height) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (entry.RolesOpen && card.DataContext == entry) card.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
