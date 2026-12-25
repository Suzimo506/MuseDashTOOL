using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class ManagementViewModel
{
    public bool News => Group == "news";
    private int _revision = -1;
    private byte[]? _image;
    private bool _removeImage;
    [ObservableProperty] private NewsInfo[] _posts = [];
    [ObservableProperty] private bool _editingNews;
    [ObservableProperty] private bool _newPost;
    private string _editingId = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewTitle), nameof(TitleMeter))]
    private string _draftTitle = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewContent), nameof(BodyMeter))]
    private string _draftContent = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewTitle), nameof(TitleMeter))]
    private string _draftTitleEn = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewContent), nameof(BodyMeter))]
    private string _draftContentEn = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewTitle), nameof(PreviewContent), nameof(TitleMeter), nameof(BodyMeter))]
    private bool _englishDraft;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlacement), nameof(PreviewScene), nameof(BothChannels), nameof(ShowPopup))]
    private bool _draftCarousel = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlacement), nameof(PreviewScene), nameof(BothChannels), nameof(ShowPopup))]
    private bool _draftNotice;

    public bool HasPlacement => DraftCarousel || DraftNotice;
    public int PreviewScene => DraftNotice ? 8 : 7;
    public bool BothChannels => DraftCarousel && DraftNotice;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPopup))]
    private bool _popupPreview;
    public bool ShowPopup => DraftNotice && (!DraftCarousel || PopupPreview);
    partial void OnDraftNoticeChanged(bool value) => PopupPreview = false;
    partial void OnDraftCarouselChanged(bool value) => PopupPreview = false;
    [RelayCommand] private void PreviewChannel(string channel) => PopupPreview = channel == "popup";
    public string TitleMeter => $"{(EnglishDraft ? DraftTitleEn : DraftTitle)?.Length ?? 0} / 60";
    public string BodyMeter => $"{(EnglishDraft ? DraftContentEn : DraftContent)?.Length ?? 0} / 1200";
    public string PreviewTitle => PreviewText(DraftTitle, DraftTitleEn, "newsPreviewTitle");
    public string PreviewContent => PreviewText(DraftContent, DraftContentEn, "newsPreviewBody");
    private string PreviewText(string text, string translation, string fallback)
    {
        var value = EnglishDraft && !string.IsNullOrWhiteSpace(translation) ? translation : text;
        return string.IsNullOrWhiteSpace(value) ? L(fallback) : value.Trim();
    }

    [RelayCommand] private void NewsLanguage(string language) => EnglishDraft = language == "en";
    [ObservableProperty] private string? _publishedImage;
    [ObservableProperty] private Bitmap? _draftImage;
    [ObservableProperty] private bool _hasArt;

    private async Task LoadNewsAsync(CancellationToken ct)
    {
        var story = await TimingZoneService.FetchNewsAsync(ct);
        CheckSession();
        Posts = story.Items!;
        _revision = story.Revision;
        CloseNewsEditor();
    }

    [RelayCommand]
    private void OpenNewsEditor(NewsInfo? post)
    {
        if (Busy || !Super || !News || EditingNews || _revision < 0 ||
            (post != null && !Posts.Contains(post))) return;
        var story = post ?? new NewsInfo();
        Status = "";
        NewPost = post == null;
        _editingId = story.Id;
        EnglishDraft = PopupPreview = false;
        DraftCarousel = story.Carousel;
        DraftNotice = story.Notice;
        DraftTitle = story.Title;
        DraftContent = story.Content;
        DraftTitleEn = story.TitleEn;
        DraftContentEn = story.ContentEn;
        ChangeImage(null, false);
        PublishedImage = story.ImageUrl;
        HasArt = story.ImageSha != null;
        EditingNews = true;
    }

    private void CloseNewsEditor()
    {
        EditingNews = false;
        _editingId = "";
        ChangeImage(null, false);
    }

    [RelayCommand]
    private void CancelNews()
    {
        if (Busy) return;
        CloseNewsEditor();
        Status = "";
    }

    [RelayCommand]
    private Task DeleteNewsAsync(NewsInfo post) => RunAsync(async ct =>
    {
        if (!Super || !News || EditingNews || !Posts.Contains(post) || Window is not { } window) return;
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L("newsDeleteConfirm"), post.Title))) return;
        CheckSession();
        var result = await TimingZoneService.CommunityAsync(new { manage = "newsDelete", id = post.Id, revision = _revision }, ct);
        CheckSession();
        _revision = result.GetProperty("revision").GetInt32();
        Posts = Posts.Where(x => x != post).ToArray();
        Status = L("newsDeleted");
    });

    private void ChangeImage(byte[]? bytes, bool remove)
    {
        var old = DraftImage;
        using var stream = bytes == null ? null : new MemoryStream(bytes);
        DraftImage = stream == null ? null : new Bitmap(stream);
        old?.Dispose();
        _image = bytes;
        _removeImage = remove;
        PublishedImage = null;
        HasArt = bytes != null;
    }

    [RelayCommand]
    private Task PickNewsImageAsync() => RunAsync(async ct =>
    {
        if (!Super || !News || !EditingNews || Window is not { } window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L("newsPick"),
            FileTypeFilter = [new FilePickerFileType("JPG / PNG / WebP") { Patterns = ["*.jpg","*.jpeg","*.png","*.webp"] }]
        });
        if (files.Count == 0) return;
        await using var file = await files[0].OpenReadAsync();
        try
        {
            var bytes = await TimingZoneService.PreparePackCoverAsync(file, 1440, 800);
            ct.ThrowIfCancellationRequested();
            CheckSession();
            ChangeImage(bytes, false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            Status = L("newsImageError");
        }
    });

    [RelayCommand]
    private void RemoveNewsImage()
    {
        if (Busy || !News || !Super) return;
        ChangeImage(null, true);
        Status = "";
    }

    [RelayCommand]
    private Task PublishNewsAsync() => RunAsync(async ct =>
    {
        if (!News || !Super || !EditingNews || Window is not { } window) return;
        var story = new NewsInfo
        {
            Carousel = DraftCarousel, Notice = DraftNotice,
            Id = _editingId, Revision = _revision, Title = (DraftTitle ?? "").Trim(), Content = (DraftContent ?? "").Trim(),
            TitleEn = (DraftTitleEn ?? "").Trim(), ContentEn = (DraftContentEn ?? "").Trim()
        };
        if (!HasPlacement) { Status = L("newsChooseChannel"); return; }
        if (story.Title.Length == 0 || story.Content.Length == 0)
        {
            EnglishDraft = false;
            Status = L("newsRequired");
            return;
        }
        var confirm = L(NewPost ? "newsConfirm" : "newsSaveConfirm");
        if (!await window.ShowConfirmMessageBoxAsync($"{confirm}\n{story.Title}\n{story.Placement}")) return;
        CheckSession();
        await TimingZoneService.PublishNewsAsync(story, story.Carousel ? _image : null, _removeImage, ct);
        CheckSession();
        CloseNewsEditor();
        try { await LoadNewsAsync(ct); }
        catch (Exception) when (!_disposed && _session == TimingUploadPage.SessionVersion)
        {
            Status = L("newsSavedReload");
            return;
        }
        Status = L("newsDone");
    });
}
