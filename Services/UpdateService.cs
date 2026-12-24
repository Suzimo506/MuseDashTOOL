using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using MdModManager.Views;

namespace MdModManager.Services;

public interface IUpdateService
{
    Task CheckAndApplyUpdateAsync();
    void ApplyPendingUpdate();
}

public class UpdateService : IUpdateService
{
    public static string CurrentVersion => "v" + typeof(UpdateService).Assembly.GetName().Version!.ToString(3);
    private readonly INotificationService _notificationService;
    private PendingUpdate? _pendingUpdate;
    private sealed record PendingUpdate(string File, string Digest);
    private int _hasStartedChecking;

    public UpdateService(INotificationService notificationService) => _notificationService = notificationService;

    public Task CheckAndApplyUpdateAsync()
    {
        if (Interlocked.Exchange(ref _hasStartedChecking,1)!=0 || Debugger.IsAttached ||
            Environment.ProcessPath is not { } exe || File.Exists(Path.ChangeExtension(exe,".runtimeconfig.json")))
            return Task.CompletedTask;
        _ = Task.Run(async () =>
        {
            while (_pendingUpdate == null)
            {
                try
                {
                    var release = await ClientDownloads.ManifestAsync(default);
                    if (Version.Parse(release.Version)>Version.Parse(CurrentVersion.TrimStart('v')))
                    {
                        await DownloadDeltaAsync(release);
                        return;
                    }
                }
                catch (Exception ex) { RuntimeLog.Write("UpdateService", $"增量更新检查失败：{ex.GetType().Name}"); }
                await Task.Delay(TimeSpan.FromMinutes(5));
            }
        });
        return Task.CompletedTask;
    }

