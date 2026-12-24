using Avalonia.Controls;

namespace MdModManager.Views.Controls;

public partial class PackBackground : UserControl
{
    public PackBackground() => InitializeComponent();

    // Size the panel from its foreground. A wide image must not push tracks off screen.
    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return default;
    }
}
