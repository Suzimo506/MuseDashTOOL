using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Helpers;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public sealed class CacheRow
{
    internal CacheKind Kind { get; }
    public string Title => I18nService.Instance["Cache_" + Kind];
    public string Count { get; }
    public long Bytes { get; }
    public string Size => SettingsViewModel.CacheSize(Bytes);
    public bool HasFiles { get; }
    public IBrush Marker { get; }

    internal CacheRow(CacheKind kind, DiskCache.Usage usage)
    {
        Kind = kind;
        Bytes = usage.Bytes;
        HasFiles = usage.Count > 0;
        Count = string.Format(I18nService.Instance[usage.Count == 1 ? "Cache_File" : "Cache_Files"], usage.Count);
        Marker = Brush.Parse(kind switch
        {
            CacheKind.Covers => "#FF867C", CacheKind.Motion => "#F7B359", CacheKind.Packs => "#B798F6",
            CacheKind.Avatars => "#5CC9AC", CacheKind.Banners => "#F28FBB", CacheKind.Lists => "#A6B5CB",
            _ => "#65B4F2"
        });
    }
}

public partial class SettingsViewModel
{
    public string CachePath => DiskCache.Local.Root;
    public bool CustomCachePath => !CacheLocation.Same(CachePath, DiskCache.Location.DefaultRoot);
    [ObservableProperty] private bool _cacheBusy;
    [ObservableProperty] private bool _cacheIncomplete;
    [ObservableProperty] private string _cacheTotal = "—";
    [ObservableProperty] private bool _hasCache;
    [ObservableProperty] private CacheRow[] _cacheRows = [];

    internal static string CacheSize(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:0.##} GiB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B"
    };

    [RelayCommand]
    private void OpenCacheFolder()
    {
        try
        {
            Directory.CreateDirectory(CachePath);
            ProcessHelper.OpenFolder(CachePath);
        }
        catch (Exception e) { _notificationService?.ShowFailure(I18nService.Instance["Cache_Open"], e.Message); }
    }

    private Task RefreshCacheAsync() => ManageCacheAsync(false, null);

    [RelayCommand]
    private async Task ChangeCacheLocationAsync(string? mode)
    {
        if (CacheBusy || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                { MainWindow: MainWindow window }) return;
        var text = I18nService.Instance;
        var location = DiskCache.Location;
        var source = location.Current;
        CacheBusy = true;
        try
        {
            var destination = location.DefaultRoot;
            if (mode != "default")
            {
                var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = text["Cache_Pick"], AllowMultiple = false
                });
                if (folders.Count == 0) return;
                using var folder = folders[0];
                if (folder.TryGetLocalPath() is not { } path) throw new InvalidDataException();
                destination = location.Destination(path);
            }
            if (CacheLocation.Same(source.Root, destination))
            {
                _notificationService?.ShowInfo(text["Cache_Same"]);
                return;
            }
            if (!await window.ShowConfirmMessageBoxAsync(string.Format(text["Cache_Move"], destination),
                    text["Cache_Change"], text["Str_Cancel"])) return;

            var clean = await Task.Run(() => location.MoveTo(source, destination));
            OnPropertyChanged(nameof(CachePath));
            OnPropertyChanged(nameof(CustomCachePath));
            if (clean) _notificationService?.ShowSuccess(text["Cache_Moved"], 2600);
            else _notificationService?.ShowFailure(text["Cache_Moved"], text["Cache_Remains"]);
            await ScanCacheAsync();
        }
        catch (Exception e)
        {
            _notificationService?.ShowFailure(text["Cache_Change"],
                e is InvalidDataException ? text["Cache_Invalid"] : e.Message);
        }
        finally { CacheBusy = false; }
    }

    private async Task ScanCacheAsync()
    {
        var scan = await Task.Run(() =>
        {
            lock (DiskCache.Location.Gate) return DiskCache.Local.Scan();
        });
        OnPropertyChanged(nameof(CachePath));
        OnPropertyChanged(nameof(CustomCachePath));
        CacheRows = scan.Groups.Select(item => new CacheRow(item.Key, item.Value)).ToArray();
        CacheTotal = CacheSize(CacheRows.Sum(r => r.Bytes));
        HasCache = CacheRows.Any(r => r.HasFiles);
        CacheIncomplete = scan.Incomplete;
    }

    [RelayCommand]
    private Task ClearCacheAsync(CacheRow? row) => ManageCacheAsync(true, row);

    private async Task ManageCacheAsync(bool clear, CacheRow? row)
    {
        if (CacheBusy) return;
        CacheBusy = true;
        var text = I18nService.Instance;
        try
        {
            if (clear)
            {
                if (!HasCache || row != null && (!row.HasFiles || !CacheRows.Contains(row)) ||
                    Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                        { MainWindow: MainWindow window }) return;
                var question = string.Format(text["Cache_Confirm"], row?.Title ?? text["Cache_All"], row?.Size ?? CacheTotal);
                if (!await window.ShowConfirmMessageBoxAsync(question + "\n\n" + text["Cache_Warning"],
                        text["Cache_Clear"], text["Str_Cancel"])) return;
                var result = await Task.Run(() =>
                {
                    lock (DiskCache.Location.Gate) return DiskCache.Local.Clear(row?.Kind);
                });
                if (row == null || row.Kind == CacheKind.Lists) ZoneListCache.Clear();
                var done = string.Format(text["Cache_Done"], CacheSize(result.Removed));
                if (result.Incomplete) _notificationService?.ShowFailure(done, text["Cache_Skipped"]);
                else _notificationService?.ShowSuccess(done, 3000);
            }
            await ScanCacheAsync();
        }
        catch (Exception e)
        {
            CacheIncomplete = true;
            _notificationService?.ShowFailure(text["Cache_Title"], e.Message);
        }
        finally { CacheBusy = false; }
    }
}
