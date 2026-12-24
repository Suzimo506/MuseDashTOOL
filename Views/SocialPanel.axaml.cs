using Avalonia.Controls;
using Avalonia.Interactivity;
using MdModManager.Models;
using MdModManager.ViewModels;
using System.ComponentModel;

namespace MdModManager.Views;

public partial class SocialPanel : UserControl
{
    private SocialViewModel? _vm;

    public SocialPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as SocialViewModel);
        Loaded += (_, _) => Observe(DataContext as SocialViewModel);
        Unloaded += (_, _) => Observe(null);
        Details.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !Details.IsVisible && Author.Content == null)
                Overlay.IsVisible = false;
        };
    }

    private void Observe(SocialViewModel? vm)
    {
        if (_vm == vm) return;
        if (_vm != null)
        {
            _vm.ResetDetail -= DismissDetail;
            _vm.ShowDetail -= OpenDetail;
            _vm.ShowProfile -= OpenProfile;
            _vm.PropertyChanged -= Changed;
        }
        _vm = vm;
        if (vm == null) return;
        vm.ResetDetail += DismissDetail;
        vm.ShowDetail += OpenDetail;
        vm.ShowProfile += OpenProfile;
        vm.PropertyChanged += Changed;
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SocialViewModel.Open) && _vm?.Open == true) Dismiss.Focus();
        if (e.PropertyName is nameof(SocialViewModel.People) or nameof(SocialViewModel.Messages))
            Scroller.ScrollToHome();
    }

    private void OpenDetail(TimingZoneChart chart, int slot)
    {
        Overlay.IsVisible = true;
        Details.Open(chart,ListHost,slot);
    }

    private void OpenAuthor(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SocialPerson { CanOpen: true } person } || Overlay.IsVisible) return;
        var vm = person.Profile is { Length: 32 }
            ? new CreatorViewModel(profile: person.Profile, name: person.Name)
            : new CreatorViewModel(new TimingZoneChart { Id = person.Chart!, Uploader = person.Name });
        ShowAuthor(vm);
    }

    private void OpenProfile(string profile, string name)
    {
        if (!Overlay.IsVisible) ShowAuthor(new CreatorViewModel(profile: profile, name: name));
    }

    private async void ShowAuthor(CreatorViewModel vm)
    {
        var view = new CreatorView { DataContext = vm };
        view.Back += ReturnToList;
        Author.Content = view;
        Overlay.IsVisible = true;
        ListHost.IsVisible = false;
        await vm.StartAsync();
    }

    private void ReturnToList()
    {
        DismissDetail();
        if (_vm != null) _ = _vm.ReloadAsync();
    }

    private void DismissDetail()
    {
        if (Author.Content is CreatorView view)
        {
            view.Back -= ReturnToList;
            (view.DataContext as CreatorViewModel)?.Dispose();
        }
        Author.Content = null;
        Details.Dismiss();
        Overlay.IsVisible = false;
        ListHost.IsVisible = true;
    }
}
