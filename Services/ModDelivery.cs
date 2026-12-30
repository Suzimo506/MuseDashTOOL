using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace MdModManager.Services;

internal static class ModDelivery
{
    private const string Prefix = "mdt-mod:";
    private const string Host = "mdt-mods-1448412421.cos.ap-chengdu.myqcloud.com";
    private static readonly HttpClient Http = new(new SocketsHttpHandler
        { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip,
          PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    private sealed record Item(string Sha256, int Size);
    private sealed record Grant(string Sha256, int Size, string Url, long? DownloadCount = null, int Offset = 0);
    private sealed record CachedCatalog(EntityTagHeaderValue Tag, string Json);
    private static volatile CachedCatalog? _catalog;
    private static volatile HashSet<string> _betterMdConflicts = [];
    internal static IReadOnlySet<string> BetterMdConflicts => _betterMdConflicts;

    internal static HashSet<string> ReadConflicts(JsonElement root)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("betterMdConflicts", out var rules) &&
            rules.ValueKind == JsonValueKind.Array && rules.GetArrayLength() <= 128)
        {
            foreach (var rule in rules.EnumerateArray())
                if (rule.ValueKind == JsonValueKind.String && rule.GetString() is { Length: 64 } id &&
                    id.All(char.IsAsciiHexDigit))
                    result.Add(id);
        }
        return result;
    }
    private static volatile Dictionary<string, Item> _files = new(StringComparer.OrdinalIgnoreCase);
    private static string Api => TimingZoneService.Website + "api/";
    private static InvalidDataException Invalid(string key = "Mods_InvalidDownload", int status = 0)
    {
        RuntimeLog.Write("ModDelivery", "", key, status);
        return new InvalidDataException(string.Format(I18nService.Instance[key], status));
    }

    internal static async Task<string> CatalogAsync(CancellationToken ct)
    {
        // 只对不扣额度的清单自动重新获取一次。授权请求本身不能盲重发。
        try { return await LoadCatalogAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException { StatusCode: null or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout
                or HttpStatusCode.ServiceUnavailable } or OperationCanceledException or JsonException or InvalidDataException)
        {
            RuntimeLog.Write("ModDelivery", ex.GetType().Name, "CatalogRetry");
            await Task.Delay(400, ct);
            return await LoadCatalogAsync(ct);
        }
    }

