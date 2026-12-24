using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    // Identical covers in the browser, queue and detail view share a cache lane.
    private static readonly SemaphoreSlim[] MotionLanes = [new(1, 1), new(1, 1)];

    internal static async Task<Uri> MotionCoverAsync(string id, string hash, CancellationToken ct)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) ||
            hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        var path = Path.Combine(CacheDir, $"motion-{hash}.gif");
        var lane = MotionLanes[hash[0] % MotionLanes.Length];
        await lane.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: > 0 and <= 1048576 })
            {
                var cached = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                if (Convert.ToHexStringLower(SHA256.HashData(cached)) == hash) return new Uri(path);
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, CoverUrl(id) + "&motion=1");
            request.Headers.Add("X-Zone-Media", "cdn-v1");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType != "application/json") throw new InvalidDataException();
            var data = await FetchCdnMediaAsync(response.Content, false, ct, hash).ConfigureAwait(false);
            if (!data.AsSpan().StartsWith("GIF89a"u8)) throw new InvalidDataException();
            return new Uri(CacheWrite(path, data));
        }
        finally { lane.Release(); }
    }
}
