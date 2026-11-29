using System.IO;
using ClassIsland.Core;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared.Helpers;
using DutyListPlugin.Components;
using DutyListPlugin.Migration;
using DutyListPlugin.Models;
using DutyListPlugin.Notifications;
using DutyListPlugin.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace DutyListPlugin;

/// <summary>
/// 值日生名单内置注册入口与配置持有者。
/// </summary>
public static class Plugin
{
    public static DutyConfig Config { get; private set; } = new();

    /// <summary>设置页点击“立即刷新”时触发，通知所有 DutyDisplayComponent 立即重绘。</summary>
    public static event Action? DisplayRefreshRequested;

    private static string _configPath = "";

    public static void RegisterServices(IServiceCollection services)
    {
        var configFolder = Path.Combine(CommonDirectories.AppConfigPath, "DutyList");
        Directory.CreateDirectory(configFolder);
        _configPath = Path.Combine(configFolder, "duty.json");

        if (LegacyConfigMigrator.IsLegacyConfig(_configPath))
        {
            var migrated = LegacyConfigMigrator.Migrate(_configPath);
            if (migrated is not null)
            {
                Config = migrated;
                ConfigureFileHelper.SaveConfig(_configPath, Config);
            }
            else
            {
                Config = new DutyConfig();
            }
        }
        else
        {
            Config = ConfigureFileHelper.LoadConfig<DutyConfig>(_configPath) ?? new DutyConfig();
        }

        Config.PropertyChanged += (_, _) => Save();

        services.AddSettingsPage<DutySettingsPage>();
        services.AddComponent<DutyDisplayComponent>();
        services.AddNotificationProvider<DutyNotificationProvider>();
    }

    public static void Save()
    {
        if (!string.IsNullOrEmpty(_configPath))
        {
            ConfigureFileHelper.SaveConfig(_configPath, Config);
        }
    }

    public static void TriggerDisplayRefresh() => DisplayRefreshRequested?.Invoke();
}
