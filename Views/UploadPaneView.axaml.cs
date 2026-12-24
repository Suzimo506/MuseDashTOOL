using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class UploadPaneView : UserControl
{
    private UploadPaneViewModel? _active;

    public UploadPaneView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Loaded += async (_, _) =>
        {
            _active = DataContext as UploadPaneViewModel;
            if (_active != null) await _active.InitializeAsync();
        };
        Unloaded += (_, _) =>
        {
            _active?.Dispose();
            _active = null;
        };
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DataContext is UploadPaneViewModel { CanPick: true }
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not UploadPaneViewModel { CanPick: true } vm) return;
#pragma warning disable CS0618
        var files = e.Data.GetFiles()?.ToArray();
#pragma warning restore CS0618
        if (vm.IsPack && files is { Length: > 0 })
        {
            var paths = files.Select(file => file.TryGetLocalPath() ?? "").ToArray();
            if (paths.Length != 1 || paths[0].EndsWith(".mdm",StringComparison.OrdinalIgnoreCase))
            {
                await vm.ImportTracksAsync(paths);
                return;
            }
        }
        await vm.SelectAsync(files is { Length: 1 } ? files[0].TryGetLocalPath() : null);
    }

    private async void Choose(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UploadPaneViewModel { CanPick: true } vm || TopLevel.GetTopLevel(this) is not { } window) return;
        var replay = vm.IsReplay;
        var mod = vm.IsMod;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = I18nService.Instance[mod ? "Mod_Choose" : replay ? "Upload_PickReplay" : "Upload_Choose"],
            FileTypeFilter = mod ? [new FilePickerFileType("Mod") { Patterns = ["*.dll"] }] : replay
                ? [new FilePickerFileType("BetterMD Replay") { Patterns = ["*.mdrp"] }]
                : [new FilePickerFileType("MDM") { Patterns = ["*.mdm"] }]
        });
        if (files.Count == 1 && vm.IsReplay == replay && vm.IsMod == mod) await vm.SelectAsync(files[0].TryGetLocalPath());
    }
}
