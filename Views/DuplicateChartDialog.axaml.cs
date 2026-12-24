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
        Title = Heading.Text = chart is TimingZoneChart
            ? (en ? "Chart already installed" : "本地已有相同谱面")
            : (en ? "Possible duplicate chart" : "发现可能重复的谱面");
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
        Explanation.Text = I18nService.Instance["Duplicate_Explain"];
        Cancel.Content = I18nService.Instance["Str_428"];
        Replace.Content = I18nService.Instance["Duplicate_Replace"];
        ApplyAll.IsVisible = batch;
        ApplyAll.Content = en ? "Apply to remaining duplicates in this batch" : "本批剩余的重复谱面都这样处理";
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
    private void OnReplace(object? sender, RoutedEventArgs e) => Close(true);
}
