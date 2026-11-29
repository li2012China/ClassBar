using System.IO;
using ClassIsland.Core;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared.Helpers;
using FancyAnima.Controls;
using FancyAnima.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FancyAnima;

/// <summary>
/// FancyAnima（Windows 版）内置注册入口：使用 GDI + UpdateLayeredWindow 原生涟漪特效。
/// </summary>
public static class Plugin
{
    public static void RegisterServices(IServiceCollection services)
    {
        var configFolder = Path.Combine(CommonDirectories.AppConfigPath, "FancyAnima");
        Directory.CreateDirectory(configFolder);
        var settingsPath = Path.Combine(configFolder, "Settings.json");

        var settings = ConfigureFileHelper.LoadConfig<Settings.Settings>(settingsPath);
        settings.PropertyChanged += (_, _) => ConfigureFileHelper.SaveConfig(settingsPath, settings);

        services.AddSingleton(settings);
        services.AddSingleton<FancyAnimaHost>();
        services.AddHostedService(sp => sp.GetRequiredService<FancyAnimaHost>());
        services.AddSettingsPage<SettingsPage>();
    }
}
