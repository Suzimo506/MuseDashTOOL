using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MdModManager.Services;

internal sealed class MailRetryException(string message, TimeSpan delay) : InvalidOperationException(message)
{
    public int Seconds { get; } = (int)Math.Clamp(Math.Ceiling(delay.TotalSeconds), 1, 86400);
}

internal static class TimingUploadPage
{
    private static readonly Lock Gate = new();
    private static readonly HttpClient Uploader = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(135), MaxResponseContentBufferSize = 16384 };

    private static int _busy;
    public static event Action? Uploaded;
    public static event Action? AccountChanged;
    private sealed record MailSession(string Grant, long Expires, string? Username, bool Remember, string? AvatarKey = null, bool Bound = false);
    public static bool GameBound { get { lock (Gate) return CurrentLogin()?.Bound == true; } }
    public static string? AvatarKey { get { lock (Gate) return CurrentLogin()?.AvatarKey; } }
    public static string? Username { get { lock (Gate) return CurrentLogin()?.Username; } }
    internal static string DownloadGrant { get { lock (Gate) return CurrentLogin()?.Grant ?? ""; } }
    private static MailSession? _login;
    private static int _sessionVersion;
    internal static int SessionVersion { get { lock (Gate) { CurrentLogin(); return _sessionVersion; } } }
    private static string? _loadedPath;
    private static CancellationTokenSource? _expiry;

    public static string? AccountName
    {
        get
        {
            lock (Gate)
                return CurrentLogin() is { } s ? s.Username ?? "待设置用户名" : null;
        }
    }

    internal static string? UsageAccount
    {
        get
        {
            lock (Gate)
                return CurrentLogin() is { Bound: true, AvatarKey.Length: 64 } s ? s.AvatarKey : null;
        }
    }

    private static Timer? _monitor;
    private static MemoryMappedFile? _live;
    private static long _revision;
    private static long _lastPoll;

    // 同一 Windows 用户和游戏账号共享会话，未勾选保持登录时仅存在于内存
    internal static void StartSharing()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (Gate)
            _monitor ??= new Timer(_ =>
            {
                lock (Gate)
                {
                    if (_monitor == null) return;
                    CurrentLogin();
                }
            }, null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    private static void AccessShared(string path, Action<MemoryMappedViewAccessor> action)
    {
        var name = @"Local\MDT.Login." + Path.GetFileNameWithoutExtension(path);
        using var mutex = new Mutex(false, name + ".gate");
        try
        {
            if (!mutex.WaitOne(1000)) throw new IOException();
        }
        catch (AbandonedMutexException) { }
        try
        {
            _live ??= MemoryMappedFile.CreateOrOpen(name, 16384);
            using var view = _live.CreateViewAccessor();
            action(view);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static MailSession? CurrentLogin()
    {
        var path = TimingZoneService.MailSessionPath();
        bool switched = path != _loadedPath;
        if (switched)
        {
            _live?.Dispose();
            _live = null;
            _loadedPath = path;
            _revision = -1;
        }
        bool changed = switched;
        if (switched || Environment.TickCount64 - _lastPoll >= 500)
        {
            _lastPoll = Environment.TickCount64;
            if (switched) _login = null;
            if (path != null)
            {
                try
                {
                    AccessShared(path, view =>
                    {
                        long revision = view.ReadInt64(0);
                        if (revision == _revision) return;
                        int size = view.ReadInt32(8);
                        byte[]? encrypted = null;
                        if (size is > 0 and <= 16372)
                        {
                            encrypted = new byte[size];
                            view.ReadArray(12, encrypted, 0, size);
                        }
                        else if (File.Exists(path)) encrypted = File.ReadAllBytes(path);
                        MailSession? saved = null;
                        if (encrypted != null)
                        {
                            var data = ProtectedData.Unprotect(encrypted, System.Text.Encoding.UTF8.GetBytes(path),
                                DataProtectionScope.CurrentUser);
                            saved = JsonSerializer.Deserialize<MailSession>(data);
                        }
                        _login = saved is { Grant.Length: 43 } && (saved.Remember || size > 0) ? saved : null;
                        _revision = revision;
                        changed = true;
                    });
                }
                catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
                {
                    RuntimeLog.Write("TimingLogin", $"无法恢复本机登录：{e.GetType().Name}");
                }
            }
        }
        if (changed)
        {
            AdvanceSession();
            ScheduleExpiry();
            if (_monitor != null) ThreadPool.QueueUserWorkItem(_ => AccountChanged?.Invoke());
        }
        if (_login != null && _login.Expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            _login = null;
            AdvanceSession();
            if (_monitor != null) ThreadPool.QueueUserWorkItem(_ => AccountChanged?.Invoke());
        }
        return _login;
    }

    private static void AdvanceSession()
    {
        _sessionVersion++;
        ZoneListCache.Clear();
    }

    private static void SetLogin(MailSession? session)
    {
        if (_loadedPath is not { } path) return;
        try
        {
            AccessShared(path, view =>
            {
                // 过期响应不能覆盖另一端刚登录的账号
                if (view.ReadInt64(0) != _revision)
                {
                    _lastPoll = -1000;
                    throw new InvalidOperationException("账号已变更，请重试。");
                }
                var encrypted = session == null ? [] : ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session),
                    System.Text.Encoding.UTF8.GetBytes(path), DataProtectionScope.CurrentUser);
                if (session?.Remember == true)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temp = path + ".tmp";
                    File.WriteAllBytes(temp, encrypted);
                    File.Move(temp, path, true);
                }
                else if (File.Exists(path)) File.Delete(path);
                int size = session is { Remember: false } ? encrypted.Length : 0;
                if (size > 16372) throw new IOException();
                int previousSize = view.ReadInt32(8);
                if (previousSize is > 0 and <= 16372) view.WriteArray(12, new byte[previousSize], 0, previousSize);
                if (size > 0) view.WriteArray(12, encrypted, 0, size);
                view.Write(8, size);
                view.Write(0, ++_revision);
            });
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
        {
            RuntimeLog.Write("TimingLogin", $"无法更新本机登录：{e.GetType().Name}");
            if (session != null) throw new InvalidOperationException("无法保存本机登录状态，请重试。", e);
        }
        AdvanceSession();
        _login = session;
        ScheduleExpiry();
    }

    private static void ScheduleExpiry()
    {
        _expiry?.Cancel();
        _expiry?.Dispose();
        _expiry = null;
        if (_login is not { } session) return;
        var seconds = session.Expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (seconds <= 0) return;
        _expiry = new CancellationTokenSource();
        _ = WatchExpiryAsync(session, _expiry.Token);
    }

    private static async Task WatchExpiryAsync(MailSession session, CancellationToken ct)
    {
        try
        {
            var delay = DateTimeOffset.FromUnixTimeSeconds(session.Expires) - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException) { return; }
        lock (Gate)
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(_login, session)) return;
            _login = null;
            AdvanceSession();
        }
        AccountChanged?.Invoke();
    }

    private static void UpdateLogin(MailSession? session, string? path, MailSession? original)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(original, CurrentLogin()) || path == null || path != _loadedPath || TimingZoneService.MailSessionPath() != path)
                throw new InvalidOperationException("游戏账号已变更，请重新登录。");
            SetLogin(session);
        }
        AccountChanged?.Invoke();
    }

    public static async Task LogoutAsync()
    {
        MailSession login;
        lock (Gate)
        {
            if (CurrentLogin() is not { } session) return;
            if (Interlocked.Exchange(ref _busy, 1) != 0)
                throw new InvalidOperationException("上传页正在处理请求，请完成后再退出");
            login = session;
            try { SetLogin(null); }
            catch
            {
                Interlocked.Exchange(ref _busy, 0);
                throw;
            }
        }
        try
        {
            AccountChanged?.Invoke();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var result = await TimingZoneService.MailAsync("mail/logout", "{}"u8.ToArray(), login.Grant, timeout.Token);
            result.EnsureSuccessStatusCode();
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public static void Close()
    {
        lock (Gate)
        {
            _monitor?.Dispose();
            _monitor = null;
            _expiry?.Cancel();
            _live?.Dispose();
            _live = null;
            _loadedPath = null;
            _login = null;
            AdvanceSession();
        }
    }

    public static Task<JsonElement> MailAsync(string route, object payload, CancellationToken ct)
        => RequestAsync("mail/" + route, JsonSerializer.SerializeToUtf8Bytes(payload), null, ct);

    // A shared list read must not block logout or a new upload after its view closes.
    internal static Task<JsonElement> ReadAssetsAsync(object payload,CancellationToken ct)
        => RequestAsync("mail/permissions",JsonSerializer.SerializeToUtf8Bytes(payload),null,ct,readOnly:true);

    internal static async Task<JsonElement> LikesAsync(object payload, int session, CancellationToken ct = default)
    {
        MailSession login;
        lock (Gate)
        {
            login = CurrentLogin() ?? throw new InvalidOperationException(I18nService.Instance["Zone_LikeLogin"]);
            if (_sessionVersion != session) throw new OperationCanceledException();
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await TimingZoneService.MailAsync("mail/likes",
            JsonSerializer.SerializeToUtf8Bytes(payload), login.Grant, timeout.Token);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        if (SessionVersion != session) throw new OperationCanceledException();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(doc.RootElement.TryGetProperty("error", out var error)
                ? error.GetString() : I18nService.Instance["Zone_LikeFailed"]);
        return doc.RootElement.Clone();
    }

    // 后台同步和消息轮询不占用上传锁
    internal static async Task<T> SocialAsync<T>(object payload, CancellationToken ct, bool binding = false, string? expectedAccount = null, bool avatar = false)
    {
        MailSession login;
        lock (Gate)
        {
            login = CurrentLogin() ?? throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
            if (expectedAccount != null && login.AvatarKey != expectedAccount)
                throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
            if (!binding && !login.Bound) throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        }
        using var result = await TimingZoneService.MailAsync(avatar ? "mail/avatar" : "mail/permissions",
            JsonSerializer.SerializeToUtf8Bytes(payload), login.Grant, ct);
        using var data = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct));
        var root = data.RootElement;
        bool changed = false;
        lock (Gate)
        {
            if (!ReferenceEquals(login, CurrentLogin()))
                throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
            if (result.StatusCode == HttpStatusCode.Forbidden)
            {
                SetLogin(null);
                changed = true;
            }
            else if (binding && result.IsSuccessStatusCode && root.TryGetProperty("bound", out var bound)
                     && bound.GetBoolean() && !login.Bound)
            {
                SetLogin(login with { Bound = true });
                changed = true;
            }
        }
        if (changed) AccountChanged?.Invoke();
        if (!result.IsSuccessStatusCode)
            throw new InvalidOperationException(root.TryGetProperty("error", out var error)
                ? error.GetString() : I18nService.Instance["Assets_Failed"]);
        return root.Deserialize<T>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
    }

    internal static async Task<JsonElement> PasswordAsync(string email, object payload, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        try
        {
            var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));
            return await RequestAsync("mail/verify", body, null, ct, avatarKey: key);
        }
        finally { CryptographicOperations.ZeroMemory(body); }
    }

    public static Task<JsonElement> PublishAsync(byte[] mdm, CancellationToken ct, string? previous = null, string? description = null,
        Dictionary<int, string[]>? tags = null, int? expectedSession = null, bool packAdd = false)
        => RequestAsync("upload", null, mdm, ct, previous, description: description, tags: tags, expectedSession: expectedSession, packAdd: packAdd);

    private static async Task<JsonElement> RequestAsync(string route, byte[]? json, byte[]? mdm, CancellationToken ct, string? previous = null,
        string? avatarKey = null, string? description = null, Dictionary<int, string[]>? tags = null, int? expectedSession = null,
        bool readOnly = false, bool packAdd = false)
    {
        if (!readOnly && Interlocked.Exchange(ref _busy, 1) != 0)
            throw new InvalidOperationException("正在处理上一条请求，请稍候。");
        try
        {
            MailSession? login;
            string? path;
            lock (Gate)
            {
                if (expectedSession.HasValue) _lastPoll = -1000;
                login = CurrentLogin();
                path = _loadedPath;
                if (expectedSession.HasValue && expectedSession.Value != _sessionVersion)
                    throw new InvalidOperationException("账号已变更，请重新确认发布。");
            }
            bool authenticated = route is "mail/username" or "mail/permissions" or "upload";
            if (authenticated && login == null) throw new InvalidOperationException("请先登录邮箱。");
            var grant = authenticated ? login!.Grant : "";
            if (previous != null && mdm != null)
                grant += ":replace:" + previous + ":" + Convert.ToHexStringLower(await Task.Run(() => SHA256.HashData(mdm), ct));
            // 签名元数据独立于原始谱包和内容哈希
            if (mdm != null && !string.IsNullOrWhiteSpace(description))
                grant += ":desc:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(description.Trim().ReplaceLineEndings("\n")));
            if (mdm != null && tags is { Count: > 0 })
                grant += ":tags:" + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(tags));
            using var result = mdm == null
                ? await TimingZoneService.MailAsync(route, json!, grant, ct)
                : await SendFileAsync(mdm, grant, ct, packAdd);
            if (authenticated && result.StatusCode == HttpStatusCode.Forbidden)
                UpdateLogin(null, path, login);
            if (result.Content.Headers.ContentType?.MediaType != "application/json")
                throw new InvalidOperationException("上传服务暂不可用，请稍后重试。");
            var data = await result.Content.ReadAsByteArrayAsync();
            // Reusing a public chart does not confer ownership or issue a withdrawal receipt.
            if (packAdd && result.StatusCode == HttpStatusCode.OK)
            {
                using var match = JsonDocument.Parse(data);
                if (match.RootElement.TryGetProperty("reused",out var reused) && reused.ValueKind == JsonValueKind.True)
                    return match.RootElement.Clone();
            }
            if (result.StatusCode != (mdm == null ? HttpStatusCode.OK : HttpStatusCode.Created))
            {
                using var error = JsonDocument.Parse(data);
                var reason = error.RootElement.TryGetProperty("error", out var message)
                    ? message.GetString() ?? I18nService.Instance["HubX_Error"] : $"请求失败（{(int)result.StatusCode}）";
                if (route == "mail/send" && result.Headers.RetryAfter?.Delta is { } delay)
                    throw new MailRetryException(reason, delay);
                throw new InvalidOperationException(reason);
            }
            if (mdm != null)
            {
                try { data = TimingZoneService.SaveReceipt(data); }
                catch (Exception) { data = JsonSerializer.SerializeToUtf8Bytes(new { warning = "上传成功，但未能保存撤回凭证，请联系管理员。" }); }
                Uploaded?.Invoke();
            }
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (route == "mail/verify" && avatarKey == null)
            {
                if (!root.TryGetProperty("setup", out _))
                    throw new InvalidOperationException(I18nService.Instance["Auth_NotReady"]);
                return root.Clone();
            }
            if (route is "mail/verify" or "mail/username")
            {
                var name = root.GetProperty("username").GetString();
                var session = route == "mail/verify"
                    ? new MailSession(root.GetProperty("grant").GetString()!, root.GetProperty("expires").GetInt64(),
                        name, root.TryGetProperty("remember", out var remembered) && remembered.GetBoolean(), avatarKey)
                    : login! with { Username = name };
                UpdateLogin(session, path, login);
                return JsonSerializer.SerializeToElement(new { canUploadStandard =
                    root.TryGetProperty("canUploadStandard", out var allowed) && allowed.GetBoolean() });
            }
            return root.Clone();
        }
        finally { if (!readOnly) Interlocked.Exchange(ref _busy, 0); }
    }

    internal static async Task<string> StagePackTrackAsync(byte[] bytes, string hash, int session, CancellationToken ct)
    {
        var grant = DownloadGrant;
        if (grant.Length != 43 || session != SessionVersion)
            throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        using var body = new ByteArrayContent(bytes);
        body.Headers.ContentType = new("application/x-mdt-pack-track");
        using var response = await TimingZoneService.UploadAsync(Uploader,body,grant+":pack:"+hash,ct);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:ct);
        if (response.IsSuccessStatusCode && data.TryGetProperty("staged",out var key)
            && key.GetString() is { Length:64 } id && id.All(char.IsAsciiHexDigit)) return id;
        throw new InvalidOperationException(data.TryGetProperty("error",out var error) ? error.GetString()
            : I18nService.Instance["Pack_RetryTrack"]);
    }

    private static async Task<HttpResponseMessage> SendFileAsync(byte[] mdm, string grant, CancellationToken ct, bool packAdd)
    {
        using var body = new ByteArrayContent(mdm);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Headers.Add("X-Mdm-Name", "chart.mdm");
        if (packAdd) body.Headers.Add("X-Mdt-Pack-Add","1");
        return await TimingZoneService.UploadAsync(Uploader, body, grant, ct);
    }
}
