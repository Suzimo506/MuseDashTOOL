using Avalonia.Controls;
using Avalonia.Threading;
using MdModManager.ViewModels;
namespace MdModManager.Views;

public partial class ManagementView : UserControl
{
    public ManagementView() => InitializeComponent();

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
