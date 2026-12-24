using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace MdModManager.Services;

public static class RuntimeLog
{
    private static readonly object Sync = new();
    internal const int MaxBytes = 512 * 1024;
    public static string DefaultLogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuseDashTOOL");
    public static string LogPath => Path.Combine(DefaultLogDirectory, "runtime-debug.log");

    // Record event locations, not arbitrary messages, URLs, player input or paths.
    public static void Write(string source, string message,
        [CallerMemberName] string operation = "", [CallerLineNumber] int line = 0)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(DefaultLogDirectory);
                Append(LogPath, FormatEvent(source, operation, line, message));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static string FormatEvent(string source, string operation, int line, string message)
    {
        static bool Identifier(string? text) => text is { Length: > 0 and <= 64 }
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        var type = Identifier(message) && message.EndsWith("Exception", StringComparison.Ordinal) ? " " + message : "";
        return $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{(Identifier(source) ? source : "App")}] {(Identifier(operation) ? operation : "event")}:{line}{type}";
    }

    internal static void Append(string path, string entry)
    {
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        var bytes = Encoding.UTF8.GetBytes(entry + Environment.NewLine);
        if (bytes.Length > MaxBytes) return;
        if (file.Length + bytes.Length > MaxBytes) file.SetLength(0);
        file.Position = file.Length;
        file.Write(bytes);
    }

    public static void Reset()
    {
        lock (Sync)
        {
            RemoveOldLog(DefaultLogDirectory, "startup");
            try
            {
                Directory.CreateDirectory(DefaultLogDirectory);
                File.WriteAllText(LogPath, $"=== MuseDashTOOL runtime log started {DateTime.Now:yyyy-MM-dd HH:mm:ss} ==={Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void RemoveLegacyGameLog(string gamePath) => RemoveOldLog(gamePath, "runtime");

    private static void RemoveOldLog(string directory, string kind)
    {
        if (!Path.IsPathFullyQualified(directory)) return;
        var path = Path.Combine(directory, kind + "-debug.log");
        try
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
            var prefix = Encoding.UTF8.GetBytes($"=== MuseDashTOOL {kind} log started ");
            Span<byte> header = stackalloc byte[prefix.Length];
            using (var file = File.OpenRead(path))
                file.ReadExactly(header);
            if (header.SequenceEqual(prefix)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
