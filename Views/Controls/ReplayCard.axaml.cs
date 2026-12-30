using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;

namespace MdModManager.Views.Controls;

public partial class ReplayCard : UserControl
{
    public ReplayCard() => InitializeComponent();

    private async void ReportReplay(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ReplayInfo { CanReport: true } replay && TopLevel.GetTopLevel(this) is Window window)
            await ChartReportDialog.ShowReplayAsync(window, replay);
    }

    private void OpenUploader(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ReplayInfo { HasProfile: true, UploaderProfile: { } reference } entry &&
            TopLevel.GetTopLevel(this) is MainWindow window)
            window.OpenReplayUploader(reference, entry.Uploader);
    }
}
