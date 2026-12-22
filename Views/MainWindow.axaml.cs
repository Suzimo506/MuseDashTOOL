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
using MdModManager.ViewModels;
using Avalonia.VisualTree;
using System;
using System.Threading.Tasks;

namespace MdModManager.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SponsorMotion.Highlight(SponsorNavigation);
        PageHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty && IsVisible && SponsorMotion.MotionEnabled)
                AnimatePage();
        };

        this.PointerPressed += (s, e) =>
        {
            var control = e.Source as Avalonia.Visual;
            while (control != null)
            {
                if (control is Avalonia.Controls.ComboBox || 
                    control is Avalonia.Controls.Button || 
                    control is Avalonia.Controls.TextBox || 
                    control is Avalonia.Controls.Slider ||
                    control is Avalonia.Controls.Primitives.Thumb ||
                    control is Avalonia.Controls.Primitives.ScrollBar ||
                    control is Avalonia.Controls.ListBoxItem)
                {
                    return; // Ignore drag if clicking on an interactive control
                }
                control = control.GetVisualParent();
            }

            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                // 清除焦点并允许拖动窗口
                this.FocusManager?.ClearFocus();
                this.BeginMoveDrag(e);
            }
        };
    }

    private CancellationTokenSource? _pageAnimation;

    private async void AnimatePage()
    {
        _pageAnimation?.Cancel();
        using var run = new CancellationTokenSource();
        _pageAnimation = run;
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(210),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters = { new Setter(OpacityProperty, 0.35d), new Setter(TranslateTransform.YProperty, 9d) }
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

    private void OnSidebarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var control = e.Source as Avalonia.Visual;
        while (control != null)
        {
            if (control is Avalonia.Controls.Button)
            {
                return;
            }
            control = control.GetVisualParent();
        }

        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsChartDownloadMenuExpanded = false;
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
