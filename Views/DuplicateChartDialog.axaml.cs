using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class DuplicateChartDialog : Window
{
    public DuplicateChartDialog() => InitializeComponent();

    internal bool ApplyToBatch => ApplyAll.IsChecked == true;

    internal DuplicateChartDialog(MdmcChart chart, string relativePath, bool batch = false) : this()
    {
        var en = I18nService.Instance.CurrentLanguage == "en-US";
        Title = Heading.Text = en ? "This chart is already installed" : "已安装相同谱面";
        Song.Text = chart.Title;
        ToolTip.SetTip(Song, chart.Title);
        var credits = new List<string>();
        if (!string.IsNullOrWhiteSpace(chart.Artist)) credits.Add(chart.Artist);
        if (!string.IsNullOrWhiteSpace(chart.Charter)) credits.Add((en ? "Chart by " : "谱师：") + chart.Charter);
        Credits.Text = string.Join("  ·  ", credits);
        Credits.IsVisible = credits.Count > 0;
        ToolTip.SetTip(Credits, Credits.Text);
        Location.Text = en ? "Existing file in Custom_Albums" : "本地文件  ·  Custom_Albums";
        LocalFile.Text = relativePath;
        ToolTip.SetTip(LocalFile, relativePath);
        Explanation.Text = en ? "The files are identical. Downloading again keeps both copies."
            : "两个文件内容完全相同。继续下载会保留两份，不会覆盖原文件。";
        Cancel.Content = en ? "Cancel" : "取消";
        Keep.Content = en ? "Download another copy" : "再下载一份";
        if (chart is not TimingZoneChart)
        {
            Explanation.Text = en ? "The files are identical. Keeping both saves the new copy under a different name."
                : "下载的文件与本地文件完全相同。保留两份不会覆盖原文件。";
            Cancel.Content = en ? "Skip" : "跳过";
            Keep.Content = en ? "Keep both" : "保留两份";
        }
        ApplyAll.IsVisible = batch;
        ApplyAll.Content = en ? "Apply to remaining duplicates in this batch" : "本批剩余的重复谱面都这样处理";
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
    private void OnKeep(object? sender, RoutedEventArgs e) => Close(true);
}
