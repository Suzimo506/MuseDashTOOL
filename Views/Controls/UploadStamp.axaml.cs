using Avalonia;
using Avalonia.Controls;

namespace MdModManager.Views.Controls;

public partial class UploadStamp : UserControl
{
    public static readonly StyledProperty<long> TimestampProperty =
        AvaloniaProperty.Register<UploadStamp, long>(nameof(Timestamp));

    public long Timestamp
    {
        get => GetValue(TimestampProperty);
        set => SetValue(TimestampProperty, value);
    }

    public UploadStamp()
    {
        InitializeComponent();
        this.GetObservable(TimestampProperty).Subscribe(seconds =>
        {
            IsVisible = seconds is > 0 and <= 253402300799;
            TimeLabel.Text = IsVisible
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd  HH:mm")
                : "";
        });
    }
}
