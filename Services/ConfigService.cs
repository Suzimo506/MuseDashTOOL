using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using MdModManager.Helpers;
using MdModManager.Models;

namespace MdModManager.Services;

public interface IConfigService
{
    AppConfig Config { get; }
    void Load();
    Task LoadAsync();
    Task SaveAsync();
}

public class ConfigService : IConfigService
{
    private readonly string _configFolderPath;
    private readonly string _configFilePath;
    private readonly System.Threading.SemaphoreSlim _writeLock = new(1, 1);

    public AppConfig Config { get; private set; } = new() { HasAppliedMdtFont = true };

    public ConfigService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _configFolderPath = Path.Combine(appData, "MdModManager");
        _configFilePath = Path.Combine(_configFolderPath, "config.json");
        // 初始化默认配置的版本号
        Config.LastRunVersion = typeof(AppConfig).Assembly.GetName().Version!.ToString();
    }

    public void Load() => LoadAsync().GetAwaiter().GetResult();

    public async Task LoadAsync()
    {
        try
        {
            if (!File.Exists(_configFilePath)) return;

            var json = await File.ReadAllTextAsync(_configFilePath).ConfigureAwait(false);
            var config = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfig);
            if (config == null) return;

            NormalizeLegacyConfig(config);
            Config = config;
            if (config.HasAppliedMdtFont) return;

            // 旧配置只重置一次字体，保留之后的手动选择
            config.CustomFontFamily = "";
            config.HasAppliedMdtFont = true;
            await SaveAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load config: {ex}");
        }
    }

    public async Task SaveAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_configFolderPath);
            var json = JsonSerializer.Serialize(Config, AppJsonContext.Default.AppConfig);
            // 同一目录内替换，避免并发保存或更新中断时留下半份配置。
            var temp = _configFilePath + ".tmp";
            await File.WriteAllTextAsync(temp, json).ConfigureAwait(false);
            File.Move(temp, _configFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ConfigService", $"保存配置失败：{ex.Message}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void NormalizeLegacyConfig(AppConfig config)
    {
        // 旧客户端用 v1.x.x 记录对第一版须知的确认，不能视为已确认后续修订。
        if (config.AcknowledgedNoticeVersion is ['v', ..] &&
            Version.TryParse(config.AcknowledgedNoticeVersion.AsSpan(1), out _))
            config.AcknowledgedNoticeVersion = "notice:1";

        // 教程选项和公告屏蔽记录独立于程序版本。
        config.SuppressedAnnouncements ??= new();
    }

}
