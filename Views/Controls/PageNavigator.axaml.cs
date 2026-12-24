using Avalonia;
using Avalonia.Controls;
using System.Windows.Input;

namespace MdModManager.Views.Controls;

public partial class PageNavigator : UserControl
{
    public PageNavigator() => InitializeComponent();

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
