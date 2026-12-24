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
    private void OnScrollToItem(int itemIndex)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (itemIndex >= 0 && itemIndex < RecordsList.ItemCount)
                RecordsList.ScrollIntoView(itemIndex);
        }, DispatcherPriority.Background);
    }
}
