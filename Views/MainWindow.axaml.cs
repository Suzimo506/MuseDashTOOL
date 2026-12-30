using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using Avalonia.Input;
using MdModManager.Services;
using MdModManager.Models;
using MdModManager.ViewModels;
using System;
using System.Threading.Tasks;

namespace MdModManager.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        NavigationMotion.Track(SectionTabs);
        // 首帧之后空闲时准备一次设置外壳。不预读账号、字体、缓存或安装状态。
        SettingsView? preparedSettings = null;
        bool settingsOpened = false;
        SettingsHost.DataTemplates.Add(new FuncDataTemplate<SettingsViewModel>((_, _) =>
        {
            settingsOpened = true;
            var view = preparedSettings ?? new SettingsView();
            preparedSettings = null;
            return view;
        }));
        // 侧栏宽度只布局一次，正文和卡片的位移在合成线程完成。
        Sidebar.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && e.PreviousSize.Width > 0 && e.NewSize.Width > 0 &&
                IsLoaded && Sidebar.IsVisible && SponsorMotion.MotionEnabled)
                NavigationMotion.ShiftContent(ContentLayout, e.PreviousSize.Width - e.NewSize.Width);
        };
        Opened += (_, _) =>
        {
            RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && SponsorMotion.MotionEnabled) NavigationMotion.Prime(MotionPrimer);
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && !settingsOpened) preparedSettings = new SettingsView();
                }, DispatcherPriority.ApplicationIdle);
            }, DispatcherPriority.Background));
            if (DataContext is not MainWindowViewModel vm) return;
            vm.StartBadgeUpdates();
            Activated += ResumeNotifications;
            vm.Social.PropertyChanged += SocialChanged;
            vm.PropertyChanged += PageChanged;
            Closed += (_, _) =>
            {
                vm.PropertyChanged -= PageChanged;
                vm.Social.PropertyChanged -= SocialChanged;
                CloseProfile();
                Activated -= ResumeNotifications;
                vm.StopBadgeUpdates();
            };
            void ResumeNotifications(object? sender, EventArgs args) => vm.ResumeBadgeUpdates();
            void SocialChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(vm.Social.Open) && vm.Social.Open) CloseProfile();
            }
            void PageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(vm.CurrentPage)) { CloseProfile(); vm.Social.Close(); }
            }
        };
        SponsorMotion.Highlight(SponsorNavigation);
        HeaderLaunch.SizeChanged += (_, _) => UpdateLaunchPosition(false);
        ProfileHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) UpdateLaunchPosition(IsLoaded);
        };
        PageLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) UpdateLaunchPosition(IsLoaded);
        };
        PageHost.PropertyChanged += ContentChanged;
        SettingsHost.PropertyChanged += ContentChanged;

        void ContentChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) UpdateLaunchPosition(IsLoaded);
            if (e.Property != ContentControl.ContentProperty || e.NewValue == null) return;
            UpdateLaunchPosition(IsLoaded);
            if (IsVisible && SponsorMotion.MotionEnabled && sender is ContentControl page)
                NavigationMotion.EnterPage(page);
        }
    }

    private void UpdateLaunchPosition(bool animate)
    {
        bool home = PageHost.Content is WelcomeViewModel && PageLayer.IsVisible && PageHost.IsVisible && !ProfileHost.IsVisible;
        HeaderLaunch.IsHitTestVisible = HeaderLaunch.Focusable = HeaderLaunch.IsTabStop = !home;
        // Slide the whole group behind the caption divider so Star and Sponsor stay together.
        var shift = (TranslateTransform)HeaderActions.RenderTransform!;
        double target = home ? HeaderLaunch.Bounds.Width + HeaderLaunch.Margin.Left + HeaderActions.Spacing : 0;
        if (animate && SponsorMotion.MotionEnabled)
        {
            shift.Transitions ??= new Transitions
            {
                new DoubleTransition
                {
                    Property = TranslateTransform.XProperty,
                    Duration = TimeSpan.FromMilliseconds(260),
                    Easing = new CubicEaseOut()
                }
            };
        }
        else shift.Transitions = null;
        shift.X = target;
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    internal void OpenProfile(string profile) => ShowCreator(new CreatorViewModel(profile: profile));

    internal void OpenResource(SharedResource resource)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        CloseProfile();
        vm.Social.Close();
        vm.OpenResource(resource);
    }

    internal void OpenReplayUploader(string reference, string name)
    {
        if (reference.Length == 32) OpenProfile(reference);
        else ShowCreator(new CreatorViewModel(new TimingZoneChart { Id = reference, Uploader = name }));
    }

    private async void ShowCreator(CreatorViewModel vm)
    {
        CloseProfile();
        var view = new CreatorView { DataContext = vm };
        view.Back += CloseProfile;
        ProfileHost.Content = view;
        ProfileHost.IsVisible = true;
        await vm.StartAsync();
    }

    private void CloseProfile()
    {
        if (ProfileHost.Content is not CreatorView view) return;
        view.Back -= CloseProfile;
        ProfileHost.Content = null;
        ProfileHost.IsVisible = false;
        (view.DataContext as CreatorViewModel)?.Dispose();
    }

    internal void OpenSocial(string tab, CreatorViewModel? owner)
    {
        if (DataContext is MainWindowViewModel { AccountPage: { } account } vm)
            account.OpenSocial(vm.Social, tab, owner);
    }

    private async void OpenInbox(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.Social.InboxActive) return;
        var account = vm.EnsureAccountPage();
        if (TimingUploadPage.GameBound) OpenSocial("inbox",null);
        else await account.SelectSectionCommand.ExecuteAsync("Profile");
    }

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void OpenProject(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://github.com/Suzimo506/MuseDashTOOL") { UseShellExecute = true });
        }
        catch (Exception ex) { RuntimeLog.Write("Star", ex.Message); }
    }

    private async void OnSelectGamePathClick(object? sender, RoutedEventArgs e)
    {
        var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = I18nService.Instance["Main_GameFolder"],
            AllowMultiple = false
        });

        if (result.Count > 0)
        {
            var path = result[0].Path.LocalPath;
            var pathService = Ioc.Default.GetRequiredService<IGamePathService>();
            var configService = Ioc.Default.GetRequiredService<IConfigService>();
            
            if (pathService.IsValidGamePath(path))
            {
                configService.Config.GamePath = path;
                await configService.SaveAsync();

                if (DataContext is MainWindowViewModel vm)
                {
                    await vm.InitializeAsync();
                }
            }
        }
    }

    private void OnTitlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                _ = vm.NavigateToTutorialAsync();
                e.Handled = true;
            }
        }
    }

    private void OnDragAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
    }

    public async Task ShowMessageBoxAsync(string message)
    {
        await MessageBox.ShowDialogAsync(this, message);
    }

    public async Task<bool> ShowConfirmMessageBoxAsync(string message)
    {
        return await MessageBox.ShowDialogAsync(this, message, showCancel: true);
    }

    public async Task<bool> ShowConfirmMessageBoxAsync(
        string message,
        string confirmText,
        string cancelText)
    {
        return await MessageBox.ShowDialogAsync(
            this,
            message,
            showCancel: true,
            confirmText: confirmText,
            cancelText: cancelText);
    }

    public async Task ShowMessageBoxWithImageAsync(string message, string imageAssetUri)
    {
        await MessageBox.ShowDialogWithImageAsync(this, message, imageAssetUri);
    }
}
