using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MdModManager.Services;

internal sealed record ClientFile(string Kind, string Hash, long Size, string Version);
internal sealed record ClientDelta(string From, string Target, long Length, ClientFile Patch);
internal sealed record ClientRelease(int Format, string Version, string Target, ClientFile[] Setup, ClientDelta[] Updates)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,ClientFile>? LoaderParts { get; init; }
    internal const string Publisher = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEuT8oPIF8V9O4ddc/sDvAPerhqxuxvxJczyoDeEB/Aa06M0QuZ4nW0s3ZKj8Cf92KUpdz9CdHzM4gkdl58eK70w==";
    internal sealed record Envelope(byte[] Payload, byte[] Signature);

    internal static ClientRelease Verify(byte[] json)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(json) ?? throw new InvalidDataException();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Publisher),out _);
        if (!key.VerifyData(envelope.Payload,envelope.Signature,HashAlgorithmName.SHA256))
            throw new InvalidDataException("发布清单签名无效。");
        var release = JsonSerializer.Deserialize<ClientRelease>(envelope.Payload);
        if (release is not { Format:1, Setup.Length:3, Target.Length:64, Updates.Length: <= 512 } ||
            !System.Version.TryParse(release.Version,out _))
            throw new InvalidDataException("请使用新版喵斯兔。");
        return release;
    }

    internal static string Digest(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    // The signed manifest bounds both input and output. Copy runs refer only to the verified base.
    internal static void Apply(string source,string patch,string destination,ClientDelta step,CancellationToken ct)
    {
        using var basis = File.OpenRead(source);
        using var input = File.OpenRead(patch);
        if (step.Length is <= 0 or > 536870912 || input.Length != step.Patch.Size ||
            Digest(input)!=step.Patch.Hash || Digest(basis)!=step.From)
            throw new InvalidDataException("程序版本或增量包校验失败。");
        input.Position = 0;
        using var decoded = new BrotliStream(input,CompressionMode.Decompress);
        using var reader = new BinaryReader(decoded);
        using var output = new FileStream(destination,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        var buffer = new byte[131072];
        int records = 0;
        while (output.Position < step.Length)
        {
            ct.ThrowIfCancellationRequested();
            long offset = reader.ReadInt64();
            int length = reader.ReadInt32();
            if (++records > 1000000 || length <= 0 || length > step.Length-output.Position ||
                offset < -1 || (offset >= 0 && offset > basis.Length-length))
                throw new InvalidDataException("增量包内容无效。");
            if (offset >= 0) basis.Position = offset;
            Stream from = offset < 0 ? decoded : basis;
            while (length > 0)
            {
                int n = Math.Min(buffer.Length,length);
                from.ReadExactly(buffer.AsSpan(0,n));
                output.Write(buffer,0,n);
                length -= n;
            }
        }
        output.Position = 0;
        if (decoded.ReadByte()!=-1 || Digest(output)!=step.Target)
            throw new InvalidDataException("增量还原后文件校验失败，已保留当前版本。");
    }
}
