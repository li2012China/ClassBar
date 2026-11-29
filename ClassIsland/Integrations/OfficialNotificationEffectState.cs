using System.IO;
using ClassIsland.Services;
using ClassIsland.Shared;
using ClassIsland.Shared.Models.Notification;

namespace ClassIsland.Integrations;

/// <summary>
/// 官方提醒特效状态探针（内置功能专用）。
///
/// 原插件（FancyAnima / FancyAnimaForLinux）以插件身份运行时，无法强类型访问宿主
/// 设置，只能靠解析 Settings.json 或 dynamic 反射获取官方特效开关。
/// 现在两者都是主程序内置功能，直接读取 SettingsService 的内存设置即可——
/// 与 MainWindowLine 的渲染门控完全同源，实时、准确、无需重启。
/// </summary>
public static class OfficialNotificationEffectState
{
    private static SettingsService SettingsService =>
        IAppHost.GetService<SettingsService>()
        ?? throw new InvalidOperationException("设置服务尚未初始化");

    /// <summary>
    /// 官方特效当前是否会播。判定与 MainWindowLine 渲染门控一致：
    /// 总闸 AllowNotificationEffect 开，且（全局 IsNotificationEffectEnabled 开
    /// 或任一 IsSettingsEnabled=true 的自定义条目 IsNotificationEffectEnabled 开）。
    /// </summary>
    public static bool IsEnabled()
    {
        var settings = SettingsService.Settings;
        if (!settings.AllowNotificationEffect)
        {
            return false;
        }
        if (settings.IsNotificationEffectEnabled)
        {
            return true;
        }
        foreach (var s in settings.NotificationProvidersNotifySettings.Values)
        {
            if (s is { IsSettingsEnabled: true, IsNotificationEffectEnabled: true })
            {
                return true;
            }
        }
        foreach (var s in settings.NotificationChannelsNotifySettings.Values)
        {
            if (s is { IsSettingsEnabled: true, IsNotificationEffectEnabled: true })
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 全面关闭官方提醒特效（总闸 + 全局开关 + 所有启用的自定义条目）。
    /// 运行时内存修改立即生效（MainWindowLine 每次提醒实时读取），
    /// 并通过 SettingsService 持久化，无需重启。返回是否成功。
    /// </summary>
    public static bool TryDisable(Action<string>? log = null)
    {
        try
        {
            var settings = SettingsService.Settings;
            settings.AllowNotificationEffect = false;
            settings.IsNotificationEffectEnabled = false;
            foreach (var s in settings.NotificationProvidersNotifySettings.Values)
            {
                if (s is { IsSettingsEnabled: true })
                {
                    s.IsNotificationEffectEnabled = false;
                }
            }
            foreach (var s in settings.NotificationChannelsNotifySettings.Values)
            {
                if (s is { IsSettingsEnabled: true })
                {
                    s.IsNotificationEffectEnabled = false;
                }
            }
            log?.Invoke("[OfficialEffect] 已通过运行时设置全面关闭官方特效（总闸+全局+自定义条目，立即生效）");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[OfficialEffect] 关闭官方特效失败: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }
}
