using System.Security.Cryptography;
using AsmResolver.DotNet;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class BetterMdUpdate
{
    private const string FileName = "BetterMD.dll";
    private static InvalidDataException Conflict() => new(I18nService.Instance["BetterMD_Conflict"]);
    private static InvalidDataException Invalid() => new(I18nService.Instance["BetterMD_InvalidFile"]);

    internal static async Task<Version> InstallAsync(string game, Version target, IModCatalogService catalog,
        CancellationToken ct, Func<Task>? waitForExit = null)
    {
        var path = Path.Combine(game, "Mods", FileName);
        var staged = Path.Combine(game, "Mods_Staging", FileName);
        if (File.Exists(staged) || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw Conflict();
        var original = await File.ReadAllBytesAsync(path, ct);
        var installed = ReadVersion(original);
        if (installed >= target) return installed;

        var (release, bytes, sha) = await DownloadAsync(catalog, target, ct);
        ct.ThrowIfCancellationRequested();
        try { Replace(path, staged, original, bytes, sha); }
        catch (Exception ex) when (waitForExit != null && (ex.HResult & 0xffff) is 5 or 32 or 33 or 1224 &&
            ex is IOException or UnauthorizedAccessException)
        {
            // 文件被独占时暂存已校验的内容。退出游戏后再检查原文件，避免覆盖期间的手动更改。
            await waitForExit();
            Replace(path, staged, original, bytes, sha);
        }
        return release;
    }

    private static async Task<(Version Release, byte[] Bytes, string Sha)> DownloadAsync(
        IModCatalogService catalog, Version? target, CancellationToken ct, Action<Version>? downloading = null)
    {
        var mods = await catalog.GetModsAsync(forceRefresh: true, cancellationToken: ct, requireOnline: true);
        var remote = mods.SingleOrDefault(m => m.Source == ModInfo.MirrorSource && m.Name == "BetterMD" &&
            m.Author == "Suzimo" && m.FileName == FileName && m.Deprecated != true && m.SHA256.Length == 64);
        if (remote == null || !Version.TryParse(remote.Version.TrimStart('v', 'V'), out var version) ||
            version.Build < 0 || version.Revision > 0 || (target != null && version < target))
            throw new InvalidDataException(target == null ? I18nService.Instance["BetterMD_Unavailable"]
                : string.Format(I18nService.Instance["BetterMD_Wait"], target));

        // 固定使用已验证目录和下载授权，不接受目录以外的 URL。
        var reference = ModDelivery.Reference("Mods/" + FileName, remote.SHA256);
        downloading?.Invoke(version);
        using var client = new HttpClient();
        var bytes = await ModDelivery.GetAsync(client, reference, ct);
        var release = new Version(version.Major, version.Minor, version.Build);
        if (ReadVersion(bytes) != release) throw Invalid();
        return (release, bytes, remote.SHA256);
    }

    internal static async Task InstallMissingAsync(string game, IModCatalogService catalog, Action checkGame,
        Action<Version> downloading, CancellationToken ct)
    {
        var folder = Path.Combine(game, "Mods");
        var path = Path.Combine(folder, FileName);
        void CheckDestination()
        {
            checkGame();
            if (new DirectoryInfo(folder).LinkTarget != null || File.Exists(path) ||
                File.Exists(path + ".disabled") || File.Exists(Path.Combine(game, "Mods_Staging", FileName)))
                throw Conflict();
        }
        CheckDestination();
        var (_, bytes, _) = await DownloadAsync(catalog, null, ct, downloading);
        ct.ThrowIfCancellationRequested();
        CheckDestination();
        Directory.CreateDirectory(folder);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await output.WriteAsync(bytes, ct);
            ct.ThrowIfCancellationRequested();
            CheckDestination();
            File.Move(temp, path, overwrite: false);
        }
        finally { TryDelete(temp); }
    }

    // 只读程序集元数据，无需加载或执行下载的模组。
    private static Version ReadVersion(byte[] bytes)
    {
        var assembly = ModuleDefinition.FromBytes(bytes).Assembly;
        var info = assembly?.CustomAttributes.FirstOrDefault(a =>
            a.Constructor?.DeclaringType?.FullName == "MelonLoader.MelonInfoAttribute")?.Signature?.FixedArguments;
        if (assembly?.Name?.ToString() != "BetterMD" || info is not { Count: >= 4 } ||
            info[1].Element?.ToString() != "BetterMD" || info[3].Element?.ToString() != "Suzimo" ||
            info[2].Element?.ToString() != assembly.Version.ToString(3))
            throw Invalid();
        return new Version(assembly.Version.Major, assembly.Version.Minor, assembly.Version.Build);
    }

    private static void Replace(string path, string staged, byte[] original, byte[] bytes, string sha)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = temp + ".bak";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(temp))) != sha) throw Invalid();
            if (File.Exists(staged) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw Conflict();
            // 游戏仍持有旧 DLL 时也只做同卷替换，绝不先删旧文件。
            File.Replace(temp, path, backup);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                File.Replace(backup, path, null);
                throw Invalid();
            }
            TryDelete(backup);
        }
        finally { TryDelete(temp); }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RuntimeLog.Write("BetterMD", ex.GetType().Name);
        }
    }
}
