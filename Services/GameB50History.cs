using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MdModManager.Services;

internal record GameB50History(double? Total = null, DateTime? RecordedAt = null, bool ReadFailed = false, int? GoldS = null)
{
    internal static string AccountKey(string uid) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uid.Trim())))[..16];

    // BetterMD 的旧版 SoloCareerHistory 只有总分，缺少金 S 数不等于零。
    internal static GameB50History Read(string? gamePath, string uid)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || string.IsNullOrWhiteSpace(uid))
            return new();

        try
        {
            var folder = Path.Combine(gamePath, "UserData", "BetterMD", "AnnualReview");
            var account = AccountKey(uid);
            foreach (var file in Directory.EnumerateFiles(folder, $"????-{account}.solo.jsonl")
                         .OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                if (!int.TryParse(Path.GetFileName(file).AsSpan(0, 4), out var year)) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                GameB50History? latest = null;
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains("\"Rating\"", StringComparison.Ordinal)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var row = doc.RootElement;
                        if (row.ValueKind == JsonValueKind.Object &&
                            row.TryGetProperty("Rating", out var score) && score.ValueKind == JsonValueKind.Number &&
                            score.TryGetDouble(out var total) && double.IsFinite(total) && total >= 0 &&
                            row.TryGetProperty("At", out var date) && date.ValueKind == JsonValueKind.String &&
                            date.TryGetDateTime(out var at) && at.Year == year &&
                            (latest == null || at >= latest.RecordedAt))
                        {
                            int? goldS = row.TryGetProperty("GoldS", out var count) &&
                                count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var value) &&
                                value >= 0 ? value : null;
                            latest = new(total, at, GoldS: goldS);
                        }
                    }
                    catch (JsonException) { } // 游戏可能正在写入最后一行。
                }
                if (latest != null) return latest;
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(ReadFailed: true);
        }
        return new();
    }
}
