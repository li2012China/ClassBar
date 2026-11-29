using System.IO;
using ClassIsland.Core;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Integrations.EntertainingIsland.Actions;
using ClassIsland.Integrations.EntertainingIsland.Services;
using ClassIsland.Integrations.EntertainingIsland.Views.SettingsPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClassIsland.Integrations.EntertainingIsland;

/// <summary>
/// 内置娱乐资讯功能（源自 EntertainingIsland 项目，源码级原生集成，不经过插件系统）。
/// RSS 新闻与体育赛事已从主界面组件改为提醒：在【行动】中添加
/// “显示RSS新闻提醒”“显示体育赛事提醒”即可触发；配置入口在【设置 → 内置功能】。
/// </summary>
public static class Plugin
{
    public static void RegisterServices(IServiceCollection services)
    {
        var configFolder = Path.Combine(CommonDirectories.AppConfigPath, "EntertainingIsland");
        Directory.CreateDirectory(configFolder);

        services.AddSingleton(serviceProvider =>
            new EntertainingIslandSettingsStore(
                configFolder,
                serviceProvider.GetRequiredService<ILogger<EntertainingIslandSettingsStore>>()));

        // 体育赛事数据服务（全局单例，随自动刷新设置后台拉取）
        services.AddSingleton(serviceProvider =>
            new SportsService(serviceProvider.GetRequiredService<EntertainingIslandSettingsStore>().Sports));

        // 行动提供方（通过“行动提醒”显示；全屏新闻为全屏覆盖轮播）
        services.AddAction<RssNotificationAction>();
        services.AddAction<SportsNotificationAction>();
        services.AddAction<FullscreenNewsAction>();

        // 设置页：【设置 → 内置功能 → RSS 新闻与体育赛事】
        services.AddSettingsPage<EntertainingIslandSettingsPage>();
    }
}
