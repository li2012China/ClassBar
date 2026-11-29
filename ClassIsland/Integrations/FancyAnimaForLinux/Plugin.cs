using System.IO;
using ClassIsland.Core;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared.Helpers;
using FancyAnimaForLinux.Controls;
using FancyAnimaForLinux.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FancyAnimaForLinux;

/// <summary>
/// FancyAnimaForLinux 内置注册入口：默认使用纯 X11 原生涟漪特效，
/// 可通过 FANCYANIMA_RENDERER=x11|skia|gdi 强制切换后端。
/// </summary>
public static class Plugin
{
    public static void RegisterServices(IServiceCollection services)
    {
        var configFolder = Path.Combine(CommonDirectories.AppConfigPath, "FancyAnimaForLinux");
        Directory.CreateDirectory(configFolder);
        var settingsPath = Path.Combine(configFolder, "Settings.json");

        var settings = ConfigureFileHelper.LoadConfig<Settings.Settings>(settingsPath);
        settings.PropertyChanged += (_, _) => ConfigureFileHelper.SaveConfig(settingsPath, settings);

        services.AddSingleton(settings);
        services.AddSingleton<FancyAnimaForLinuxHost>();
        services.AddHostedService(sp => sp.GetRequiredService<FancyAnimaForLinuxHost>());
        services.AddSingleton<FirstRunGuideService>();
        services.AddSettingsPage<SettingsPage>();
    }
}
