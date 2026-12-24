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
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    private sealed record Item(string Sha256, int Size);
    private sealed record Grant(string Sha256, int Size, string Url, long? DownloadCount = null);
    private static volatile Dictionary<string, Item> _files = new(StringComparer.OrdinalIgnoreCase);
    private static string Api => TimingZoneService.Website + "api/";
    private static InvalidDataException Invalid() => new(I18nService.Instance["Mods_InvalidDownload"]);

    internal static async Task<string> CatalogAsync(CancellationToken ct)
    {
        var json = await Http.GetStringAsync(Api + "charts?mods=1", ct);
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
        _files = files;
        return json;
    }

    internal static string Reference(string relativePath, string? expected = null)
    {
        if (!relativePath.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase) ||
            !_files.TryGetValue(relativePath[5..], out var item) ||
            (!string.IsNullOrEmpty(expected) && item.Sha256 != expected)) throw Invalid();
        return Prefix + item.Sha256;
    }

    internal static async Task<byte[]> GetAsync(HttpClient external, string reference, CancellationToken ct = default,
        Action<long>? onVerifiedCount = null)
    {
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal))
            return await external.GetByteArrayAsync(reference, ct);
        var sha = reference[Prefix.Length..];
        var item = _files.Values.FirstOrDefault(x => x.Sha256 == sha) ?? throw Invalid();
        var route = "download/mods/" + sha;
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + route);
        TimingDevice.Sign(request, route);
        using var result = await Http.SendAsync(request, ct);
        if (!result.IsSuccessStatusCode) throw new IOException(I18nService.Instance["Mods_GrantFailed"]);
        var grant = await result.Content.ReadFromJsonAsync<Grant>(cancellationToken: ct);
        if (grant?.Sha256 != sha || grant.Size != item.Size ||
            !Uri.TryCreate(grant.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host != Host || uri.AbsolutePath != $"/mods/{sha}.dll") throw Invalid();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var direct = new HttpRequestMessage(HttpMethod.Get, uri);
        direct.Headers.Range = new RangeHeaderValue(0, item.Size - 1);
        try
        {
            using var file = await Http.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var range = file.Content.Headers.ContentRange;
            if (file.StatusCode != HttpStatusCode.PartialContent || range?.From != 0 ||
                range.To != item.Size - 1 || range.Length != item.Size ||
                file.Content.Headers.ContentLength != item.Size) throw Invalid();
            var bytes = new byte[item.Size];
            await using var stream = await file.Content.ReadAsStreamAsync(timeout.Token);
            await stream.ReadExactlyAsync(bytes, timeout.Token);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha) throw Invalid();
            if (grant.DownloadCount is >= 0) onVerifiedCount?.Invoke(grant.DownloadCount.Value);
            return bytes;
        }
        catch (HttpRequestException) { throw new IOException(I18nService.Instance["Mods_GrantFailed"]); }
    }
}
