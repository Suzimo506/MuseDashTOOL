using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;

namespace MdModManager.Services;

// Windows 用户级持久密钥。只导出公钥，不使用硬件序列号。
internal static class TimingDevice
{
    private static readonly Lock Gate = new();
    private const string KeyName = "MuseDashTOOL.Timing.v1";
    // 同一进程的游戏注册、通知重连和备用轮询共用一次启动标识。
    internal static readonly string LaunchId = Guid.NewGuid().ToString("N");

    private static CngKey OpenKey(string name = KeyName)
    {
        lock (Gate)
        {
            var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
            if (CngKey.Exists(name, provider)) return CngKey.Open(name, provider);
            return CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
            {
                Provider = provider, ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing
            });
        }
    }

    // 游戏只能使用单独的谱面交互密钥，登录凭据留在桌面端
    internal static async Task RegisterGameAsync(int session, CancellationToken ct)
    {
        if (!TimingUploadPage.GameBound || TimingZoneService.MailSessionPath() is not { } path) return;
        try
        {
            var name = "MuseDashTOOL.Chart.v1." + Path.GetFileNameWithoutExtension(path);
            var pub = await Task.Run(() =>
            {
                using var key = OpenKey(name);
                using var signer = new ECDsaCng(key);
                var q = signer.ExportParameters(false).Q;
                return Convert.ToHexStringLower([..q.X!, ..q.Y!]);
            }, ct);
            if (session != TimingUploadPage.SessionVersion || path != TimingZoneService.MailSessionPath()) return;
            await TimingUploadPage.SocialAsync<System.Text.Json.JsonElement>(
                new { assets = "gameCharts", @public = pub, launch = LaunchId }, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { RuntimeLog.Write("GameCharts", ex.GetType().Name); }
    }

    public static void Sign(HttpRequestMessage request, string path, byte[]? json = null, string grant = "", DateTimeOffset? serverTime = null)
    {
        using var key = OpenKey();
        using var signer = new ECDsaCng(key);
        var q = signer.ExportParameters(false).Q;
        var stamp = (serverTime ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var length = (request.Content?.Headers.ContentLength ?? 0).ToString(CultureInfo.InvariantCulture);
        var message = string.Join("\n", "mdt-zone-v1", request.Method.Method, "/api/" + path, stamp, nonce,
            request.Headers.Authorization?.ToString() ?? "", request.Headers.Range?.ToString() ?? "", grant,
            length, Convert.ToHexStringLower(SHA256.HashData(json ?? Array.Empty<byte>())));
        var signature = signer.SignData(Encoding.UTF8.GetBytes(message), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        request.Headers.Add("X-Zone-Key", Convert.ToBase64String([..q.X!, ..q.Y!]));
        request.Headers.Add("X-Zone-Time", stamp);
        request.Headers.Add("X-Zone-Nonce", nonce);
        request.Headers.Add("X-Zone-Sign", Convert.ToBase64String(signature));
        if (grant.Length != 0) request.Headers.Add("X-Zone-Upload", grant);
    }
}
