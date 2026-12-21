using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using MdModManager.Helpers;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class NoticePanel : UserControl
{
    internal enum Guide { Welcome, Mods, Charts, Migration, Categories, Albums, Config }

    private sealed record Page(string Key, string Section, string Title, string Body, string Confirm,
        string Dismiss, Func<bool> IsMuted, Action Mute);

    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _queue = new(1, 1);
    private List<Page> _pages = [];
    private TaskCompletionSource? _closed;
    private IConfigService? _config;
    private Task _saving = Task.CompletedTask;
    private int _index;

    public NoticePanel()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => _closed?.TrySetResult();
    }

    private static NoticePanel? Current =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
            is MainWindow window ? window.NoticeHost : null;

    internal static Task TipsAsync(IConfigService? config, params Guide[] topics) =>
        config == null ? Task.CompletedTask : Current?.ShowTipsAsync(config, topics) ?? Task.CompletedTask;

    internal static Task AnnouncementsAsync(IConfigService config, IEnumerable<NoticeInfo> notices) =>
        Current?.ShowAnnouncementsAsync(config, notices) ?? Task.CompletedTask;

    internal Task ShowTipsAsync(IConfigService config, params Guide[] topics)
    {
        var c = config.Config;
        var i = I18nService.Instance;
        Page Tip(Guide id, string title, string content, Func<bool> read, Action<bool> save) =>
            new("guide:" + id, i["Tutorial_Title"], i[title], i[content], i["Tutorial_Confirm"],
                i["Tutorial_DontShowAgain"], read, () => save(true));

        return PresentAsync(config, topics.Select(id => id switch
        {
            Guide.Welcome => Tip(id,"Guide_Welcome","Tutorial_Welcome", () => c.SuppressWelcomeTutorial, v => c.SuppressWelcomeTutorial = v),
            Guide.Mods => Tip(id,"Str_148","Tutorial_ModManager", () => c.SuppressModManagerTutorial, v => c.SuppressModManagerTutorial = v),
            Guide.Charts => Tip(id,"Str_064","Tutorial_ChartManager", () => c.SuppressChartManagerTutorial, v => c.SuppressChartManagerTutorial = v),
            Guide.Migration => Tip(id,"Guide_Migration","Tutorial_ChartMigration", () => c.SuppressChartMigrationTutorial, v => c.SuppressChartMigrationTutorial = v),
            Guide.Categories => Tip(id,"Str_411","Str_412", () => c.SuppressCustomAlbumsWarning, v => c.SuppressCustomAlbumsWarning = v),
            Guide.Albums => Tip(id,"Str_012","Tutorial_AlbumCollection", () => c.SuppressAlbumCollectionTutorial, v => c.SuppressAlbumCollectionTutorial = v),
            Guide.Config => Tip(id,"Str_105","Tutorial_ConfigManager", () => c.SuppressConfigManagerTutorial, v => c.SuppressConfigManagerTutorial = v),
            _ => throw new ArgumentOutOfRangeException(nameof(id))
        }));
    }

    internal Task ShowAnnouncementsAsync(IConfigService config, IEnumerable<NoticeInfo> notices)
    {
        var hidden = config.Config.SuppressedAnnouncements;
        return PresentAsync(config, notices.Where(n => n is { IsEnabled: true }).Select(n =>
        {
            // 旧公告可能缺少 ID，不能让空 ID 屏蔽所有后续公告。
            var id = string.IsNullOrWhiteSpace(n.Id)
                ? "content:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{n.Title}\0{n.Content}\0{n.TitleEn}\0{n.ContentEn}")))
                : n.Id;
            return new Page("notice:" + id, n.DisplayBadge, n.DisplayTitle, n.DisplayContent,
                n.DisplayActionButtonText, n.DisplayCancelButtonText, () => hidden.Contains(id),
                () => hidden.Add(id));
        }));
    }

    private async Task PresentAsync(IConfigService config, IEnumerable<Page> source)
    {
        await _queue.WaitAsync();
        try
        {
            var pages = source.Where(p => !p.IsMuted() && _shown.Add(p.Key)).ToList();
            if (pages.Count == 0 || TopLevel.GetTopLevel(this) is not { } owner) return;
            var previous = owner.FocusManager?.GetFocusedElement();
            _pages = pages;
            _config = config;
            _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IsVisible = true;
            SetPage(0);
            Confirm.Focus();
            await _closed.Task;
            IsVisible = false;
            previous?.Focus();
            await _saving;
        }
        finally
        {
            IsVisible = false;
            _pages = [];
            _config = null;
            _closed = null;
            _queue.Release();
        }
    }

    private void SetPage(int index)
    {
        if (index < 0 || index >= _pages.Count) return;
        _index = index;
        var page = _pages[index];
        Section.Text = page.Section;
        Headline.Text = page.Title;
        TextBlockHelper.SetMarkupText(Body, page.Body);
        Reader.Offset = Vector.Zero;
        DismissLabel.Text = _pages.Count > 1 ? I18nService.Instance["Notice_MutePage"] : page.Dismiss;
        ActionLabel.Text = page.Confirm;
        Pager.IsVisible = _pages.Count > 1;
        Position.Text = $"{index + 1}  /  {_pages.Count}";
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < _pages.Count;
        if (SponsorMotion.MotionEnabled)
        {
            var fade = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(150),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0.45) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d) } }
                }
            };
            _ = fade.RunAsync(Article);
        }
    }

    private void DismissPage(object? sender, RoutedEventArgs e)
    {
        if (_config == null || _pages.Count == 0) return;
        _pages[_index].Mute();
        _saving = _config.SaveAsync();
        _pages.RemoveAt(_index);
        if (_pages.Count == 0)
        {
            _closed?.TrySetResult();
            return;
        }
        SetPage(_index % _pages.Count);
        Confirm.Focus();
    }

    private void TurnPage(object? sender, RoutedEventArgs e) => SetPage(_index + (sender == Next ? 1 : -1));
    private void ClosePanel(object? sender, RoutedEventArgs e) => _closed?.TrySetResult();

    private void HandleKeys(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: _closed?.TrySetResult(); break;
            case Key.Left: SetPage(_index - 1); break;
            case Key.Right: SetPage(_index + 1); break;
            default: return;
        }
        e.Handled = true;
    }
}
