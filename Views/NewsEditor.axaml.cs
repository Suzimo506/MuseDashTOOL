using Avalonia.Controls;

namespace MdModManager.Views;

public partial class NewsEditor : UserControl
{
    public NewsEditor()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 780;
            Grid.SetRow(Options, stacked ? 1 : 0);
            Grid.SetColumn(Options, stacked ? 0 : 1);
            Grid.SetColumnSpan(Options, stacked ? 2 : 1);
            Grid.SetColumnSpan(Article, stacked ? 2 : 1);
        };
    }
}
