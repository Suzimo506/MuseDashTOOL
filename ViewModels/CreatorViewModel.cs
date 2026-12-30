using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;
using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace MdModManager.ViewModels;

public sealed partial class CreatorViewModel : ObservableObject, IDisposable, IZoneChartActions
{
    private readonly TimingZoneChart? _anchor;
    private readonly CancellationTokenSource _life = new();
    private bool _disposed;
    private bool _loaded;
    private bool _resetList;
    private string _query = "";
    private int _sort;
    private int _page = 1;
    private int _pages = 1;
    private static string L(string key) => I18nService.Instance["Assets_" + key];
    public UploadPaneViewModel Login { get; } = new() { AccountOnly = true };
    private readonly string? _profile;
    private string? _profileName;
    public CreatorViewModel(TimingZoneChart? anchor = null, string? profile = null, string? name = null)
    {
        _anchor = anchor;
        _profile = profile;
        _profileName = name;
    }
    public bool Public => _anchor != null || _profile != null;
    [ObservableProperty] private AvatarRef? _portrait;
    [ObservableProperty] private ProfileBanner? _banner;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SignatureLabel))] private string _signature = "";
    public string SignatureLabel => Signature.Length == 0 ? L("AddSignature") : Signature;

    [RelayCommand]
    private Task EditSignatureAsync() => RunAsync(async () =>
    {
        if (!IsOwnerProfile || !Login.Ready ||
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow window) return;
        var session = TimingUploadPage.SessionVersion;
        var input = await InputDialog.ShowDialogAsync(window, L("Signature"), L("SignatureHint"), Signature,
            maxLength: 30, watermark: L("AddSignature"), confirmLabel: I18nService.Instance["Draft_Save"]);
        if (input == null || input == Signature || _disposed || !Login.Ready || session != TimingUploadPage.SessionVersion) return;
        var result = await TimingUploadPage.MailAsync("permissions", new { assets = "signature", signature = input }, _life.Token);
        ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
        if (_disposed || session != TimingUploadPage.SessionVersion) return;
        if (!result.TryGetProperty("signature", out var saved) || saved.GetString() is not string text)
            throw new InvalidDataException(L("Failed"));
        Signature = text;
    });

    [ObservableProperty] private string _bannerNotice = "";
    [ObservableProperty] private string _bannerError = "";

    partial void OnBannerChanged(ProfileBanner? value) => BannerNotice = "";

    private async Task ClearSuccessAsync(string message)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(4), _life.Token); }
        catch (OperationCanceledException) { return; }
        if (!_disposed && BannerNotice == message) BannerNotice = "";
    }

    internal async Task<bool> ChangeBannerAsync(byte[]? image, int session)
    {
        if (_disposed || Busy || !IsOwnerProfile || !Login.Ready) return false;
        var changed = false;
        BannerError = BannerNotice = "";
        await RunAsync(async () =>
        {
            try
            {
                var saved = await TimingZoneService.SaveBannerAsync(image, session, _life.Token);
                ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
                if (_disposed || !Login.Ready || session != TimingUploadPage.SessionVersion) return;
                Banner = saved.Banner.Length == 0 ? null : saved with { IsOwner = true };
                BannerNotice = L(image == null ? "BannerRemoved" : "BannerSaved");
                _ = ClearSuccessAsync(BannerNotice);
                changed = true;
            }
            catch (Exception ex) when (!_disposed)
            {
                var reason = ex is InvalidOperationException ? ex.Message : L("BannerFailed");
                if (image == null) BannerNotice = reason;
                else BannerError = reason;
            }
        });
        return changed;
    }

    [RelayCommand]
    private Task ResetAvatarAsync() => ChangeAvatarAsync(null);

    internal Task ChangeAvatarAsync(Avalonia.Media.Imaging.Bitmap? image) => RunAsync(async () =>
    {
        if (!IsOwnerProfile || !Login.Ready) return;
        var session = TimingUploadPage.SessionVersion;
        byte[]? portrait = null;
        if (image != null)
        {
            using var small = image.CreateScaledBitmap(new Avalonia.PixelSize(64, 64));
            using var png = new MemoryStream();
            small.Save(png);
            portrait = png.ToArray();
        }
        JsonElement result;
        try { result = await TimingUploadPage.SocialAsync<JsonElement>(new { portrait }, _life.Token, avatar: true); }
        catch (Exception e) when (e is JsonException or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            if (!_disposed) Status = L("AvatarFailed");
            return;
        }
        if (_disposed || !Login.Ready || session != TimingUploadPage.SessionVersion) return;
        ZoneListCache.Clear();
        if (!result.TryGetProperty("profile", out var profile) || profile.GetString() is not { Length: 32 } reference ||
            !result.TryGetProperty("portrait", out var version) || version.GetString() is not { Length: > 0 } name)
            throw new InvalidOperationException(L("AvatarFailed"));
        Portrait = new AvatarRef(reference, 0, name);
    });
    [ObservableProperty] private int _following;
    [ObservableProperty] private int _followers;
    [ObservableProperty] private bool _self;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FollowText))] private bool _followingAuthor;
    public string FollowText => I18nService.Instance[FollowingAuthor ? "Social_Followed" : "Social_Follow"];

    [RelayCommand]
    private Task FollowAsync() => RunAsync(() => RelationAsync(true));

    private async Task RelationAsync(bool toggle)
    {
        if (!Public) return;
        if (!TimingUploadPage.GameBound)
        {
            if (toggle) throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
            return;
        }
        object body = toggle
            ? new { social = "relation", chart = _anchor?.Id, profile = _profile, follow = !FollowingAuthor }
            : new { social = "relation", chart = _anchor?.Id, profile = _profile };
        var state = await TimingUploadPage.SocialAsync<Relationship>(body, _life.Token);
        if (toggle)
        {
            ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
            ExploreRanking.NotifyChanged();
        }
        Self = state.Self;
        FollowingAuthor = state.Active;
        Following = state.Following;
        Followers = state.Followers;
    }
    public bool EnableMarquee => Ioc.Default.GetService<IConfigService>()?.Config.EnableChartNameMarquee ?? false;
    public string Name => _profileName ?? _anchor?.Uploader ?? (Public ? "" : Login.Identity);
    [ObservableProperty] private string _accountUidText = "";
    public string Initial => string.IsNullOrEmpty(Name) ? "" : System.Globalization.StringInfo.GetNextTextElement(Name);
    public bool ShowLogin => !Public && !Login.Ready;
    public UploadPaneViewModel? LoginForm => ShowLogin ? Login : null;
    public bool IsOwnerProfile => !Public && !Managing;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowProfile))] private InterestViewModel? _interests;
    public bool ShowProfile => !ShowLogin && Interests == null && ModEditor == null && TrackEditor == null;

    [RelayCommand]
    private void OpenInterests()
    {
        if (!IsOwnerProfile || ShowLogin || _disposed) return;
        StopPreview();
        Interests = new InterestViewModel(LocalAccountPreferences.InterestPath, () => Interests = null);
        _ = Interests.LoadOptionsAsync();
        _ = RefreshInterestsAsync(Interests);
    }

    private static Task RefreshInterestsAsync(InterestViewModel interests) =>
        interests.LoadHistoryAsync(Ioc.Default.GetRequiredService<IConfigService>().Config.GamePath,
            MuseDashAccountService.ReadRegistryAccountInfo()?.Uid);
    private long _editorSeconds;
    private readonly Avalonia.Threading.DispatcherTimer _usageTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    public string EditorTime
    {
        get
        {
            if (ShowLogin || (Public && !EditorShared)) return "";
            var seconds = Public ? _editorSeconds : Math.Max(_editorSeconds, EditorUsage.LocalSeconds());
            return string.Format(L("EditorTime"), seconds / 3600);
        }
    }

    public bool ShowEditorTime => EditorShared || (!Public && _loaded && !VisibilityReady);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditorTime), nameof(ShowEditorTime))] private bool _editorShared;
    [ObservableProperty] private bool _uidShared;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEditorTime))] private bool _visibilityReady;
    [ObservableProperty] private string _visibilityError = "";

    private void ApplyVisibility(TimingZoneService.ProfileVisibility? visibility)
    {
        VisibilityReady = !Public && visibility != null;
        EditorShared = visibility?.EditorTime ?? false;
        UidShared = visibility?.AccountUid ?? false;
        VisibilityError = "";
    }

    [RelayCommand]
    private Task ToggleVisibilityAsync(string kind) => RunAsync(async () =>
    {
        if (!IsOwnerProfile || !VisibilityReady || kind is not ("editorTime" or "accountUid")) return;
        var session = TimingUploadPage.SessionVersion;
        bool show = kind == "editorTime" ? !EditorShared : !UidShared;
        VisibilityError = "";
        try
        {
            var data = await TimingUploadPage.MailAsync("permissions", new { assets = "visibility", kind, show }, _life.Token);
            ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
            if (_disposed || session != TimingUploadPage.SessionVersion || !Login.Ready) return;
            var settings = data.GetProperty("visibility").Deserialize<TimingZoneService.ProfileVisibility>(JsonSerializerOptions.Web);
            ApplyVisibility(settings ?? throw new InvalidDataException());
        }
        catch (Exception) when (!_disposed && session == TimingUploadPage.SessionVersion)
        {
            VisibilityError = L("VisibilityFailed");
        }
    });

    public bool HasRatings => B50Shared || MoeShared;
    public bool B50Shared => B50.HasValue;
    public bool MoeShared => Moe.HasValue;
    public bool BothShared => B50Shared && MoeShared;
    public int CountSpan => HasRatings ? 1 : 2;
    public int FansColumn => HasRatings ? 1 : 3;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRatings), nameof(B50Shared), nameof(BothShared), nameof(CountSpan), nameof(FansColumn))] private double? _b50;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRatings), nameof(MoeShared), nameof(BothShared), nameof(CountSpan), nameof(FansColumn))] private double? _moe;
    [ObservableProperty] private bool _settingsReady;
    private void ApplyRatings(TimingZoneService.Ratings? ratings)
    {
        B50 = ratings?.B50;
        Moe = ratings?.Moe;
        SettingsReady = ratings != null;
    }

    [RelayCommand]
    private Task ToggleRatingAsync(string kind) => RunAsync(async () =>
    {
        if (Public || !SettingsReady) return;
        var show = (kind == "b50" ? B50 : Moe) == null;
        var game = show ? MuseDashAccountService.ReadRegistryAccountInfo()?.Uid : null;
        if (show && string.IsNullOrEmpty(game)) throw new InvalidOperationException(I18nService.Instance["Zone_NeedLogin"]);
        double? score = null;
        if (show && kind == "b50")
        {
            var folder = Ioc.Default.GetRequiredService<IConfigService>().Config.GamePath;
            var snapshot = await Task.Run(() => LocalB50.ReadAsync(folder, game!), _life.Token);
            score = snapshot.Summary.Total ?? throw new InvalidOperationException(L("MissingB50"));
        }
        var data = await TimingUploadPage.MailAsync("permissions", new
        {
            assets = "rating", kind, show, game = game?.ToLowerInvariant(), score
        }, _life.Token);
        ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
        if (!data.TryGetProperty("ratings", out var ratings)) throw new InvalidOperationException(L("NotReady"));
        ApplyRatings(ratings.Deserialize<TimingZoneService.Ratings>(JsonSerializerOptions.Web));
    });
    public string SortLabel => I18nService.Instance[_sort switch { 1 => "Zone_Downloads", 2 => "Detail_Likes", _ => "Zone_Time" }];
    public string[] ProfileSorts { get; } = [L("Latest"), L("TopLikes"), L("TopDownloads")];
    public string[] ModSorts { get; } = [L("Latest"), L("TopDownloads")];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChartFilterLabel))]
    private ZoneFilter _chartFilter = ZoneFilter.Empty;
    public string ChartFilterLabel => I18nService.Instance[ChartFilter.Active ? "Zone_Filtered" : "Zone_Filter"];
    internal Task ApplyChartFilterAsync(ZoneFilter filter) => RunAsync(async () =>
    {
        if (!ChartsSelected || Managing) return;
        var previous = (ChartFilter, _query);
        ChartFilter = filter;
        _query = Search.Trim();
        try { await ReadPageAsync(1); }
        catch { (ChartFilter, _query) = previous; throw; }
    });
    public int ChartSort
    {
        get => _sort switch { 1 => 2, 2 => 1, _ => 0 };
        set
        {
            if (value is < 0 or > 2 || value == ChartSort || Busy || Managing || !ChartsSelected) return;
            _sort = value switch { 1 => 2, 2 => 1, _ => 0 };
            OnPropertyChanged();
            OnPropertyChanged(nameof(SortLabel));
            _ = LoadAsync(1);
        }
    }
    public int Page => _page;
    public int TotalPages => _pages;
    public bool HasPages => _pages > 1 && ChartsSelected;
    public bool HasPrev => _page > 1;
    public bool HasNext => _page < _pages;
    public bool ChartsSelected => Category == "Chart";
    public bool ModsSelected => Category == "Mod";
    public bool ReplaysSelected => Category == "Replay";
    public string CategoryCount => Category switch
    {
        "Pack" => _profilePacks.Length.ToString("N0"),
        "Mod" => SharedMods.Length.ToString("N0"),
        "Replay" => SharedReplays?.Published ?? "—",
        _ => Published
    };
    public string CategoryDownloads => Category switch
    {
        "Pack" => _profilePacks.Sum(p => p.DownloadCount).ToString("N0"),
        "Mod" => SharedMods.Sum(m => m.DownloadCount).ToString("N0"),
        "Replay" => SharedReplays?.Downloads ?? "—",
        _ => Downloads
    };
    public string? CategoryLikes => ChartsSelected ? Likes :
        PacksSelected ? _profilePacks.Sum(p => p.LikesCount).ToString("N0") : null;
    private void UpdateCategoryStats()
    {
        OnPropertyChanged(nameof(CategoryCount));
        OnPropertyChanged(nameof(CategoryDownloads));
        OnPropertyChanged(nameof(CategoryLikes));
    }
    partial void OnSharedReplaysChanged(ReplayHubViewModel? oldValue, ReplayHubViewModel? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= ReplayStatsChanged;
        if (newValue != null) newValue.PropertyChanged += ReplayStatsChanged;
    }
    private void ReplayStatsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReplayHubViewModel.Published) or nameof(ReplayHubViewModel.Downloads))
            UpdateCategoryStats();
    }
    [ObservableProperty] private ReplayHubViewModel? _sharedReplays;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditingTracks), nameof(IsOwnerProfile), nameof(PublicWorks), nameof(OwnerWorks), nameof(VisibleMods), nameof(NoModMatches))] private bool _managing;
    partial void OnManagingChanged(bool value)
    {
        if (SharedReplays != null) SharedReplays.Managing = value && !Public;
        PackQuery = ModQuery = "";
        if (value)
        {
            Interests = null;
            StopPreview();
            if (ChartFilter.Active)
            {
                ChartFilter = ZoneFilter.Empty;
                _page = 1;
                if (Busy) _resetList = true;
            }
            return;
        }
        Category = "Chart";
        Search = "";
        if (_query.Length == 0 && _sort == 0) return;
        _query = "";
        _sort = 0;
        OnPropertyChanged(nameof(SortLabel));
        if (Busy) _resetList = true;
        else _ = LoadAsync(1);
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChartsSelected), nameof(PacksSelected), nameof(ModsSelected), nameof(ReplaysSelected), nameof(HasPages))]
    private string _category = "Chart";
    [ObservableProperty] private string _search = "";
    public bool LoadingEmpty => Busy && Works.Count == 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingEmpty), nameof(NoMods))] private bool _busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoMods))] private string _status = "";
    [ObservableProperty] private string _registered = "";
    [ObservableProperty] private string _published = "—";
    [ObservableProperty] private string _downloads = "—";
    [ObservableProperty] private string _likes = "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingEmpty), nameof(PublicWorks), nameof(OwnerWorks))]
    private IReadOnlyList<TimingZoneChart> _works = [];
    public IReadOnlyList<TimingZoneChart>? PublicWorks => Managing ? null : Works;
    public IReadOnlyList<TimingZoneChart>? OwnerWorks => Managing ? Works : null;

    public async Task StartAsync()
    {
        if (!Public)
        {
            await Login.InitializeAsync();
            if (_disposed) return;
            _usageTimer.Tick += (_, _) => OnPropertyChanged(nameof(EditorTime));
            _usageTimer.Start();
            Login.PropertyChanged += LoginChanged;
            OnPropertyChanged(string.Empty);
        }
        if (!ShowLogin) await LoadAsync(1);
    }

    private void LoginChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Login.Identity)) Interests = null;
        if (e.PropertyName != nameof(Login.Ready) || _disposed) return;
        if (!Login.Ready)
        {
            Interests = null;
            AccountUidText = "";
            _packIds = [];
            ClearPacks();
            Works = [];
            Portrait = null;
            Banner = null;
            BannerNotice = BannerError = "";
            Signature = "";
            Status = Search = _query = Registered = "";
            ChartFilter = ZoneFilter.Empty;
            Published = Downloads = Likes = "—";
            _loaded = false;
            _editorSeconds = 0;
            ApplyVisibility(null);
            ApplyRatings(null);
            _page = _pages = 1;
            Category = "Chart";
        }
        else if (!_loaded && !Busy && Login.Identity.Length > 0) _ = LoadAsync(1);
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand] private void PickCategory(string category)
    {
        if (Dirty && category != Category) { Status = PackText("Dirty"); return; }
        Category = category;
    }
    partial void OnCategoryChanged(string value)
    {
        if (value != "Chart") StopPreview();
        if (!PacksSelected && (ActivePack != null || Maintained.Count != 0 || ReviewPage != null || ShowPackHistory)) ClearPacks();
        Status = "";
        SharedReplays?.Dispose();
        SharedReplays = ReplaysSelected ? new ReplayHubViewModel
            { Standalone = false, Mine = !Public, Author = _profile ?? _anchor?.Id, Managing = this.Managing && !Public } : null;
        CloseModEditor();
        PackQuery = ModQuery = "";
        SharedMods = [];
        UpdateCategoryStats();
        if (PacksSelected) _ = RunAsync(() => ReadPacksAsync());
        if (ModsSelected) _ = RunAsync(ReadModsAsync);
    }

    private void StopPreview()
    {
        if (Works.Any(c => c.IsPlaying))
            Ioc.Default.GetRequiredService<ChartDownloadViewModel>().StopPlayback();
    }
    public Task ReloadAsync(bool refresh = true)
    {
        if (Interests is { } profile) return RefreshInterestsAsync(profile);
        if (PacksSelected) return Dirty ? Task.CompletedTask :
            RunAsync(() => ReadPacksAsync(ActivePack?.Uid,ReviewPage?.Page ?? 1,refresh));
        if (ReplaysSelected && SharedReplays != null)
            return refresh ? SharedReplays.RefreshCommand.ExecuteAsync(null) : SharedReplays.OpenAsync();
        if (refresh) ZoneListCache.Clear(ModsSelected ? ZoneList.Mods : Public ? ZoneList.Authors : ZoneList.Assets);
        return ModsSelected ? RunAsync(ReadModsAsync) : LoadAsync(_page);
    }
    [RelayCommand] private Task FindAsync() { _query = Search.Trim(); return LoadAsync(1); }
    [RelayCommand] private Task SortAsync()
    {
        _sort = (_sort + 1) % 3;
        OnPropertyChanged(nameof(SortLabel));
        return LoadAsync(1);
    }
    [RelayCommand] private Task FirstAsync() => LoadAsync(1);
    [RelayCommand] private Task JumpPageAsync(int page) => LoadAsync(page);
    [RelayCommand] private Task LastAsync() => LoadAsync(_pages);
    [RelayCommand] private Task PreviousAsync() => LoadAsync(Math.Max(1, _page - 1));
    [RelayCommand] private Task NextAsync() => LoadAsync(Math.Min(_pages, _page + 1));

    private async Task RunAsync(Func<Task> action)
    {
        if (_disposed || Busy || ShowLogin) return;
        Busy = true;
        Status = "";
        try { await action(); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception e)
        {
            Status = e is InvalidDataException or InvalidOperationException ? e.Message : L("Failed");
        }
        finally
        {
            Busy = false;
            if (_resetList)
            {
                _resetList = false;
                await LoadAsync(1);
            }
        }
    }

    private Task LoadAsync(int page) => RunAsync(() => ReadPageAsync(page));

    private async Task ReadPageAsync(int page)
    {
        int session = TimingUploadPage.SessionVersion;
        var sort = _sort switch { 1 => "downloads", 2 => "likes", _ => "newest" };
        var result = Public
            ? await TimingZoneService.AuthorAsync(_profile ?? _anchor!.Id, page, _life.Token, _profile != null, _query, sort, ChartFilter)
            : await TimingZoneService.AssetsAsync(page, _query, sort, _life.Token, ChartFilter);
        if (_disposed || ShowLogin) return;
        if (!Public && session != TimingUploadPage.SessionVersion)
        {
            _resetList = true;
            return;
        }
        if (Public && result.Name != null) _profileName = result.Name;
        Portrait = result.Profile is { Length: 32 } profile ? new AvatarRef(profile, 0, result.Portrait) : null;
        Banner = Portrait != null && result.Banner is { Length: > 0 } version
            ? new ProfileBanner(Portrait.ChartId, version) { IsOwner = !Public } : null;
        bool hasUid = result.AccountUid is >= 0;
        AccountUidText = hasUid ? $"UID {result.AccountUid}" : "";
        Signature = result.Signature ?? "";
        _packIds = result.PackUids ?? [];
        _editorSeconds = result.EditorSeconds ?? 0;
        ApplyVisibility(Public
            ? new TimingZoneService.ProfileVisibility(result.EditorSeconds.HasValue, hasUid)
            : result.Visibility);
        if (!Public && result.Visibility == null)
        {
            // Older servers show usage only to the owner and expose the account number.
            UidShared = hasUid;
            VisibilityError = L("VisibilityUnavailable");
        }
        OnPropertyChanged(nameof(EditorTime));
        _loaded = true;
        ApplyRatings(result.Ratings);
        Following = result.Following;
        Followers = result.Followers;
        _page = result.Page;
        _pages = result.TotalPages;
        Published = result.Published.ToString("N0");
        Likes = result.Likes.ToString("N0");
        Downloads = result.Downloads.ToString("N0");
        Registered = result.Registered is > 0 ? string.Format(L("Registered"), DateTimeOffset.FromUnixTimeSeconds(result.Registered.Value).ToLocalTime()) : "";
        StopPreview();
        Works = result.Charts;
        Status = Works.Count != 0 ? "" : L(_query.Length > 0 || ChartFilter.Active ? "NoMatch" : "Empty");
        OnPropertyChanged(string.Empty);
        if (PacksSelected && !Dirty && TrackEditor == null)
        {
            Status = "";
            await ReadPacksAsync(ActivePack?.Uid);
        }
        if (Public) await RelationAsync(false);
    }

    [RelayCommand]
    private Task DownloadChartAsync(TimingZoneChart chart) => RunAsync(async () =>
    {
        await Ioc.Default.GetRequiredService<IDownloadManagerService>().EnqueueDownloadAsync(chart, ct: _life.Token);
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PreviewAsync(TimingZoneChart chart) =>
        chart.HasPreview && chart.TransfersEnabled && !_disposed
            ? Ioc.Default.GetRequiredService<ChartDownloadViewModel>().TogglePreviewCommand.ExecuteAsync(chart)
            : Task.CompletedTask;

    private bool Owns(TimingZoneChart chart) => !_disposed && Managing && ChartsSelected && !Public &&
        Login.Ready && Works.Contains(chart) && TimingUploadPage.Username == Login.Identity;

    [RelayCommand]
    private Task EditChartInfoAsync(TimingZoneChart chart) => RunAsync(async () =>
    {
        if (!Owns(chart) || (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow window) return;
        var session = TimingUploadPage.SessionVersion;
        bool Valid() => Owns(chart) && session == TimingUploadPage.SessionVersion;
        var editor = new ChartInfoDialog(chart, async (description, tags) =>
        {
            if (!Valid()) throw new OperationCanceledException();
            var saved = await TimingZoneService.EditChartInfoAsync(chart.Id, description, tags, _life.Token);
            if (!Valid()) throw new OperationCanceledException();
            chart.Description = saved.Description;
            if (saved.Tags != null) chart.ChartTags = saved.Tags;
        });
        if (await editor.EditAsync(window) && Valid())
            Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(L("InfoSaved"));
    });

    [RelayCommand]
    private Task DeleteReturnAsync(string? returnId) => ChangeApplicationAsync(returnId, cancel: false);

    [RelayCommand]
    private Task CancelReviewAsync(string? reviewId) => ChangeApplicationAsync(reviewId, cancel: true);

    private Task ChangeApplicationAsync(string? recordId, bool cancel) => RunAsync(async () =>
    {
        if (string.IsNullOrEmpty(recordId) ||
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow window) return;
        var session = TimingUploadPage.SessionVersion;
        var mod = SharedMods.FirstOrDefault(m => (cancel ? m.PendingRecord : m.RejectedRecord) == recordId);
        var pack = PackApplications.FirstOrDefault(p => cancel ? p.Pending && p.ReviewId == recordId : p.Returned && p.ReturnId == recordId);
        bool Valid() => !_disposed && Managing && !Public && Login.Ready && session == TimingUploadPage.SessionVersion &&
            (mod != null ? ModsSelected && _modSession == session && ModEditor == null && SharedMods.Contains(mod)
                         : pack != null && PacksSelected && ShowPackHistory && _reviewSession == session && PackApplications.Contains(pack));
        if (!Valid()) return;
        var title = mod == null ? pack!.Title : $"{mod.Title} · v{mod.Revision?.Version ?? mod.Version}";
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L(cancel ? "ConfirmCancelReview" : "ConfirmDeleteReturn"), title)) || !Valid()) return;
        object payload = cancel ? new { assets = "cancelReview", reviewId = recordId }
                                : new { assets = "deleteReturn", returnId = recordId };
        var result = await TimingZoneService.CommunityAsync(payload, _life.Token);
        if (!result.TryGetProperty(cancel ? "cancelled" : "deleted", out var done) || !done.GetBoolean())
            throw new InvalidDataException(I18nService.Instance["HubX_Error"]);
        ZoneListCache.Clear(mod != null ? ZoneList.Mods : ZoneList.Packs);
        if (!Valid()) return;
        if (cancel) Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(L("ReviewCancelled"));
        if (mod != null) await ReadModsAsync();
        else await ReadPacksAsync(ActivePack?.Uid, ReviewPage?.Page ?? 1, refresh: true);
    });

    [RelayCommand]
    private Task WithdrawAsync(TimingZoneChart chart) => RunAsync(async () =>
    {
        if (!Owns(chart) || (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow window) return;
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L("ConfirmRemove"), chart.Title)) || !Owns(chart)) return;
        await TimingZoneService.WithdrawOwnedAsync(chart.Id, _life.Token);
        Works = Works.Where(item => item != chart).ToArray();
        Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(I18nService.Instance["Zone_Removed"]);
        await ReadPageAsync(_page);
    });

    public Task ReplaceAsync(TimingZoneChart chart, string path, MainWindow window) => RunAsync(async () =>
    {
        if (!Owns(chart)) return;
        if (!path.EndsWith(".mdm", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(L("Invalid"));
        byte[] bytes;
        await using (var file = File.OpenRead(path))
        {
            if (file.Length is <= 0 or > 52428800) throw new InvalidDataException(L("Invalid"));
            bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes, _life.Token);
        }
        var preview = await Task.Run(() => UploadPreview.Read(bytes), _life.Token);
        using var cover = preview.Cover;
        if (!Owns(chart)) return;
        var message = string.Format(L("ConfirmUpdate"), chart.Title, chart.Revision + 1,
            preview.Song, preview.Artist, preview.Sheets, bytes.Length / 1048576d);
        if (!await window.ShowConfirmMessageBoxAsync(message) || !Owns(chart)) return;
        var result = await TimingUploadPage.PublishAsync(bytes, CancellationToken.None, chart.Id);
        if (_disposed) return;
        Works = Works.Where(item => item != chart).ToArray();
        Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(
            result.TryGetProperty("warning", out var warning) ? warning.GetString()! : L("Updated"));
        _query = Search = "";
        _sort = 0;
        await ReadPageAsync(1);
    });

    public void Dispose()
    {
        if (_disposed) return;
        _usageTimer.Stop();
        PendingImage?.Dispose();
        _disposed = true;
        CloseTrackEditor();
        CloseModEditor();
        SharedReplays?.Dispose();
        StopPreview();
        Login.PropertyChanged -= LoginChanged;
        Login.Dispose();
        _life.Cancel();
        _life.Dispose();
    }
}
