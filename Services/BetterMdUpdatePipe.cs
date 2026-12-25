using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using Microsoft.Win32.SafeHandles;

namespace MdModManager.Services;

// 更新仅通过同用户管道触发。游戏位置取自实际连接进程，不接受外部路径或下载地址。
internal static class BetterMdUpdatePipe
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);

    internal static async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream("MuseDashTOOL-BetterMD-Update", PipeDirection.InOut,
                    1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var id)) continue;
                using var client = Process.GetProcessById(id);
                var exe = client.MainModule?.FileName;
                if (!string.Equals(Path.GetFileName(exe), "MuseDash.exe", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetDirectoryName(exe) is not { } game || !File.Exists(Path.Combine(game, "GameAssembly.dll")))
                    continue;

                var target = await ReadVersionAsync(pipe, timeout.Token).ConfigureAwait(false);
                if (target == null) continue;
                Dispatcher.UIThread.Post(() => _ = Ioc.Default.GetRequiredService<DeepLinkService>()
                    .UpdateBetterMdAsync(game, target, id));
                await pipe.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                RuntimeLog.Write("BetterMD", ex.GetType().Name);
                if (!ct.IsCancellationRequested) await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }

    internal static async Task<Version?> ReadVersionAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new byte[34];
        var length = 0;
        while (length < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) return null;
            length += read;
            if (bytes[length - 1] != '\n') continue;
            var value = Encoding.ASCII.GetString(bytes, 0, length - 1);
            return Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision < 0 &&
                version.ToString() == value ? version : null;
        }
        return null;
    }
}
