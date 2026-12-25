using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class ModHistoryDialog : Window
{
    private readonly ObservableCollection<ModRelease> _entries = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string _id = "";
    private int _page = 1;

    public ModHistoryDialog()
    {
        InitializeComponent();
        Entries.ItemsSource = _entries;
        Title = I18nService.Instance["Mod_History"];
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    internal ModHistoryDialog(ModInfo mod) : this()
    {
        _id = mod.SHA256;
        ModTitle.Text = mod.Name;
        Intro.Text = mod.Description;
        Intro.IsVisible = !string.IsNullOrWhiteSpace(mod.Description);
        Opened += (_, _) => LoadPage();
    }

    private void LoadMore(object? sender, RoutedEventArgs args) => LoadPage();

    private async void LoadPage()
    {
        if (Spinner.IsVisible || _lifetime.IsCancellationRequested) return;
        var ct = _lifetime.Token;
        More.IsVisible = ErrorText.IsVisible = false;
        Spinner.IsVisible = true;
        try
        {
            var result = await TimingZoneService.ModHistoryAsync(_id, _page, ct);
            if (ct.IsCancellationRequested) return;
            foreach (var item in result.Items) _entries.Add(item);
            _page++;
            More.Content = I18nService.Instance["Mod_Older"];
            More.IsVisible = result.More;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            ErrorText.IsVisible = More.IsVisible = true;
            More.Content = I18nService.Instance["Mod_RetryHistory"];
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally { Spinner.IsVisible = false; }
    }
}
