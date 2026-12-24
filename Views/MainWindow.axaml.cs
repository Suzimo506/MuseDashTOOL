using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;
using System.Threading;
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
        Opened += (_, _) =>
        {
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
        PageHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty || e.Property == IsVisibleProperty)
                UpdateLaunchPosition(IsLoaded);
            if (e.Property == ContentControl.ContentProperty && IsVisible && SponsorMotion.MotionEnabled)
                AnimatePage();
        };
    }

    private void UpdateLaunchPosition(bool animate)
    {
        bool home = PageHost.Content is WelcomeViewModel && PageHost.IsVisible && !ProfileHost.IsVisible;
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

    private CancellationTokenSource? _pageAnimation;

    private async void AnimatePage()
    {
        _pageAnimation?.Cancel();
        using var run = new CancellationTokenSource();
        _pageAnimation = run;
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(230),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters = { new Setter(OpacityProperty, 0.48d), new Setter(TranslateTransform.YProperty, 8d) }
                },
                new KeyFrame
                {
                    Cue = new Cue(1),
                    Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) }
                }
            }
        };
        try { await animation.RunAsync(PageHost, run.Token); }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally { if (_pageAnimation == run) _pageAnimation = null; }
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
