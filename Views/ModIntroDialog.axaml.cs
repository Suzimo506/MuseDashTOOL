using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ModIntroDialog : Window
{
    private readonly string _original = "";
    private readonly Func<string, Task>? _send;

    public ModIntroDialog()
    {
        InitializeComponent();
        Title = I18nService.Instance["Mod_EditIntro"];
        Opened += (_, _) => Intro.Focus();
    }

    internal ModIntroDialog(ModAsset item, Func<string, Task> send) : this()
    {
        _send = send;
        _original = item.Description?.Trim() ?? "";
        Subject.Text = item.Title;
        Version.Text = item.DisplayVersion;
        var draft = item.Revision?.DraftIntro ?? _original;
        Intro.MaxLength = Math.Max(160, draft.Length);
        Intro.Text = draft;
        ValidateIntro();
    }

    private void ValidateIntro()
    {
        var text = Intro.Text ?? "";
        Counter.Text = $"{text.Length} / 160";
        Submit.IsEnabled = text.Length <= 160 && !string.IsNullOrWhiteSpace(text) && text.Trim() != _original;
        Feedback.IsVisible = false;
    }

    private void Changed(object? sender, TextChangedEventArgs e) => ValidateIntro();
    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);

    private async void Send(object? sender, RoutedEventArgs e)
    {
        ValidateIntro();
        if (!IsEnabled || !Submit.IsEnabled || _send == null) return;
        IsEnabled = false;
        try
        {
            await _send(Intro.Text!.Trim());
            Close(true);
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            Feedback.Text = ex is InvalidOperationException ? ex.Message : I18nService.Instance["Manage_failed"];
            Feedback.IsVisible = true;
            Intro.Focus();
        }
    }
}
