using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class CreatorPacksView : UserControl
{
    public CreatorPacksView()
    {
        InitializeComponent();
        TrackArea.AddHandler(DragDrop.DragOverEvent, TrackDrag);
        TrackArea.AddHandler(DragDrop.DropEvent, TrackDrag);
        ((INotifyCollectionChanged)SongList.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) SongScroll.ScrollToHome();
        };
    }

    private void TrackDrag(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (DataContext is not CreatorViewModel { CanOpenTrackUpload: true } vm) return;
        var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
        if (files is not [IStorageFile file] || file.TryGetLocalPath() is not { } path ||
            !path.EndsWith(".mdm", StringComparison.OrdinalIgnoreCase)) return;
        e.DragEffects = DragDropEffects.Copy;
        if (e.RoutedEvent == DragDrop.DropEvent) vm.OpenTrackUpload(path);
    }

    public event Action<TimingZoneChart>? ChartSelected;
    private void ShowTrack(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimingZoneChart chart }) ChartSelected?.Invoke(chart);
    }

    private void RevealAddedTrack(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreatorViewModel vm || sender is not Control row ||
            vm.AddedTrack == null || row.DataContext != vm.AddedTrack) return;
        vm.AddedTrack = null;
        row.BringIntoView();
    }

    private async void ChooseArt(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreatorViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18nService.Instance["Pack_Art"], AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png","*.jpg","*.jpeg"] }]
            });
            if (files.Count != 1) return;
            await using var stream = await files[0].OpenReadAsync();
            await vm.ChooseArtAsync(stream);
        }
        catch (Exception) { vm.Status = I18nService.Instance["Pack_Invalid"]; }
    }
}
