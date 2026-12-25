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
    [ObservableProperty] private string _draftTitle = "";
    [ObservableProperty] private string _draftContent = "";
    [ObservableProperty] private string _draftTitleEn = "";
    [ObservableProperty] private string _draftContentEn = "";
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
            Id = _editingId, Revision = _revision, Title = (DraftTitle ?? "").Trim(), Content = (DraftContent ?? "").Trim(),
            TitleEn = (DraftTitleEn ?? "").Trim(), ContentEn = (DraftContentEn ?? "").Trim()
        };
        if (story.Title.Length == 0 || story.Content.Length == 0)
        {
            Status = L("newsRequired");
            return;
        }
        var confirm = L(NewPost ? "newsConfirm" : "newsSaveConfirm");
        if (!await window.ShowConfirmMessageBoxAsync($"{confirm}\n{story.Title}")) return;
        CheckSession();
        await TimingZoneService.PublishNewsAsync(story, _image, _removeImage, ct);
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
