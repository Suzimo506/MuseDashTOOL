using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MdModManager.Views;

public sealed class ThemePalette : StackPanel
{
    public static readonly StyledProperty<string> ValueProperty =
        AvaloniaProperty.Register<ThemePalette, string>(nameof(Value), "#");

    private static readonly string[] Presets =
    {
        "#FFFFFF", "#BFC9DF", "#FF76A9", "#FF827A", "#FFB478", "#FFDF78",
        "#82E99E", "#65E4D2", "#69CAFE", "#839CFF", "#B998FF", "#ED9CFF"
    };

    private readonly Button[] _buttons = new Button[Presets.Length];
    private readonly ColorPicker _picker = new()
    {
        IsAlphaEnabled = false, IsAlphaVisible = false, IsHexInputVisible = false,
        IsComponentTextInputVisible = false, IsColorPaletteVisible = false,
        MinWidth = 0, Width = 56, Height = 30, Margin = new Thickness(6, 0, 0, 0)
    };
    private bool _syncing;
    private string _defaultColor = "#FFFFFF";

    public string Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string DefaultColor
    {
        get => _defaultColor;
        set { _defaultColor = value; UpdateSelection(); }
    }

    public ThemePalette()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        for (int i = 0; i < Presets.Length; i++)
        {
            var hex = Presets[i];
            var button = new Button
            {
                Width = 30, Height = 30, Padding = new Thickness(2),
                CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2),
                Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                    Background = new SolidColorBrush(Color.Parse(hex))
                }
            };
            ToolTip.SetTip(button, hex);
            button.Click += (_, _) => SetCurrentValue(ValueProperty, hex);
            Children.Add(_buttons[i] = button);
        }
        Children.Add(_picker);
        _picker.ColorChanged += (_, _) =>
        {
            if (_syncing) return;
            var c = _picker.Color;
            SetCurrentValue(ValueProperty, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        };
        UpdateSelection();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty) UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = Color.TryParse(Value, out var color) ? color : Color.Parse(DefaultColor);
        _syncing = true;
        try
        {
            _picker.Color = selected;
            for (int i = 0; i < Presets.Length; i++)
                _buttons[i].BorderBrush = Color.Parse(Presets[i]) == selected ? Brushes.White : Brushes.Transparent;
        }
        finally { _syncing = false; }
    }
}
