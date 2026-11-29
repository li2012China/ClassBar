using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using ClassIsland.Integrations;
using FancyAnima.Settings;
using Microsoft.Extensions.Logging;

namespace FancyAnima.Services;

/// <summary>
/// 首次运行引导 —— 直接使用 FluentAvalonia 官方 ContentDialog（ClassBar
/// 内置对话框同款），官方样式、深浅色主题自动适配，不再自绘任何界面。
///
/// 内置化变更：原插件只能引导用户手动关闭官方特效；现在可直接通过
/// <see cref="OfficialNotificationEffectState"/> 运行时直改设置，
/// 一键「自动关闭并启用」立即生效、免重启。
/// </summary>
public static class FirstRunGuideService
{
    public static async void ShowIfNeeded(Settings.Settings settings)
    {
        if (settings.FirstRunComplete) return;

        var dialog = new ContentDialog
        {
            Title = "欢迎使用 FancyAnima",
            Content = new TextBlock
            {
                Text = "官方全屏提醒特效会与 FancyAnima 的特效叠加。\n\n" +
                       "点击「自动关闭并启用」将自动完成：\n" +
                       "· 全面关闭官方全屏提醒特效（含全局开关与自定义设置）\n" +
                       "· 启用 FancyAnima 高性能提醒特效\n\n" +
                       "立即生效、无需重启。",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "自动关闭并启用",
            CloseButtonText = "稍后提醒我"
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
            return; // 稍后提醒我 —— 不做任何写入

        OfficialNotificationEffectState.TryDisable();
        settings.EnableHighPerformanceAnimation = true;
        settings.FirstRunComplete = true;
    }
}
