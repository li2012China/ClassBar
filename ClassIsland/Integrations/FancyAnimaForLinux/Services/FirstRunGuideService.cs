using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;

namespace FancyAnimaForLinux.Services;

/// <summary>
/// 首次运行引导 —— 直接使用 FluentAvalonia 官方 ContentDialog（ClassIsland
/// 内置对话框同款），官方样式、深浅色主题自动适配，不再自绘任何界面。
///
/// v1.0.1.0 变更：
///   - 「我已关闭官方特效」→「自动关闭并启用」；
///   - 点击后自动关闭 ClassIsland 官方全屏特效（FR-02，运行时直改立即生效，
///     失败回退写 Settings.json）、启用插件特效（FR-03）、
///     标记引导完成不再弹窗（FR-04）；
///   - 「稍后提醒我」保持原样，不做任何写入（FR-05）。
///
/// dev2.1 变更：
///   - 关闭逻辑升级为"全面关闭"：总闸 AllowNotificationEffect + 全局
///     IsNotificationEffectEnabled + 所有启用自定义设置的 provider/通道条目
///     （单改全局字段会被请求级自定义设置覆盖，官方特效仍在播）；
///   - 新增 ShowIfOfficialEffectEnabled()：进入插件设置页时自动检测官方特效，
///     若仍开启则弹出引导窗口（用户可一键关闭）。
/// </summary>
public class FirstRunGuideService
{
    private readonly Settings.Settings _settings;
    private readonly ILogger<FirstRunGuideService> _logger;

    public FirstRunGuideService(
        Settings.Settings settings,
        ILogger<FirstRunGuideService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    /// <summary>首次启动引导：仅当引导未完成时弹出（FR-04 标记后不再弹）。</summary>
    public async void ShowIfNeeded()
    {
        if (_settings.FirstRunComplete) return;
        await ShowGuideDialogAsync();
    }

    /// <summary>
    /// 自动检测引导：进入插件设置页时调用。
    /// 检测官方全屏特效是否开启（总闸/全局/自定义条目任一开启即视为开），
    /// 开启则弹出引导窗口，让用户一键关闭 —— 无论首启标记是否已完成。
    /// 内置化后直接读取 SettingsService 的内存设置，与渲染门控同源、实时准确。
    /// </summary>
    public async void ShowIfOfficialEffectEnabled()
    {
        var enabled = ClassIslandSettingsHelper.IsOfficialEffectEnabled(
            out _, msg => _logger.LogInformation("{Message}", msg));
        _logger.LogInformation("[FancyAnimaForLinux] 设置页自动检测官方特效: 开启={Enabled}", enabled);
        if (!enabled) return;

        await ShowGuideDialogAsync();
    }

    /// <summary>弹出引导对话框并处理用户选择（首启与设置页自动检测共用）。</summary>
    private async Task ShowGuideDialogAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "检测到官方全屏特效仍开启",
            Content = new TextBlock
            {
                Text = "ClassIsland 官方全屏提醒特效仍处于开启状态，会与 FancyAnimaForLinux 的特效叠加。\n\n" +
                       "点击「自动关闭并启用」将自动完成：\n" +
                       "· 全面关闭 ClassIsland 官方全屏提醒特效（含全局开关与自定义设置）\n" +
                       "· 启用 FancyAnimaForLinux 高性能提醒特效\n\n" +
                       "通常立即生效、无需重启。",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "自动关闭并启用",
            CloseButtonText = "稍后提醒我"
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
            return; // FR-05：稍后提醒我 —— 不做任何写入

        // FR-02：自动关闭官方特效 —— 运行时内存直改（全面关闭，立即生效、免重启）
        var changeResult = ClassIslandSettingsHelper.SetOfficialEffectOff(
            msg => _logger.LogInformation("{Message}", msg));
        if (changeResult == ClassIslandSettingsHelper.OfficialEffectChangeResult.Failed)
        {
            _logger.LogWarning("[FancyAnimaForLinux] 自动关闭官方特效失败，已提示用户手动操作");
            await ShowManualFallbackDialog();
        }

        // FR-03：启用插件特效
        _settings.EnableHighPerformanceAnimation = true;

        // FR-04：标记完成，首启弹窗不再重复弹出
        _settings.FirstRunComplete = true;
    }

    /// <summary>自动关闭失败时的兜底提示：引导用户手动关闭官方特效。</summary>
    private static async Task ShowManualFallbackDialog()
    {
        var dialog = new ContentDialog
        {
            Title = "未能自动关闭官方特效",
            Content = new TextBlock
            {
                Text = "自动修改 ClassIsland 设置失败（罕见情况，通常是文件被占用）。\n\n" +
                       "请手动关闭官方特效：\n" +
                       "1. 打开 ClassIsland 设置\n" +
                       "2. 进入「提醒」→「高级设置」\n" +
                       "3. 关闭「启用提醒强调特效」与「允许提醒特效」开关\n\n" +
                       "FancyAnimaForLinux 特效仍会正常启用。",
                TextWrapping = TextWrapping.Wrap
            },
            CloseButtonText = "知道了"
        };
        await dialog.ShowAsync();
    }
}
