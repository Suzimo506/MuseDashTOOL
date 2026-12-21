using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using MdModManager.Helpers;

namespace MdModManager.Services;

internal static class DotNetRuntimeInstaller
{
    public const string Version = "6.0.36";
    public const string Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/" + Version +
                              "/dotnet-runtime-" + Version + "-win-x64.exe";
    // Microsoft .NET 6 release metadata, runtime.files[win-x64.exe]. Pin the final release.
    private const string Sha512 = "A8E493587D741DFC5AB3AEB548E8ABAE1BC180DFA28CC0AA4DDAF159BDD99064" +
                                  "4A97D5E987A17E25DEF1A41947938B0FABCFE35CF9D81DF29B2619B54EC3A86C";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static async Task EnsureInstalledAsync(Action<string, double> report)
    {
        if (DotNetRuntimeHelper.IsDotNet6Installed()) return;
        var folder = Directory.CreateTempSubdirectory("MuseDashTOOL-runtime-");
        var path = Path.Combine(folder.FullName, "runtime.exe");
        try
        {
            report("正在下载 .NET 6 Runtime x64", 0);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var response = await OpenDownloadAsync(timeout.Token);
            response.EnsureSuccessStatusCode();
            var size = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int previous = -1;
                int n;
                while ((n = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (output.Position + n > 40 * 1024 * 1024)
                        throw new InvalidDataException(".NET 6 安装包大小异常。");
                    await output.WriteAsync(buffer.AsMemory(0, n), timeout.Token);
                    var percent = size > 0 ? (int)(100 * output.Position / size.Value) : 0;
                    if (percent == previous) continue;
                    previous = percent;
                    report($"正在下载 .NET 6 Runtime x64… {percent}%", percent);
                }
            }

            report("正在校验微软安装包及数字签名", 100);
            // Keep the verified file locked against writes and replacement through process launch.
            await using var locked = File.OpenRead(path);
            await VerifyAsync(locked, timeout.Token);
            if (DotNetRuntimeHelper.IsDotNet6Installed()) return;
            report("正在安装 .NET 6 Runtime x64，请确认系统授权", 100);
            using var installer = Process.Start(new ProcessStartInfo(path, "/install /quiet /norestart")
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = folder.FullName
            }) ?? throw new InvalidOperationException("无法启动 .NET 6 安装程序。");
            await installer.WaitForExitAsync();
            if (installer.ExitCode is 3010 or 1641)
                throw new InvalidOperationException("运行库安装要求重启，请重启电脑后继续一键安装。");
            if (installer.ExitCode is not (0 or 1638) || !DotNetRuntimeHelper.IsDotNet6Installed())
                throw new InvalidOperationException($".NET 6 x64 安装后未通过检测，退出码 {installer.ExitCode}。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("已取消 .NET 6 安装。", ex);
        }
        finally
        {
            try { File.Delete(path); folder.Delete(); }
            catch (Exception ex) { RuntimeLog.Write("Runtime", ex.Message); }
        }
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(CancellationToken ct)
    {
        // Both Microsoft endpoints serve the same signed release. Never retry a failed verification.
        using var primary = CancellationTokenSource.CreateLinkedTokenSource(ct);
        primary.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var response = await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, primary.Token);
            if (response.IsSuccessStatusCode) return response;
            response.Dispose();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
        {
            RuntimeLog.Write("Runtime", ex.Message);
        }
        var backup = new UriBuilder(Url) { Host = "dotnetcli.blob.core.windows.net" };
        return await Client.GetAsync(backup.Uri, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    internal static async Task VerifyAsync(FileStream file, CancellationToken ct)
    {
        if (Convert.ToHexString(await SHA512.HashDataAsync(file, ct)) != Sha512)
            throw new InvalidDataException(".NET 6 安装包 SHA-512 校验失败，已停止安装。");
        await Task.Run(() => VerifySignature(file.Name), ct);
    }

    // The pinned SHA-512 identifies Microsoft's exact release. Windows verifies the
    // Authenticode chain and timestamp without assuming a particular signer display name.
    private static void VerifySignature(string path)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Path = path };
        var data = new TrustData
        {
            Size = Marshal.SizeOf<TrustData>(),
            UiChoice = 2, // WTD_UI_NONE
            UnionChoice = 1, // WTD_CHOICE_FILE
            File = Marshal.AllocHGlobal(file.Size)
        };
        try
        {
            Marshal.StructureToPtr(file, data.File, false);
            try
            {
                var status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                if (status != 0)
                    throw new InvalidDataException($"微软数字签名校验失败，已停止安装 (0x{status:X8})。");
            }
            finally { Marshal.DestroyStructure<TrustFile>(data.File); }
        }
        finally { Marshal.FreeHGlobal(data.File); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        public int Size;
        public string Path;
        public IntPtr Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public IntPtr Policy, Sip;
        public int UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public int StateAction;
        public IntPtr State, Url;
        public int Flags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
