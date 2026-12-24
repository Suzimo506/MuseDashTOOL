using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class DraftsView : UserControl
{
    public DraftsView() => InitializeComponent();

    private void OnDetailsBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || DataContext is not DraftsViewModel vm ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        e.Handled = true;
        vm.CloseCommand.Execute(null);
    }

    private async void DeleteDraft(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: DraftCard card } || DataContext is not DraftsViewModel vm ||
            TopLevel.GetTopLevel(this) is not MainWindow window) return;
        var l = I18nService.Instance;
        if (await window.ShowConfirmMessageBoxAsync(string.Format(l["Draft_DeleteAsk"], card.Project.Title, card.Folder),
                l["Draft_Delete"], l["Draft_Cancel"]))
            await vm.DeleteAsync([card]);
    }

    private async void DeleteSelected(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DraftsViewModel { Batch: true } vm ||
            TopLevel.GetTopLevel(this) is not MainWindow window) return;
        var targets = vm.Projects.Where(c => c.IsSelected).ToArray();
        if (targets.Length == 0) return;
        var l = I18nService.Instance;
        var list = string.Join("\n\n", targets.Select(c => $"{c.Project.Title}\n{c.Folder}"));
        if (await window.ShowConfirmMessageBoxAsync(string.Format(l["Draft_BatchAsk"], targets.Length, list),
                l["Draft_Delete"], l["Draft_Cancel"]))
            await vm.DeleteAsync(targets);
    }

    private async void OpenEditor(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DraftCard card } || TopLevel.GetTopLevel(this) is not { } top ||
            DataContext is not DraftsViewModel vm) return;
        const string editor = "MDT.ChartEditor.exe";
        string pathCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MdModManager", "chart-editor.path");
        try
        {
            var path = File.Exists(pathCache) ? await File.ReadAllTextAsync(pathCache) : null;
            if (!File.Exists(path) || !Path.GetFileName(path).Equals(editor, StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(AppContext.BaseDirectory, editor);

            bool selected = !File.Exists(path);
            if (selected)
            {
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = I18nService.Instance["Draft_EditorPicker"],
                    FileTypeFilter = [new FilePickerFileType(editor) { Patterns = [editor] }]
                });
                path = files.FirstOrDefault()?.TryGetLocalPath();
                if (path == null) return;
            }
            if (!File.Exists(card.Project.Manifest) || !Path.GetFileName(path).Equals(editor, StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException();

            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!,
                ArgumentList = { card.Project.Manifest }
            });
            if (selected)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pathCache)!);
                await File.WriteAllTextAsync(pathCache, path);
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("DraftEditor", ex.Message);
            vm.Report(I18nService.Instance["Draft_EditorMissing"]);
        }
    }
}
