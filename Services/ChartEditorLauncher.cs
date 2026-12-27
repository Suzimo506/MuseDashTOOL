using System.Diagnostics;
using Microsoft.Win32;

namespace MdModManager.Services;

internal static class ChartEditorLauncher
{
    internal const string Executable = "MDT.ChartEditor.exe";
    private const string InstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B1B6B70E-D5A9-4E10-8539-B765DA2FD757}_is1";
    private static readonly string PathCache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MdModManager", "chart-editor.path");

    private static bool IsEditor(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        Path.GetFileName(path).Equals(Executable, StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    internal static string? Find()
    {
        try
        {
            if (File.Exists(PathCache))
            {
                var saved = File.ReadAllText(PathCache).Trim();
                if (IsEditor(saved)) return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        var adjacent = Path.Combine(AppContext.BaseDirectory, Executable);
        if (IsEditor(adjacent)) return adjacent;

        // Use the stable launcher, not the version-specific editor inside the installation.
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(InstallKey);
                if (key?.GetValue("InstallLocation") is not string directory) continue;
                var path = Path.Combine(directory, Executable);
                if (IsEditor(path)) return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return null;
    }

    internal static void Open(string editor, string file)
    {
        if (!IsEditor(editor) || !File.Exists(file)) throw new FileNotFoundException();
        using var process = Process.Start(new ProcessStartInfo(editor)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(editor)!,
            ArgumentList = { Path.GetFullPath(file) }
        }) ?? throw new InvalidOperationException();
    }

    internal static Task RememberAsync(string editor)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathCache)!);
        return File.WriteAllTextAsync(PathCache, editor);
    }
}
