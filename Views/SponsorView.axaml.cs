using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MdModManager.Views;

public partial class SponsorView : UserControl
{
    public SponsorView()
    {
        InitializeComponent();
    }

    private void OnOrderChanged(object? sender, RoutedEventArgs e)
    {
        SponsorScrollViewer?.ScrollToHome();
    }
}
