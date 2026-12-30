using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using MdModManager.Models;

namespace MdModManager.Services;

public sealed record BetterMdConflict(string FilePath, string DisplayName);

public sealed record BetterMdDisableResult(int DisabledCount, IReadOnlyList<string> FailedMods);

/// <summary>复用模组更新检查的扫描结果，兼容独立冲突名单和市场废弃标记。</summary>
public sealed class BetterMdConflictService
{
    internal static bool Matches(IReadOnlySet<string> rules, string? name) =>
        rules.Count != 0 && !string.IsNullOrWhiteSpace(name) &&
        rules.Contains(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name.Trim().ToUpperInvariant()))));

    private static bool Active(LocalMod mod) => !mod.IsDisabled && !mod.IsStaged && !mod.IsPendingDelete
        && mod.FilePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    private static bool BetterMd(LocalMod mod) => mod.Name.Equals("BetterMD", StringComparison.OrdinalIgnoreCase)
        || mod.FileName.Equals("BetterMD.dll", StringComparison.OrdinalIgnoreCase);

    internal static bool HasActiveBetterMd(IEnumerable<LocalMod> mods) =>
        mods.Any(mod => Active(mod) && BetterMd(mod));

    public IReadOnlyList<BetterMdConflict> FindConflicts(IReadOnlyList<LocalMod> mods)
    {
        if (!HasActiveBetterMd(mods)) return [];
        return mods.Where(mod => Active(mod) && !BetterMd(mod) &&
                (mod.ConflictsWithBetterMd || mod.RemoteInfo?.Deprecated == true))
            .Select(mod => new BetterMdConflict(mod.FilePath, mod.Name)).ToList();
    }

    public async Task<BetterMdDisableResult> DisableAsync(IEnumerable<BetterMdConflict> conflicts)
    {
        var disabledCount = 0;
        var failedMods = new List<string>();

        foreach (var conflict in conflicts)
        {
            try
            {
                if (!File.Exists(conflict.FilePath))
                    continue;

                await Task.Run(() => File.Move(conflict.FilePath, conflict.FilePath + ".disabled"));
                disabledCount++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BetterMD] 禁用冲突模组失败 {conflict.FilePath}: {ex.Message}");
                failedMods.Add(conflict.DisplayName);
            }
        }

        return new BetterMdDisableResult(disabledCount, failedMods);
    }

}
