using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MdModManager.Models;

namespace MdModManager.Views.Controls;

// 以行为单位虚拟化，首屏分帧创建卡片
public sealed class PackTrackRows : ItemsControl
{
    public static readonly StyledProperty<IList<TimingZoneChart>?> TracksProperty =
        AvaloniaProperty.Register<PackTrackRows, IList<TimingZoneChart>?>(nameof(Tracks));

    public IList<TimingZoneChart>? Tracks
    {
        get => GetValue(TracksProperty);
        set => SetValue(TracksProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ItemsControl);
    private int _columns;

    public PackTrackRows()
    {
        Loaded += (_, _) => RefreshRows();
        SizeChanged += (_, e) =>
        {
            if (ChartGrid.ColumnsForWidth(e.NewSize.Width) != _columns) RefreshRows();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TracksProperty || change.Property == IsVisibleProperty) RefreshRows();
    }

    private void RefreshRows()
    {
        _columns = ChartGrid.ColumnsForWidth(Bounds.Width);
        if (!IsLoaded || !IsVisible || Tracks is not { Count: > 0 } tracks ||
            TopLevel.GetTopLevel(this) is not { } root)
        {
            ItemsSource = null;
            return;
        }

        var rows = new AvaloniaList<TimingZoneChart[]>();
        ItemsSource = rows;
        var source = tracks.Chunk(_columns).ToArray();
        var scroll = this.FindAncestorOfType<ScrollViewer>();
        void AddRow(TimeSpan _)
        {
            if (ItemsSource != rows || !IsLoaded) return;
            if (rows.Count > 0 && scroll != null && Bounds.Height >= scroll.Bounds.Height)
            {
                rows.AddRange(source.Skip(rows.Count));
                return;
            }
            rows.Add(source[rows.Count]);
            if (rows.Count < source.Length) root.RequestAnimationFrame(AddRow);
        }
        root.RequestAnimationFrame(AddRow);
    }
}
