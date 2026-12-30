using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class ChartReportDialog : Window
{
    public ChartReportDialog() => InitializeComponent();

    public static async Task ShowAsync(Window owner, string title, string id)
    {
        var dialog = new ChartReportDialog();
        dialog.ChartName.Text = title;
        dialog._id = id;
        await dialog.ShowDialog(owner);
    }

    private string _id = "";
    private bool _replay;

    internal static Task ShowReplayAsync(Window owner, MdModManager.Models.ReplayInfo replay)
    {
        var dialog = new ChartReportDialog
        {
            Title = I18nService.Instance["Report_Replay"], _id = replay.PublicReplayId!, _replay = true
        };
        dialog.ChartName.Text = $"{replay.Title} · {replay.Player}\n{replay.Description}".TrimEnd();
        dialog.Reasons.Children.Clear();
        foreach (var key in new[] { "Report_Intro", "Report_Other" })
            dialog.Reasons.Children.Add(new RadioButton { GroupName = "reason", Content = I18nService.Instance[key],
                IsEnabled = key != "Report_Intro" || replay.ShowDescription });
        return dialog.ShowDialog(owner);
    }
    private uint _commentId;
    private int _slot;
    private string? _hash;

    internal static Task ShowCommentAsync(Window owner, string chart, MdModManager.Models.MdmcSheet sheet,
        TimingZoneService.CommunityComment comment)
    {
        var dialog = new ChartReportDialog
        {
            Title = $"{comment.ReportTitle} {comment.Reference}",
            _id = chart, _slot = sheet.Slot, _hash = sheet.ChartHash, _commentId = comment.Id
        };
        dialog.ChartName.Text = $"{comment.Author} · {comment.Text}";
        return dialog.ShowDialog(owner);
    }

    private async void Send(object? sender, RoutedEventArgs e)
    {
        var reason = Array.FindIndex(Reasons.Children.OfType<RadioButton>().ToArray(), b => b.IsChecked == true);
        if (reason < 0) { Feedback.Text = I18nService.Instance["Report_Select"]; return; }
        Submit.IsEnabled = false;
        try
        {
            var details = Details.Text ?? "";
            if (_replay && reason == 1 && string.IsNullOrWhiteSpace(details))
                throw new InvalidOperationException(I18nService.Instance["Report_Hint"]);
            object request = _commentId == 0
                ? new { manage = _replay ? "reportReplay" : "report", id = _id, reason, details }
                : new { manage = "reportComment", id = _id, slot = _slot, hash = _hash, commentId = _commentId, reason, details };
            await TimingZoneService.CommunityAsync(request, CancellationToken.None);
            Feedback.Text = I18nService.Instance["Report_Sent"];
            Reasons.IsEnabled = Details.IsEnabled = false;
        }
        catch (Exception ex)
        {
            Submit.IsEnabled = true;
            Feedback.Text = ex is InvalidOperationException ? ex.Message : I18nService.Instance["HubX_Error"];
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
