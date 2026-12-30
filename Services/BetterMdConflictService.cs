using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MdModManager.Models;

namespace MdModManager.Services;

public sealed record BetterMdConflict(string FilePath, string DisplayName);

public sealed record BetterMdDisableResult(int DisabledCount, IReadOnlyList<string> FailedMods);

/// <summary>复用模组更新检查的本地匹配结果，仅提示目录明确标记为已废弃的启用项。</summary>
public sealed class BetterMdConflictService
{
    public IReadOnlyList<BetterMdConflict> FindConflicts(IReadOnlyList<LocalMod> mods)
    {
        static bool Active(LocalMod mod) => !mod.IsDisabled && !mod.IsStaged && !mod.IsPendingDelete
            && mod.FilePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        static bool BetterMd(LocalMod mod) => mod.Name.Equals("BetterMD", StringComparison.OrdinalIgnoreCase)
            || mod.FileName.Equals("BetterMD.dll", StringComparison.OrdinalIgnoreCase);

        if (!mods.Any(mod => Active(mod) && BetterMd(mod))) return [];
        return mods.Where(mod => Active(mod) && !BetterMd(mod) && mod.RemoteInfo?.Deprecated == true)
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
