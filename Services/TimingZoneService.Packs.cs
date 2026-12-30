using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    internal sealed record PackInfo(long PackUid, string Title, string? Description, string? Series,
        int ChartCount, long Size, string? CoverId = null, string? Artwork = null, string? SeriesArtwork = null,
        string? Maintainer = null, string[]? Covers = null, string? Version = null,
        string? MaintainerProfile = null, string? MaintainerAvatar = null, long DownloadCount = 0,
        long LikesCount = 0, long PublishedAt = 0, long UploadedAt = 0);

    internal static Task<byte[]> PreparePackCoverAsync(Stream source, double maxWidth = 960, double maxHeight = 720) =>
        Task.Run(() =>
        {
            if (source.Length > 12 * 1024 * 1024) throw new InvalidDataException();
            using var input = new SkiaSharp.SKManagedStream(source);
            using var codec = SkiaSharp.SKCodec.Create(input);
            if (codec == null || (long)codec.Info.Width * codec.Info.Height > 32000000) throw new InvalidDataException();
            using var bitmap = SkiaSharp.SKBitmap.Decode(codec) ?? throw new InvalidDataException();
            var factor = Math.Min(1d, Math.Min(maxWidth / bitmap.Width, maxHeight / bitmap.Height));
            using var scaled = bitmap.Resize(new SkiaSharp.SKImageInfo(Math.Max(1,(int)(bitmap.Width*factor)),
                Math.Max(1,(int)(bitmap.Height*factor))), SkiaSharp.SKFilterQuality.High) ?? throw new InvalidDataException();
            using var jpeg = scaled.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90) ?? throw new InvalidDataException();
            return jpeg.ToArray();
        });

    internal static async Task<Dictionary<string,JsonElement>> FindPackTracksAsync(string[] hashes, int session, CancellationToken ct)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (grant.Length != 43 || session != TimingUploadPage.SessionVersion)
            throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        var payload = JsonSerializer.SerializeToUtf8Bytes(hashes);
        grant += ":pack:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        using var body = new System.Net.Http.ByteArrayContent(payload);
        body.Headers.ContentType = new("application/x-mdt-pack-lookup");
        using var response = await UploadAsync(Http,body,grant,ct);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:ct);
        if (session != TimingUploadPage.SessionVersion)
            throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        if (!response.IsSuccessStatusCode || !data.TryGetProperty("matches",out var matches))
            throw new InvalidOperationException(data.TryGetProperty("error",out var error) ? error.GetString()
                : I18nService.Instance["Pack_SaveFailed"]);
        return matches.EnumerateArray().ToDictionary(m => m.GetProperty("id").GetString()!);
    }

    internal static async Task<(int Reused, bool Published)> SubmitPackAsync(string title,string description,byte[] image,
        List<object> imports,int session,CancellationToken ct)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (grant.Length != 43 || session != TimingUploadPage.SessionVersion)
            throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { packUid=0,title,description,image,imports });
        var remaining = imports.Count;
        while (true)
        {
            if (session != TimingUploadPage.SessionVersion)
                throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
            var proof = grant + ":pack:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
            using var body = new System.Net.Http.ByteArrayContent(payload);
            body.Headers.ContentType = new("application/json");
            using var response = await UploadAsync(Http,body,proof,ct);
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:ct);
            if (response.IsSuccessStatusCode && data.TryGetProperty("published",out var live) && live.GetBoolean())
            {
                InvalidatePackCatalog();
                return (data.GetProperty("reused").GetInt32(), true);
            }
            if (!response.IsSuccessStatusCode || !data.TryGetProperty("pending",out var value) || !value.GetBoolean())
                throw new InvalidOperationException(data.TryGetProperty("error",out var error) ? error.GetString()
                    : I18nService.Instance["Pack_SaveFailed"]);
            ZoneListCache.Clear(ZoneList.Packs);
            if (!data.TryGetProperty("remaining",out var left))
                return (data.TryGetProperty("reused",out var count) ? count.GetInt32() : 0, false);
            if (!left.TryGetInt32(out var next) || next <= 0 || next >= remaining ||
                data.GetProperty("id").GetString() is not { Length: 64 } ticket || !ticket.All(char.IsAsciiHexDigit))
                throw new InvalidDataException(I18nService.Instance["Pack_SaveFailed"]);
            remaining = next;
            payload = JsonSerializer.SerializeToUtf8Bytes(new { continuePack = ticket });
        }
    }

    internal static async Task<bool> SavePackAsync(long uid, string? version, long[] tracks, byte[]? image,
        bool series, string? description, CancellationToken ct, string? title = null)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (grant.Length != 43) throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        var payload = new Dictionary<string, object?>
        {
            ["packUid"] = uid, ["version"] = version, ["tracks"] = tracks, ["image"] = image, ["series"] = series
        };
        if (description != null) payload["description"] = description;
        if (title != null) payload["title"] = title;
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        grant += ":pack:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
        using var response = await UploadAsync(Http, new System.Net.Http.ByteArrayContent(body), grant, ct);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (response.IsSuccessStatusCode && data.TryGetProperty("pending", out var pending) && pending.ValueKind == JsonValueKind.True)
        {
            ZoneListCache.Clear(ZoneList.Packs);
            return true;
        }
        if (uid == 0 || !response.IsSuccessStatusCode || !data.TryGetProperty("saved", out var saved) || saved.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException(data.TryGetProperty("error", out var error)
                ? error.GetString() : I18nService.Instance["Pack_SaveFailed"]);
        InvalidatePackCatalog();
        return false;
    }

    private sealed record PackPage(List<PackInfo> Packs, int Page, int Total, int TotalPages);

    private static readonly PublicCache<IReadOnlyList<PackInfo>> PackCatalog = new(TimeSpan.FromSeconds(90));
    private static int _catalogRevision;
    internal static int CatalogRevision => Volatile.Read(ref _catalogRevision);

    internal static void InvalidatePackCatalog()
    {
        ZoneListCache.Clear(ZoneList.Packs,ZoneList.Tracks,ZoneList.Assets,ZoneList.Authors,ZoneList.Favorites);
        PackCatalog.Clear();
        Interlocked.Increment(ref _catalogRevision);
    }

    internal static Task<IReadOnlyList<PackInfo>> FetchPacksAsync(CancellationToken ct, bool refresh = false) =>
        PackCatalog.GetAsync(ReadPacksAsync, ct, refresh);

    private static async Task<IReadOnlyList<PackInfo>> ReadPacksAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var packs = new List<PackInfo>();
        var seen = new HashSet<long>();
        // Read all pages before grouping. Editions in the same series may cross a page boundary.
        for (var page = 1; ; page++)
        {
            var data = await ListHttp.GetFromJsonAsync<JsonElement>($"{Api}charts?delivery=cdn-v1&packs=1&page={page}", timeout.Token);
            if (page == 1 && !data.TryGetProperty("packs", out _) && data.TryGetProperty("charts", out _))
                return []; // Older servers ignore unknown filters and return the singles feed.
            var result = data.Deserialize<PackPage>(JsonSerializerOptions.Web);
            if (result is not { Packs: not null, TotalPages: > 0 and <= 100, Total: >= 0 } ||
                result.Page != page || result.TotalPages < page ||
                result.Packs.Any(p => p.PackUid <= 0 || !seen.Add(p.PackUid) ||
                    string.IsNullOrWhiteSpace(p.Title) || p.ChartCount <= 0 || p.Size < 0))
                throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
            packs.AddRange(result.Packs);
            if (page != result.TotalPages) continue;
            if (packs.Count != result.Total) throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
            return packs;
        }
    }

    internal static async Task<ChartListing> FetchPackTracksAsync(long packUid, CancellationToken ct, string? version = null, bool refresh = false)
    {
        var tracks = new List<TimingZoneChart>();
        var seen = new HashSet<long>();
        var transfers = true;
        for (var page = 1; ; page++)
        {
            var url = $"{Api}charts?delivery=cdn-v1&pack={packUid}&page={page}";
            var data = await ZoneListCache.ReadAsync(ZoneList.Tracks,$"{packUid}:{version}:{page}","charts",
                token => ListHttp.GetFromJsonAsync<JsonElement>(url,token),ct,refresh).ConfigureAwait(false);
            if (!data.TryGetProperty("packUid", out var id) || !id.TryGetInt64(out var actual) || actual != packUid)
                throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
            var result = data.Deserialize<ChartPage>(JsonSerializerOptions.Web);
            if (result is not { Charts: not null, TotalPages: > 0 and <= 100 } || result.TotalPages < page)
                throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
            transfers &= result.TransfersEnabled;
            foreach (var chart in result.Charts)
            {
                if (chart.Uid <= 0 || !seen.Add(chart.Uid))
                    throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
                PrepareChart(chart, result.TransfersEnabled, result.CommunityEnabled);
                tracks.Add(chart);
            }
            if (page != result.TotalPages) continue;
            if (tracks.Count != data.GetProperty("total").GetInt32())
                throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
            return new(tracks, result.TotalPages, transfers, false);
        }
    }
}
