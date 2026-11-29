using ClassIsland.Core.Extensions.Registry;
using EarthquakeWarning.Controls.NotificationProviders;
using EarthquakeWarning.Services.NotificationProviders;
using Microsoft.Extensions.DependencyInjection;

namespace EarthquakeWarning;

/// <summary>
/// 地震预警内置注册入口。
/// </summary>
public static class Plugin
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddNotificationProvider<EarthquakeNotificationProvider, EarthquakeNotificationProviderSettingsControl>();
    }
}
