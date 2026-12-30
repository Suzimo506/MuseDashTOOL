using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;

namespace MdModManager.Services;

public sealed record UploadSheet(int Slot, string Level, string Charter, string Bpm, int Notes, bool Timing, bool Talk);

internal sealed record UploadPreview(string Song, string Artist, string Bpm, string Scene, string Audio, bool HasDemo,
    bool HasVideo, IReadOnlyList<UploadSheet> Maps, Bitmap Cover, IReadOnlyList<UploadPart> Files)
{
    public string Sheets => $"BPM {Bpm}\n" + string.Join("\n", Maps.Select(m => $"Lv. {m.Level}   ·   {m.Charter}   ·   {m.Notes} Notes"));
    private const int MiB = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Allowed = new(
        @"\A(?:info\.json|map[1-5]\.(?:bms|talk)|mdt-map[1-5]-keyframes\.json|(?:demo|music[1-5]?)\.(?:ogg|mp3|flac|wav)|cover\.(?:png|jpe?g|gif|webp)|cinema\.json|video\.mp4)\z",
        RegexOptions.CultureInvariant);

    private static void Check(bool valid, string message = "谱面包损坏或格式不受支持。")
    {
        if (!valid) throw new InvalidDataException(message);
    }

    public static UploadPreview Read(byte[] bytes)
    {
        Check(bytes.Length is > 22 and <= 50 * MiB, "文件为空或超过 50 MB。");
        int end = bytes.Length - 22;
        Check(bytes.AsSpan(0, 4).SequenceEqual("PK\x03\x04"u8) &&
              bytes.AsSpan(end, 4).SequenceEqual("PK\x05\x06"u8) &&
              BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(end + 20)) == 0);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(end + 10));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 12));
        Check(count is > 0 and <= 32 && size <= 65536 &&
              end - size == BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16)));
        using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read, false, Utf8);
        Check(archive.Entries.Count == count);
        var entries = new Dictionary<string, ZipArchiveEntry>();
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.ToLowerInvariant();
            Check(Allowed.IsMatch(name), "谱面内含不支持的文件：" + name[..Math.Min(70, name.Length)]);
            Check(entries.TryAdd(name, entry) && entry.Length > 0 && entry.Length <= entry.CompressedLength * 300);
            int limit = name == "info.json" ? 131072 :
                Path.GetExtension(name) is ".bms" or ".talk" or ".json" ? 3 * MiB : 50 * MiB;
            total += entry.Length;
            Check(total <= 64 * MiB && entry.Length <= limit, "解压后的文件过大。");
        }

        var cover = entries.FirstOrDefault(x => x.Key.StartsWith("cover.", StringComparison.Ordinal)).Value;
        Check(entries.ContainsKey("info.json") && cover != null &&
              entries.Keys.Any(x => x.StartsWith("music.", StringComparison.Ordinal)), "缺少 info.json、封面或主音频。");
        using var info = JsonDocument.Parse(ReadText(entries["info.json"]));
        string Get(string key) => info.RootElement.TryGetProperty(key, out var value) ? value.ToString().Trim() : "";
        string song = Get("name"), artist = Get("author"), bpm = Get("bpm");
        Check(song.Length > 0 && artist.Length > 0, "请填写曲名和曲师。");
        var maps = new List<UploadSheet>();
        bool selectable = false;
        string scene = Get("scene");
        for (int slot = 1; slot <= 5; ++slot)
        {
            if (!entries.TryGetValue($"map{slot}.bms", out var entry)) continue;
            var sheet = Inspect(ReadText(entry));
            string mapBpm = sheet.Bpm.ToString("0.###", CultureInfo.InvariantCulture);
            if (bpm.Length == 0) bpm = mapBpm;
            if (scene.Length == 0) scene = sheet.Scene;
            string level = Get($"difficulty{slot}");
            if (level is not ("" or "0")) selectable = true;
            string charter = Get($"levelDesigner{slot}");
            if (charter.Length == 0) charter = Get("levelDesigner");
            if (charter.Length == 0) charter = Get("charter");
            maps.Add(new(slot, level is "" or "0" ? "—" : level, charter.Length > 0 ? charter : "—",
                mapBpm, sheet.Notes, sheet.Timing, entries.ContainsKey($"map{slot}.talk")));
        }
        Check(maps.Count > 0, "未找到 map1–5.bms。");
        Check(selectable, "谱面至少需要一个可选难度。");
        using var image = cover!.Open();
        using var stream = new MemoryStream();
        image.CopyTo(stream);
        stream.Position = 0;
        var music = entries.Keys.First(name => name.StartsWith("music.", StringComparison.Ordinal));
        return new UploadPreview(song, artist, bpm, scene, Path.GetExtension(music)[1..].ToUpperInvariant(),
            entries.Keys.Any(name => name.StartsWith("demo.", StringComparison.Ordinal)),
            entries.ContainsKey("video.mp4"), maps, Bitmap.DecodeToWidth(stream, 320),
            entries.Values.Select(e => new UploadPart(e.FullName, e.Length))
                .OrderBy(p => p.IsAudio ? 0 : p.Name.Equals("video.mp4", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var data = new byte[(int)entry.Length];
        input.ReadExactly(data);
        Check(input.ReadByte() == -1);
        return Utf8.GetString(data).TrimStart('\uFEFF');
    }

    internal static (int Notes, double Bpm, bool Timing, string Scene) Inspect(string text)
    {
        var rates = new Dictionary<ChartFeatureReader.TimingKey, double>();
        int notes = 0, lines = 0;
        double bpm = 0;
        string scene = "";
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            Check(++lines <= 60001 && raw.Length <= 65536, "谱面行数过多或单行过长。");
            string line = raw.Trim();
            if (line.StartsWith("#GENRE scene_", StringComparison.OrdinalIgnoreCase))
                scene = line[7..].Trim();
            if (line.StartsWith("#BPM ", StringComparison.Ordinal))
                double.TryParse(line.AsSpan(5), CultureInfo.InvariantCulture, out bpm);
            if (line.StartsWith("#BMD_TRACK", StringComparison.OrdinalIgnoreCase))
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (!ChartFeatureReader.IsTimingTrack(fields)) continue;
                if (!ChartFeatureReader.TryTimingPoint(fields, out var key, out var rate))
                    throw new InvalidDataException("Timing 参数无效。");
                rates[key] = rate;
            }
            if (!Regex.IsMatch(line, @"^#[0-9]{3}[135D][1-4]:(?:[0-9A-Z]{2})+$")) continue;
            for (int i = 7; i < line.Length; i += 2)
            {
                char c = line[i + 1];
                if (line[i] switch
                {
                    '0' => c is >= '1' and <= '9' or >= 'A' and <= 'J',
                    '1' => c is >= '1' and <= '8',
                    '2' => c is >= '0' and <= '3',
                    '3' => c is >= '0' and <= '9' or >= 'A' and <= 'I',
                    '4' => c is >= '0' and <= '2',
                    _ => false
                }) ++notes;
            }
        }
        Check(bpm is > 0 and <= 10000 && notes is > 0 and <= 100000, "缺少有效 BPM 或 Note，或数量超限。");
        return (notes, bpm, rates.Values.Any(rate => rate != 1), scene);
    }
}
