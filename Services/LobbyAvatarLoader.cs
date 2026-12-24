using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class LobbyAvatarLoader
{
    // Called under CommunityAvatar's single lobby lane, after memory and disk misses.
    private static long _nextRequest;
    private const int MaxBytes = 48 * 1024;

    // Session-only references let older matches reuse known faces without querying by UID.
    private static readonly Dictionary<string, string> Seen = new(StringComparer.Ordinal);

    internal static void Remember(string uid, string name)
    {
        lock (Seen)
        {
            if (Seen.Count >= 256 && !Seen.ContainsKey(uid)) Seen.Remove(Seen.Keys.First());
            Seen[uid] = name;
        }
    }

    internal static AvatarRef? ForHistory(string? uid, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(uid))
            lock (Seen) name = Seen.GetValueOrDefault(uid);
        if (string.IsNullOrWhiteSpace(name)) return null;
        return new AvatarRef("", -1, name == "head_0" ? "native_head_0" : name) { LocalOnly = true };
    }

    internal static async Task<byte[]?> FetchAsync(LobbyAvatarSource? player, string name, CancellationToken ct)
    {
        if (name.Length != 23 || !name.StartsWith("avatar_", StringComparison.Ordinal) ||
            !name[7..].All(char.IsAsciiHexDigit)) return null;

        var game = Ioc.Default.GetService<IConfigService>()?.Config.GamePath;
        if (!string.IsNullOrEmpty(game) && Path.IsPathFullyQualified(game))
        {
            foreach (var mod in new[] { "CamPlus", "BetterMD" })
            try
            {
                var file = Path.Combine(game, "UserData", mod, "Avatars", name + ".png");
                if (new FileInfo(file) is { Exists: true, Length: > 0 and <= MaxBytes })
                {
                    var saved = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
                    if (Matches(saved, name)) return saved;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        if (player == null) return null;
        var service = Ioc.Default.GetService<IEnsembleLobbyService>();
        if (service == null) return null;
        var wait = _nextRequest - Environment.TickCount64;
        if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _nextRequest = Environment.TickCount64 + Random.Shared.Next(550, 850);
        var encoded = await service.GetAvatarAsync(player.NodeId, player.RoomId, player.Uid, name, ct).ConfigureAwait(false);
        if (encoded is not { Length: > 0 and <= 65536 })
        {
            _nextRequest = Environment.TickCount64 + Random.Shared.Next(2000, 3000);
            return null;
        }
        var bytes = Convert.FromBase64String(encoded);
        return Matches(bytes, name) ? bytes : null;
    }

    private static bool Matches(ReadOnlySpan<byte> bytes, string name)
    {
        if (bytes.Length is < 24 or > MaxBytes ||
            BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0AUL ||
            !bytes.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        return width is >= 64 and <= 160 && BinaryPrimitives.ReadInt32BigEndian(bytes[20..]) == width &&
               name.AsSpan(7).Equals(Convert.ToHexString(SHA256.HashData(bytes), 0, 8), StringComparison.OrdinalIgnoreCase);
    }
}
