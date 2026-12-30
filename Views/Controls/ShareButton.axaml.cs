using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Services;

namespace MdModManager.Views.Controls;

public partial class ShareButton : UserControl
{
    public ShareButton()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => IsVisible = SharedResource.From(DataContext) != null;
        Loaded += (_, _) =>
        {
            Label.IsVisible = Classes.Contains("label");
            IsVisible = SharedResource.From(DataContext) != null;
        };
    }

    private async void CopyLink(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (SharedResource.From(DataContext) is not { } resource) return;
        var notifications = Ioc.Default.GetRequiredService<INotificationService>();
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException();
            await clipboard.SetTextAsync(resource.Link);
            notifications.ShowSuccess(I18nService.Instance["Share_Copied"]);
        }
        catch (Exception)
        {
            notifications.ShowInfo(I18nService.Instance["Share_CopyFailed"]);
        }
    }
}
