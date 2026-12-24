using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.Windows.Input;

namespace MdModManager.Views.Controls;

public partial class PageNavigator : UserControl
{
    public PageNavigator()
    {
        InitializeComponent();
        Unloaded += CancelEdit;
    }

    public static readonly StyledProperty<ICommand?> JumpCommandProperty =
        AvaloniaProperty.Register<PageNavigator, ICommand?>(nameof(JumpCommand));
    public ICommand? JumpCommand { get => GetValue(JumpCommandProperty); set => SetValue(JumpCommandProperty, value); }

    private void EditPage(object? sender, RoutedEventArgs e)
    {
        if (TotalPages < 2 || JumpCommand == null) return;
        Number.IsVisible = false;
        PageInput.Text = Page.ToString();
        PageInput.IsVisible = true;
        PageInput.Focus();
        PageInput.SelectAll();
    }

    private void CancelEdit(object? sender, RoutedEventArgs e)
    {
        Number.IsVisible = true;
        PageInput.IsVisible = false;
    }

    private void InputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        var text = PageInput.Text;
        CancelEdit(sender, e);
        Number.Focus();
        if (e.Key == Key.Enter && TotalPages > 1 && int.TryParse(text, out var page))
        {
            page = Math.Clamp(page, 1, TotalPages);
            if (page != Page && JumpCommand?.CanExecute(page) == true) JumpCommand.Execute(page);
        }
    }

    public static readonly StyledProperty<int> PageProperty =
        AvaloniaProperty.Register<PageNavigator, int>(nameof(Page));
    public int Page { get => GetValue(PageProperty); set => SetValue(PageProperty, value); }

    public static readonly StyledProperty<int> TotalPagesProperty =
        AvaloniaProperty.Register<PageNavigator, int>(nameof(TotalPages));
    public int TotalPages { get => GetValue(TotalPagesProperty); set => SetValue(TotalPagesProperty, value); }

    public static readonly StyledProperty<bool> CanPreviousProperty =
        AvaloniaProperty.Register<PageNavigator, bool>(nameof(CanPrevious), true);
    public bool CanPrevious { get => GetValue(CanPreviousProperty); set => SetValue(CanPreviousProperty, value); }

    public static readonly StyledProperty<bool> CanNextProperty =
        AvaloniaProperty.Register<PageNavigator, bool>(nameof(CanNext), true);
    public bool CanNext { get => GetValue(CanNextProperty); set => SetValue(CanNextProperty, value); }

    public static readonly StyledProperty<ICommand?> FirstCommandProperty =
        AvaloniaProperty.Register<PageNavigator, ICommand?>(nameof(FirstCommand));
    public ICommand? FirstCommand { get => GetValue(FirstCommandProperty); set => SetValue(FirstCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> PreviousCommandProperty =
        AvaloniaProperty.Register<PageNavigator, ICommand?>(nameof(PreviousCommand));
    public ICommand? PreviousCommand { get => GetValue(PreviousCommandProperty); set => SetValue(PreviousCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> NextCommandProperty =
        AvaloniaProperty.Register<PageNavigator, ICommand?>(nameof(NextCommand));
    public ICommand? NextCommand { get => GetValue(NextCommandProperty); set => SetValue(NextCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> LastCommandProperty =
        AvaloniaProperty.Register<PageNavigator, ICommand?>(nameof(LastCommand));
    public ICommand? LastCommand { get => GetValue(LastCommandProperty); set => SetValue(LastCommandProperty, value); }
}
