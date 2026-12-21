using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class CustomChartSetupDialog : Window
{
    public CustomChartSetupDialog() => InitializeComponent();

    internal CustomChartSetupDialog(CustomChartEnvironment env) : this()
    {
        var en = I18nService.Instance.CurrentLanguage == "en-US";
        string T(string zh, string english) => en ? english : zh;
        Title = Heading.Text = T("自制谱环境检查", "Custom chart setup");
        var minimum = CustomChartEnvironment.MinimumVersion;
        Summary.Text = env.Ready ? T("所需组件均已安装。", "All required components are installed.")
            : env.NeedsCore ? T($"需要 MelonLoader {minimum} 或更高版本，仅安装缺失或不兼容的组件。",
                $"Requires MelonLoader {minimum} or later. Only missing or incompatible components will be installed.")
            : T("仅补齐缺失的组件，保留已安装的版本。", "Only missing components will be installed.");
        EntryLabel.Text = T("加载入口", "Loader entry");
        var missing = T("未安装", "Not installed");
        var installed = T("已安装", "Installed");
        var loaderStatus = !env.HasCore && env.LoaderVersion == null ? missing
            : !env.VersionKnown ? T("无法识别版本", "Unknown version")
            : !env.HasCore ? T($"{env.NumericVersion} · 缺少 net6 核心", $"{env.NumericVersion} · Missing net6 core")
            : !env.VersionSupported ? T($"{env.NumericVersion} · 版本过低", $"{env.NumericVersion} · Outdated")
            : env.NumericVersion!;
        SetStatus(Loader, env.HasCore && env.VersionSupported, loaderStatus);
        SetStatus(Entry, env.HasEntry, env.HasEntry ? T("已检测到", "Detected") : T("缺少入口文件", "Missing entry DLL"));
        SetStatus(Mod, env.HasBetterMd, env.HasBetterMd ? installed : missing);
        SetStatus(Runtime, env.HasRuntime, env.HasRuntime ? installed : missing);
        Later.Content = T("稍后再说", "Not now");
        Dismiss.SetValue(Avalonia.Automation.AutomationProperties.NameProperty, T("关闭", "Close"));
        Later.IsVisible = !env.Ready;
        Install.Content = env.Ready ? T("完成", "Done") : T("一键安装", "Install now");
    }

    private static void SetStatus(TextBlock label, bool ready, string text)
    {
        label.Text = text;
        label.Classes.Set("ready", ready);
    }

    private void DragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (!Dismiss.IsPointerOver && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}
