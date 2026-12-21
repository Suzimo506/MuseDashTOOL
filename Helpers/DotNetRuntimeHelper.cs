using System;
using System.IO;
using System.Linq;

namespace MdModManager.Helpers;

public static class DotNetRuntimeHelper
{
    public static bool IsDotNet6Installed()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (HasRuntime(Path.Combine(programFiles, "dotnet"))) return true;
        try
        {
            using var registry = Microsoft.Win32.RegistryKey.OpenBaseKey(
                Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32);
            using var key = registry.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
            return key?.GetValue("InstallLocation") is string root && HasRuntime(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool HasRuntime(string root)
    {
        if (!Path.IsPathFullyQualified(root)) return false;
        var shared = Path.Combine(root, "shared", "Microsoft.NETCore.App");
        try
        {
            return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "6.0.*")
                .Any(dir => Version.TryParse(Path.GetFileName(dir), out _) &&
                            File.Exists(Path.Combine(dir, "coreclr.dll")) &&
                            File.Exists(Path.Combine(dir, "hostpolicy.dll")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
