using ClassIsland.Integrations;

namespace FancyAnimaForLinux.Services;

/// <summary>
/// 官方特效状态助手（内置化精简版）。
///
/// 原插件以插件身份运行时，无法强类型访问宿主设置，需要：
///   - 逐级查找并解析 Settings.json（便携版/安装版/XDG 多路径）；
///   - 用 dynamic 反射读 App.Settings（运行时检测）；
///   - 写 Settings.json 兜底（需重启生效）。
///
/// 现在已作为主程序内置功能，直接通过
/// <see cref="OfficialNotificationEffectState"/> 读取 SettingsService 的
/// 内存设置——与 MainWindowLine 渲染门控完全同源，实时准确；
/// 关闭官方特效也是内存直改、立即生效并由 SettingsService 持久化，免重启。
/// 保留本类仅作调用方兼容 façade。
/// </summary>
public static class ClassIslandSettingsHelper
{
    public enum OfficialEffectChangeResult
    {
        /// <summary>已通过运行时设置直接修改（立即生效，无需重启）</summary>
        RuntimeApplied,

        /// <summary>失败（原文件写入回退路径已移除）</summary>
        Failed
    }

    /// <summary>
    /// 官方全屏特效是否开启（与渲染门控同源：总闸 + 全局 + 启用自定义的条目）。
    /// </summary>
    public static bool IsOfficialEffectEnabled(out string? matchedField, Action<string>? log = null)
    {
        matchedField = null;
        try
        {
            var enabled = OfficialNotificationEffectState.IsEnabled();
            log?.Invoke($"[FancyAnimaForLinux] 运行时直读官方特效状态: 开启={enabled}");
            return enabled;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[FancyAnimaForLinux] 读取官方特效状态失败，保守视为开启: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// 读取运行时设置判断官方特效是否开启。内置化后与文件检测同源，恒成功。
    /// </summary>
    public static bool TryGetOfficialEffectEnabledRuntime(out bool value, Action<string>? log = null)
    {
        try
        {
            value = OfficialNotificationEffectState.IsEnabled();
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[FancyAnimaForLinux] 运行时设置读取失败: {ex.Message}");
            value = true;
            return false;
        }
    }

    /// <summary>
    /// 全面关闭官方特效（总闸 + 全局 + 自定义条目），运行时立即生效、免重启。
    /// </summary>
    public static OfficialEffectChangeResult SetOfficialEffectOff(Action<string>? log = null)
        => OfficialNotificationEffectState.TryDisable(log)
            ? OfficialEffectChangeResult.RuntimeApplied
            : OfficialEffectChangeResult.Failed;
}
