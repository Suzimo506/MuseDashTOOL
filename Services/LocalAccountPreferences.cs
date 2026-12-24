using Avalonia.Media.Imaging;

namespace MdModManager.Services;

internal static class LocalAccountPreferences
{
    // Old releases saved a reversible email/password pair for each game account.
    // Delete only that exact file format, leaving encrypted sessions and receipts intact.
    internal static void RemoveLegacyPasswords(string directory)
    {
        try
        {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return;
            const string suffix = ".bin.credentials";
            foreach (var path in Directory.EnumerateFiles(directory, "*" + suffix, SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                if (name.Length != 64 + suffix.Length || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    !name[..64].All(char.IsAsciiHexDigit)) continue;
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    RuntimeLog.Write("LegacyPassword", e.GetType().Name);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RuntimeLog.Write("LegacyPassword", e.GetType().Name);
        }
    }

    private static string? AccountFile(string extension) =>
        TimingUploadPage.AvatarKey is { Length: 64 } key && key.All(char.IsAsciiHexDigit)
        && TimingZoneService.MailSessionPath() is { } path ? path + "." + key + extension : null;

    private static string? AvatarPath => AccountFile(".png");
    internal static string? InterestPath => AccountFile(".interests.json");
    internal static string? InboxReadsPath => AccountFile(".inbox-reads.json");

    internal static Bitmap? ReadAvatar()
    {
        try { return AvatarPath is { } path && File.Exists(path) ? new Bitmap(path) : null; }
        catch (Exception) { return null; }
    }

    internal static void SaveAvatar(Bitmap image)
    {
        if (AvatarPath is not { } path) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        image.Save(path);
    }
}
