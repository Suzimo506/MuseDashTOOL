using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Threading.Tasks;

namespace MdModManager.Views;

public partial class InputDialog : Window
{
    private string? _result;
    private bool _confirmed;

    public InputDialog()
    {
        InitializeComponent();
    }

    public static async Task<string?> ShowDialogAsync(Window owner, string title, string prompt, string defaultValue = "",
        int maxLength = 0, string? watermark = null, string? confirmLabel = null)
    {
        var dialog = new InputDialog
        {
            Title = title
        };
        dialog.FindControl<TextBlock>("PromptText")!.Text = prompt;
        var input = dialog.InputTextBox;
        if (watermark != null) input.Watermark = watermark;
        if (confirmLabel != null) dialog.ConfirmButton.Content = confirmLabel;
        if (maxLength > 0)
        {
            input.MaxLength = maxLength;
            input.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            var counter = new TextBlock { Text = $"0/{maxLength}", FontSize = 12, Margin = new Avalonia.Thickness(0, 0, 12, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Opacity = 0.8 };
            input.InnerRightContent = counter;
            input.TextChanged += (_, _) => counter.Text = $"{input.Text?.Length ?? 0}/{maxLength}";
        }
        input.Text = defaultValue;

        await dialog.ShowDialog(owner);
        return dialog._confirmed ? dialog._result : null;
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        var textBox = this.FindControl<TextBox>("InputTextBox");
        _result = textBox?.Text?.Trim() ?? "";
        _confirmed = true;
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        _confirmed = false;
        _result = null;
        Close();
    }
}
