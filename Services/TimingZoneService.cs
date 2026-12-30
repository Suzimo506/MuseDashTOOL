using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    private static readonly string Root = ResolveRoot();
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25) };
    // Keep automatic decompression separate from signed byte ranges and binary transfers.
    private static readonly HttpClient ListHttp = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip })
        { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    private static Task<JsonElement> PublicListAsync(ZoneList kind, string url, string array, CancellationToken ct, bool refresh = false)
        => ZoneListCache.ReadAsync(kind,url,array,token => ListHttp.GetFromJsonAsync<JsonElement>(url,token),ct,refresh);
    private static readonly SemaphoreSlim LoginLock = new(1);
    private record ChartPage(List<TimingZoneChart> Charts, int TotalPages, bool TransfersEnabled, bool UploadEnabled,
        bool CommunityEnabled, bool Filtered = false, bool FeaturesFiltered = false);
    internal sealed record Ratings(double? B50, double? Moe);
    internal sealed record ProfileVisibility(bool EditorTime, bool AccountUid);
    internal sealed record AssetPage(List<TimingZoneChart> Charts, int Page, int TotalPages, int Total,
        int Published, long Downloads, long Likes, long? Registered, bool CanUploadStandard, Ratings? Ratings,
        int Following = 0, int Followers = 0, long? EditorSeconds = null, string? Profile = null,
        string? Name = null, string? Portrait = null, long[]? PackUids = null, long? AccountUid = null, string? Banner = null,
        string? Signature = null, ProfileVisibility? Visibility = null);

    internal static async Task<AssetPage> AssetsAsync(int page, string query, string sort, CancellationToken ct, ZoneFilter filter)
    {
        var payload = new { assets = "list", page, query, sort, filter = filter.Query };
        var data = await ZoneListCache.ReadAsync(ZoneList.Assets,JsonSerializer.Serialize(payload),"charts",
            token => TimingUploadPage.ReadAssetsAsync(payload,token),ct);
        var result = data.Deserialize<AssetPage>(JsonSerializerOptions.Web);
        if (result is not { Charts: not null, Page: > 0, TotalPages: > 0 })
            throw new InvalidOperationException(I18nService.Instance["Assets_NotReady"]);
        PrepareProfileCharts(result);
        return result;
    }

    internal static async Task<AssetPage> AuthorAsync(string anchor, int page, CancellationToken ct, bool profile = false,
        string query = "", string sort = "newest", ZoneFilter? filter = null)
    {
        var url = $"{Api}charts?delivery=cdn-v1&page={page}&{(profile ? "profile" : "author")}={Uri.EscapeDataString(anchor)}";
        url += $"&sort={sort}&q={Uri.EscapeDataString(query)}{filter?.Query}";
        var data = (await PublicListAsync(ZoneList.Authors,url,"charts",ct)).Deserialize<AssetPage>(JsonSerializerOptions.Web);
        if (data is not { Charts: not null, Page: > 0, TotalPages: > 0 } || profile && data.Profile != anchor)
            throw new InvalidDataException(I18nService.Instance["Assets_NotReady"]);
        PrepareProfileCharts(data, profile ? null : anchor);
        return data;
    }

    // The author endpoint resolves the actual owner of a chart. Display names are not unique.
    private static readonly Dictionary<string, (AvatarRef? Portrait, long Until)> AuthorPortraits = new();

    internal sealed record TeamMember(string? Name, string[] Roles, string? Profile, string? Portrait)
    {
        public AvatarRef? Avatar => ProfilePortrait(Profile, Portrait);
    }
    private sealed record TeamRoster(TeamMember[] Members);
    private static readonly PublicCache<TeamMember[]> TeamCache = new(TimeSpan.FromSeconds(30));
    internal static void InvalidateTeam() => TeamCache.Clear();

    internal static Task<TeamMember[]> TeamAsync(CancellationToken ct) => TeamCache.GetAsync(async () =>
    {
        var roster = await ListHttp.GetFromJsonAsync<TeamRoster>(Api + "charts?team=1");
        if (roster?.Members == null || roster.Members.Any(m => m?.Roles is not { Length: > 0 } ||
            m.Roles.Any(r => r is not ("super" or "admin" or "reviewer"))))
            throw new InvalidDataException();
        return roster.Members;
    }, ct);

    private static AvatarRef? ProfilePortrait(AssetPage page) => ProfilePortrait(page.Profile, page.Portrait);

    private static AvatarRef? ProfilePortrait(string? reference, string? portrait)
    {
        if (reference is not { Length: 32 } profile || !profile.All(char.IsAsciiHexDigit) ||
            portrait is not { } name) return null;
        if (name.StartsWith("native_head_", StringComparison.Ordinal) && name.Length is >= 13 and <= 16 &&
            name[12..].All(char.IsAsciiDigit) && int.Parse(name.AsSpan(12)) <= 4095)
            return new AvatarRef(profile, 0, name);
        if (name.Length != 39 || !name.StartsWith("rabbit_", StringComparison.Ordinal) ||
            !name[7..].All(char.IsAsciiHexDigit)) return null;
        return new AvatarRef(profile, 0, name);
    }

    internal static async Task<AvatarRef?> UploaderPortraitAsync(string chartId, CancellationToken ct)
    {
        if (chartId.Length != 64 || !chartId.All(char.IsAsciiHexDigit)) return null;
        lock (AuthorPortraits)
            if (AuthorPortraits.TryGetValue(chartId, out var entry) && entry.Until > Environment.TickCount64)
                return entry.Portrait;

        return ProfilePortrait(await AuthorAsync(chartId, 1, ct));
    }

    private static void PrepareProfileCharts(AssetPage page, string? anchor = null)
    {
        foreach (var chart in page.Charts)
        {
            PrepareChart(chart, true, true);
            chart.UseLocalAvatars = true;
        }
        var portrait = ProfilePortrait(page);
        var entry = (portrait, Environment.TickCount64 + (portrait == null ? 30_000 : 120_000));
        lock (AuthorPortraits)
        {
            void Remember(string id)
            {
                if (AuthorPortraits.Count >= 256 && !AuthorPortraits.ContainsKey(id))
                    AuthorPortraits.Remove(AuthorPortraits.MinBy(p => p.Value.Until).Key);
                AuthorPortraits[id] = entry;
            }
            foreach (var chart in page.Charts) Remember(chart.Id);
            if (anchor != null) Remember(anchor);
        }
    }

    internal static async Task<(string Description, Dictionary<int, string[]>? Tags)> EditChartInfoAsync(
        string id, string description, Dictionary<int, string[]>? chartTags, CancellationToken ct)
    {
        // A description-only edit must preserve legacy tags and work against older servers.
        object payload = chartTags == null ? new { assets = "description", id, description }
            : new { assets = "chartInfo", id, description, chartTags };
        var data = await TimingUploadPage.MailAsync("permissions", payload, ct);
        if (!data.TryGetProperty("description", out var saved) || saved.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException(I18nService.Instance["Assets_InfoFailed"]);
        if (chartTags == null)
        {
            InvalidatePackCatalog();
            return (saved.GetString()!, null);
        }
        if (!data.TryGetProperty("chartTags", out var tags) || tags.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(I18nService.Instance["Assets_InfoFailed"]);
        ExploreRanking.NotifyChanged(catalog: true);
        return (saved.GetString()!, tags.Deserialize<Dictionary<int, string[]>>());
    }

    internal static async Task WithdrawOwnedAsync(string id, CancellationToken ct)
    {
        var data = await TimingUploadPage.MailAsync("permissions", new { assets = "withdraw", id }, ct);
        if (!data.TryGetProperty("hidden", out var hidden) || !hidden.GetBoolean())
            throw new InvalidOperationException(I18nService.Instance["Zone_FailedWithdraw"]);
        ExploreRanking.NotifyChanged(catalog: true);
    }
    private record Session(string Token, long Expires, string Ticket, string Code);

    internal static async Task<TimingZoneChart> MessageChartAsync(string id, CancellationToken ct)
    {
        var result = await Http.GetFromJsonAsync<ChartPage>(Api+"charts?delivery=cdn-v1&item="+Uri.EscapeDataString(id), ct);
        var chart = result?.Charts.SingleOrDefault(c => c.Id == id);
        if (chart == null) throw new InvalidOperationException(I18nService.Instance["Social_Gone"]);
        PrepareChart(chart, result!.TransfersEnabled, result.CommunityEnabled);
        return chart;
    }

    private static string ResolveRoot()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("MDT_TIMING_LOCAL") == "1")
            return "http://127.0.0.1:18770/";
#endif
        var endpoint = typeof(TimingZoneService).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TimingZoneUrl")?.Value;
        if (endpoint == "http://127.0.0.1:18770/") return endpoint;
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" : "";
    }

    public static string Website => Root.Length > 0 ? Root : throw new InvalidOperationException(I18nService.Instance["Zone_Closed"]);
    private static string Api => Website + "api/";

    internal static async Task CheckPasswordSupportAsync(CancellationToken ct)
    {
        var data = await Http.GetFromJsonAsync<JsonElement>(Api + "charts?auth=capabilities", ct);
        if (!data.TryGetProperty("passwordLogin", out var enabled) || enabled.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException(I18nService.Instance["Auth_NotReady"]);
    }

    private static readonly PublicCache<string[]> PopularTags = new(TimeSpan.FromMinutes(5));
    private static readonly PublicCache<string[]> AllTags = new(TimeSpan.FromMinutes(5));

    internal static Task<string[]> TagSuggestionsAsync(CancellationToken ct, bool all = false) =>
        (all ? AllTags : PopularTags).GetAsync(async () =>
        {
            var data = await ListHttp.GetFromJsonAsync<JsonElement>(Api + "charts?tags=1" + (all ? "&all=1" : ""));
            return data.GetProperty("tags").Deserialize<string[]>() ?? throw new InvalidDataException();
        }, ct);

    internal static async Task CheckMetadataSupportAsync(bool description, bool tags, CancellationToken ct)
    {
        if (!description && !tags) return;
        var data = await Http.GetFromJsonAsync<JsonElement>(Api + "charts?auth=capabilities", ct);
        if (tags && (!data.TryGetProperty("chartTags", out var supported) || supported.ValueKind != JsonValueKind.True))
            throw new InvalidOperationException(I18nService.Instance["Tag_Unavailable"]);
        if (description && (!data.TryGetProperty("chartDescription", out var enabled) || enabled.ValueKind != JsonValueKind.True))
            throw new InvalidOperationException(I18nService.Instance["UploadPane_DescriptionUnavailable"]);
    }

    internal sealed record ChartListing(IList<TimingZoneChart> Charts, int TotalPages, bool TransfersEnabled, bool UploadEnabled, int Total = 0);

    internal static async Task<ChartListing> FavoritesAsync(int page, string query, CancellationToken ct, bool refresh = false)
    {
        var session = TimingUploadPage.SessionVersion;
        var data = await ZoneListCache.ReadAsync(ZoneList.Favorites,$"{page}:{query}","charts",
            token => TimingUploadPage.LikesAsync(new { favorites = page, q = query },session,token),ct,refresh);
        ct.ThrowIfCancellationRequested();
        if (session != TimingUploadPage.SessionVersion) throw new OperationCanceledException();
        var result = data.Deserialize<ChartPage>(JsonSerializerOptions.Web);
        if (result is not { Charts: not null, TotalPages: > 0 })
            throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        var listing = ParseZone(result, query);
        foreach (var chart in listing.Charts)
        {
            chart.Liked = true;
            chart.LikesSession = session;
        }
        return listing with { Total = data.GetProperty("total").GetInt32() };
    }

    public static async Task<ChartListing> FetchLobbyAsync(int page, string query, CancellationToken ct, bool refresh = false)
    {
        var data = await PublicListAsync(ZoneList.Lobby,
            $"{Api}charts?lobby=1&page={page}&q={Uri.EscapeDataString(query)}","charts",ct,refresh);
        return ParseLobby(data, query);
    }

    private static ChartListing ParseLobby(JsonElement data, string query)
    {
        // Older servers ignore unknown query strings. Never substitute the singles feed.
        if (!data.TryGetProperty("lobby", out var flag) || flag.ValueKind != JsonValueKind.True)
            return new([], 1, false, false);
        var result = data.Deserialize<ChartPage>(JsonSerializerOptions.Web);
        if (result is not { Charts: not null, TotalPages: > 0 })
            throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        foreach (var chart in result.Charts)
        {
            PrepareChart(chart, result.TransfersEnabled, result.CommunityEnabled);
            chart.IsLobby = true;
            // Old lobby responses contain separate counters, not verified zone data.
            if (!chart.ZoneMatch)
            {
                chart.DownloadCount = chart.LikesCount = 0;
                chart.ChartTags = null;
            }
            chart.SearchText = query;
            // 联机爱玩是来源，不是可访问的上传账号。
            chart.Uploader = string.Empty;
        }
        return new(result.Charts, result.TotalPages, result.TransfersEnabled, false);
    }

    public static async Task<ChartListing> FetchAsync(int page, string query, CancellationToken ct, ZoneFilter? filter = null)
    {
        var result = await ListHttp.GetFromJsonAsync<ChartPage>(
            $"{Api}charts?delivery=cdn-v1&page={page}&q={Uri.EscapeDataString(query)}{filter?.Query}", ct)
            ?? throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        if (filter?.Active == true && (!result.Filtered || (filter.Features != default && !result.FeaturesFiltered)))
            throw new InvalidOperationException(I18nService.Instance["Zone_FilterUnavailable"]);
        return ParseZone(result, query);
    }

    private static ChartListing ParseZone(ChartPage result, string query)
    {
        foreach (var chart in result.Charts)
        {
            PrepareChart(chart, result.TransfersEnabled, result.CommunityEnabled);
            chart.SearchText = query;
        }
        return new(result.Charts, result.TotalPages, result.TransfersEnabled, result.UploadEnabled);
    }

    private static void PrepareChart(TimingZoneChart chart, bool transfers, bool community)
    {
        if (chart.Id.Length != 64 || !chart.Id.All(char.IsAsciiHexDigit))
            throw new InvalidDataException(I18nService.Instance["Zone_BadId"]);
        chart.CustomCoverUrl = CoverUrl(chart.Id);
        chart.CustomDownloadUrl = Api + "download/" + chart.Id;
        chart.CommunityEnabled = community;
        chart.TransfersEnabled = transfers;
    }

    public static byte[] SaveReceipt(byte[] data)
    {
        ExploreRanking.NotifyChanged(catalog: true);
        PopularTags.Clear();
        AllTags.Clear();
        using var doc = JsonDocument.Parse(data);
        var chart = doc.RootElement;
        var id = chart.GetProperty("id").GetString();
        var receipt = chart.GetProperty("receipt").GetString();
        if (id is not { Length: 64 } || !id.All(char.IsAsciiHexDigit) || receipt is not { Length: 43 })
            throw new InvalidDataException(I18nService.Instance["Zone_BadReceipt"]);
        var path = SessionPath("owner:" + id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(receipt), null, DataProtectionScope.CurrentUser));
        var chartUid = chart.TryGetProperty("chartUid", out var number) && number.TryGetInt64(out var uid) ? uid : 0;
        return JsonSerializer.SerializeToUtf8Bytes(new { id, chartUid, title = chart.GetProperty("title").GetString() });
    }


    private static string SessionPath(string uid)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Website + uid)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MuseDashTOOL", "Timing", id + ".bin");
    }

    internal static string? MailSessionPath()
    {
        var uid = MuseDashGameIdentity.Read().Uid;
        return Root.Length > 0 && uid != null
            ? SessionPath("mail-v1:" + uid) : null;
    }

    private static Session? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<Session>(ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException) { return null; }
    }

    private static void Save(string path, Session session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session),
            null, DataProtectionScope.CurrentUser));
    }

    private static async Task<(string Token, string Path)> AuthenticateAsync(CancellationToken ct)
    {
        await LoginLock.WaitAsync(ct);
        try
        {
            var uid = MuseDashAccountService.RequireGameUid();
            var path = SessionPath("signed-v1:" + uid);
            var session = Read(path);
            if (session is { Token.Length: > 0 } && session.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30)
                return (session.Token, path);

            using var body = JsonContent.Create(new { uid, ticket = session?.Ticket ?? "" });
            await body.LoadIntoBufferAsync();
            using var request = new HttpRequestMessage(HttpMethod.Post, Api + "login") { Content = body };
            TimingDevice.Sign(request, "login", await body.ReadAsByteArrayAsync(ct));
            using var response = await Http.SendAsync(request, ct);
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (response.StatusCode == HttpStatusCode.Gone) File.Delete(path);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                var code = data.GetProperty("code").GetString()!;
                Save(path, new("", 0, data.GetProperty("ticket").GetString()!, code));
                throw new InvalidOperationException(string.Format(I18nService.Instance["Zone_Challenge"], code));
            }
            if (!response.IsSuccessStatusCode)
            {
                var hint = session is { Code.Length: > 0 } && response.StatusCode == HttpStatusCode.Forbidden
                    ? string.Format(I18nService.Instance["Zone_Code"], session.Code) : "";
                throw new InvalidOperationException(data.GetProperty("error").GetString() + hint);
            }
            var token = data.GetProperty("token").GetString()!;
            Save(path, new(token, data.GetProperty("expires").GetInt64(), "", ""));
            return (token, path);
        }
        finally { LoginLock.Release(); }
    }

    internal sealed record ObserverTicket(long TimestampUnixMs, string Nonce, string Signature);

    public static async Task<ObserverTicket> GetObserverTicketAsync(string uid, CancellationToken ct)
    {
        if (uid.Length != 32 || !uid.All(char.IsAsciiHexDigit) ||
            !string.Equals(uid, MuseDashAccountService.ReadRegistryAccountInfo()?.Uid, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(I18nService.Instance["Lobby_SignIn"]);
        var body = JsonSerializer.SerializeToUtf8Bytes(new { uid });
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + "observer") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, "observer", body);
        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                if (error.TryGetProperty("error", out var message))
                    throw new InvalidOperationException(message.GetString());
            }
            throw new InvalidOperationException(I18nService.Instance["Lobby_AuthOffline"]);
        }
        var ticket = await response.Content.ReadFromJsonAsync<ObserverTicket>(cancellationToken: ct);
        if (ticket is not { Nonce.Length: 32, Signature.Length: 44, TimestampUnixMs: > 0 })
            throw new InvalidDataException(I18nService.Instance["Lobby_BadTicket"]);
        return ticket;
    }

    public static async Task VerifyAsync() => await AuthenticateAsync(CancellationToken.None);

    internal sealed record CommunityComment(string Author, string Text, long Created, bool Reply, string? Avatar, uint Id = 0, string? Profile = null, uint ParentId = 0)
    {
        public string ReportTitle => I18nService.Instance[Reply ? "Report_ReplyTitle" : "Report_CommentTitle"];
        public string Reference => ParentId > 0 ? $"#{Id} → #{ParentId}" : $"#{Id}";
        public bool Linked => Profile is { Length: 32 } && Profile.All(char.IsAsciiHexDigit);
        public bool CanReply => Id > 0 && Origin != null;
        [System.Text.Json.Serialization.JsonIgnore] public MdmcSheet? Origin { get; private set; }
        public void Attach(TimingZoneChart chart, MdmcSheet sheet)
        {
            Origin = chart.CanInteract ? sheet : null;
            Portrait = Linked ? new AvatarRef(Profile!, 0, Avatar) : new AvatarRef(chart.Id, sheet.Slot, Avatar);
        }
        public string Time => DateTimeOffset.FromUnixTimeSeconds(Created).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        [System.Text.Json.Serialization.JsonIgnore] public AvatarRef? Portrait { get; set; }
    }
    internal sealed record CommunityScore(string PlayerName, long Score, int Accuracy, string? Avatar);
    internal sealed record CommunityPage(string ChartHash, long Updated, CommunityScore[] Scores, CommunityComment[] Comments, bool ScoresPending = false);

    internal static async Task<CommunityPage> FetchCommunityAsync(TimingZoneChart chart, MdmcSheet sheet, CancellationToken ct, bool refresh = false)
    {
        var url = $"{Api}charts?community={Uri.EscapeDataString(chart.Id)}&slot={sheet.Slot}";
        var page = (await PublicListAsync(ZoneList.Community,url,"comments",ct,refresh))
            .Deserialize<CommunityPage>(JsonSerializerOptions.Web);
        if (page is not { Scores: not null, Comments: not null } ||
            !string.Equals(page.ChartHash, sheet.ChartHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        foreach (var comment in page.Comments)
            comment.Attach(chart, sheet);
        return page;
    }

    internal sealed record RevisionBoard(int Slot, string Difficulty, string ChartHash, CommunityScore[] Scores, bool ScoresPending);
    private sealed record RevisionPage(int Revision, RevisionBoard[] Boards);

    internal static async Task<RevisionBoard[]> FetchRevisionAsync(string current, int revision, CancellationToken ct, bool refresh)
    {
        var url = $"{Api}charts?ranking={Uri.EscapeDataString(current)}&revision={revision}";
        var data = (await PublicListAsync(ZoneList.Community,url,"boards",ct,refresh))
            .Deserialize<RevisionPage>(JsonSerializerOptions.Web);
        if (data?.Revision != revision || data.Boards is not { Length: <= 5 } boards ||
            boards.Any(b => b is not { Slot: >= 1 and <= 5, ChartHash.Length: 32, Scores: not null } ||
                !b.ChartHash.All(char.IsAsciiHexDigit) || string.IsNullOrWhiteSpace(b.Difficulty)) ||
            boards.DistinctBy(b => b.Slot).Count() != boards.Length)
            throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        return boards;
    }

    private static DateTimeOffset _avatarBackoff;

    private static async Task<byte[]?> FetchAvatarAsync(AvatarRef avatar, string name, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow < _avatarBackoff) return null;
        var uri = $"{Api}cover/{Uri.EscapeDataString(avatar.ChartId)}?slot={avatar.Slot}&avatar={name}";
        if (avatar.RankRevision > 0) uri += $"&revision={avatar.RankRevision}";
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            _avatarBackoff = DateTimeOffset.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "image/png" ||
            response.Content.Headers.ContentLength is > 49152) return null;
        await response.Content.LoadIntoBufferAsync(49152, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public static async Task<HttpResponseMessage> MailAsync(string route, byte[] json, string grant, CancellationToken ct)
    {
        if (route is not ("mail/send" or "mail/verify" or "mail/logout" or "mail/username" or "mail/permissions" or "mail/avatar" or "mail/likes"))
            throw new InvalidOperationException(I18nService.Instance["Zone_BadRequest"]);
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + route) { Content = new ByteArrayContent(json) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, route, json, grant);
        var client = route is "mail/permissions" or "mail/likes" ? ListHttp : Http;
        var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
        return response;
    }

    public static async Task<HttpResponseMessage> UploadAsync(HttpClient uploader, HttpContent body, string grant, CancellationToken ct)
    {
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + "upload") { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, "upload", grant: grant);
        var response = await uploader.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
        return response;
    }

    public static async Task<byte[]> PreviewAsync(string id, CancellationToken ct)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw new InvalidDataException(I18nService.Instance["Zone_BadId"]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var route = "preview/" + id;
        for (var attempt = 0; ; attempt++)
        {
            var (token, path) = await AuthenticateAsync(timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + route);
            request.Headers.Add("X-Zone-Media", "cdn-v1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            TimingDevice.Sign(request, route);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                File.Delete(path);
                if (attempt == 0) continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: timeout.Token);
                    if (error.TryGetProperty("error", out var message))
                        throw new InvalidOperationException(message.GetString());
                }
                throw new InvalidOperationException(string.Format(I18nService.Instance["Zone_PreviewHttp"], (int)response.StatusCode));
            }
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
                return await FetchCdnMediaAsync(response.Content, true, timeout.Token);
            return await ReadPreviewAsync(response.Content, timeout.Token);
        }
    }

    // 分块响应没有 Content-Length。按实际读取字节数设上限，避免无界缓冲。
    internal static async Task<byte[]> ReadPreviewAsync(HttpContent content, CancellationToken ct)
    {
        const int max = 256000;
        var length = content.Headers.ContentLength;
        if (!string.Equals(content.Headers.ContentType?.MediaType, "audio/mpeg", StringComparison.OrdinalIgnoreCase)
            || length is < 256 or > max)
            throw new InvalidDataException(I18nService.Instance["Zone_PreviewBad"]);
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[max + 1];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (size is < 256 or > max || length.HasValue && size != length.Value)
            throw new InvalidDataException(I18nService.Instance["Zone_PreviewSize"]);
        return buffer[..size];
    }

    private sealed record DirectDownload(string Url, long Size, string? Ticket = null);
    internal sealed class DownloadLimitException(string message) : InvalidOperationException(message);

    private static InvalidOperationException DownloadError(HttpResponseMessage response, JsonElement error, bool signedIn)
    {
        var message = error.GetProperty("error").GetString();
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return new InvalidOperationException(message);
        var kind = error.TryGetProperty("limit", out var code) ? code.GetString() : null;
        var wait = response.Headers.RetryAfter?.Delta;
        if (kind is "member" or "repeat" && wait.HasValue)
        {
            var key = kind == "repeat" ? "Download_RepeatPause" : "Download_DailyCap";
            return new DownloadLimitException(string.Format(I18nService.Instance[key],
                Math.Max(1, Math.Ceiling(wait.Value.TotalMinutes))));
        }
        if (kind == "guest" || (kind == null && message?.StartsWith("已超出下载限制", StringComparison.Ordinal) == true))
            return new DownloadLimitException(I18nService.Instance[signedIn ? "Download_LimitMember" : "Download_LimitGuest"]);
        return new InvalidOperationException(message);
    }

    public static async Task<(HttpResponseMessage Response, string? Ticket)> SendAsync(HttpRequestMessage request, string id, CancellationToken ct)
    {
        if (request.RequestUri?.AbsoluteUri != Api + "download/" + id)
            throw new InvalidOperationException(I18nService.Instance["Zone_BadUrl"]);
        var (token, path) = await AuthenticateAsync(ct);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("X-Zone-Delivery", "cdn-v1");
        request.Headers.Add("X-Zone-Lobby-Delivery", "cdn-v1");
        var loginGrant = TimingUploadPage.DownloadGrant;
        TimingDevice.Sign(request, "download/" + id, grant: loginGrant);
        var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentType?.MediaType == "application/octet-stream")
            return (response, null); // 本地存储或旧版服务
        DirectDownload? grant;
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                throw DownloadError(response, error, loginGrant.Length != 0);
            }
            grant = await response.Content.ReadFromJsonAsync<DirectDownload>(cancellationToken: ct);
        }
        long start = request.Headers.Range?.Ranges.Single().From ?? 0;
        if (grant == null) throw new InvalidDataException(I18nService.Instance["Zone_CosUrl"]);
        return (await OpenDirectAsync(grant, id, start, ct), grant.Ticket);
    }

    private static async Task<HttpResponseMessage> OpenDirectAsync(DirectDownload grant, string id,
        long start, CancellationToken ct, bool singlesOnly = false)
    {
        if (grant.Size <= start || grant.Size > 300 * 1024 * 1024 ||
            !Uri.TryCreate(grant.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !AllowedObject(uri, id, grant.Size) || (singlesOnly && uri.AbsolutePath != $"/charts/singles/{id}.mdm"))
            throw new InvalidDataException(I18nService.Instance["Zone_CosUrl"]);

        // 分发请求不转发游戏会话、设备签名或 If-Range
        using var direct = new HttpRequestMessage(HttpMethod.Get, uri);
        direct.Headers.Range = new RangeHeaderValue(start, grant.Size - 1);
        HttpResponseMessage file;
        try { file = await Http.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException) { throw new IOException(I18nService.Instance["Zone_CosOffline"]); }
        var range = file.Content.Headers.ContentRange;
        if (file.StatusCode == HttpStatusCode.PartialContent && range?.From == start &&
            range.To == grant.Size - 1 && range.Length == grant.Size &&
            file.Content.Headers.ContentLength == grant.Size - start)
            return file;
        file.Dispose();
        throw new IOException(file.StatusCode == HttpStatusCode.Forbidden
            ? I18nService.Instance["Zone_CosAuth"] : string.Format(I18nService.Instance["Zone_CosRange"], (int)file.StatusCode));
    }

    private static bool AllowedObject(Uri uri, string id, long size)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) return false;
        if (uri.Host == "charts.jiazuidi.com")
            return (size <= 300 * 1024 * 1024 && uri.AbsolutePath == $"/charts/singles/{id}.mdm") ||
                   (size <= 100 * 1024 * 1024 && uri.AbsolutePath == $"/charts/lobby/{id}.mdm");
        if (uri.Host == "musetool-timing-1448412421.cos.ap-chengdu.myqcloud.com")
            return size <= 50 * 1024 * 1024 && uri.AbsolutePath == $"/charts/singles/{id}.mdm";
        return size <= 100 * 1024 * 1024 && uri.Host == "bettermd-charts-1448412421.cos.ap-chengdu.myqcloud.com" &&
               System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                   $@"\A/charts/packages/{id}/[a-f0-9]{{32}}\.mdm\z");
    }

    public static async Task ConfirmDownloadAsync(string id, string ticket)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = timeout.Token;
            var (token, _) = await AuthenticateAsync(ct);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { id, ticket });
            using var request = new HttpRequestMessage(HttpMethod.Post, Api + "complete") { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            TimingDevice.Sign(request, "complete", body);
            using var result = await Http.SendAsync(request, ct);
            result.EnsureSuccessStatusCode();
        }
        catch (Exception e)
        {
            // 统计回执发送失败不能影响校验成功的下载，也不要在日志中输出签名链接。
            RuntimeLog.Write("TimingZone", $"下载回执未确认 {id} ({e.GetType().Name})");
        }
    }

    public static async Task<bool> CheckHashAsync(string path, string id, CancellationToken ct)
    {
        return (await ChartDuplicateService.DigestAsync(path, ct)).Equals(id, StringComparison.OrdinalIgnoreCase);
    }
}
