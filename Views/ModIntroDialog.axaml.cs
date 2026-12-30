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

    private readonly bool _rename;
    internal ModIntroDialog(ModAsset item, Func<string, Task> send, bool rename = false) : this()
    {
        _send = send;
        _rename = rename;
        _original = rename ? item.Title : item.Description?.Trim() ?? "";
        Subject.Text = item.Title;
        Version.Text = item.DisplayVersion;
        var draft = rename ? System.IO.Path.GetFileNameWithoutExtension(item.Revision?.DraftName) ?? _original
                           : item.Revision?.DraftIntro ?? _original;
        if (rename)
        {
            Title = I18nService.Instance["Mod_Rename"];
            FieldLabel.Text = I18nService.Instance["Mod_NewName"];
            Avalonia.Automation.AutomationProperties.SetName(Intro, FieldLabel.Text);
            Hint.Text = I18nService.Instance["Mod_RenameHelp"];
            Intro.Height = 44;
            Intro.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
            Opened += (_, _) => Intro.SelectAll();
        }
        Intro.MaxLength = Math.Max(rename ? 76 : 160, draft.Length);
        Intro.Text = draft;
        ValidateIntro();
    }

    private void ValidateIntro()
    {
        var text = Intro.Text ?? "";
        int limit = _rename ? 76 : 160;
        Counter.Text = $"{text.Length} / {limit}";
        Submit.IsEnabled = text.Length <= limit && !string.IsNullOrWhiteSpace(text) &&
            (_rename ? !text.Trim().Equals(_original, StringComparison.OrdinalIgnoreCase)
                       && !text.Trim().EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                       && System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"\A[\w-][\w. +\-]*\z")
                     : text.Trim() != _original);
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
