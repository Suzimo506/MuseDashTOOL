using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MdModManager.Services;

namespace MdModManager.Views;

public partial class CustomChartSetupDialog : Window
{
    public CustomChartSetupDialog() => InitializeComponent();

    private static string T(string zh,string en) => I18nService.Instance.CurrentLanguage=="en-US" ? en : zh;
    private bool _required;
    internal bool InstallBetterMd => ModChoice.IsEnabled && ModChoice.IsChecked == true;
    internal bool Migrate => MigrationRow.IsVisible && MigrationChoice.IsChecked == true;
    internal bool SuppressMigrationPrompt { get; private set; }

    internal CustomChartSetupDialog(CustomChartEnvironment env, bool migration, bool migrationOnly) : this()
    {
        Title = Heading.Text = T("自制谱环境检查","Custom chart setup");
        _required = !env.LoaderReady || !env.HasRuntime;
        Summary.Text = _required ? T("缺失的运行环境已勾选，确认后安装。可选项目可按需调整。",
            "Missing requirements are selected. Choose any optional items before continuing.")
            : T("运行环境已就绪，已安装的组件会保留。","Your runtime is ready. Installed components will be kept.");
        string installed=T("已安装","Installed"), required=T("必须安装","Required"), optional=T("可选","Optional");
        LoaderHint.Text = env.LoaderReady ? $"v{env.NumericVersion}" :
            env.Dependencies.ResetLegacyPin ? T("将备份配置并解除 Cpp2IL .10 版本锁定","Back up settings and remove the Cpp2IL .10 pin") :
            env.NeedsCore ? T($"模组加载器 · 需要 {CustomChartEnvironment.MinimumVersion} 或更高版本",
                $"Mod loader · requires {CustomChartEnvironment.MinimumVersion} or later") :
            !env.HasEntry ? T("缺少加载入口，将补齐入口文件","Missing loader entry file") :
                T("将补齐首次启动所需的 Cpp2IL 或 Unity 依赖","Restore missing Cpp2IL or Unity files for first launch");
        RuntimeHint.Text = T("轻量运行库 · 无需安装 SDK","Runtime only · no SDK needed");
        ModHint.Text = T("在游戏中加载和游玩自制谱","Play custom charts in Muse Dash");
        LoaderChoice.IsChecked = RuntimeChoice.IsChecked = true;
        LoaderChoice.IsEnabled = RuntimeChoice.IsEnabled = false;
        ModChoice.IsEnabled = !env.HasBetterMd;
        ModChoice.IsChecked = true;
        MigrationRow.IsVisible = migration;
        MigrationTitle.Text = T("迁移非 MDM 谱面","Convert legacy charts");
        MigrationHint.Text = T("打包至 Custom_Albums，校验成功后移除原文件。","Pack into Custom_Albums. Originals are removed after verification.");
        MigrationStatus.Text = optional;
        SkipMigration.IsVisible = migrationOnly && migration;
        SkipMigration.Content = T("不再提醒迁移","Don't remind me again");
        SetStatus(Loader,env.LoaderReady,env.LoaderReady ? installed : required);
        SetStatus(Runtime,env.HasRuntime,env.HasRuntime ? installed : required);
        SetStatus(Mod,env.HasBetterMd,env.HasBetterMd ? installed : optional);
        Later.Content = T("稍后再说","Not now");
        Dismiss.SetValue(Avalonia.Automation.AutomationProperties.NameProperty,T("关闭","Close"));
        Later.IsVisible = !env.Ready || migration;
        Refresh();
    }

    private void SelectionChanged(object? sender,RoutedEventArgs e) => Refresh();
    private void Refresh()
    {
        if (Install == null) return;
        bool install = _required || InstallBetterMd;
        Install.Content = install ? (Migrate ? T("安装并迁移","Install and convert") : T("一键安装","Install now"))
            : Migrate ? T("开始迁移","Convert charts") : T("完成","Done");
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

    private void SkipMigrationClick(object? sender, RoutedEventArgs e)
    {
        SuppressMigrationPrompt = true;
        Close(false);
    }

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}
