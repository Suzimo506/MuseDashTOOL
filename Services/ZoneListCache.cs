using System.Text;
using System.Text.Json;

namespace MdModManager.Services;

internal enum ZoneList { Assets, Authors, Packs, Tracks, Mods, Replays, Favorites, Lobby, Community }

// Only list snapshots. Keep account data in RAM and deserialize new UI models on each read.
internal static class ZoneListCache
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxEntries = 32;
    private readonly record struct Key(ZoneList Kind, int Session, string Query);
    private sealed record Snapshot(JsonElement Data, long Until, int Bytes, long Used);
    private static readonly object Gate = new();
    private static readonly Dictionary<Key,Snapshot> Saved = [];
    private static readonly Dictionary<Key,Lazy<Task<JsonElement>>> Pending = [];
    private static long _clock;

    internal static void Clear(params ZoneList[] kinds)
    {
        lock (Gate)
        {
            if (kinds.Length == 0) { Saved.Clear(); Pending.Clear(); return; }
            foreach (var k in Saved.Keys.Where(k => kinds.Contains(k.Kind)).ToArray()) Saved.Remove(k);
            foreach (var k in Pending.Keys.Where(k => kinds.Contains(k.Kind)).ToArray()) Pending.Remove(k);
        }
    }

    internal static async Task<JsonElement> ReadAsync(ZoneList kind, string query, string array,
        Func<CancellationToken, Task<JsonElement>> load, CancellationToken ct, bool refresh = false)
    {
        ct.ThrowIfCancellationRequested();
        var key = new Key(kind,TimingUploadPage.SessionVersion,query);
        Lazy<Task<JsonElement>>? work;
        lock (Gate)
        {
            if (!refresh && Saved.TryGetValue(key,out var hit) && hit.Until > Environment.TickCount64)
            {
                Saved[key] = hit with { Used = ++_clock };
                return hit.Data;
            }
            Saved.Remove(key);
            if (!Pending.TryGetValue(key,out work))
            {
                work = new(() => FetchAsync(key,work!,array,load));
                if (Pending.Count < 16) Pending.Add(key,work);
            }
        }
        // One view leaving should not cancel another view waiting for the same page.
        var value = await work.Value.WaitAsync(ct).ConfigureAwait(false);
        if (key.Session != TimingUploadPage.SessionVersion) throw new OperationCanceledException();
        return value;
    }

    private static async Task<JsonElement> FetchAsync(Key key, Lazy<Task<JsonElement>> work, string array,
        Func<CancellationToken, Task<JsonElement>> load)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var data = await load(timeout.Token).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(array,out var list)
                || list.ValueKind != JsonValueKind.Array) return data;
            var bytes = Encoding.UTF8.GetByteCount(data.GetRawText()) + key.Query.Length * 2;
            if (bytes > 512 * 1024) return data;
            var seconds = key.Kind switch
            {
                ZoneList.Community or ZoneList.Packs => 15,
                ZoneList.Mods or ZoneList.Replays or ZoneList.Lobby => 30,
                ZoneList.Tracks => 90,
                _ => 45
            };
            lock (Gate)
            {
                // Invalidated in-flight reads must not repopulate a new session or overwrite edits.
                if (Pending.GetValueOrDefault(key) != work) return data;
                var now = Environment.TickCount64;
                foreach (var k in Saved.Where(e => e.Value.Until <= now).Select(e => e.Key).ToArray()) Saved.Remove(k);
                Saved[key] = new(data,now + seconds * 1000,bytes,++_clock);
                while (Saved.Count > MaxEntries || Saved.Values.Sum(v => v.Bytes) > MaxBytes)
                    Saved.Remove(Saved.MinBy(e => e.Value.Used).Key);
            }
            return data;
        }
        finally
        {
            lock (Gate)
                if (Pending.GetValueOrDefault(key) == work) Pending.Remove(key);
        }
    }
}
