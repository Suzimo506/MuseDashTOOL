using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;

namespace MdModManager.Views.Controls;

public partial class ZoneChartList : ItemsControl
{
    protected override Type StyleKeyOverride => typeof(ItemsControl);
    public event Action<TimingZoneChart>? ChartSelected;

    public ZoneChartList() => InitializeComponent();

    private void OpenChart(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimingZoneChart chart }) ChartSelected?.Invoke(chart);
    }
}
