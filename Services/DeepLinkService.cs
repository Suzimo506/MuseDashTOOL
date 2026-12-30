using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.ViewModels;
using Microsoft.Win32;

namespace MdModManager.Services;

public sealed class DeepLinkService
{
    private const string ActivationScheme = "musedashtool";
    public const string SponsorUri = "musedashtool://sponsor";

    internal static bool ProfileLink(string uri, out string profile)
    {
        const string prefix = "musedashtool://profile/";
        profile = uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? uri[prefix.Length..] : "";
        return profile.Length == 32 && profile.All(char.IsAsciiHexDigitLower);
    }

    public Task SetupAsync()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(processPath))
                return Task.CompletedTask;

            // Only public navigation links pass the --web allowlist.
            if (string.Equals(System.IO.Path.GetFileName(processPath), "MuseDashTOOL.exe", StringComparison.OrdinalIgnoreCase))
            {
                using var protocol = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ActivationScheme}");
                protocol.SetValue("", "URL:MuseDashTOOL");
                protocol.SetValue("URL Protocol", "");
                using var open = protocol.CreateSubKey(@"shell\open\command");
                open.SetValue("", $"\"{processPath}\" --web \"%1\"");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
        }
        return Task.CompletedTask;
    }

    public void HandleStartupArgs(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            return;
        }

        HandleUri(args[0]);
    }

    public void HandleUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme != ActivationScheme)
        {
            return;
        }

        ActivateMainWindow(true);
        if (string.Equals(uri.TrimEnd('/'), SponsorUri, StringComparison.OrdinalIgnoreCase))
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow?.DataContext is MainWindowViewModel vm)
                vm.OpenSponsorFromLink();
            return;
        }

        if (SharedResource.Parse(uri) is { } resource)
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: Views.MainWindow main })
                main.OpenResource(resource);
            return;
        }

        if (ProfileLink(uri, out var profile))
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: Views.MainWindow window })
                window.OpenProfile(profile);
            return;
        }

        if (TryParseGlobalSearchRequest(parsed, out var request))
        {
            Ioc.Default.GetRequiredService<INavigationService>().RequestNavigateToGlobalChartSearch(request);
        }
    }

    internal async Task UpdateBetterMdAsync(string game, Version target, int processId)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
            { MainWindow: Views.MainWindow { DataContext: MainWindowViewModel vm } window }) return;
        ActivateMainWindow(true);
        var manager = vm.ModManager;
        if (manager == null || manager.UpdatingBetterMd) return;

        manager.UpdatingBetterMd = true;
        try
        {
            var notifications = Ioc.Default.GetRequiredService<INotificationService>();
            var catalog = Ioc.Default.GetRequiredService<IModCatalogService>();
            var text = I18nService.Instance;
            var progress = notifications.ShowPersistentProgress(text["BetterMD_Updating"]);
            string message;
            try
            {
                if (manager.HasPendingBetterMdChange(game))
                    throw new InvalidDataException(text["BetterMD_Conflict"]);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var waitedForExit = false;
                async Task WaitForExitAsync()
                {
                    waitedForExit = true;
                    System.Diagnostics.Process process;
                    try { process = System.Diagnostics.Process.GetProcessById(processId); }
                    catch (ArgumentException) { return; }
                    using (process)
                    {
                        if (process.HasExited || !string.Equals(process.MainModule?.FileName,
                            Path.Combine(game, "MuseDash.exe"), StringComparison.OrdinalIgnoreCase)) return;
                        await Dispatcher.UIThread.InvokeAsync(() => window.ShowMessageBoxAsync(text["BetterMD_Locked"]));
                        await process.WaitForExitAsync();
                    }
                }
                var installed = await Task.Run(() =>
                    BetterMdUpdate.InstallAsync(game, target, catalog, timeout.Token, WaitForExitAsync));
                message = string.Format(text[waitedForExit ? "BetterMD_Reopen" : "BetterMD_Ready"], installed);
                if (vm.CurrentPage == manager) _ = manager.InitializeAsync();
                else _ = manager.RefreshUpdateBadgeAsync();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("BetterMD", ex.GetType().Name);
                message = ex is InvalidDataException ? ex.Message : text["BetterMD_Failed"];
            }
            finally { notifications.RemoveNotification(progress); }

            if (!window.IsVisible) return;
            ActivateMainWindow(true);
            await window.ShowMessageBoxAsync(message);
        }
        catch (Exception ex) { RuntimeLog.Write("BetterMD", ex.GetType().Name); }
        finally { manager.UpdatingBetterMd = false; }
    }

    private static bool TryParseGlobalSearchRequest(Uri uri, out MdenGlobalSearchRequest request)
    {
        request = null!;

        var command = string.IsNullOrWhiteSpace(uri.Host)
            ? uri.AbsolutePath.Trim('/')
            : uri.Host;
        if (!string.Equals(command, "global-search", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var query = GetQueryValue(uri.Query, "query");
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        _ = int.TryParse(GetQueryValue(uri.Query, "difficulty"), out var difficulty);
        request = new MdenGlobalSearchRequest(
            query.Trim(),
            NormalizeOptional(GetQueryValue(uri.Query, "chartKey")),
            difficulty,
            NormalizeOptional(GetQueryValue(uri.Query, "artist")),
            NormalizeOptional(GetQueryValue(uri.Query, "charter")));
        return true;
    }

    private static string? GetQueryValue(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var value = query[0] == '?' ? query[1..] : query;
        foreach (var part in value.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var name = Uri.UnescapeDataString(pair[0].Replace("+", " "));
            if (!string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return pair.Length > 1
                ? Uri.UnescapeDataString(pair[1].Replace("+", " "))
                : string.Empty;
        }

        return null;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private void ActivateMainWindow(bool force)
    {
        var app = Application.Current;
        if (app?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = desktop.MainWindow;
            if (mainWindow != null)
            {
                if (mainWindow.WindowState == WindowState.Minimized)
                {
                    mainWindow.WindowState = WindowState.Normal;
                }

                if (force)
                {
                    mainWindow.Topmost = true;
                    mainWindow.Topmost = false;
                }

                Dispatcher.UIThread.Post(mainWindow.Activate);
            }
        }
    }
}
