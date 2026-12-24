using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ChartDownloadView : UserControl
{
    public ChartDownloadView()
    {
        InitializeComponent();
        
        var scrollViewer = this.FindControl<ScrollViewer>("ChartScrollViewer");
        if (scrollViewer != null)
        {
            scrollViewer.ScrollChanged += OnScrollChanged;
        }

        // 监听属性变化处理滚动
        this.DataContextChanged += (s, e) =>
        {
            if (DataContext is ChartDownloadViewModel vm)
            {
                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(ChartDownloadViewModel.RequestedScrollY) 
                        && vm.RequestedScrollY.HasValue)
                    {
                        var y = vm.RequestedScrollY.Value;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            if (scrollViewer != null)
                            {
                                scrollViewer.Offset = new Avalonia.Vector(scrollViewer.Offset.X, y);
                            }
                        }, Avalonia.Threading.DispatcherPriority.Background); // 在布局完成后执行
                        // 重置请求防止重复
                        vm.RequestedScrollY = null;
                    }
                };
            }
        };
    }

    // 处理滚动事件
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer && DataContext is ChartDownloadViewModel vm)
        {
            // 内存管理
            vm.UpdateScrollPosition(scrollViewer.Offset.Y);

            // 翻页不加载更多
        }
    }

    private void OnBackgroundPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        topLevel?.FocusManager?.ClearFocus();
    }
}
