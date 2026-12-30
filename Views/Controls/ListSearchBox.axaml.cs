using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using System.Windows.Input;

namespace MdModManager.Views.Controls;

/// <summary>SubmitCommand also runs on clear. Live filters already react to clearing Text.</summary>
public partial class ListSearchBox : UserControl
{
    public ListSearchBox()
    {
        InitializeComponent();
        Input.PropertyChanged += (_, e) =>
        {
            // 加载期间点进只读框时，Avalonia 不会绑定输入法。恢复编辑后焦点没变，需要主动重新查询。
            if (e.Property == TextBox.IsReadOnlyProperty && !Input.IsReadOnly && Input.IsFocused)
                Input.RaiseEvent(new TextInputMethodClientRequeryRequestedEventArgs
                {
                    RoutedEvent = InputMethod.TextInputMethodClientRequeryRequestedEvent
                });
        };
    }

    public static readonly StyledProperty<string?> TextProperty = TextBox.TextProperty.AddOwner<ListSearchBox>();
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly StyledProperty<string?> WatermarkProperty = TextBox.WatermarkProperty.AddOwner<ListSearchBox>();
    public string? Watermark { get => GetValue(WatermarkProperty); set => SetValue(WatermarkProperty, value); }

    public static readonly StyledProperty<int> MaxLengthProperty = TextBox.MaxLengthProperty.AddOwner<ListSearchBox>();
    public int MaxLength { get => GetValue(MaxLengthProperty); set => SetValue(MaxLengthProperty, value); }

    public static readonly StyledProperty<bool> IsReadOnlyProperty = TextBox.IsReadOnlyProperty.AddOwner<ListSearchBox>();
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }

    public event EventHandler<TextChangingEventArgs> TextChanging
    {
        add => Input.TextChanging += value;
        remove => Input.TextChanging -= value;
    }

    public static readonly StyledProperty<ICommand?> SubmitCommandProperty =
        AvaloniaProperty.Register<ListSearchBox, ICommand?>(nameof(SubmitCommand));
    public ICommand? SubmitCommand { get => GetValue(SubmitCommandProperty); set => SetValue(SubmitCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> FilterCommandProperty =
        AvaloniaProperty.Register<ListSearchBox, ICommand?>(nameof(FilterCommand));
    public ICommand? FilterCommand { get => GetValue(FilterCommandProperty); set => SetValue(FilterCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> ResetCommandProperty =
        AvaloniaProperty.Register<ListSearchBox, ICommand?>(nameof(ResetCommand));
    public ICommand? ResetCommand { get => GetValue(ResetCommandProperty); set => SetValue(ResetCommandProperty, value); }

    private void Submit(object? sender, RoutedEventArgs e) => Run(false);
    private void Reset(object? sender, RoutedEventArgs e) => Run(true);

    private void Run(bool reset)
    {
        if (IsReadOnly) return;
        Input.Focus();
        var command = reset ? ResetCommand ?? SubmitCommand : SubmitCommand ?? FilterCommand;
        if (reset && ResetCommand == null) SetCurrentValue(TextProperty, string.Empty);
        if (command?.CanExecute(null) == true) command.Execute(null);
    }

    private void InputKeyDown(object? sender, KeyEventArgs e)
    {
        // Tag editors reserve Enter for their explicit Add binding.
        if ((e.Key == Key.Enter && !KeyBindings.Any(b => b.Gesture?.Matches(e) == true))
            || (e.Key == Key.Escape && !string.IsNullOrEmpty(Text)))
        {
            Run(e.Key == Key.Escape);
            e.Handled = true;
        }
    }
}
