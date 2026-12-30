using Avalonia;
using System;

namespace MdModManager;

sealed class Program
{
    // 初始化代码
    [STAThread]
    public static void Main(string[] args)
    {
#if !DEBUG
        // Avoid leaking legacy diagnostic messages into redirected console logs.
        Console.SetOut(System.IO.TextWriter.Null);
        Console.SetError(System.IO.TextWriter.Null);
#endif
        if (args is ["--web", ..])
        {
            if (args.Length != 2 || !Services.DeepLinkService.ProfileLink(args[1], out _) &&
                Services.SharedResource.Parse(args[1]) == null &&
                !string.Equals(args[1].TrimEnd('/'), Services.DeepLinkService.SponsorUri, StringComparison.OrdinalIgnoreCase))
                return;
            args = [args[1]];
        }

        bool createdNew;
        System.Threading.Mutex? mutex = null;
        try
        {
            // 使用当前会话的互斥锁，避免受限账户没有 Global 命名空间权限时被误判为已有实例。
            mutex = new System.Threading.Mutex(true, "Local\\MuseDashTOOL-SingleInstance", out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // 无法创建互斥锁时仍应允许主窗口启动，不能将权限问题伪装成已有实例。
            createdNew = true;
        }

        if (!createdNew)
        {
            // 如果有参数则发送参数否则发送激活指令以唤醒主窗口
            var sendArgs = (args != null && args.Length > 0) ? args : new[] { "musedashtool://activate" };
            Bootstrapper.SendArgsToPrimaryInstance(sendArgs);
            return;
        }

        Bootstrapper.StartDeepLinkPipeServer();
        
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            Bootstrapper.StopDeepLinkPipeServer();
            mutex?.Dispose();
        }
    }

    // ANGLE 在个别旧驱动上可能卡在创建首个窗口，未到达首帧时下次使用软件渲染。
    private static string? _pendingRenderer;

    private static Win32PlatformOptions CreateWindowOptions()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MdModManager");
                Directory.CreateDirectory(directory);
                var marker = Path.Combine(directory, "angle-startup.pending");
                if (!TryMarkRendererStartup(marker)) return SoftwareRendering();
                _pendingRenderer = marker;
                return new Win32PlatformOptions
                {
                    WinUICompositionBackdropCornerRadius = 16,
                    RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
                    CompositionMode = [Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition,
                        Win32CompositionMode.RedirectionSurface]
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Using software rendering: {ex.Message}");
            }
        }
        return SoftwareRendering();
    }

    private static bool TryMarkRendererStartup(string marker)
    {
        // 启动失败只让同一构建回退，更新后允许重新尝试硬件渲染
        var build = typeof(Program).Module.ModuleVersionId.ToByteArray();
        using var file = File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Span<byte> previous = stackalloc byte[16];
        if (file.Length == previous.Length)
        {
            file.ReadExactly(previous);
            if (previous.SequenceEqual(build)) return false;
        }
        file.SetLength(0);
        file.Position = 0;
        file.Write(build);
        return true;
    }

    private static Win32PlatformOptions SoftwareRendering() => new()
    {
        RenderingMode = [Win32RenderingMode.Software],
        CompositionMode = [Win32CompositionMode.RedirectionSurface]
    };

    internal static void RendererReady()
    {
        if (_pendingRenderer == null) return;
        try { File.Delete(_pendingRenderer); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Services.RuntimeLog.Write("Renderer", ex.Message);
        }
        _pendingRenderer = null;
    }

    // Avalonia 配置
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(CreateWindowOptions())
            .With(Services.AppFonts.CreateOptions())
            .LogToTrace();

        return builder;
    }
}
