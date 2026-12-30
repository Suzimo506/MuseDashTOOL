using System.Security.Cryptography;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal sealed record ReplaySelection(ReplayInfo Info, byte[] Content, string Id);
internal sealed record ReplayIndex(IReadOnlyList<ReplayInfo> Entries, int Page, int Pages, int Total, int? Published, long? Downloads);
internal static class ReplayHubService
{
    private const int MaxFileSize = 50 * 1024 * 1024;
    private const long MaxDecodedSize = 512L * 1024 * 1024;
    private static string L(string key) => I18nService.Instance["HubX_" + key];

    private static FileStream OpenBounded(string path)
    {
        if (Path.GetExtension(path).Equals(".mdrp", StringComparison.OrdinalIgnoreCase)
            && File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
        {
            var file = File.OpenRead(path);
            if (file.Length is > 0 and <= MaxFileSize) return file;
            file.Dispose();
        }
        throw new InvalidDataException(L("Limit"));
    }

    internal static Task<ReplaySelection> InspectAsync(string? path, CancellationToken ct) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException(L("Limit"));
        try
        {
            using var file = OpenBounded(path);
            using (var stream = ReplayStorage.OpenRead(path, checkpoint: ct.ThrowIfCancellationRequested))
            {
                if (stream.Length > MaxDecodedSize) throw new InvalidDataException();
                ValidatePayload(stream, ct);
            }
            var card = ReplayCardReader.Read(path, ct);
            if (card.Result.Score < 0 || card.Result.MaxCombo < 0 || card.Result.Miss < 0 ||
                card.Result.Perfect < 0 || card.Result.Great < 0 || card.ChartUid.Length > 128)
                throw new InvalidDataException();
            ct.ThrowIfCancellationRequested();
            var content = new byte[checked((int)file.Length)];
            file.ReadExactly(content);
            var info = new ReplayInfo { Card = card, FileSize = content.Length, FilePath = Path.GetFileName(path) };
            return new ReplaySelection(info, content, Convert.ToHexStringLower(SHA256.HashData(content)));
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException(L("BadReplay"), e);
        }
    }, ct);

    // Inspect the entire JSON stream, including the input arrays after the metadata.
    // Native engine state and score authenticity are still the game's responsibility.
    private static void ValidatePayload(Stream stream, CancellationToken ct)
    {
        var state = new JsonReaderState();
        var buffer = new byte[128 * 1024];
        int remaining = 0, steps = 0, ids = 0, times = 0;
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string field = "";
        bool complete = false, movement = false, expectMovement = false;
        bool timing = false, expectTiming = false;
        long lastTrigger = -10_000_000;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, remaining, buffer.Length - remaining);
            bool final = read == 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, remaining + read), final, state);
            while (reader.Read())
            {
                if (reader.CurrentDepth == 0)
                {
                    if (reader.TokenType == JsonTokenType.EndObject) complete = true;
                    else if (reader.TokenType != JsonTokenType.StartObject) throw new InvalidDataException();
                }
                else if (reader.CurrentDepth == 1)
                {
                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        field = reader.GetString()!.ToLowerInvariant();
                        if (fields.Count >= 128 || !fields.Add(field)) throw new InvalidDataException();
                    }
                    else if (field is "nativesteps" or "triggerids" or "triggertimesmicroseconds"
                        && reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.EndArray))
                        throw new InvalidDataException();
                    else if (field is "initialstate" or "result" && reader.TokenType is not
                        (JsonTokenType.StartObject or JsonTokenType.EndObject)) throw new InvalidDataException();
                }
                else if (reader.CurrentDepth == 2)
                {
                    switch (field)
                    {
                        case "nativesteps":
                            if (reader.TokenType == JsonTokenType.StartObject) { steps++; timing = false; }
                            else if (reader.TokenType != JsonTokenType.EndObject || !timing) throw new InvalidDataException();
                            break;
                        case "triggerids":
                            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetUInt32(out var id)
                                || id > 3 || ++ids > 300000) throw new InvalidDataException();
                            break;
                        case "triggertimesmicroseconds":
                            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out var time)
                                || time < lastTrigger || time > 86_400_000_000 || ++times > 300000)
                                throw new InvalidDataException();
                            lastTrigger = time;
                            break;
                        case "initialstate":
                            if (expectMovement)
                            {
                                if (reader.TokenType != JsonTokenType.StartObject || movement) throw new InvalidDataException();
                                movement = true;
                            }
                            expectMovement = reader.TokenType == JsonTokenType.PropertyName &&
                                (reader.ValueTextEquals("movement"u8) || reader.ValueTextEquals("Movement"u8));
                            break;
                    }
                }
                else if (reader.CurrentDepth == 3 && field == "nativesteps")
                {
                    if (expectTiming)
                    {
                        if (reader.TokenType != JsonTokenType.StartObject || timing) throw new InvalidDataException();
                        timing = true;
                    }
                    expectTiming = reader.TokenType == JsonTokenType.PropertyName &&
                        (reader.ValueTextEquals("inputTiming"u8) || reader.ValueTextEquals("InputTiming"u8));
                }
            }
            int consumed = (int)reader.BytesConsumed;
            state = reader.CurrentState;
            remaining += read - consumed;
            if (remaining >= buffer.Length) throw new InvalidDataException();
            if (final)
            {
                if (!complete || remaining != 0 || !movement || steps == 0 || times != ids ||
                    !fields.Contains("triggerids") || !fields.Contains("triggertimesmicroseconds"))
                    throw new InvalidDataException();
                return;
            }
            if (remaining > 0) Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
        }
    }

    private sealed record Row(string Id, long Size, ReplayCardInfo Card, bool Mine, string Uploader, string? Profile, string? UploaderPortrait, long DownloadCount = 0, long UploadedAt = 0);

    internal static async Task<ReplayIndex> ListAsync(int page, string q, int sort, ReplayFilter filter, string? author, bool mine, CancellationToken ct)
    {
        var json = await TimingZoneService.ReplayPageAsync(page, q, sort, filter, author, mine, ct);
        var rows = json.GetProperty("replays").Deserialize<Row[]>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
        var entries = rows.Select(row => new ReplayInfo
        {
            FilePath = row.Id + ".mdrp", PublicReplayId = row.Id, FileSize = row.Size, Card = row.Card, DownloadCount = row.DownloadCount,
            CanWithdraw = mine && row.Mine, Uploader = row.Uploader, UploaderProfile = row.Profile, UploadedAt = row.UploadedAt,
            UploaderPortrait = row.Profile is { Length: 32 } ? new AvatarRef(row.Profile, 0, row.UploaderPortrait) : null
        }).ToArray();
        return new ReplayIndex(entries, json.GetProperty("page").GetInt32(), json.GetProperty("pages").GetInt32(),
            json.GetProperty("total").GetInt32(),
            json.TryGetProperty("published", out var count) ? count.GetInt32() : null,
            json.TryGetProperty("downloads", out var downloads) ? downloads.GetInt64() : null);
    }

    internal static async Task<bool> DownloadAsync(ReplayInfo entry, string gamePath, CancellationToken cancellation)
    {
        string id = Path.GetFileNameWithoutExtension(entry.FilePath);
        var target = ReplayService.GetDirectory(gamePath);
        if (await Task.Run(() =>
        {
            if (!Directory.Exists(target)) return false;
            foreach (var existing in new DirectoryInfo(target).EnumerateFiles("*.mdrp"))
            {
                cancellation.ThrowIfCancellationRequested();
                if ((existing.Attributes & FileAttributes.ReparsePoint) != 0 || existing.Length != entry.FileSize) continue;
                using var other = File.OpenRead(existing.FullName);
                if (Convert.ToHexStringLower(SHA256.HashData(other)) == id) return true;
            }
            return false;
        }, cancellation)) return false;
        var bytes = await CommunityFiles.DownloadAsync(id, false, cancellation, count => entry.DownloadCount = count);
        var temp = Directory.CreateTempSubdirectory("mdt-replay-");
        var path = Path.Combine(temp.FullName, id + ".mdrp");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, cancellation);
            using var input = OpenBounded(path);
            if ((await InspectAsync(path, cancellation)).Id != id) throw new InvalidDataException(L("BadReplay"));
            return await Task.Run(() => new ReplayService().Import(path, gamePath, cancellation), cancellation);
        }
        finally
        {
            File.Delete(path);
            temp.Delete();
        }
    }
}