    private async Task DownloadDeltaAsync(ClientRelease release)
    {
        if (Environment.ProcessPath is not { } source) return;
        using var basis = File.OpenRead(source);
        var hash = ClientRelease.Digest(basis);
        int start = Array.FindIndex(release.Updates,d => d.From==hash);
        if (start<0)
        {
            _notificationService.ShowFailure("无法增量更新","当前文件与正式发布包不匹配，请手动安装最新正式版。");
            return;
        }
        var folder=Directory.CreateTempSubdirectory("MuseDashTOOL-update-");
        var notice=_notificationService.ShowPersistentProgress("正在下载增量更新…");
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(30));
            var ct=timeout.Token;
            for (int i=start;i<release.Updates.Length;i++)
            {
                var step=release.Updates[i];
                if (step.From!=hash || step.Patch.Kind!="updates" || step.Patch.Size>=step.Length)
                    throw new InvalidDataException("增量更新链不完整。");
                string patch=Path.Combine(folder.FullName,"update.mdt");
                string target=Path.Combine(folder.FullName,$"build-{i}.exe");
                await ClientDownloads.DownloadAsync(step.Patch,patch,p =>
                {
                    notice.Message=$"增量更新 {step.Patch.Version} · {step.Patch.Size/1048576d:F1} MB · {p:F0}%";
                    notice.ProgressValue=p;
                },ct);
                notice.Message="正在还原并校验新版喵斯兔…";
                ClientRelease.Apply(source,patch,target,step,ct);
                File.Delete(patch);
                if (i>start) File.Delete(source);
                source=target;
                hash=step.Target;
            }
            if (hash!=release.Target) throw new InvalidDataException("目标版本校验失败。");
            _pendingUpdate=new PendingUpdate(source,hash);
            Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ShowUpdateReadyDialogAsync());
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("UpdateService",$"增量更新失败：{ex.GetType().Name}");
            _notificationService.ShowFailure("增量更新失败","已保留当前版本，请稍后重启软件重试。");
            try { folder.Delete(true); } catch (IOException) { }
        }
        finally { _notificationService.RemoveNotification(notice); }
    }

    private async Task ShowUpdateReadyDialogAsync()
    {
        try
        {
            var mainWindow =
                (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
                ?.MainWindow;

            if (mainWindow == null)
            {
                RuntimeLog.Write("UpdateService", "更新包已下载完成，但主窗口尚未就绪，无法弹出确认对话框。将在退出软件时自动安装。");
                _notificationService.ShowInfo("更新已下载完成，将在软件关闭后自动安装", 4000);
                return;
            }

            bool shouldRestart = await MessageBox.ShowDialogAsync(mainWindow, "新版本下载完成，是否立即重启以应用更新？", showCancel: true);
            if (shouldRestart)
            {
                RuntimeLog.Write("UpdateService", "用户确认立即重启并应用更新。");
                ApplyUpdateInternal();
            }
            else
            {
                RuntimeLog.Write("UpdateService", "用户选择稍后安装更新，等待程序退出时自动替换。");
                _notificationService.ShowInfo("更新已就绪，将在软件关闭后自动安装", 3000);
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("UpdateService", $"显示更新确认对话框失败：{ex.Message}");
            _notificationService.ShowInfo("更新已下载完成，将在软件关闭后自动安装", 4000);
        }
    }

    public void ApplyPendingUpdate() => ApplyUpdateInternal();

    private void ApplyUpdateInternal()
    {
        var pending = Interlocked.Exchange(ref _pendingUpdate, null);
        if (pending == null || !File.Exists(pending.File) || Environment.ProcessPath is not { } exe) return;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            // 文件路径只作为数据传递，避免将用户名或安装路径拼入脚本。
            start.Environment["MDT_UPDATE_PARENT"] = Environment.ProcessId.ToString();
            start.Environment["MDT_UPDATE_FILE"] = pending.File;
            start.Environment["MDT_UPDATE_SHA256"] = pending.Digest;
            start.Environment["MDT_UPDATE_TARGET"] = exe;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(InstallUpdate);
            using var updater = Process.Start(start);
            if (updater != null) Environment.Exit(0);
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("UpdateService", $"无法启动更新程序：{ex.Message}");
        }
    }

    // 等待当前实例退出，锁定并再次核对安装包，避免下载完成到退出之间文件被替换。
    private const string InstallUpdate = """
        $ErrorActionPreference = 'Stop'
        $previousModules = $env:PSModulePath
        $env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')
        $source = $env:MDT_UPDATE_FILE
        $target = $env:MDT_UPDATE_TARGET
        $folder = [IO.Path]::GetDirectoryName($target)
        $parent = Get-Process -Id ([int]$env:MDT_UPDATE_PARENT) -ErrorAction SilentlyContinue
        if ($parent -and !$parent.WaitForExit(30000)) { exit 1 }
        $file = [IO.File]::OpenRead($source)
        try {
            if ((Get-FileHash -InputStream $file -Algorithm SHA256).Hash -ne $env:MDT_UPDATE_SHA256) { exit 1 }
            $next = [IO.Path]::Combine($folder, [guid]::NewGuid().ToString('N') + '.tmp')
            try {
                [IO.File]::Copy($source, $next, $false)
                if ((Get-FileHash -LiteralPath $next -Algorithm SHA256).Hash -ne $env:MDT_UPDATE_SHA256) { exit 1 }
                [IO.File]::Replace($next, $target, [NullString]::Value)
            } finally {
                if ([IO.File]::Exists($next)) { [IO.File]::Delete($next) }
            }
        } finally {
            $file.Dispose()
        }
        [IO.File]::Delete($source)
        try { [IO.Directory]::Delete([IO.Path]::GetDirectoryName($source)) } catch { }
        $env:PSModulePath = $previousModules
        $env:MDT_UPDATE_FILE = $env:MDT_UPDATE_PARENT = $env:MDT_UPDATE_TARGET = $env:MDT_UPDATE_SHA256 = $null
        Start-Process -FilePath $target -WorkingDirectory $folder
        """;

}
