using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;
using MdModManager.Views.Controls;

namespace MdModManager.Views;

public partial class FavoritesView : UserControl
{
    private TimingZoneViewModel? _active;

    public FavoritesView()
    {
        InitializeComponent();
        Loaded += (_, _) => Bind(DataContext as TimingZoneViewModel);
        DataContextChanged += (_, _) => { if (IsLoaded) Bind(DataContext as TimingZoneViewModel); };
        Unloaded += (_, _) => Bind(null);
    }

    private void Bind(TimingZoneViewModel? next)
    {
        if (_active == next) return;
        if (_active != null)
        {
            TimingUploadPage.AccountChanged -= AccountChanged;
            ZoneLikeButton.FavoritesChanged -= FavoritesChanged;
            _active.PropertyChanged -= PageChanged;
            Details.Dismiss();
            _active.ClearFavorites();
        }
        _active = next;
        if (next == null) return;
        TimingUploadPage.AccountChanged += AccountChanged;
        ZoneLikeButton.FavoritesChanged += FavoritesChanged;
        next.PropertyChanged += PageChanged;
        _ = next.UpdateFavoritesAsync();
    }

    private void PageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TimingZoneViewModel.Page)) ChartScroll.ScrollToHome();
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_active == null) return;
        Details.Dismiss();
        _active.ClearFavorites();
        _ = _active.UpdateFavoritesAsync();
    });

    private void FavoritesChanged()
    {
        if (_active != null) _ = _active.UpdateFavoritesAsync();
    }

    private void OpenChart(TimingZoneChart chart) => Details.Open(chart, Library);

    private void GoToProfile(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<AccountView>()?.DataContext is AccountViewModel account)
            account.SelectSectionCommand.Execute("Profile");
    }
}
