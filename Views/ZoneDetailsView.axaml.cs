using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ZoneDetailsView : UserControl
{
    private Control? _list;
    private uint _reportedComment;
    public event Action<string>? TagSelected;

    private void ChooseTag(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChartTag tag } button) return;
        if (TagSelected != null) TagSelected(tag.Id);
        else ToolTip.SetIsOpen(button, true);
    }
    public ZoneDetailsView()
    {
        InitializeComponent();
        Unloaded += Close;
    }

    public void Open(TimingZoneChart chart, Control list, int slot = 0, uint reportedComment = 0)
    {
        if (_list != null) return;
        var vm = new ZoneDetailsViewModel(chart);
        _list = list;
        _reportedComment = reportedComment;
        list.IsVisible = false;
        DataContext = vm;
        IsVisible = true;
        BackButton.Focus();
        vm.Start(slot);
    }

    private async void Report(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ZoneDetailsViewModel detail && TopLevel.GetTopLevel(this) is Window owner)
            await ChartReportDialog.ShowAsync(owner, detail.Chart.Title, detail.Chart.Id);
    }

    private void LocateReportedComment(object? sender, RoutedEventArgs e)
    {
        if (_reportedComment == 0 || sender is not Grid { DataContext: TimingZoneService.CommunityComment comment } row ||
            comment.Id != _reportedComment) return;
        row.Background = (Avalonia.Media.IBrush)Avalonia.Application.Current!.Resources["AccentSoftBrush"]!;
        row.BringIntoView();
        _reportedComment = 0;
    }

    private async void ReportComment(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimingZoneService.CommunityComment { Id: > 0, Origin: { } origin } comment } &&
            DataContext is ZoneDetailsViewModel detail &&
            TopLevel.GetTopLevel(this) is Window owner)
            await ChartReportDialog.ShowCommentAsync(owner, detail.Chart.Id, origin, comment);
    }

    private async void ShowAuthor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ZoneDetailsViewModel { HasUploader: true } detail || AuthorHost.IsVisible) return;
        if (this.FindAncestorOfType<CreatorView>() is { DataContext: CreatorViewModel { Public: true } })
        {
            Close(sender, e);
            return;
        }
        await OpenAuthorAsync(new CreatorViewModel(detail.Chart));
    }

    private async void OpenCommenter(object? sender, RoutedEventArgs e)
    {
        if (!AuthorHost.IsVisible && sender is Button { DataContext: TimingZoneService.CommunityComment { Linked: true } comment })
            await OpenAuthorAsync(new CreatorViewModel(profile: comment.Profile, name: comment.Author));
    }

    private void Reply(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimingZoneService.CommunityComment comment } &&
            DataContext is ZoneDetailsViewModel { Sending: false } vm)
        {
            vm.ReplyTo = comment;
            CommentInput.Focus();
        }
    }

    private async Task OpenAuthorAsync(CreatorViewModel vm)
    {
        var view = new CreatorView { DataContext = vm };
        view.Back += CloseAuthor;
        AuthorHost.Content = view;
        DetailContent.IsVisible = false;
        AuthorHost.IsVisible = true;
        await vm.StartAsync();
    }

    private void CloseAuthor()
    {
        if (AuthorHost.Content is CreatorView view)
        {
            view.Back -= CloseAuthor;
            (view.DataContext as CreatorViewModel)?.Dispose();
        }
        AuthorHost.Content = null;
        AuthorHost.IsVisible = false;
        DetailContent.IsVisible = true;
        if (AuthorButton.IsVisible) AuthorButton.Focus();
        else BackButton.Focus();
    }

    private async void Close(object? sender, RoutedEventArgs e)
    {
        if (_list == null) return;
        CloseAuthor();
        IsVisible = false;
        _list.IsVisible = true;
        _list = null;
        var old = DataContext as ZoneDetailsViewModel;
        DataContext = null;
        if (old != null) await old.DisposeAsync();
    }

    internal void Dismiss() => Close(this, new RoutedEventArgs());
}
