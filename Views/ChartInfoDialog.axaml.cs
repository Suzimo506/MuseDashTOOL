using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public partial class ChartInfoDialog : Window
{
    private readonly ChartTagPicker _picker;
    private readonly string[] _originalTags;
    private readonly string _originalDescription;
    private readonly Func<string, Dictionary<int, string[]>?, Task>? _save;

    public ChartInfoDialog() : this(new TimingZoneChart(), null) { }

    public ChartInfoDialog(TimingZoneChart chart, Func<string, Dictionary<int, string[]>?, Task>? save)
    {
        InitializeComponent();
        _save = save;
        Form.IsEnabled = save != null;
        Song.Text = chart.Title;
        VersionLabel.Text = chart.VersionText;
        Cover.Url = chart.DisplayCoverSource;
        Description.Text = _originalDescription = chart.Description ?? "";
        _originalTags = ChartTags.For(chart).Select(tag => tag.Id).ToArray();
        DataContext = _picker = new ChartTagPicker(_originalTags);
        _picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChartTagPicker.Count) && !string.IsNullOrEmpty(_picker.Input))
                _picker.Input = "";
            if (e.PropertyName is nameof(ChartTagPicker.Input) or nameof(ChartTagPicker.Count))
            {
                ErrorText.Text = "";
                TagScroll.ScrollToHome();
            }
        };
    }

    internal async Task<bool> EditAsync(Window owner)
    {
        using var loading = new CancellationTokenSource();
        _ = _picker.LoadAsync(loading.Token);
        try { return await ShowDialog<bool>(owner); }
        finally { loading.Cancel(); }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);

    private async void Save(object? sender, RoutedEventArgs e)
    {
        if (_save == null || !Form.IsEnabled) return;
        if (!string.IsNullOrWhiteSpace(_picker.Input))
        {
            ErrorText.Text = I18nService.Instance["Assets_PendingTag"];
            return;
        }
        var description = Description.Text?.Trim() ?? "";
        var tags = _picker.Collect();
        bool changed = !_originalTags.SequenceEqual(tags.GetValueOrDefault(0) ?? []);
        if (!changed && description == _originalDescription) { Close(false); return; }

        Form.IsEnabled = false;
        ErrorText.Text = "";
        try
        {
            await _save(description, changed ? tags : null);
            if (IsVisible) Close(true);
        }
        catch (Exception ex)
        {
            Form.IsEnabled = true;
            ErrorText.Text = ex is InvalidOperationException ? ex.Message : I18nService.Instance["Assets_InfoFailed"];
        }
    }
}
