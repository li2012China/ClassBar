using System.IO;
using ClassIsland.Core;
using ClassIsland.Core.Extensions.Registry;
using ClassGuard.Services;
using ClassGuard.Views.NotificationProviderSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClassGuard;

/// <summary>
/// ClassGuard 离班提醒内置注册入口。
/// </summary>
public static class Plugin
{
    public static void RegisterServices(IServiceCollection services)
    {
        var configFolder = Path.Combine(CommonDirectories.AppConfigPath, "ClassGuard");
        Directory.CreateDirectory(configFolder);

        services.AddSingleton(serviceProvider =>
            new ClassGuardSettingsStore(
                configFolder,
                serviceProvider.GetRequiredService<ILogger<ClassGuardSettingsStore>>()));

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IClassGuardSystemProbe, WindowsClassGuardSystemProbe>();
        }
        else
        {
            // Linux 使用 /proc/mounts + DriveInfo 双路径探测可移动磁盘。
            services.AddSingleton<IClassGuardSystemProbe, LinuxClassGuardSystemProbe>();
        }
        services.AddSingleton<IClassGuardLessonState, ClassIslandLessonState>();
        services.AddSingleton<IClassGuardReminderService, ClassGuardReminderService>();
        services.AddSingleton<ClassGuardSubjectCatalog>();
        services.AddSingleton<ClassGuardInspector>();
        services.AddSingleton<ClassGuardPendingCheck>();
        // 离班提醒：设置入口在【设置 → 提醒】的“离班提醒”条目中。
        services.AddNotificationProvider<ClassGuardNotificationProvider, ClassGuardNotificationProviderSettingsControl>();
        services.AddHostedService<ClassGuardMonitorService>();
    }
}
