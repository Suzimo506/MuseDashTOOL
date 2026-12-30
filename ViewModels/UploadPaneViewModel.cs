using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.Services;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MdModManager.ViewModels;

public sealed partial class UploadPaneViewModel : ViewModelBase, IDisposable
{
    private bool _available;
    public UploadPaneViewModel(bool verified = false) => _available = verified;
    public bool AccountOnly { get; init; }
    internal string? InitialReplay { private get; set; }
    public string SignInHeading => I18nService.Instance[AccountOnly ? "Account_Profile" : "UploadAuth_Center"];
    private readonly CancellationTokenSource _lifetime = new();
    private string? _ticket;
    private string? _setup;
    private bool _passwordSupported;
    private byte[]? _file;
    private UploadPreview? _preview;
    private bool _disposed;
    private bool _published;

    [ObservableProperty] private string _email = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _repeatPassword = "";
    [ObservableProperty] private bool _newName;
    [ObservableProperty] private bool _registering;
    [ObservableProperty] private Bitmap? _avatar;
    [ObservableProperty] private AvatarRef? _publicPortrait;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPassword), nameof(IsVerification), nameof(IsSetup), nameof(AuthTitle))]
    private string _authMode = "password";
    public bool IsPassword => AuthMode == "password";
    public bool IsSetup => AuthMode == "setup";
    public bool IsVerification => AuthMode is "register" or "recover";
    public string AuthTitle => I18nService.Instance[AuthMode switch
    {
        "register" => "Auth_Register", "recover" => "Auth_Recover",
        "setup" => NewName ? "Auth_Profile" : "Auth_SetPassword", _ => "UploadAuth_Title"
    }];
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _confirmName;
    [ObservableProperty] private bool _remember = true;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _publishing;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PublishCommand))]
    private bool _isReplay;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsChart))]
    private bool _isMod;
    public bool IsChart => !IsReplay && !IsMod && !IsPack;
    public ModAsset? UpdateTarget { get; init; }
    internal string? RetryName { get; init; }
    private string? ExpectedModName => UpdateTarget?.Name ?? RetryName;
    public bool EditingMod => ExpectedModName != null;
    internal Func<bool,bool,Task>? EndUpdate { get; init; }
    public bool UpdatingMod => UpdateTarget != null;
    public string UploadHeading => I18nService.Instance[EditingDraft ? "Pack_EditTrack" : AddingTrack ? "Pack_Upload" :
        UpdatingMod ? "Mod_RevisionTitle" : RetryName != null ? "Mod_Resubmit" : "UploadAuth_Center"];
    public string ModHeading => ExpectedModName is { } name ? LegacyChartSource.DisplayModName(name) : I18nService.Instance["Mod_Heading"];
    public string ModFileHint => UpdateTarget is { } item
        ? string.Format(I18nService.Instance["Mod_UpdateHint"], item.DisplayVersion)
        : I18nService.Instance["Mod_Spec"];
    public string ReviewHint => I18nService.Instance[UpdatingMod ? "Mod_UpdateNote" : "Mod_Approval"];
    public string ModVersionLabel => I18nService.Instance[UpdatingMod ? "Mod_NewVersion" : "Mod_Release"];
    private string _detectedVersion = "";
    public string VersionError => _detectedVersion.Length > 0 && ModVersion.Trim() != _detectedVersion
        ? string.Format(I18nService.Instance["Mod_VersionMismatch"], _detectedVersion)
        : I18nService.Instance[UpdatingMod ? "Mod_MustIncrease" : "Mod_WrongVersion"];
    private readonly int _initialSession = TimingUploadPage.SessionVersion;

    [RelayCommand]
    private Task CancelModUpdateAsync() => Busy || EndUpdate == null ? Task.CompletedTask : EndUpdate(false,false);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ModDisplayName),nameof(ModFileLabel))] private string _modName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSubmitMod), nameof(VersionInvalid), nameof(VersionError))] private string _modVersion = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSubmitMod), nameof(DescriptionCount), nameof(Intro))] private string _modDescription = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSubmitMod), nameof(RepositoryInvalid))]
    private string _repository = "";
    public bool RepositoryInvalid => !string.IsNullOrWhiteSpace(Repository) && ModRepository.Normalize(Repository) == null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSubmitMod), nameof(ModSize))] private bool _modSelected;
    public string ModFileLabel => LegacyChartSource.DisplayModName(ModName);
    public string ModDisplayName => ModName.Length == 0 ? UpdateTarget?.Title ?? I18nService.Instance["Mod_Example"] : Path.GetFileNameWithoutExtension(ModFileLabel);
    public string ModSize => $"{(_mod?.Length ?? 0) / 1048576d:F2} MB";
    private bool KeepingIntro => UpdateTarget != null && ModDescription == UpdateTarget.Description;
    public int IntroLimit => Math.Max(160, UpdateTarget?.Description?.Length ?? 0);
    public string DescriptionCount => KeepingIntro && ModDescription.Length > 160
        ? I18nService.Instance["Mod_KeepIntro"] : $"{ModDescription.Length} / 160";
    public string VersionHint => I18nService.Instance["Mod_AutoVersion"];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChangesMeter), nameof(CanSubmitMod))]
    private string _modChanges = "";
    public string ChangesMeter => $"{ModChanges.Length} / 600";
    public string Intro => KeepingIntro ? ModDescription : ModDescription.ReplaceLineEndings(" ").Trim();
    public bool VersionInvalid
    {
        get
        {
            if (_detectedVersion.Length > 0 && ModVersion.Trim() != _detectedVersion) return true;
            if (ModVersion.Length == 0) return false;
            var next = ModVersion.Trim();
            if (!Regex.IsMatch(next, @"^[0-9]{1,5}(\.[0-9]{1,5}){1,3}$")) return true;
            if (UpdateTarget == null) return false;
            static Version Normalize(string s)
            {
                if (!Version.TryParse(s.TrimStart('v','V'), out var version)) return new Version(0,0,0,0);
                return new Version(version.Major,version.Minor,Math.Max(version.Build,0),Math.Max(version.Revision,0));
            }
            return Normalize(next) <= Normalize(UpdateTarget.Version);
        }
    }
    private bool ValidMod => IsMod && Ready && ModSelected && !VersionInvalid && _detectedVersion.Length > 0
        && !RepositoryInvalid && ModChanges.Length <= 600 && (KeepingIntro || Intro.Length <= 160);
    public bool CanSubmitMod => ValidMod && !Busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRecent))] private ReplayInfo[] _recent = [];
    public bool HasRecent => Recent.Length > 0;
    private bool _loadingRecent;
    private async Task LoadRecentAsync()
    {
        if (!IsReplay || !Ready || HasReplay || _loadingRecent || _disposed || InitialReplay != null) return;
        _loadingRecent = true;
        try
        {
            var game = Ioc.Default.GetRequiredService<IConfigService>().Config.GamePath;
            if (string.IsNullOrWhiteSpace(game)) return;
            var service = Ioc.Default.GetRequiredService<ReplayService>();
            var token = _lifetime.Token;
            var recent = await Task.Run(() => service.Load(game, token, recentLimit: 8)
                .Where(r => r.CanUpload && r.FileSize <= 50 * 1048576).Take(4).ToArray(), token);
            if (!_disposed && Ready && IsReplay) Recent = recent;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Recent = [];
        }
        finally { _loadingRecent = false; }
    }

    [RelayCommand]
    private Task PickRecentAsync(ReplayInfo info) =>
        IsReplay && Recent.Contains(info) ? SelectAsync(info.FilePath) : Task.CompletedTask;
    private byte[]? _mod;
    private void ClearMod()
    {
        _mod = null;
        ModSelected = false;
        _detectedVersion = ModName = ModVersion = ModDescription = ModChanges = Repository = "";
    }

    [RelayCommand]
    private Task SubmitModAsync() => RunAsync(async () =>
    {
        if (!ValidMod || _mod is not { } bytes) return;
        var id = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        AccountStatus = I18nService.Instance["HubX_Uploading"];
        if (EditingMod && TimingUploadPage.SessionVersion != _initialSession)
            throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
        var (created,published) = await CommunityFiles.SubmitAsync(bytes, id, _lifetime.Token, ModName, _detectedVersion,
            KeepingIntro ? null : Intro, UpdateTarget?.Id, UpdatingMod ? ModChanges.ReplaceLineEndings("\n").Trim() : "",
            ModRepository.Normalize(Repository) ?? (UpdateTarget?.GitHubUrl != null ? "" : null));
        if (_disposed || _mod != bytes) return;
        if (!created) throw new InvalidOperationException(I18nService.Instance["Mod_Duplicate"]);
        if (published) Ioc.Default.GetService<IModCatalogService>()?.Invalidate();
        if (EndUpdate != null) { await EndUpdate(true,published); return; }
        ClearMod();
        AccountStatus = I18nService.Instance[published ? "Mod_PublishedDirectly" : "Mod_Submitted"];
    });

    private ReplaySelection? _selection;
    [ObservableProperty] private string _replayStatus = "";
    [ObservableProperty] private bool _replaySaved;
    public ReplayInfo? Replay => _selection?.Info;
    public bool HasReplay => _selection != null;
    public bool CanSaveReplay => Ready && IsReplay && !Busy && Replay?.CanUpload == true && !ReplaySaved;

    partial void OnIsReplayChanged(bool value)
    {
        OnPropertyChanged(nameof(IsChart));
        if (value) { StopTrack(); _ = LoadRecentAsync(); }
        if (!value) ClearReplay();
        OnPropertyChanged(nameof(CanSaveReplay));
    }

    [RelayCommand]
    private void ReselectReplay()
    {
        if (!IsReplay || !CanPick) return;
        ClearReplay();
        _ = LoadRecentAsync();
    }

    [ObservableProperty] private string _replayDescription = "";
    private void ClearReplay()
    {
        ReplayDescription = "";
        _selection = null;
        ReplayStatus = "";
        ReplaySaved = false;
        OnPropertyChanged(nameof(Replay));
        OnPropertyChanged(nameof(HasReplay));
        OnPropertyChanged(nameof(CanSaveReplay));
    }

    [RelayCommand]
    private async Task SaveReplayAsync()
    {
        if (!CanSaveReplay || _selection is not { } selected) return;
        Busy = true;
        try
        {
            ReplayStatus = I18nService.Instance["HubX_Uploading"];
            var (created,_) = await CommunityFiles.SubmitAsync(selected.Content, selected.Id, _lifetime.Token,
                description: ReplayDescription.Trim());
            if (_disposed || !Ready || _selection != selected) return;
            ReplaySaved = true;
            ReplayStatus = I18nService.Instance[created ? "HubX_Saved" : "HubX_Duplicate"];
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (InvalidOperationException e) { ReplayStatus = e.Message; }
        catch (Exception) { ReplayStatus = I18nService.Instance["HubX_Error"]; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void SwitchCategory(string category)
    {
        if (Busy || !StandaloneUpload || TrackEditor != null) return;
        AccountStatus = "";
        if (category != "Chart") StopTrack();
        IsReplay = category == "Replay";
        IsMod = category == "Mod";
        IsPack = category == "Pack";
        if (!IsMod) ClearMod();
        PublishCommand.NotifyCanExecuteChanged();
    }
    [NotifyPropertyChangedFor(nameof(Ready), nameof(CanPick))]
    [ObservableProperty] private bool _signedIn;
    [NotifyPropertyChangedFor(nameof(Ready), nameof(CanPick))]
    [ObservableProperty] private bool _needsName;
    [ObservableProperty] private string _identity = "";
    [ObservableProperty] private string _accountStatus = "";
    [ObservableProperty] private string _publishStatus = "登录后即可发布，首次上传前请确认公开用户名。";
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private ChartTagPicker? _tagPicker;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PublishCommand))]
    private bool _isDetailsStep;
    public IReadOnlyList<UploadPart> Files => _preview?.Files ?? [];
    private UploadPart? _track;

    [RelayCommand]
    private void ChangeStep()
    {
        if (!CanPick || IsReplay || !HasFile || _published) return;
        StopTrack();
        if (TagPicker == null)
        {
            TagPicker = new ChartTagPicker();
            _ = TagPicker.LoadAsync(_lifetime.Token);
        }
        IsDetailsStep = !IsDetailsStep;
        UpdateStatus();
    }

    [RelayCommand]
    private async Task ListenAsync(UploadPart part)
    {
        if (_file is not { } package || !CanPick || IsReplay || IsDetailsStep || !part.IsAudio || !Files.Contains(part)) return;
        try
        {
            if (_track == part) { part.Toggle(); return; }
            StopTrack();
            PublishStatus = "";
            _track = part;
            var stream = await Task.Run(() => part.ReadTrack(package));
            if (_track != part) { stream.Dispose(); return; }
            part.Start(stream, StopTrack);
        }
        catch (Exception)
        {
            if (_track != part) return;
            StopTrack();
            PublishStatus = I18nService.Instance["UploadPane_AudioError"];
        }
    }

    private void StopTrack()
    {
        _track?.Dispose();
        _track = null;
    }
    public bool CanEditDescription => CanPick && !_published;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private int _seconds;

    public string SendLabel => Seconds switch
    {
        >= 3600 => $"{Seconds / 3600}:{Seconds / 60 % 60:00}:{Seconds % 60:00}",
        > 60 => $"{Seconds / 60}:{Seconds % 60:00}",
        > 0 => $"{Seconds}s",
        _ => I18nService.Instance["UploadAuth_Send"]
    };
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready), nameof(CanPick))]
    private bool _needsBinding;
    [ObservableProperty] private string _gameUid = "";
    public bool Ready => SignedIn && !NeedsName && !NeedsBinding;
    public bool CanPick => Ready && !Busy && TrackEditor == null;
    public bool HasFile => _preview != null;
    public Bitmap? Cover => _preview?.Cover;
    public string Song => _preview?.Song ?? "";
    public string Artist => _preview?.Artist ?? "";
    public IReadOnlyList<UploadSheet> Maps => _preview?.Maps ?? [];
    public string Bpm => _preview?.Bpm ?? "";
    public string SceneName => _preview?.Scene is { Length: > 0 } scene
        ? DraftScene.Choices().FirstOrDefault(s => s.Id.Equals(scene, StringComparison.OrdinalIgnoreCase))?.Name ?? scene
        : "—";
    public string Audio => _preview?.Audio ?? "";
    public bool HasVideo => _preview?.HasVideo == true;
    public bool HasDemo => _preview?.HasDemo == true;
    public string FileSize => $"{_file?.Length / 1048576d:F2} MB";
    public string PublishLabel => I18nService.Instance[EditingDraft ? "Draft_Save" : Publishing ? "UploadPane_Publishing" : _published ? "UploadPane_Done" : AddingTrack ? "Pack_Publish" : "UploadPane_Publish"];

    partial void OnEmailChanged(string value)
    {
        _ticket = null;
        Code = AccountStatus = "";
    }
    partial void OnUsernameChanged(string value) => ConfirmName = false;

    // Match the zone's normalized username alphabet, including kana and Japanese name marks.
    internal static bool IsValidUsername(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9\u3400-\u4dbf\u4e00-\u9fff\u3041-\u3096\u30a1-\u30fa々〆〇ゝゞ・ーヽヾ_-]{2,16}\z")
        && name.Trim('_', '-', '々', 'ゝ', 'ゞ', '・', 'ー', 'ヽ', 'ヾ').Length != 0;
    partial void OnSecondsChanged(int value) => OnPropertyChanged(nameof(SendLabel));
    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditDescription));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(CanSubmitMod));
        OnPropertyChanged(nameof(CanSaveReplay));
        PublishCommand.NotifyCanExecuteChanged();
    }

    public async Task InitializeAsync()
    {
        TimingUploadPage.AccountChanged += AccountChanged;
        SyncAccount();
        if (NeedsBinding) await RunAsync(() => CheckBindingAsync(false));
        if (Ready && !AccountOnly && PublicPortrait == null) await RunAsync(LoadIdentityAsync);
        if (!_disposed && CanPick && AddingTrack && _initialSession == _session && _initialTrack is { } path)
        {
            _initialTrack = null;
            await SelectAsync(path);
        }
    }

    private async Task LoadIdentityAsync()
    {
        var session = TimingUploadPage.SessionVersion;
        var result = await TimingUploadPage.MailAsync("permissions", new { replay = "identity" }, _lifetime.Token);
        if (_disposed || session != TimingUploadPage.SessionVersion) return;
        SyncAccount();
        if (result.TryGetProperty("profile", out var profile) && profile.GetString() is { Length: 32 } id &&
            result.TryGetProperty("portrait", out var portrait))
            PublicPortrait = new AvatarRef(id, 0, portrait.GetString());
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(() => { if (!_disposed) SyncAccount(); });

    private int _session = -1;

    private void SyncAccount()
    {
        var session = TimingUploadPage.SessionVersion;
        if (SignedIn && _session != session)
        {
            ClearPackDraft();
            SignedIn = false;
            PublicPortrait = null;
            ClearMod();
            ClearReplay();
            SetAvatar(null);
            if (HasFile) ResetFile();
        }
        _session = session;
        Identity = TimingUploadPage.Username ?? "";
        var loggedIn = TimingUploadPage.AccountName != null;
        NeedsBinding = loggedIn && !TimingUploadPage.GameBound;
        GameUid = NeedsBinding ? MuseDashGameIdentity.Read().Uid ?? "" : "";
        NeedsName = loggedIn && Identity.Length == 0;
        SignedIn = loggedIn;
        OnPropertyChanged(nameof(CanSubmitMod));
        if (Ready && Recent.Length == 0) _ = LoadRecentAsync();
        if (Ready && Avatar == null) Avatar = LocalAccountPreferences.ReadAvatar();
        if (!SignedIn)
        {
            if (!IsSetup) SetAvatar(null);
            ClearReplay();
            if (HasFile) ResetFile();
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        PublishStatus = _published ? PublishStatus :
            !SignedIn ? "登录后即可发布，首次上传前请确认公开用户名。" :
            NeedsName ? "请先设置公开用户名。" :
            !HasFile || !IsDetailsStep ? "" :
            I18nService.Instance[EditingDraft ? "Pack_EditHintLocal" : AddingTrack ? "Pack_Confirm" : "UploadPane_Confirm"];
        OnPropertyChanged(nameof(PublishLabel));
        PublishCommand.NotifyCanExecuteChanged();
    }

    private async Task RunAsync(Func<Task> action, bool fileAction = false)
    {
        if (Busy || _disposed) return;
        Busy = true;
        if (!fileAction) AccountStatus = "";
        try { await action(); }
        catch (Exception ex)
        {
            string message = ex switch
            {
                InvalidDataException or InvalidOperationException => ex.Message,
                OperationCanceledException => "请求已取消或超时。",
                IOException => "文件读写失败，请检查文件是否被占用或网络是否正常。",
                _ => "请求失败，请检查网络和游戏登录状态后重试。"
            };
            if (fileAction && IsChart) PublishStatus = message;
            else AccountStatus = message;
        }
        finally { Busy = false; }
        if (!_disposed && Ready && IsReplay && InitialReplay is { } path)
        {
            InitialReplay = null;
            await SelectAsync(path);
            if (!HasReplay) _ = LoadRecentAsync();
        }
    }

    private bool CanSend => Seconds == 0;
    private async Task CheckPasswordSupportAsync()
    {
        if (_passwordSupported) return;
        await TimingZoneService.CheckPasswordSupportAsync(_lifetime.Token);
        _passwordSupported = true;
    }
    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync() => RunAsync(async () =>
    {
        if (!IsVerification || !CanSend) return;
        string address = Email.Trim();
        if (!MailAddress.TryCreate(address, out var parsed) || parsed.Address != address)
            throw new InvalidOperationException(I18nService.Instance["UploadAuth_InvalidEmail"]);
        var delay = 10;
        try
        {
            await CheckPasswordSupportAsync();
            var data = await TimingUploadPage.MailAsync("send", new { email = address }, _lifetime.Token);
            delay = 60;
            if (_disposed || !IsVerification || !string.Equals(Email.Trim(), address, StringComparison.OrdinalIgnoreCase))
                return;
            var reused = data.TryGetProperty("reused", out var retry) && retry.ValueKind == JsonValueKind.True;
            var validFor = data.TryGetProperty("expiresIn", out var ttl) && ttl.TryGetInt32(out var seconds)
                ? Math.Clamp(seconds, 1, 300) : 300;
            _ticket = data.GetProperty("ticket").GetString();
            if (!reused) Code = "";
            var resources = I18nService.Instance;
            var hint = parsed.Host.Equals("qq.com", StringComparison.OrdinalIgnoreCase)
                ? "UploadAuth_CheckQQ" : "UploadAuth_CheckSpam";
            var expiry = DateTime.Now.AddSeconds(validFor).ToString("HH:mm:ss");
            AccountStatus = string.Format(resources[reused ? "UploadAuth_Resent" : "UploadAuth_Sent"], expiry)
                + "\n" + resources[hint];
            if (_ticket is { Length: 43 } ticket && data.TryGetProperty("deliveryCheck", out var check)
                && check.ValueKind == JsonValueKind.True)
                _ = CheckDeliveryAsync(ticket, AccountStatus, expiry, resources[hint], _lifetime.Token);
        }
        catch (MailRetryException ex)
        {
            delay = ex.Seconds;
            throw;
        }
        finally
        {
            if (!_disposed) _ = CountdownAsync(delay, address);
        }
    });

    private async Task CheckDeliveryAsync(string ticket, string initial, string expiry, string hint, CancellationToken ct)
    {
        bool Waiting() => !_disposed && !Busy && IsVerification && _ticket == ticket
            && AccountStatus == initial && Code.Length == 0;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            if (!Waiting()) return;
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { action = "delivery", deliveryTicket = ticket });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(7));
            using var response = await TimingZoneService.MailAsync("mail/verify", payload, "", timeout.Token);
            if (!response.IsSuccessStatusCode || !Waiting()) return;
            using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            if (!Waiting() || !result.RootElement.TryGetProperty("delivery", out var status)) return;
            var resources = I18nService.Instance;
            AccountStatus = status.GetString() switch
            {
                "delivered" => string.Format(resources["UploadAuth_Accepted"], expiry) + "\n" + hint,
                "invalid" => resources["UploadAuth_NoMailbox"],
                "rejected" => resources["UploadAuth_Rejected"],
                "delayed" => string.Format(resources["UploadAuth_Delayed"], expiry),
                _ => initial
            };
        }
        catch (Exception)
        {
            // The optional delivery check must never invalidate a pending code or interrupt sign-in.
        }
    }

    private async Task CountdownAsync(int delay, string address)
    {
        var started = Environment.TickCount64;
        var ct = _lifetime.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // A long quota wait for one address must not lock out a different mailbox.
                var wait = delay > 60 && !string.Equals(Email.Trim(), address, StringComparison.OrdinalIgnoreCase)
                    ? 10 : delay;
                Seconds = (int)Math.Max(0, wait - (Environment.TickCount64 - started) / 1000);
                if (Seconds == 0) return;
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private void SwitchAuth(string mode)
    {
        _ticket = _setup = null;
        Code = Password = RepeatPassword = Username = AccountStatus = "";
        NewName = ConfirmName = Registering = false;
        SetAvatar(null);
        AuthMode = mode;
    }

    public void SetAvatar(Bitmap? value)
    {
        var old = Avatar;
        Avatar = value;
        old?.Dispose();
    }

    [RelayCommand]
    private Task LoginAsync() => RunAsync(async () =>
    {
        if (IsVerification)
        {
            if (_ticket == null) throw new InvalidOperationException(I18nService.Instance["UploadAuth_Missing"]);
            if (Code.Length != 6 || !Code.All(char.IsAsciiDigit)) throw new InvalidOperationException(I18nService.Instance["UploadAuth_InvalidCode"]);
            var verified = await TimingUploadPage.MailAsync("verify",
                new { action = AuthMode, ticket = _ticket, code = Code }, _lifetime.Token);
            Registering = AuthMode == "register";
            _setup = verified.GetProperty("setup").GetString();
            Username = verified.GetProperty("username").GetString() ?? "";
            NewName = Username.Length == 0;
            _ticket = null;
            Code = "";
            AuthMode = "setup";
            return;
        }
        string email = Email.Trim();
        if (!MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
            throw new InvalidOperationException(I18nService.Instance["UploadAuth_InvalidEmail"]);
        if (string.IsNullOrWhiteSpace(Password) || Password.EnumerateRunes().Count() is < 8 or > 128)
            throw new InvalidOperationException(I18nService.Instance["Auth_PasswordHint"]);
        var name = Username.Trim().Normalize(System.Text.NormalizationForm.FormKC);
        if (IsSetup)
        {
            if (_setup == null) throw new InvalidOperationException(I18nService.Instance["UploadAuth_Missing"]);
            if (NewName)
            {
                if (name != Username && name.Length <= 16)
                {
                    Username = name;
                    throw new InvalidOperationException(I18nService.Instance["UploadAuth_NameNormalized"]);
                }
                if (!ConfirmName || !IsValidUsername(name))
                    throw new InvalidOperationException(I18nService.Instance["UploadAuth_InvalidName"]);
            }
            if (Password != RepeatPassword) throw new InvalidOperationException(I18nService.Instance["Auth_Mismatch"]);
        }
        await CheckPasswordSupportAsync();
        object body = IsSetup
            ? new { action = "finish", setup = _setup, username = name, confirmed = ConfirmName,
                password = Password, remember = Remember, registrationSource = Registering ? "musedashtool" : null }
            : new { action = "password", email, password = Password, remember = Remember };
        await TimingUploadPage.PasswordAsync(email, body, _lifetime.Token);
        if (_disposed) return;
        try
        {
            if (IsSetup && Registering && Avatar != null) LocalAccountPreferences.SaveAvatar(Avatar);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AccountStatus = I18nService.Instance["Auth_SaveFailed"];
        }
        _setup = null;
        Password = RepeatPassword = "";
        AuthMode = "password";
        SyncAccount();
        await CheckBindingAsync(false);
        if (Ready && !AccountOnly && PublicPortrait == null) await LoadIdentityAsync();
    });

    [RelayCommand]
    private Task BindGameAsync() => RunAsync(async () =>
    {
        await CheckBindingAsync(true);
        if (Ready && !AccountOnly) await LoadIdentityAsync();
    });

    private async Task CheckBindingAsync(bool confirm)
    {
        if (!NeedsBinding) return;
        var current = MuseDashAccountService.RequireGameUid();
        if (GameUid != current)
        {
            // Never confirm a UID that was not displayed when the user clicked.
            SyncAccount();
            throw new InvalidOperationException(I18nService.Instance["Zone_GameChanged"]);
        }
        await TimingUploadPage.SocialAsync<JsonElement>(new {
            social = confirm ? "bind" : "binding", game = GameUid, confirmed = confirm
        }, _lifetime.Token, binding: true);
        if (!_disposed) SyncAccount();
    }

    private async Task EnsureAvailableAsync()
    {
        if (!_available)
        {
            var zone = await TimingZoneService.FetchAsync(1, "", _lifetime.Token);
            _available = zone.TransfersEnabled && zone.UploadEnabled;
            if (!_available) throw new InvalidOperationException(I18nService.Instance["UploadAuth_Unavailable"]);
        }
    }

    [RelayCommand] private Task LogoutAsync() => RunAsync(async () =>
    {
        try { await TimingUploadPage.LogoutAsync(); }
        finally { Email = ""; SyncAccount(); SwitchAuth("password"); }
    });

    public Task SelectAsync(string? path) => !CanPick ? Task.CompletedTask : RunAsync(async () =>
    {
        if (IsPack) { await ReadPackCoverAsync(path); return; }
        if (IsMod)
        {
            _mod = null;
            ModSelected = false;
            _detectedVersion = "";
            ModName = ModVersion = "";
            AccountStatus = "";
            if (path == null || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(I18nService.Instance["Mod_Choose"]);
            if (RetryName is { } name && !string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(string.Format(I18nService.Instance["Mod_NameMismatch"], name));
            var current = TimingUploadPage.SessionVersion;
            await using var dll = File.OpenRead(path);
            if (dll.Length is <= 0 or > 33554432) throw new InvalidDataException(I18nService.Instance["Mod_Choose"]);
            var content = new byte[(int)dll.Length];
            await dll.ReadExactlyAsync(content, _lifetime.Token);
            var detected = await Task.Run(() => ModVersionReader.Read(content), _lifetime.Token);
            if (_disposed || !Ready || current != TimingUploadPage.SessionVersion) return;
            if (detected == null) throw new InvalidDataException(I18nService.Instance["Mod_NoVersion"]);
            var filename = Path.GetFileNameWithoutExtension(path) + ".dll";
            if (UpdateTarget is { } target && !filename.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
            {
                if (!target.CanRename)
                    throw new InvalidDataException(string.Format(I18nService.Instance["Mod_NameMismatch"], target.Name));
                if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow
                    is not Views.MainWindow window || !await window.ShowConfirmMessageBoxAsync(
                        string.Format(I18nService.Instance["Mod_ConfirmRename"], target.Name, filename))
                    || _disposed || !Ready || current != TimingUploadPage.SessionVersion) return;
            }
            else filename = ExpectedModName ?? filename;
            _detectedVersion = detected;
            ModVersion = detected;
            _mod = content;
            ModName = filename;
            ModSelected = true;
            return;
        }
        if (IsReplay)
        {
            ClearReplay();
            ReplayStatus = I18nService.Instance["HubX_Checking"];
            try
            {
                var selected = await ReplayHubService.InspectAsync(path, _lifetime.Token);
                if (_disposed || !Ready || !IsReplay) return;
                if (!selected.Info.CanUpload)
                {
                    ReplayStatus = I18nService.Instance["HubX_OfficialOnly"];
                    return;
                }
                _selection = selected;
                ReplayStatus = I18nService.Instance["HubX_Confirm"];
                OnPropertyChanged(nameof(Replay));
                OnPropertyChanged(nameof(HasReplay));
            }
            catch (OperationCanceledException) when (_disposed) { }
            catch (Exception) { ReplayStatus = I18nService.Instance["HubX_BadReplay"]; }
            return;
        }
        ResetFile();
        var session = _session;
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".mdm", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请一次选择一个 .mdm 文件。");
        await using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > 52428800) throw new InvalidDataException("请选择不超过 50 MB 的有效谱面。");
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, _lifetime.Token);
        if (_draftSong != null && await Task.Run(() => LocalPackTrack.Digest(bytes)) != _draftSong.Hash)
            throw new InvalidDataException(PackString("Changed"));
        var preview = await Task.Run(() => UploadPreview.Read(bytes));
        if (_disposed || !Ready || session != TimingUploadPage.SessionVersion) { preview.Cover?.Dispose(); return; }
        _file = bytes;
        _preview = preview;
        if (_draftSong != null)
        {
            Description = _draftSong.Description;
            TagPicker = new ChartTagPicker(_draftSong.Tags.GetValueOrDefault(0) ?? []);
            _ = TagPicker.LoadAsync(_lifetime.Token);
            IsDetailsStep = true;
        }
        FileName = Path.GetFileName(path);
        OnPropertyChanged(string.Empty);
        UpdateStatus();
    }, true);

    private bool CanPublish => IsDetailsStep && TagPicker != null && IsChart && Ready && HasFile && !Busy && !_published;

    [RelayCommand(CanExecute = nameof(CanPublish))]
    private Task PublishAsync() => !CanPublish ? Task.CompletedTask : RunAsync(async () =>
    {
        if (IsReplay) return;
        if (_draftSong != null)
        {
            if (_session != _initialSession || _session != TimingUploadPage.SessionVersion)
                throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
            _draftSong.Description = Description.Trim();
            _draftSong.Tags = TagPicker!.Collect();
            EndTrack?.Invoke(null,null);
            return;
        }
        Publishing = true;
        OnPropertyChanged(nameof(PublishLabel));
        try
        {
            await EnsureAvailableAsync();
            var tags = TagPicker?.Collect();
            await TimingZoneService.CheckMetadataSupportAsync(!string.IsNullOrWhiteSpace(Description), tags?.Count > 0, _lifetime.Token);
            if (_disposed || !Ready || !HasFile) return;
            // 离开页面后仍完成已确认的发布，确保撤回凭证落盘。
            if (AddingTrack && _session != _initialSession) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
            if (AddingTrack)
            {
                var hash = await Task.Run(() => LocalPackTrack.Digest(_file!), _lifetime.Token);
                var matches = await TimingZoneService.FindPackTracksAsync([hash], _session, _lifetime.Token);
                if (_disposed || _session != _initialSession) return;
                if (matches.TryGetValue(hash,out var match))
                {
                    await FinishTrackAsync(match, true);
                    return;
                }
            }
            var result = await TimingUploadPage.PublishAsync(_file!, CancellationToken.None, description: Description, tags: tags,
                expectedSession: _session, packAdd: AddingTrack);
            _published = true;
            PublishStatus = result.TryGetProperty("warning", out var warning) ? warning.GetString()! : "上传成功，可前往喵斯兔专区查看。";
            if (AddingTrack) await FinishTrackAsync(result, result.TryGetProperty("reused",out var reused) && reused.GetBoolean());
        }
        finally { Publishing = false; OnPropertyChanged(nameof(PublishLabel)); }
    }, true);

    private void ResetFile()
    {
        StopTrack();
        IsDetailsStep = false;
        _preview?.Cover?.Dispose();
        _preview = null;
        _file = null;
        _published = false;
        Description = "";
        TagPicker = null;
        PublishStatus = "";
        FileName = "";
        OnPropertyChanged(string.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TimingUploadPage.AccountChanged -= AccountChanged;
        Password = RepeatPassword = "";
        SetAvatar(null);
        _lifetime.Cancel();
        ClearPackDraft();
        ClearMod();
        ClearReplay();
        ResetFile();
        _lifetime.Dispose();
    }
}
