using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class PackSubmissionView : UserControl
{
    public PackSubmissionView() => InitializeComponent();
    private void RevealAddedTrack(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UploadPaneViewModel vm || sender is not Control row ||
            vm.AddedTrack == null || row.DataContext != vm.AddedTrack) return;
        vm.AddedTrack = null;
        row.BringIntoView();
    }

    private async void ChooseCover(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UploadPaneViewModel { CanPick:true, IsPack:true } vm ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18nService.Instance["Pack_Pick"],
                FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png","*.jpg","*.jpeg"] }]
            });
            if (files.Count == 1 && vm.IsPack) await vm.SelectAsync(files[0].TryGetLocalPath());
        }
        catch (Exception) { vm.AccountStatus = I18nService.Instance["Pack_Invalid"]; }
    }
}
