using Avalonia;
using Avalonia.Controls;

namespace MdModManager.Views.Controls;

/// <summary>按实际可用宽度保留整枚难度标签，末格用于显示剩余数量。</summary>
public sealed class DifficultyStrip : ItemsControl
{
    public const double SlotWidth = 28;
    public static readonly StyledProperty<IReadOnlyList<string>?> LabelsProperty =
        AvaloniaProperty.Register<DifficultyStrip, IReadOnlyList<string>?>(nameof(Labels));

    public IReadOnlyList<string>? Labels
    {
        get => GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ItemsControl);
    private int _capacity = -1;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelsProperty)
        {
            ToolTip.SetTip(this, Labels is { Count: > 0 } labels ? string.Join("  /  ", labels) : null);
            _capacity = -1;
            UpdateLabels();
        }
        else if (change.Property == BoundsProperty)
            UpdateLabels();
    }

    private void UpdateLabels()
    {
        var labels = Labels;
        int slots = Math.Min(labels?.Count ?? 0, (int)(Bounds.Width / SlotWidth));
        if (_capacity == slots) return;
        _capacity = slots;
        if (labels == null || slots == 0) ItemsSource = null;
        else if (labels.Count == slots) ItemsSource = labels;
        else ItemsSource = labels.Take(slots - 1).Append($"+{labels.Count - slots + 1}").ToArray();
    }
}
