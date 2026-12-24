using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class ChartFeatureReader
{
    private const int MaxBmsBytes = 3 * 1024 * 1024;

    internal static ChartFeatures Read(ZipArchive archive, List<string> labels)
    {
        ChartFeatures flags = default;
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
            else if (!flags.HasTiming && name.EndsWith(".bms", StringComparison.OrdinalIgnoreCase)
                     && entry.Length <= MaxBmsBytes && HasTiming(entry))
                flags = flags with { HasTiming = true };
        }
        return flags;
    }

    private static bool HasTiming(ZipArchiveEntry entry)
    {
        // 先按字节找轨道，普通谱面不生成 BMS 字符串，也不解压图片和音频。
        var buffer = ArrayPool<byte>.Shared.Rent((int)entry.Length);
        try
        {
            using var stream = entry.Open();
            var bytes = buffer.AsSpan(0, (int)entry.Length);
            stream.ReadExactly(bytes);
            if (bytes.IndexOf("#BMD_TRACK"u8) < 0 && bytes.IndexOf("#bmd_track"u8) < 0) return false;
            var rates = new Dictionary<(int, int, double), double>();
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

    internal static bool TryTimingPoint(string[] fields, out (int Layer, int Measure, double Offset) key, out double rate)
    {
        key = default;
        rate = 0;
        if (fields.Length < 5 || !fields[0].Equals("#BMD_TRACK", StringComparison.OrdinalIgnoreCase)
            || fields[3] != "timing") return false;
        var position = fields[2].Split('/');
        if (position.Length != 2 || !int.TryParse(position[0], out var n) ||
            !int.TryParse(position[1], out var d) || n < 0 || n >= d ||
            !int.TryParse(fields[1], out var measure) ||
            !int.TryParse(fields.ElementAtOrDefault(6) ?? "1", out var layer) ||
            !double.TryParse(fields[4], CultureInfo.InvariantCulture, out rate) || !double.IsFinite(rate))
            return false;
        key = (layer, measure, (double)n / d);
        return true;
    }
}
