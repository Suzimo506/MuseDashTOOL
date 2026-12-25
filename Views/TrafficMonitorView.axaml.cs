using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class TrafficMonitorView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };

    public TrafficMonitorView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible || DataContext is not ManagementViewModel
                { Monitoring: true, Busy: false } vm) return;
            // Keep new alerts visible without interrupting searches or closing a detail row.
            if (vm.ShowRanking && (RankScroll.Offset.Y > 0 || RankSearch.IsKeyboardFocusWithin ||
                !string.IsNullOrWhiteSpace(vm.MonitorQuery) ||
                RankScroll.GetVisualDescendants().OfType<ToggleButton>().Any(t => t.IsChecked == true))) return;
            vm.SearchCommand.Execute(null);
        };
    }
}
