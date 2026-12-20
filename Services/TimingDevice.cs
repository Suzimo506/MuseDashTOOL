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

    private static CngKey OpenKey()
    {
        lock (Gate)
        {
            var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
            if (CngKey.Exists(KeyName, provider)) return CngKey.Open(KeyName, provider);
            return CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters
            {
                Provider = provider, ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing
            });
        }
    }

    public static void Sign(HttpRequestMessage request, string path, byte[]? json = null, string grant = "")
    {
        using var key = OpenKey();
        using var signer = new ECDsaCng(key);
        var q = signer.ExportParameters(false).Q;
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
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
