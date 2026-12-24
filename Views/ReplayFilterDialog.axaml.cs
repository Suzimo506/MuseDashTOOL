using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using MdModManager.Models;

namespace MdModManager.Views;

public partial class ReplayFilterDialog : Window
{
    private string _badge = "";

    public ReplayFilterDialog() : this(ReplayFilter.Empty) { }

    public ReplayFilterDialog(ReplayFilter filter)
    {
        InitializeComponent();
        LevelPicker.Levels = filter.Levels;
        SetBadge(filter.Badge);
    }

    private void SetBadge(string badge)
    {
        _badge = badge;
        foreach (var button in Badges.Children.OfType<ToggleButton>())
            button.IsChecked = Equals(button.Tag, badge);
    }

    private void SelectBadge(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string badge } button)
            SetBadge(button.IsChecked == true ? badge : "");
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private void Reset(object? sender, RoutedEventArgs e)
    {
        LevelPicker.Levels = [];
        SetBadge("");
    }

    private void Apply(object? sender, RoutedEventArgs e) => Close(new ReplayFilter(LevelPicker.Levels, _badge));
}
