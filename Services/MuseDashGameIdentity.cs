using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MdModManager.Services;

// Only use game-owned PlayerPrefs. A profile lookup UID is never a login identity.
internal readonly record struct MuseDashGameIdentity(string? Uid, string ErrorKey)
{
    private const string RegistryPath = @"Software\PeroPeroGames\MuseDash";
    private const string UserInfo = "peropero_account_user_info_h3003705636";
    private const string GameConfig = "GameConfig_h1083209793";
    private const string LegacyId = "374bfde32ff3436890ff977bc94f8015_#account_id_h274776658";
    private static readonly MuseDashGameIdentity Missing = new(null, "Zone_NeedLogin");
    private static readonly MuseDashGameIdentity Conflict = new(null, "Zone_GameConflict");

    internal static MuseDashGameIdentity Read()
    {
        if (!OperatingSystem.IsWindows()) return Missing;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            if (key == null) return Missing;
            return Resolve(name => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new(null, "Zone_GameReadFailed");
        }
    }

    internal static MuseDashGameIdentity Resolve(Func<string, object?> read)
    {
        var account = JsonUid(read(UserInfo), "uid", out var cleared);
        if (cleared) return Missing;
        var game = JsonUid(read(GameConfig), "pero_uid", out _);
        // When both first-party fields agree, ignore stale tracking data after switching accounts.
        if (account != null && game != null)
            return account == game ? new(account, "") : Conflict;

        var legacy = Normalize(Text(read(LegacyId)));
        var current = account ?? game;
        if (current != null && legacy != null && current != legacy) return Conflict;
        return (current ?? legacy) is { } uid ? new(uid, "") : Missing;
    }

    private static string? Text(object? value)
    {
        var text = value switch
        {
            string s => s,
            byte[] { Length: > 1 } b when b[1] == 0 || (b[0] == 0xff && b[1] == 0xfe)
                => Encoding.Unicode.GetString(b),
            byte[] b => Encoding.UTF8.GetString(b),
            _ => null
        };
        return text?.Trim('\0', '\uFEFF', ' ', '\t', '\r', '\n');
    }

    private static string? JsonUid(object? raw, string field, out bool cleared)
    {
        cleared = false;
        if (Text(raw) is not { Length: > 0 } text) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty(field, out var id)) return null;
            if (id.ValueKind == JsonValueKind.Null) { cleared = true; return null; }
            if (id.ValueKind != JsonValueKind.String) return null;
            var value = id.GetString()?.Trim();
            cleared = string.IsNullOrEmpty(value) || value == "0" || value == "00000000000000000000000000000000";
            return Normalize(value);
        }
        catch (JsonException) { return null; }
    }

    private static string? Normalize(string? value) =>
        value is { Length: 32 } && value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0')
            ? value.ToLowerInvariant() : null;
}
