using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;
using System.ComponentModel;

namespace MdModManager.Views;

public partial class CreatorView : UserControl
{
    public event Action? Back;
    private async void ChartFilters(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreatorViewModel { ChartsSelected: true, Busy: false } vm ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var filter = await new ZoneFilterDialog(vm.ChartFilter).ShowDialog<ZoneFilter?>(owner);
        if (filter != null && IsLoaded && DataContext == vm) await vm.ApplyChartFilterAsync(filter);
    }
    private async void ReplayFilters(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreatorViewModel { SharedReplays: { } vm } || TopLevel.GetTopLevel(this) is not Window owner) return;
        var filter = await new ReplayFilterDialog(vm.Filter).ShowDialog<ReplayFilter?>(owner);
        if (filter != null && IsLoaded && (DataContext as CreatorViewModel)?.SharedReplays == vm) vm.Filter = filter;
    }
    private CreatorViewModel? _current;
    public CreatorView()
    {
        InitializeComponent();
        HeaderArt.ReadFinished += (art, error) =>
        {
            if (_current is not { IsOwnerProfile: true } vm || vm.Banner != art || !art.IsOwner) return;
            if (error.Length > 0) vm.BannerNotice = error;
            else if (vm.BannerNotice != I18nService.Instance["Assets_BannerSaved"]) vm.BannerNotice = "";
        };
        Loaded += (_, _) => Observe(DataContext as CreatorViewModel);
        Unloaded += (_, _) => Observe(null);
        DataContextChanged += (_, _) => { if (IsLoaded) Observe(DataContext as CreatorViewModel); };
    }

    private void Observe(CreatorViewModel? vm)
    {
        if (_current == vm) return;
        ClearPreview();
        if (_current != null) _current.PropertyChanged -= ProfileChanged;
        Detail.Dismiss();
        _current = vm;
        if (_current != null) _current.PropertyChanged += ProfileChanged;
    }

    private void ProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CreatorViewModel.Managing) || _current?.ShowLogin == true)
        {
            ProfileSettings.Flyout?.Hide();
            ClearPreview();
            Detail.Dismiss();
        }
    }
    private void GoBack(object? sender, RoutedEventArgs e) => Back?.Invoke();

    private byte[]? _preview;
    private int _previewSession;
    private void ClearPreview()
    {
        BannerPreview.IsVisible = false;
        _preview = null;
        var previous = BannerImage.Source as IDisposable;
        BannerImage.Source = null;
        previous?.Dispose();
    }
    private void DismissPreview(object? sender, RoutedEventArgs e)
    {
        if (_current?.Busy != true) ClearPreview();
    }
    private void PreviewKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Escape && _current?.Busy != true) { ClearPreview(); e.Handled = true; }
    }
    private async void SavePreview(object? sender, RoutedEventArgs e)
    {
        if (_preview is not { } bytes || _current is not { Busy: false } vm) return;
        if (_previewSession != TimingUploadPage.SessionVersion)
        {
            ClearPreview();
            vm.BannerNotice = I18nService.Instance["Social_Login"];
            return;
        }
        if (await vm.ChangeBannerAsync(bytes, _previewSession) && _current == vm && bytes == _preview)
            ClearPreview();
    }

    private async void RemoveBanner(object? sender, RoutedEventArgs e)
    {
        if (_current is not { IsOwnerProfile: true, Busy: false, Login.Ready: true } vm ||
            TopLevel.GetTopLevel(this) is not Window window) return;
        var session = TimingUploadPage.SessionVersion;
        ProfileSettings.Flyout?.Hide();
        if (await MessageBox.ShowDialogAsync(window, I18nService.Instance["Assets_RemoveBannerConfirm"], true) && vm == _current)
            await vm.ChangeBannerAsync(null, session);
    }

    private async void ChooseBanner(object? sender, RoutedEventArgs e)
    {
        if (_current is not { IsOwnerProfile: true, Busy: false, Login.Ready: true } vm ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        var session = TimingUploadPage.SessionVersion;
        ProfileSettings.Flyout?.Hide();
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18nService.Instance["Assets_ChooseBanner"],
                FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
            });
            if (files.Count != 1) return;
            await using var stream = await files[0].OpenReadAsync();
            var bytes = await Task.Run(() => TimingZoneService.PrepareBanner(stream));
            if (_current != vm || session != TimingUploadPage.SessionVersion || !vm.IsOwnerProfile || !vm.Login.Ready) return;
            using var preview = new MemoryStream(bytes, false);
            BannerImage.Source = new Avalonia.Media.Imaging.Bitmap(preview);
            vm.BannerError = "";
            _preview = bytes;
            _previewSession = session;
            BannerPreview.IsVisible = true;
            CancelPreview.Focus();
        }
        catch (Exception)
        {
            if (_current == vm && session == TimingUploadPage.SessionVersion)
                vm.BannerNotice = I18nService.Instance["Assets_BannerInvalid"];
        }
    }

    private async void ChooseAvatar(object? sender, RoutedEventArgs e)
    {
        if (_current is not { IsOwnerProfile: true, Busy: false, Login.Ready: true } vm ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        var session = TimingUploadPage.SessionVersion;
        ProfileSettings.Flyout?.Hide();
        try
        {
            using var avatar = await AccountSignInView.SelectAvatarAsync(top);
            if (avatar == null || _current != vm || session != TimingUploadPage.SessionVersion) return;
            await vm.ChangeAvatarAsync(avatar);
        }
        catch (Exception)
        {
            if (_current == vm && session == TimingUploadPage.SessionVersion)
                vm.Status = I18nService.Instance["Auth_InvalidImage"];
        }
    }

    private void ShowPeople(object? sender, RoutedEventArgs e)
    {
        if (_current?.IsOwnerProfile == true && sender is Button { Tag: string tab } && TopLevel.GetTopLevel(this) is MainWindow window)
            window.OpenSocial(tab, _current);
    }

    private void OpenPublicChart(TimingZoneChart chart) => Detail.Open(chart, Main);

    private void OpenChart(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimingZoneChart chart }) Detail.Open(chart, Main);
    }

    private async void UpdateFile(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TimingZoneChart chart } ||
            DataContext is not CreatorViewModel vm || TopLevel.GetTopLevel(this) is not MainWindow window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = I18nService.Instance["Assets_Update"],
            FileTypeFilter = [new FilePickerFileType("MDM") { Patterns = ["*.mdm"] }]
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } file)
            await vm.ReplaceAsync(chart, file, window);
    }
}
