using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MdModManager.Services;
using MdModManager.ViewModels;
using System.Diagnostics;

namespace MdModManager.Views;

public partial class WelcomeView : UserControl
{
    // 远端图片尚未加载或不可用时，显示缓存的本地场景。
    private static readonly Dictionary<int, Bitmap> Scenes = [];
    public static FuncValueConverter<int, Bitmap> SceneArt { get; } = new(scene =>
    {
        if (Scenes.TryGetValue(scene, out var image)) return image;
        using var source = AssetLoader.Open(new Uri(scene == 0
            ? "avares://MuseDashTOOL/Assets/Home/launch.jpg" : $"avares://MuseDashTOOL/Assets/Scenes/{scene}.png"));
        return Scenes[scene] = new Bitmap(source);
    });

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private WelcomeViewModel? _model;
    private bool _keyboardReading;

    public WelcomeView()
    {
        try
        {
            InitializeComponent();
            SponsorMotion.Highlight(SupportLink);
            Stories.PageTransition = !SponsorMotion.MotionEnabled ? null : new PageSlide(TimeSpan.FromMilliseconds(260), PageSlide.SlideAxis.Horizontal)
            {
                SlideInEasing = new CubicEaseOut(),
                SlideOutEasing = new CubicEaseOut()
            };
            _timer.Tick += (_, _) =>
            {
                if (IsEffectivelyEnabled && IsEffectivelyVisible && !StoryCard.IsPointerOver && !_keyboardReading)
                    MoveStory(false);
            };
            Loaded += (_, _) => Observe(DataContext as WelcomeViewModel);
            DataContextChanged += (_, _) => { if (IsLoaded) Observe(DataContext as WelcomeViewModel); };
            Unloaded += (_, _) =>
            {
                _keyboardReading = false;
                Observe(null);
            };
            StoryCard.PointerEntered += (_, _) => _timer.Stop();
            StoryCard.PointerExited += (_, _) => UpdatePlayback();
            StoryCard.GotFocus += (_, e) =>
            {
                _keyboardReading = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
                UpdatePlayback();
            };
            StoryCard.LostFocus += (_, _) =>
            {
                _keyboardReading = false;
                UpdatePlayback();
            };
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("WelcomeView", $"欢迎页视图创建失败：{ex}");
            Content = new TextBlock
            {
                Text = I18nService.Instance["Main_WelcomeError"],
                Margin = new Avalonia.Thickness(24)
            };
        }
    }

    private void Observe(WelcomeViewModel? model)
    {
        if (_model != null) _model.PropertyChanged -= StoriesChanged;
        _model = model;
        if (_model != null) _model.PropertyChanged += StoriesChanged;
        UpdatePlayback();
    }

    private void StoriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WelcomeViewModel.CanRotate)) UpdatePlayback();
    }

    private void UpdatePlayback()
    {
        _timer.Stop();
        if (IsLoaded && _model is { CanRotate: true } && !StoryCard.IsPointerOver && !_keyboardReading)
            _timer.Start();
    }

    private void TurnStory(object? sender, RoutedEventArgs e)
    {
        MoveStory(sender == PreviousStory);
        UpdatePlayback();
    }

    private void MoveStory(bool previous)
    {
        Stories.IsTransitionReversed = previous;
        _model?.AdvanceStory(previous);
    }

    private void OpenStory(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HomeStory { Link: { } url } }) return;
        OpenWebsite(url);
    }

    private void OpenFooterLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string link } && Uri.TryCreate(link, UriKind.Absolute, out var url)
            && url.Scheme == Uri.UriSchemeHttps)
            OpenWebsite(url);
    }

    private static void OpenWebsite(Uri url)
    {
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { RuntimeLog.Write("WelcomeView", $"打开链接失败：{ex.GetType().Name}"); }
    }
}
