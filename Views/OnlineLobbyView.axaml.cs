using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MdModManager.Models;

namespace MdModManager.Views;

public partial class OnlineLobbyView : UserControl
{
    public static FuncMultiValueConverter<object, int> RoomColumns { get; } = new(values =>
    {
        using var args = values.GetEnumerator();
        if (!args.MoveNext() || args.Current is not double width ||
            !args.MoveNext() || args.Current is not int count) return 1;
        return Math.Clamp((int)(width / 320), 1, Math.Clamp(count, 1, 3));
    });

    public OnlineLobbyView() => InitializeComponent();

    private void RevealRoom(object? sender, RoutedEventArgs e)
    {
        // 展开后视口只保留两行，确保后面的选中房间仍然可见。
        if (sender is Button button)
            Dispatcher.UIThread.Post(() =>
            {
                if (button.DataContext is EnsembleLobbyRoom { IsSelected: true })
                    button.BringIntoView();
            }, DispatcherPriority.Loaded);
    }

    private void FitPlayers(object? sender, SizeChangedEventArgs e)
    {
        if (sender is UniformGrid grid)
            grid.Columns = e.NewSize.Width >= 570 ? 2 : 1;
    }
}
