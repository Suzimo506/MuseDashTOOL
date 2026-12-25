using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MdModManager.Services;

public sealed record DraftDifficulty(string Name, string Level, string Charter, string Scene, string SceneEgg = "none");

public sealed record DraftProject(
    string Manifest, string Title, string Artist, string Charter, string Scene, decimal Bpm,
    string? CoverPath, string? AudioPath, DateTime Created, DateTime Modified,
    IReadOnlyList<DraftDifficulty> Difficulties)
{
    internal Dictionary<string, string> Versions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string SceneEgg { get; init; } = "none";
    public string BattleUi { get; init; } = "default";
    public string[] SearchTags { get; init; } = [];
    public string HiddenMode { get; init; } = "CLICK";
    public string HiddenMessage { get; init; } = "";
}

internal sealed class DraftRecycleException(string messageKey) : IOException(messageKey)
{
    internal string MessageKey => Message;
}

public static class DraftProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static DraftProject Read(string manifest)
    {
        manifest = Path.GetFullPath(manifest);
        if (!Path.GetFileName(manifest).Equals("project.creater.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择制谱器的 project.creater.json 工程文件。");

        var root = Path.GetDirectoryName(manifest)!;
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var data = File.ReadAllBytes(manifest);
        versions.Add(manifest, Digest(data));
        var project = Parse(data);
        var meta = project["metadata"] ?? throw new InvalidDataException("工程缺少基本信息。");
        var assets = project["assets"];
        var charter = Text(meta["charter"]);
        var scene = Text(meta["scene"], "scene_01");
        var egg = Text(meta["sceneEgg"], "none");
        var modified = File.GetLastWriteTime(manifest);
        var difficulties = new List<DraftDifficulty>();
        var audio = Media(assets?["demoAudioPath"]) ?? Media(assets?["sourceAudioPath"]);
        foreach (var item in Difficulties(project))
        {
            var path = ChartPath(root, item);
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                versions[path] = Convert.ToHexString(SHA256.HashData(stream));
                var time = File.GetLastWriteTime(path);
                if (time > modified) modified = time;
            }
            difficulties.Add(new DraftDifficulty(Text(item?["name"], Text(item?["id"])),
                Text(item?["levelText"], Text(item?["level"], "?")),
                Text(item?["charter"], charter), Text(item?["scene"], scene), Text(item?["sceneEgg"], egg)));
            audio ??= Media(item?["sourceAudioPath"]);
        }
        return new DraftProject(manifest, Text(meta["title"], Path.GetFileName(root)), Text(meta["artist"]),
            charter, scene, meta["baseBpm"]?.GetValue<decimal>() ?? 0,
            Media(assets?["coverPath"]) ?? Media(assets?["coverSourcePath"]), audio,
            Directory.GetCreationTime(root), modified, difficulties)
        {
            Versions = versions, SceneEgg = egg, BattleUi = Text(meta["battleUi"], "default"),
            SearchTags = meta["searchTags"] is JsonArray tags
                ? tags.Select(t => Text(t)).Where(t => t.Length > 0).ToArray()
                : DraftKeywords.Parse(Text(meta["searchTags"])),
            HiddenMode = Text(project["hiddenChart"]?["activationMode"], "CLICK"),
            HiddenMessage = project["hiddenChart"]?["message"]?.ToString() ?? ""
        };

        string? Media(JsonNode? value)
        {
            var relative = Text(value);
            if (relative.Length == 0) return null;
            var file = Resolve(root, relative);
            return File.Exists(file) ? file : null;
        }
    }

    public static void Recycle(DraftProject project, string projectsRoot)
    {
        var folder = ValidateRecycle(project, projectsRoot);
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
            Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
        if (Directory.Exists(folder)) throw new IOException();
    }

    private static string ValidateRecycle(DraftProject project, string projectsRoot)
    {
        if (!Path.IsPathFullyQualified(projectsRoot)) throw new DraftRecycleException("Nav_DraftError");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectsRoot));
        var folder = Path.GetDirectoryName(project.Manifest)!;
        if (!folder.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new DraftRecycleException("Draft_DeleteOutside");
        if (new DriveInfo(Path.GetPathRoot(folder)!).DriveType != DriveType.Fixed)
            throw new DraftRecycleException("Draft_DeleteDrive");
        if (!Path.GetFileName(project.Manifest).Equals("project.creater.json", StringComparison.OrdinalIgnoreCase) ||
            Directory.GetCreationTime(folder) != project.Created)
            throw new DraftRecycleException("Draft_DeleteChanged");

        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new DraftRecycleException("Draft_DeleteLink");

        // Never recycle nested projects or follow links, even in hidden subdirectories.
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new DraftRecycleException("Draft_DeleteLink");
            if (entry.Name.Equals("project.creater.json", StringComparison.OrdinalIgnoreCase) &&
                !entry.FullName.Equals(project.Manifest, StringComparison.OrdinalIgnoreCase))
                throw new DraftRecycleException("Draft_DeleteNested");
        }
        CheckedBytes(project.Manifest, project, deleting: true);
        return folder;
    }

    public static DraftProject Save(DraftProject original, DraftProject edited)
    {
        var (title, artist, charter, scene, bpm) = (edited.Title, edited.Artist, edited.Charter, edited.Scene, edited.Bpm);
        if (edited.Difficulties.Count != original.Difficulties.Count ||
            edited.Difficulties.Any(d => string.IsNullOrWhiteSpace(d.Level) || string.IsNullOrWhiteSpace(d.Scene) ||
                d.Level.Any(char.IsControl) || d.Charter.Any(char.IsControl) || d.Scene.Any(char.IsControl)))
            throw new InvalidDataException(I18nService.Instance["Draft_BadDifficulty"]);
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(scene) ||
            new[] { title, artist, charter, scene }.Any(s => s.Any(char.IsControl)))
            throw new InvalidDataException("曲名和场景不能为空，基本信息不能包含换行或控制字符。");
        if (bpm <= 0 || decimal.Round(bpm, 3) != bpm)
            throw new InvalidDataException("BPM 必须大于 0，最多保留三位小数。");

        var manifest = original.Manifest;
        var root = Path.GetDirectoryName(manifest)!;
        var project = Parse(CheckedBytes(manifest, original));
        if (project["formatVersion"]?.GetValue<int>() > 10)
            throw new InvalidDataException("该工程来自较新的制谱器，请在制谱器内修改。");

        var meta = project["metadata"]!;
        meta["title"] = title;
        meta["artist"] = artist;
        meta["charter"] = charter;
        meta["baseBpm"] = bpm;
        meta["scene"] = scene;
        if (edited.SceneEgg != original.SceneEgg) meta["sceneEgg"] = edited.SceneEgg;
        if (edited.BattleUi != original.BattleUi) meta["battleUi"] = edited.BattleUi;
        if (!edited.SearchTags.SequenceEqual(original.SearchTags))
            meta["searchTags"] = JsonSerializer.SerializeToNode(edited.SearchTags);
        if (edited.HiddenMode != original.HiddenMode || edited.HiddenMessage != original.HiddenMessage)
        {
            var hidden = project["hiddenChart"] ??= new JsonObject();
            hidden["activationMode"] = edited.HiddenMode;
            hidden["message"] = edited.HiddenMessage;
        }

        var updates = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var charts = Difficulties(project);
        for (int i = 0; i < charts.Count; i++)
        {
            var item = charts[i]!;
            var before = original.Difficulties[i];
            var after = edited.Difficulties[i];
            var path = ChartPath(root, item);
            var bytes = CheckedBytes(path, original);
            var content = Utf8.GetString(bytes);
            var bom = content.StartsWith('\uFEFF') ? "\uFEFF" : "";
            content = content[bom.Length..];
            if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("工程存在空的 BMS 文件，请先在制谱器中修复。");

            // Preserve independent overrides when the project defaults change.
            if (before.Charter != after.Charter || original.Charter != charter)
                item["charter"] = after.Charter;
            if (before.Scene != after.Scene || original.Scene != scene)
                item["scene"] = after.Scene;
            if (before.SceneEgg != after.SceneEgg || original.SceneEgg != edited.SceneEgg)
                item["sceneEgg"] = after.SceneEgg;
            if (before.Level != after.Level)
            {
                item["levelText"] = after.Level;
                if (int.TryParse(after.Level, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    item["level"] = number;
                content = SetHeader(content, "PLAYLEVEL", after.Level);
            }
            if (original.Title != title) content = SetHeader(content, "TITLE", title);
            if (original.Artist != artist) content = SetHeader(content, "ARTIST", artist);
            if (original.Bpm != bpm) content = SetHeader(content, "BPM", bpm.ToString("0.###", CultureInfo.InvariantCulture));
            if (before.Scene != after.Scene) content = SetHeader(content, "GENRE", after.Scene);
            if (!updates.TryAdd(path, Utf8.GetBytes(bom + content)))
                throw new InvalidDataException("多个难度引用了同一 BMS 文件，请在制谱器中检查。");
        }

        // 先写各难度，最后切换工程文件；保留未知字段及原有素材引用。
        updates.Add(manifest, JsonSerializer.SerializeToUtf8Bytes(project, JsonOptions));
        Commit(original, updates);
        return Read(manifest);
    }

    private static JsonObject Parse(byte[] data) =>
        JsonNode.Parse(Utf8.GetString(data).TrimStart('\uFEFF')) as JsonObject
        ?? throw new InvalidDataException("无法识别制谱器工程。");

    private static JsonArray Difficulties(JsonObject project) =>
        project["difficulties"] as JsonArray ?? throw new InvalidDataException("工程缺少难度信息。");

    private static string Text(JsonNode? value, string fallback = "") =>
        string.IsNullOrWhiteSpace(value?.ToString()) ? fallback : value.ToString();

    private static string ChartPath(string root, JsonNode? difficulty)
    {
        var relative = Text(difficulty?["chartPath"]);
        if (!relative.EndsWith(".bms", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("工程中存在无效的 BMS 文件路径。");
        return Resolve(root, relative);
    }

    private static string Resolve(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new InvalidDataException("工程不支持绝对路径或外部文件。");
        var path = Path.GetFullPath(relative, root);
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("工程引用了目录外的文件。");
        for (var cursor = path; !cursor.Equals(root, StringComparison.OrdinalIgnoreCase); cursor = Path.GetDirectoryName(cursor)!)
            if ((File.Exists(cursor) || Directory.Exists(cursor)) &&
                File.GetAttributes(cursor).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("工程引用了文件链接，请在制谱器内检查。");
        return path;
    }

    private static string SetHeader(string content, string key, string value)
    {
        // 仅更新首个同名头，不匹配 #BPM01 等变速事件。
        var pattern = new Regex(@"^([ \t]*#" + key + @")([ \t]+|(?=\r?$))[^\r\n]*",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var match = pattern.Match(content);
        if (!match.Success)
            return $"#{key} {value}" + (content.Contains("\r\n") ? "\r\n" : "\n") + content;
        var separator = match.Groups[2].Length > 0 ? match.Groups[2].Value : " ";
        return content[..match.Index] + match.Groups[1].Value + separator + value +
            content[(match.Index + match.Length)..];
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] CheckedBytes(string path, DraftProject original, bool deleting = false)
    {
        if (original.Versions.TryGetValue(path, out var expected) && File.Exists(path) &&
            !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            var bytes = File.ReadAllBytes(path);
            if (Digest(bytes) == expected) return bytes;
        }
        if (deleting) throw new DraftRecycleException("Draft_DeleteChanged");
        throw new IOException("工程文件已被修改或缺失。请先在制谱器保存并关闭工程，再刷新草稿。");
    }

    private static void Commit(DraftProject original, Dictionary<string, byte[]> updates)
    {
        var root = Path.GetDirectoryName(original.Manifest)!;
        var backup = Resolve(root, $".musedashtool-backups/{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backup);
        var applied = new Stack<(string Path, string Backup)>();
        try
        {
            foreach (var (path, bytes) in updates)
            {
                if (Digest(bytes) == original.Versions[path]) continue;
                var destination = Path.Combine(backup, Path.GetRelativePath(root, path) + ".bak");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var temporary = destination + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    CheckedBytes(path, original);
                    File.Replace(temporary, path, destination);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
                applied.Push((path, destination));
            }
        }
        catch (Exception error)
        {
            bool restored = true;
            foreach (var (path, copy) in applied)
            {
                try
                {
                    if (Digest(File.ReadAllBytes(path)) == Digest(updates[path])) File.Copy(copy, path, true);
                    else restored = false;
                }
                catch (IOException) { restored = false; }
                catch (UnauthorizedAccessException) { restored = false; }
            }
            if (!restored) throw new IOException($"保存失败，未完全回滚。请检查备份：{backup}", error);
            throw;
        }
    }
}