    private static async Task<string> LoadCatalogAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + "charts?mods=1");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        var previous = _catalog;
        if (previous != null) request.Headers.IfNoneMatch.Add(previous.Tag);
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotModified && previous != null && previous == _catalog)
            return previous.Json;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("version").GetInt32() != 1) throw Invalid();
        var files = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in root.GetProperty("files").EnumerateObject())
        {
            var item = entry.Value.Deserialize<Item>(JsonSerializerOptions.Web);
            if (item is not { Size: > 0 and <= 33554432, Sha256.Length: 64 } ||
                !item.Sha256.All(char.IsAsciiHexDigit) || !entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                || entry.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !files.TryAdd(entry.Name, item))
                throw Invalid();
        }
        foreach (var mod in root.GetProperty("mods").EnumerateArray())
        {
            if (!files.TryGetValue(mod.GetProperty("fileName").GetString() ?? "", out var item)
                || mod.GetProperty("sha256").GetString() != item.Sha256) throw Invalid();
        }
        _betterMdConflicts = ReadConflicts(root);
        _files = files;
        _catalog = response.Headers.ETag is { } tag ? new(tag,json) : null;
        return json;
    }

    internal static string Reference(string relativePath, string? expected = null)
    {
        if (!relativePath.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        if (!_files.TryGetValue(relativePath[5..], out var item) ||
            (!string.IsNullOrEmpty(expected) && item.Sha256 != expected)) throw new ModCatalogChangedException();
        return Prefix + item.Sha256;
    }

    internal static async Task<long?> InstallAsync(HttpClient external, string reference, string target, CancellationToken ct = default)
    {
        if (reference.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var sha = reference[Prefix.Length..];
            var item = _files.Values.FirstOrDefault(x => x.Sha256 == sha) ?? throw new ModCatalogChangedException();
            if (await PackageCache.ReadAsync("mod",sha,item.Size,ct,target).ConfigureAwait(false) != null)
                return null;
        }
        long? count = null;
        var bytes = await GetAsync(external,reference,ct,value => count=value).ConfigureAwait(false);
        await SaveAsync(target,bytes,ct).ConfigureAwait(false);
        return count;
    }

    internal static async Task<byte[]> GetAsync(HttpClient external, string reference, CancellationToken ct = default,
        Action<long>? onVerifiedCount = null)
    {
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal))
            return await external.GetByteArrayAsync(reference, ct);
        var sha = reference[Prefix.Length..];
        var item = _files.Values.FirstOrDefault(x => x.Sha256 == sha) ?? throw new ModCatalogChangedException();
        var result = await Transfers.RunAsync(sha, token => DownloadAsync(item, token), ct);
        if (result.Count is >= 0) onVerifiedCount?.Invoke(result.Count.Value);
        return result.Bytes;
    }

    private static readonly ModTransfers Transfers = new();

    internal static async Task SaveAsync(string target, byte[] bytes, CancellationToken ct = default)
    {
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
                await output.WriteAsync(bytes, ct);
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try { File.Move(temp, target, overwrite: true); return; }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && attempt < 2)
                {
                    await Task.Delay(250 * (attempt + 1), ct);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Invalid("Mods_WriteFailed", ex.HResult & 0xffff);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RuntimeLog.Write("ModDelivery", ex.GetType().Name, "TempCleanup");
            }
        }
    }

    private static async Task<ModTransfers.Result> DownloadAsync(Item item, CancellationToken ct)
    {
        var sha = item.Sha256;
        if (await PackageCache.ReadAsync("mod",sha,item.Size,ct).ConfigureAwait(false) is { } cached)
            return new(cached,null);
        var partial = await PackageCache.ReadAsync("resume",sha,item.Size,ct).ConfigureAwait(false);
        var result = await TransferAsync(sha,item.Size,partial,ModTransfers.CreateClient,
            saved => PackageCache.Save("resume",sha,saved),ct).ConfigureAwait(false);
        PackageCache.Save("mod",sha,result.Bytes);
        return result;
    }

    internal static async Task<ModTransfers.Result> TransferAsync(string sha,int size,byte[]? partial,
        Func<HttpClient> createClient,Action<byte[]> checkpoint,CancellationToken ct)
    {
        var item = new Item(sha,size);
        long? count = null;
        for (int attempt=0; ; attempt++)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                using var http = createClient();
                var offset = partial?.Length ?? 0;
                var started = Stopwatch.GetTimestamp();
                var grant = await AuthorizeAsync(http,item,offset,ct).ConfigureAwait(false);
                count ??= grant.DownloadCount;
                var bytes = await FetchAsync(http,new Uri(grant.Url),item.Size,sha,started,ct,partial,
                    saved => { partial = saved; checkpoint(saved); }, canRenew: attempt==0).ConfigureAwait(false);
                return new(bytes,count);
            }
            catch (Interrupted) when (attempt==0 && !ct.IsCancellationRequested)
            {
                await Task.Delay(400,ct).ConfigureAwait(false);
            }
            catch (Interrupted) { throw new ModTransfers.Cooldown(Invalid("Mods_FileIncomplete"),15); }
            catch (InvalidDataException ex) { throw new ModTransfers.Cooldown(ex,15); }
        }
    }

    private static async Task<Grant> AuthorizeAsync(HttpClient http, Item item, int offset, CancellationToken ct, DateTimeOffset? serverTime = null)
    {
        var sha = item.Sha256;
        var route = "download/mods/" + sha;
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + route);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        if (offset>0) request.Headers.Range = new RangeHeaderValue(offset,item.Size-1);
        TimingDevice.Sign(request, route, serverTime: serverTime);
        Grant? grant;
        try { grant = await RequestGrantAsync(http, request, ct, serverTime == null); }
        catch (ClockSkew skew)
        {
            // 仅用本次 HTTPS 授权响应的时间重新签名一次，不修改本机时钟或其他请求。
            return await AuthorizeAsync(http,item,offset,ct,skew.ServerTime).ConfigureAwait(false);
        }
        if (grant?.Sha256 != sha || grant.Size != item.Size || grant.Offset != offset ||
            !Uri.TryCreate(grant.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host != Host || uri.AbsolutePath != $"/mods/{sha}.dll") throw Invalid("Mods_BadGrant");

        return grant;
    }

    internal sealed class Interrupted : Exception;

    internal static async Task<byte[]> FetchAsync(HttpClient http, Uri uri, int size, string sha, long started,
        CancellationToken ct, byte[]? partial = null, Action<byte[]>? checkpoint = null, bool canRenew = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                // 短暂断连先在原授权内重试，超时或 COS 拒绝时最多重新授权一次。
                using var direct = new HttpRequestMessage(HttpMethod.Get, uri);
                direct.Headers.Range = new RangeHeaderValue(partial?.Length ?? 0, size - 1);
                direct.Headers.AcceptEncoding.ParseAdd("identity");
                direct.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoTransform = true };
                try
                {
                    using var headers = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    headers.CancelAfter(TimeSpan.FromSeconds(25));
                    using var file = await http.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, headers.Token);
                    headers.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (canRenew && file.Headers.RetryAfter == null &&
                        file.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
                        throw new Interrupted();
                    if (attempt == 0 && file.StatusCode is (HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) &&
                        file.Headers.RetryAfter == null && Stopwatch.GetElapsedTime(started).TotalSeconds < 15)
                        throw new HttpRequestException("Transient response", null, file.StatusCode);
                    return await ReadVerifiedAsync(file, size, sha, timeout.Token, partial, checkpoint);
                }
                catch (Exception ex) when (attempt == 0 && !timeout.IsCancellationRequested &&
                    Stopwatch.GetElapsedTime(started).TotalSeconds < 15 &&
                    ex is IOException or OperationCanceledException or HttpRequestException)
                {
                    RuntimeLog.Write("ModDelivery", ex.GetType().Name, "TransferRetry");
                    await Task.Delay(400, timeout.Token);
                }
            }
        }
        catch (OperationCanceledException) when (canRenew && !ct.IsCancellationRequested) { throw new Interrupted(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid("Mods_FileTimeout"); }
        catch (HttpRequestException) { throw Invalid("Mods_FileNetwork"); }
        catch (IOException) { throw Invalid("Mods_FileIncomplete"); }
    }

    private sealed class ClockSkew(DateTimeOffset time) : Exception
    {
        public DateTimeOffset ServerTime => time;
    }

    private static async Task<Grant?> RequestGrantAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct, bool checkClock)
    {
        try
        {
            using var result = await http.SendAsync(request, ct);
            if (checkClock && result.StatusCode == HttpStatusCode.Unauthorized && result.Headers.Date is { } date &&
                (date - DateTimeOffset.UtcNow).Duration() > TimeSpan.FromMinutes(2))
                throw new ClockSkew(date);
            if (result.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var seconds = (int)Math.Clamp(result.Headers.RetryAfter?.Delta?.TotalSeconds ?? 60, 1, 300);
                throw new ModTransfers.Cooldown(Invalid("Mods_GrantLimited", 429), seconds);
            }
            if (result.StatusCode == HttpStatusCode.NotFound)
                throw new ModCatalogChangedException();
            if (result.StatusCode == HttpStatusCode.Forbidden) throw Invalid("Mods_GrantDenied", 403);
            if (!result.IsSuccessStatusCode)
                throw Invalid("Mods_GrantStatus", (int)result.StatusCode);
            return await result.Content.ReadFromJsonAsync<Grant>(cancellationToken: ct);
        }
        catch (JsonException) { throw Invalid("Mods_BadGrant"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid("Mods_GrantFailed"); }
        catch (HttpRequestException) { throw Invalid("Mods_GrantFailed"); }
    }

    private static async Task<byte[]> ReadVerifiedAsync(HttpResponseMessage file, int size, string sha, CancellationToken ct,
        byte[]? partial, Action<byte[]>? checkpoint)
    {
        var status = (int)file.StatusCode;
        if (file.StatusCode == HttpStatusCode.Forbidden) throw Invalid("Mods_FileDenied", status);
        if (file.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK))
            throw Invalid("Mods_FileStatus", status);

        // 续传只接受签发范围完全相同的 206 响应，最后仍校验完整文件。
        int start = partial?.Length ?? 0;
        var headers = file.Content.Headers;
        var range = headers.ContentRange;
        if ((headers.ContentLength is long length && length != size-start) ||
            headers.ContentEncoding.Any(x => !x.Equals("identity", StringComparison.OrdinalIgnoreCase)) ||
            (file.StatusCode == HttpStatusCode.OK ? start!=0 || headers.Contains("Content-Range") :
                range == null || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                range.From != start || range.To != size - 1 || range.Length != size))
            throw Invalid("Mods_FileIncomplete", status);
        var bytes = new byte[size];
        await using var stream = await file.Content.ReadAsStreamAsync(ct);
        partial?.CopyTo(bytes,0);
        var position = start;
        try
        {
            while (position < size)
            {
                int read = await stream.ReadAsync(bytes.AsMemory(position),ct);
                if (read == 0) throw new EndOfStreamException();
                position += read;
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            if (checkpoint == null || position < 65536 || position == start) throw;
            checkpoint(bytes[..position]);
            ct.ThrowIfCancellationRequested();
            throw new Interrupted();
        }
        // 分块传输可能没有 Content-Length；必须恰好读到目录声明的大小且已经结束。
        if (await stream.ReadAsync(new byte[1], ct) != 0) throw Invalid("Mods_FileIncomplete", status);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha)
        {
            if (start>0) PackageCache.RemovePartial(sha);
            throw Invalid("Mods_FileHash", status);
        }
        return bytes;
    }
}
