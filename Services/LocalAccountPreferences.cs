using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;

namespace MdModManager.Services;

internal static class LocalAccountPreferences
{
    internal sealed record Credentials(string Email, string Password);

    internal static Credentials? ReadPassword()
    {
        if (TimingZoneService.MailSessionPath() is not { } path) return null;
        path += ".credentials";
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(path), DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<Credentials>(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { return null; }
    }

    internal static void SavePassword(Credentials? value)
    {
        if (TimingZoneService.MailSessionPath() is not { } path) return;
        path += ".credentials";
        if (value == null) { File.Delete(path); return; }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes(path), DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static string? AccountFile(string extension) =>
        TimingUploadPage.AvatarKey is { Length: 64 } key && key.All(char.IsAsciiHexDigit)
        && TimingZoneService.MailSessionPath() is { } path ? path + "." + key + extension : null;

    private static string? AvatarPath => AccountFile(".png");
    internal static string? InterestPath => AccountFile(".interests.json");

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
