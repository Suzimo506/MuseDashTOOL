using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;
using SharedCharts;
using SkiaSharp;

namespace MdModManager.ViewModels;

public sealed record OfficialChartNotice(int Count)
{
    public string Title => string.Format(I18nService.Instance["Category_OfficialCount"], Count);
}

public partial class ChartManagerViewModel
{
    private ChartCategoryFile? _categoryFile;
    private string? _categoryGame;
    private static Window? Owner => (Avalonia.Application.Current?.ApplicationLifetime as
        IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    private static string T(string key) => I18nService.Instance[key];

    private void DisposeGroupCovers()
    {
        foreach (var item in CategoryItems) item.Cover?.Dispose();
    }

    private static Bitmap? DecodeCover(byte[]? bytes)
    {
        if (!ChartCategoryFile.IsCover(bytes)) return null;
        try
        {
            using var stream = new MemoryStream(bytes!);
            return new Bitmap(stream);
        }
        catch (Exception) { return null; }
    }

    private static void ApplyGroupMembership(IEnumerable<ChartInfo> charts, IReadOnlyList<ChartCategory> groups)
    {
        var lookup = groups.SelectMany(group => group.Albums
            .Select(key => (key, group.Name))).ToLookup(x => x.key, x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var chart in charts) chart.SetGroups(lookup[chart.AlbumKey].ToArray());
    }

    // 重建分类索引，不重载歌曲和试听资源
    private void BindGroups(string selected, bool membershipReady = false)
    {
        var groups = _categoryFile?.Items ?? [];
        if (!membershipReady) ApplyGroupMembership(_allCharts, groups);
        var marked = CategoryItems.Where(c => c.IsSelectedForDeletion).Select(c => c.Name).ToHashSet();
        DisposeGroupCovers();
        Categories.Clear();
        CategoryItems.Clear();
        Categories.Add("全部");
        Categories.Add(RootCategoryKey);
        foreach (var group in groups) Categories.Add(group.Name);
        if (!Categories.Contains(selected)) selected = "全部";
        var byName = groups.ToDictionary(c => c.Name);
        foreach (var name in Categories)
        {
            var group = byName.GetValueOrDefault(name);
            CategoryItems.Add(new CategoryItem
            {
                Name = name, IsActive = name == selected, IsSelectedForDeletion = marked.Contains(name),
                Cover = DecodeCover(group?.Cover),
                OfficialCount = group?.OfficialUids.Length ?? 0
            });
        }
        OnPropertyChanged(nameof(MoveCategories));
        OnPropertyChanged(nameof(HasManageableCategories));
        NotifyCategorySelection();
        UpdateCategoryCounts();
        FilterCategories();
        if (SelectedCategory != selected) SelectedCategory = selected;
        else if (!IsLoading) ApplyFilter();
    }

    private bool _readingCategories;

    private static string[] ResolveMembershipKeys(ChartInfo[] charts, IReadOnlyList<ChartCategory> groups)
    {
        var resolve = ChartCategoryFile.CreateKeyResolver(groups);
        return charts.Select(c => resolve(c.FilePath, null) ?? "").ToArray();
    }

    internal async Task CheckForCategoryUpdatesAsync()
    {
        var current = _categoryFile;
        var game = _categoryGame;
        if (_readingCategories || IsLoading || current == null || game == null || game != _configService.Config.GamePath) return;
        _readingCategories = true;
        try
        {
            if (!current.Changed) return;
            var charts = _allCharts.ToArray();
            var (updated, keys) = await Task.Run(() =>
            {
                var file = new ChartCategoryFile(game);
                return (file, ResolveMembershipKeys(charts, file.Items));
            });
            if (IsLoading || current != _categoryFile || game != _configService.Config.GamePath || updated.Changed) return;
            _categoryFile = updated;
            for (int i = 0; i < charts.Length; i++) charts[i].AlbumKey = keys[i];
            BindGroups(SelectedCategory);
        }
        catch (Exception) { StatusMessage = T("Category_ReadError"); }
        finally { _readingCategories = false; }
    }

    private async Task<bool> WriteGroupsAsync(List<ChartCategory> groups, string selected, Action? onSaved = null)
    {
        try
        {
            if (_categoryFile == null || _categoryGame != _configService.Config.GamePath) throw new InvalidDataException();
            _categoryFile.Save(groups);
            onSaved?.Invoke();
            BindGroups(selected);
            return true;
        }
        catch (Exception ex)
        {
            var conflict = ex is InvalidOperationException;
            if (conflict) await CheckForCategoryUpdatesAsync();
            StatusMessage = T(conflict ? "Category_Changed" : "Category_ReadError");
            if (Owner is { } window) await MessageBox.ShowDialogAsync(window, StatusMessage);
            return false;
        }
    }

    private async Task<string?> CreateCategoryCoreAsync(Window mainWindow)
    {
        if (_categoryFile == null) { await MessageBox.ShowDialogAsync(mainWindow, T("Category_ReadError")); return null; }
        var name = (await InputDialog.ShowDialogAsync(mainWindow, T("Charts_New"), T("Charts_CategoryName"),
            maxLength: ChartCategoryFile.NameLimit))?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (!ChartCategoryFile.ValidName(name) || Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            await MessageBox.ShowDialogAsync(mainWindow, T("Category_Invalid"));
            return null;
        }
        var groups = _categoryFile.Items.ToList();
        groups.Add(new ChartCategory { Name = name });
        return await WriteGroupsAsync(groups, SelectedCategory) ? name : null;
    }

    [RelayCommand]
    private async Task RenameSpecificCategoryAsync(string oldName)
    {
        if (!CanManageCategoryName(oldName) || _categoryFile == null || Owner is not { } window) return;
        var name = (await InputDialog.ShowDialogAsync(window, T("Charts_Rename"), T("Charts_RenameHint"),
            oldName, ChartCategoryFile.NameLimit))?.Trim();
        if (string.IsNullOrEmpty(name) || name == oldName) return;
        var groups = _categoryFile.Items.ToList();
        int index = groups.FindIndex(g => g.Name == oldName);
        if (index < 0) return;
        if (!ChartCategoryFile.ValidName(name) || groups.Any(g => g.Name != oldName && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            await MessageBox.ShowDialogAsync(window, T("Category_Invalid"));
            return;
        }
        groups[index] = groups[index] with { Name = name };
        await WriteGroupsAsync(groups, SelectedCategory == oldName ? name : SelectedCategory);
    }

    [RelayCommand]
    private Task DeleteSpecificCategoryAsync(string oldName) => DeleteGroupsAsync([oldName]);

    [RelayCommand]
    private Task DeleteSelectedCategoriesAsync() =>
        DeleteGroupsAsync(CategoryItems.Where(i => i.CanManage && i.IsSelectedForDeletion).Select(i => i.Name).ToArray());

    private async Task DeleteGroupsAsync(string[] names)
    {
        if (names.Length == 0 || _categoryFile == null || Owner is not { } window) return;
        string label = names.Length == 1 ? $"「{names[0]}」" : names.Length.ToString();
        if (!await MessageBox.ShowDialogAsync(window, string.Format(T("Category_Confirm"), label), true)) return;
        if (await WriteGroupsAsync(_categoryFile.Items.Where(g => !names.Contains(g.Name)).ToList(), SelectedCategory))
            IsCategoryDeleteMode = false;
    }

    // 空目标只从当前分类移除一份，保留其他分类和谱面文件。
    [RelayCommand]
    private async Task RemoveFromGroupAsync()
    {
        if (!IsCategorySelected) return;
        var paths = CurrentMovingChart is { } chart
            ? new[] { chart.FilePath }
            : _allCharts.Where(c => c.IsSelected).Select(c => c.FilePath).ToArray();
        CloseMovePanel();
        await AssignChartsAsync(paths, null);
    }

    private async Task AssignChartsAsync(string[] paths, string? destination)
    {
        if (_categoryFile == null || paths.Length == 0 || destination == "全部") return;
        if (destination == null ? !IsCategorySelected : !Categories.Contains(destination)) return;
        var file = _categoryFile;
        var original = file.Items;
        var selected = SelectedCategory;
        var targets = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 同一下载谱面可能有多个副本，新加的分类引用需要同时匹配它们。
        var charts = _allCharts.Where(c => c.AlbumKey.Length == 0 || targets.Contains(c.FilePath)).ToArray();
        List<ChartCategory> groups;
        string[] keys;
        int movedCount;
        try
        {
            (groups, keys, movedCount) = await Task.Run(() =>
            {
                var moving = targets.Select(ChartCategoryFile.AlbumKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var updated = original.Select(group =>
                {
                    if (destination == RootCategoryKey)
                        return group with { Albums = group.Albums.Where(k => !moving.Contains(k)).ToArray() };
                    if (group.Name == destination)
                        return group with { Albums = [.. group.Albums, .. moving] };
                    if (group.Name != selected) return group;

                    // 每个选中的谱面只移动一次，即使分类中有多份。
                    var remaining = new HashSet<string>(moving, StringComparer.OrdinalIgnoreCase);
                    return group with { Albums = group.Albums.Where(k => !remaining.Remove(k)).ToArray() };
                }).ToList();
                return (updated, ResolveMembershipKeys(charts, updated), moving.Count);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = T("Category_ReadError");
            return;
        }
        if (file != _categoryFile || original != file.Items || selected != SelectedCategory || IsLoading)
        {
            StatusMessage = T("Category_Changed");
            return;
        }
        if (!await WriteGroupsAsync(groups, selected, () =>
        {
            for (int i = 0; i < charts.Length; i++) charts[i].AlbumKey = keys[i];
        })) return;
        ClearAllSelections();
        IsBatchMode = false;
        if (destination != null)
            StatusMessage = string.Format(T("Charts_BatchMoved"), movedCount, GetCategoryDisplayName(destination));
    }

    [RelayCommand]
    private async Task SetCategoryCoverAsync(string name)
    {
        if (_categoryFile == null || Owner is not { } window || !CanManageCategoryName(name)) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Category_Cover"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            var bytes = await Task.Run(() => PrepareCategoryCover(stream));
            var groups = _categoryFile.Items.ToList();
            int index = groups.FindIndex(g => g.Name == name);
            if (index < 0) return;
            groups[index] = groups[index] with { Cover = bytes };
            await WriteGroupsAsync(groups, SelectedCategory);
        }
        catch (Exception) { await MessageBox.ShowDialogAsync(window, T("Category_ImageError")); }
    }

    internal static byte[] PrepareCategoryCover(Stream stream)
    {
        const int size = ChartCategoryFile.CoverSize;
        if (stream.Length is <= 0 or > 12 * 1024 * 1024) throw new InvalidDataException();
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png)
            || codec.Info.Width is < 1 or > 8192 || codec.Info.Height is < 1 or > 8192 ||
            (long)codec.Info.Width * codec.Info.Height > 24000000) throw new InvalidDataException();
        var origin = (int)codec.EncodedOrigin;
        using var source = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
        using var square = new SKBitmap(size, size);
        using var canvas = new SKCanvas(square);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(size / 2f, size / 2f);
        canvas.Scale((float)size / Math.Min(source.Width, source.Height));
        canvas.RotateDegrees(origin switch { 3 or 4 => 180, 5 or 8 => -90, 6 or 7 => 90, _ => 0 });
        if (origin is 2 or 4 or 5 or 7) canvas.Scale(-1, 1);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f, paint);
        using var png = square.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
