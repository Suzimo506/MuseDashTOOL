using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class AlbumCollectionView : UserControl
{
    private bool _canSave = false;

    public AlbumCollectionView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => Observe(DataContext as AlbumCollectionViewModel);
        Loaded += (_, _) => Observe(DataContext as AlbumCollectionViewModel);
        Unloaded += (_, _) =>
        {
            Observe(null);
            CloseBlindBox();
        };

        var scrollViewer = this.FindControl<ScrollViewer>("AlbumScrollViewer");
        if (scrollViewer != null)
        {
            // 保存滚动位置到 VM
            scrollViewer.ScrollChanged += (s, e) =>
            {
                // 只有在已加载且未在卸载过程时才保存
                if (_canSave && DataContext is AlbumCollectionViewModel vm)
                {
                    if (scrollViewer.Viewport.Height > 0)
                    {
                        vm.ScrollOffset = scrollViewer.Offset.Y;
                    }

                    _ = LoadVisibleCategoryCoversAsync(scrollViewer, vm);
                }
            };

            this.Loaded += (s, e) =>
            {
                _canSave = true;

                // 恢复位置（仅在当前 View 的 Offset 与 VM 中保存的不一致时执行，例如首次创建或被重置时）
                if (DataContext is AlbumCollectionViewModel vm &&
                    vm.ScrollOffset > 0 &&
                    Math.Abs(scrollViewer.Offset.Y - vm.ScrollOffset) > 1)
                {
                    // 确保在布局完成后设置 Offset
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        scrollViewer.Offset = new Avalonia.Vector(scrollViewer.Offset.X, vm.ScrollOffset);
                    }, Avalonia.Threading.DispatcherPriority.Loaded);
                }

                if (DataContext is AlbumCollectionViewModel loadedVm)
                {
                    _ = LoadVisibleCategoryCoversAsync(scrollViewer, loadedVm);
                }
            };

            this.Unloaded += (s, e) =>
            {
                _canSave = false;
            };
        }
    }

    private AlbumCollectionViewModel? _observed;

    private void Observe(AlbumCollectionViewModel? vm)
    {
        if (_observed == vm) return;
        if (_observed != null) _observed.PropertyChanged -= OnAlbumChanged;
        _observed = vm;
        if (vm != null) vm.PropertyChanged += OnAlbumChanged;
    }

    private void OnAlbumChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (sender is not AlbumCollectionViewModel vm) return;
        if (args.PropertyName == nameof(AlbumCollectionViewModel.RequestedSearchScrollY)
            && vm.RequestedSearchScrollY.HasValue)
        {
            var requestedScrollY = vm.RequestedSearchScrollY.Value;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var sv = this.FindControl<ScrollViewer>("AlbumScrollViewer");
                if (sv != null)
                {
                    sv.Offset = new Avalonia.Vector(sv.Offset.X, requestedScrollY); // 重置滚动位置到最上方
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
            vm.RequestedSearchScrollY = null;
        }

        if (args.PropertyName is nameof(AlbumCollectionViewModel.SearchText) or nameof(AlbumCollectionViewModel.SelectedSection))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var sv = this.FindControl<ScrollViewer>("AlbumScrollViewer");
                if (sv != null)
                {
                    sv.ScrollToHome();
                    _ = LoadVisibleCategoryCoversAsync(sv, vm);
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }

        if (args.PropertyName == nameof(AlbumCollectionViewModel.CurrentPage))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var sv = this.FindControl<ScrollViewer>("AlbumScrollViewer");
                if (sv != null)
                {
                    sv.Offset = new Avalonia.Vector(sv.Offset.X, 0); // 翻页后重置滚动位置
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }

        if (args.PropertyName == nameof(AlbumCollectionViewModel.IsEditingPageNumber)
            && vm.IsEditingPageNumber)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var tb = this.FindControl<TextBox>("PageJumpTextBox_Top")
                    ?? this.FindControl<TextBox>("PageJumpTextBox_Bottom");
                if (tb != null)
                {
                    tb.Focus();
                    tb.SelectAll();
                }
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        if (args.PropertyName == nameof(AlbumCollectionViewModel.IsListMode)
            && !vm.IsListMode)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var sv = this.FindControl<ScrollViewer>("AlbumScrollViewer");
                if (sv != null)
                {
                    _ = LoadVisibleCategoryCoversAsync(sv, vm);
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _canSave = false;
    }

    private void OnBackgroundPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        topLevel?.FocusManager?.ClearFocus();
    }

    private void OnPageNumberClick(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (DataContext is AlbumCollectionViewModel vm)
        {
            vm.StartEditPageCommand.Execute(null);
        }
    }

    private void OnPageJumpLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is AlbumCollectionViewModel vm)
        {
            vm.JumpPageCommand.Execute(null);
        }
    }

    private void OnPageJumpKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not AlbumCollectionViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            vm.JumpPageCommand.Execute(null);
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.CancelEditPageCommand.Execute(null);
        }
    }

    private void OnSearchBoxLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is AlbumCollectionViewModel vm)
        {
            vm.ApplySearch();
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is AlbumCollectionViewModel vm)
        {
            e.Handled = true;
            vm.ApplySearch();
        }
    }

    private async Task LoadVisibleCategoryCoversAsync(ScrollViewer scrollViewer, AlbumCollectionViewModel vm)
    {
        if (vm.IsListMode)
            return;

        var designerItems = new List<DesignerCategoryItemViewModel>();
        var communityItems = new List<CommunityCategoryItemViewModel>();

        foreach (var visual in this.GetSelfAndVisualDescendants())
        {
            if (visual is not Button control || !control.IsEffectivelyVisible)
                continue;

            if (control.DataContext is not (DesignerCategoryItemViewModel or CommunityCategoryItemViewModel))
                continue;

            var position = control.TranslatePoint(default, scrollViewer);
            if (position == null || position.Value.Y + control.Bounds.Height < -180 ||
                position.Value.Y > scrollViewer.Viewport.Height + 180)
                continue;

            switch (control.DataContext)
            {
                case DesignerCategoryItemViewModel designer when !designerItems.Contains(designer):
                    designerItems.Add(designer);
                    break;
                case CommunityCategoryItemViewModel community when !communityItems.Contains(community):
                    communityItems.Add(community);
                    break;
            }
        }

        if (designerItems.Count > 0)
            await vm.EnsureCategoryCoversLoadedAsync(designerItems);
        if (communityItems.Count > 0)
            await vm.EnsureCommunityCoversLoadedAsync(communityItems);
    }

    private TopLevel? _blindBoxRoot;

    private void OnBlindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !BlindBoxHost.IsEnabled) return;
        CloseBlindBox();
        BlindBoxButton.Focus();
        e.Handled = true;
    }

    private async void OnBlindBoxClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (BlindBoxHost.IsVisible || DataContext is not AlbumCollectionViewModel album) return;
        album.ChartDownload.StopPlayback();
        var vm = new ChartBlindBoxViewModel();
        var view = new ChartBlindBoxView { DataContext = vm };
        view.BackButton.Click += (_, _) =>
        {
            CloseBlindBox();
            BlindBoxButton.Focus();
        };
        BlindBoxHost.Children.Add(view);
        BlindBoxHost.IsVisible = true;
        _blindBoxRoot = TopLevel.GetTopLevel(this);
        if (_blindBoxRoot != null) _blindBoxRoot.KeyDown += OnBlindBoxKeyDown;
        view.BackButton.Focus();
        await vm.InitializeAsync();
    }

    private void CloseBlindBox()
    {
        if (BlindBoxHost.Children.Count == 0) return;
        if (_blindBoxRoot != null) _blindBoxRoot.KeyDown -= OnBlindBoxKeyDown;
        _blindBoxRoot = null;
        var vm = (ChartBlindBoxViewModel)BlindBoxHost.Children[0].DataContext!;
        if (DataContext is AlbumCollectionViewModel { ChartDownload: var download } &&
            download.IsDuplicateDialogOpen && download.DuplicateDialogTarget is { } target && vm.Charts.Contains(target))
            download.ConfirmSingleDownloadActionCommand.Execute("skip");

        BlindBoxHost.Children.Clear();
        BlindBoxHost.IsVisible = false;
        vm.Dispose();
    }
}
