using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class FirstLaunchDialog : Window
{
    public FirstLaunchDialog() => InitializeComponent();

    internal static async Task<bool> ConfirmAsync(Window owner, IConfigService config)
    {
        var version = UpdateService.CurrentVersion;
        if (config.Config.AcknowledgedNoticeVersion == version) return true;
        if (!await new FirstLaunchDialog().ShowDialog<bool>(owner)) return false;

        config.Config.AcknowledgedNoticeVersion = version;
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
