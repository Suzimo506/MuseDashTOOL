using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace MdModManager.Views.Controls;

public partial class PromptHeader : UserControl
{
    public PromptHeader() => InitializeComponent();

    private void DragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && TopLevel.GetTopLevel(this) is Window window)
            window.BeginMoveDrag(e);
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as Window)?.Close();
}
