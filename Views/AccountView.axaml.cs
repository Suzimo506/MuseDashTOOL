using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class AccountView : UserControl
{
    private AccountViewModel? _currentVm;

    public AccountView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        
        // 清理旧订阅，防止多次触发或内存泄漏
        if (_currentVm != null)
            _currentVm.ScrollToItemRequested -= OnScrollToItem;

        _currentVm = DataContext as AccountViewModel;

        if (_currentVm != null)
            _currentVm.ScrollToItemRequested += OnScrollToItem;
    }

    // 搜索框回车触发搜索
    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is AccountViewModel vm)
        {
            vm.SearchConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }

    // 搜索框失去焦点时自动触发搜索
    private void OnSearchBoxLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is AccountViewModel vm && !string.IsNullOrWhiteSpace(vm.SearchText))
        {
            vm.SearchConfirmCommand.Execute(null);
        }
    }

    // 搜索按钮右键清空搜索
    private void OnSearchButtonPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(sender as Control);
        if (point.Properties.IsRightButtonPressed)
        {
            if (DataContext is AccountViewModel vm)
            {
                vm.SearchText = "";
                e.Handled = true;
            }
        }
    }

    private void OnScrollToItem(int itemIndex)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (itemIndex >= 0 && itemIndex < RecordsList.ItemCount)
                RecordsList.ScrollIntoView(itemIndex);
        }, DispatcherPriority.Background);
    }
}
