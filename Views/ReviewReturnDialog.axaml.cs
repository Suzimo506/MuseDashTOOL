using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class ReviewReturnDialog : Window
{
    private Func<string,Task>? _send;

    public ReviewReturnDialog()
    {
        InitializeComponent();
        Opened += (_, _) => Reason.Focus();
    }

    internal static Task<bool> ShowAsync(Window owner, bool pack, string subject, Func<string,Task> send)
    {
        var dialog = new ReviewReturnDialog
        {
            Title = I18nService.Instance[pack ? "Manage_returnPack" : "Manage_returnMod"],
            _send = send
        };
        dialog.Subject.Text = subject;
        return dialog.ShowDialog<bool>(owner);
    }

    private void Changed(object? sender, TextChangedEventArgs e)
    {
        Submit.IsEnabled = !string.IsNullOrWhiteSpace(Reason.Text);
        Feedback.IsVisible = false;
    }

    private async void Send(object? sender, RoutedEventArgs e)
    {
        var reason = Reason.Text?.Trim();
        if (!IsEnabled || string.IsNullOrEmpty(reason) || _send == null) return;
        IsEnabled = false;
        try
        {
            await _send(reason);
            Close(true);
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            Feedback.Text = ex is InvalidOperationException ? ex.Message : I18nService.Instance["Manage_failed"];
            Feedback.IsVisible = true;
            Reason.Focus();
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}
