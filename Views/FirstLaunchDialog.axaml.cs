using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class FirstLaunchDialog : Window
{
    // 仅在须知内容变更、需要重新确认时递增。
    private const string NoticeRevision = "notice:1";

    public FirstLaunchDialog() => InitializeComponent();

    internal static async Task<bool> ConfirmAsync(Window owner, IConfigService config)
    {
        if (config.Config.AcknowledgedNoticeVersion == NoticeRevision) return true;
        if (!await new FirstLaunchDialog().ShowDialog<bool>(owner)) return false;

        config.Config.AcknowledgedNoticeVersion = NoticeRevision;
        await config.SaveAsync();
        return true;
    }

    private void DragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void Exit(object? sender, RoutedEventArgs e) => Close(false);
    private void Continue(object? sender, RoutedEventArgs e) => Close(true);
}
