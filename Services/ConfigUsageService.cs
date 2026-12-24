using MdModManager.Models;

namespace MdModManager.Services;

/// <summary>One local MelonLoader session. A loaded assembly alone does not prove a file was read.</summary>
internal sealed class ConfigUsageService
{
    private readonly HashSet<string> _readFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LocalMod> _mods = new(StringComparer.OrdinalIgnoreCase);
    private int? _loadedCount;
    private DateTime _logTime;
    private static I18nService Text => I18nService.Instance;
    public string Summary => _loadedCount is int count
        ? string.Format(Text["Config_LogSummary"], count)
        : Text[_logTime == default ? "Config_NoLog" : "Config_PartialLog"];
    public string Hint => _logTime == default ? Text["Config_StartOnce"]
        : string.Format(Text["Config_LogTime"], _logTime);

    public static string LogPath(string gamePath) => Path.Combine(gamePath, "MelonLoader", "Latest.log");

    public static ConfigUsageService Scan(string gamePath, ILocalModService? service)
    {
        var result = new ConfigUsageService();
        try
        {
            result.ReadLog(gamePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A log can be rotated or locked during startup. Never mix in an older session.
            result = new ConfigUsageService();
        }

        try
        {
            foreach (var mod in (service?.GetLocalMods([]) ?? []).OrderBy(m => m.IsDisabled))
            {
                result._mods.TryAdd(Path.GetFileNameWithoutExtension(AssemblyName(mod)), mod);
                if (!string.IsNullOrWhiteSpace(mod.Name)) result._mods.TryAdd(mod.Name, mod);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private static string AssemblyName(LocalMod mod) =>
        mod.FileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(mod.FileName) : mod.FileName;

    private void ReadLog(string gamePath)
    {
        var path = LogPath(gamePath);
        if (!File.Exists(path)) return;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        _logTime = File.GetLastWriteTime(path);
        // Only sample the beginning, even if another process keeps appending to the log.
        var buffer = new byte[Math.Min(stream.Length, 4 * 1024 * 1024)];
        var size = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        // Do not interpret a partial line at the sample boundary as an exact filename.
        if (stream.Length > size) size = buffer.AsSpan(0, size).LastIndexOf((byte)'\n') + 1;
        using var reader = new StreamReader(new MemoryStream(buffer, 0, size));
        var inMods = false;
        const string assembly = "Assembly: ";
        const string read = "MelonPreferences Loaded from ";
        while (reader.ReadLine() is { } line)
        {
            var message = line.AsSpan().Trim();
            if (message.StartsWith("[") && message.IndexOf(']') is > 0 and < 32)
                message = message[(message.IndexOf(']') + 1)..].TrimStart();
            if (message.SequenceEqual("Loading Mods..."))
            {
                if (inMods || _loadedCount != null) _readFiles.Clear();
                inMods = true;
                _loadedCount = null;
                _assemblies.Clear();
            }
            else if (inMods && message.StartsWith(assembly, StringComparison.OrdinalIgnoreCase))
            {
                var dll = message[assembly.Length..].Trim();
                if (dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    _assemblies.Add(Path.GetFileName(dll).ToString());
            }
            else if (inMods && (message.EndsWith(" Mods loaded.") || message.EndsWith(" Mod loaded."))
                && int.TryParse(message[..message.IndexOf(' ')], out var count) && count >= 0)
            {
                _loadedCount = count;
                inMods = false;
            }
            else if (message.StartsWith(read, StringComparison.OrdinalIgnoreCase))
            {
                // Compare to scanned paths only. Never open a path supplied by the log.
                var raw = message[read.Length..].ToString().Trim(' ', '"', '\'');
                if (raw.Length is 0 or > 2048) continue;
                try { _readFiles.Add(Path.GetFullPath(raw, gamePath)); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { }
            }
        }
    }

    public void Apply(CfgFile file)
    {
        var root = string.IsNullOrEmpty(file.ParentFolder);
        var stem = Path.GetFileNameWithoutExtension(file.FileName);
        var mod = root ? _mods.GetValueOrDefault(stem) : null;
        var name = mod?.Name ?? "";
        var read = _readFiles.Contains(file.FilePath);
        var kind = file.RelativePath.ToLowerInvariant() switch
        {
            "loader.cfg" => "System",
            "melonpreferences.cfg" => "Shared",
            _ when mod?.IsDisabled == true => "Disabled",
            _ when read => "Read",
            _ when mod == null => "Unknown",
            _ when _loadedCount > 0 && _assemblies.Contains(AssemblyName(mod)) => "Likely",
            _ => "Installed",
        };
        file.ModName = name;
        file.UsageLabel = kind == "Unknown" ? "" : Text["Config_Usage" + kind];
        file.UsageDetail = string.Format(Text["Config_Detail" + kind], name);
        if (read && kind != "Read") file.UsageDetail += " " + Text["Config_DetailRead"];
        file.ReadConfirmed = read && kind == "Read";
        file.UsageHint = file.Location + Environment.NewLine + file.UsageDetail;
    }
}
