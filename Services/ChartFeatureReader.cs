using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class ChartFeatureReader
{
    private const int MaxBmsBytes = 3 * 1024 * 1024;

    internal static string? SceneId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var id = raw.AsSpan().Trim();
        if (id.StartsWith("scene_", StringComparison.OrdinalIgnoreCase)) id = id[6..];
        return int.TryParse(id, out int n) && n is >= 1 and <= 12 ? $"scene_{n:00}" : null;
    }

    internal static ChartFeatures Read(ZipArchive archive, List<string> labels, HashSet<string> scenes,
        ChartFeatures? cachedFeatures = null)
    {
        ChartFeatures flags = cachedFeatures ?? default;
        for (var i = labels.Count - 1; i >= 0; --i)
        {
            var marker = ChartFeatures.Marker(labels[i]);
            if (marker == default) continue;
            flags = flags.Merge(marker);
            labels.RemoveAt(i);
        }

        foreach (var entry in archive.Entries)
        {
            if (entry.Length == 0) continue;
            var name = entry.Name;
            if (name.Equals("video.mp4", StringComparison.OrdinalIgnoreCase))
                flags = flags with { HasVideo = true };
            else if (name.EndsWith(".talk", StringComparison.OrdinalIgnoreCase))
                flags = flags with { HasTalk = true };
            else if (name.EndsWith(".bms", StringComparison.OrdinalIgnoreCase)
                     && entry.Length <= MaxBmsBytes && ReadMap(entry, scenes, cachedFeatures.HasValue || flags.HasTiming))
                flags = flags with { HasTiming = true };
        }
        return flags;
    }

    private static bool ReadMap(ZipArchiveEntry entry, HashSet<string> scenes, bool headerOnly)
    {
        // Old indexes already have Timing flags. Only inflate the header to backfill scenes.
        int headerLength = Math.Min((int)entry.Length, 4096);
        int length = headerOnly ? headerLength : (int)entry.Length;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            using var stream = entry.Open();
            var bytes = buffer.AsSpan(0, length);
            stream.ReadExactly(bytes);
            // The map header may override info.json independently for each difficulty.
            foreach (var raw in Encoding.UTF8.GetString(bytes[..headerLength]).AsSpan().EnumerateLines())
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (!line.StartsWith("#GENRE", StringComparison.OrdinalIgnoreCase)) continue;
                if (SceneId(line[6..].ToString()) is { } scene) scenes.Add(scene);
                break;
            }
            if (headerOnly || (bytes.IndexOf("#BMD_TRACK"u8) < 0 && bytes.IndexOf("#bmd_track"u8) < 0)) return false;
            var rates = new Dictionary<TimingKey, double>();
            foreach (var raw in Encoding.UTF8.GetString(bytes).AsSpan().EnumerateLines())
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length > 65536 || !line.StartsWith("#BMD_TRACK", StringComparison.OrdinalIgnoreCase)) continue;
                if (TryTimingPoint(line.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
                    out var key, out var rate))
                    rates[key] = rate;
            }
            return rates.Values.Any(rate => rate != 1);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            // 单个难度不可读时仍允许管理其余谱面元数据。
            return false;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    // A reset replaces only a sample at the same position, layer and target.
    internal readonly record struct TimingKey(string Target, int Layer, int Measure, double Offset);

    internal static bool IsTimingTrack(string[] fields) =>
        fields.Length >= 4 && fields[0].Equals("#BMD_TRACK", StringComparison.OrdinalIgnoreCase)
        && fields[3] is "timing" or "scene";

    internal static bool TryTimingPoint(string[] fields, out TimingKey key, out double rate)
    {
        key = default;
        rate = 0;
        if (!IsTimingTrack(fields) || fields.Length is not (6 or 7) || fields[5] is not ("15" or "18"))
            return false;
        var position = fields[2].Split('/');
        if (position.Length != 2 || !int.TryParse(position[0], out var n) ||
            !int.TryParse(position[1], out var d) || n < 0 || n >= d ||
            !int.TryParse(fields[1], out var measure) || measure is < 0 or > 999 ||
            !int.TryParse(fields.ElementAtOrDefault(6) ?? "1", NumberStyles.None, CultureInfo.InvariantCulture, out var layer) ||
            layer is < 1 or > 256 ||
            !double.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out rate) ||
            rate is not (>= -9999 and <= 9999))
            return false;
        key = new(fields[3], layer, measure, (double)n / d);
        return true;
    }
}
