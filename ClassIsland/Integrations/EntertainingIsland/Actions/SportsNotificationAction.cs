using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using ClassIsland.Integrations.EntertainingIsland.Services;
using ClassIsland.Services.NotificationProviders;
using ClassIsland.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassIsland.Integrations.EntertainingIsland.Actions;

/// <summary>
/// 显示体育赛事提醒：读取设置页配置的赛事数据，并通过“行动提醒”显示。
/// </summary>
[ActionInfo("classbar.entertainment.sports", "显示体育赛事提醒", "\uF02B", defaultGroupToMenu: "娱乐")]
public class SportsNotificationAction : ActionBase
{
    static ActionNotificationProvider ActionNotificationProvider { get; } =
        IAppHost.Host.Services.GetServices<IHostedService>().OfType<ActionNotificationProvider>().First();

    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await ShowSportsNotificationCore();
    }

    /// <summary>读取赛事数据并显示提醒，可由设置页的测试按钮调用。</summary>
    public static async Task ShowSportsNotificationCore()
    {
        var service = IAppHost.GetService<SportsService>();

        if (service.Count == 0)
        {
            await service.FetchFromUrlAsync();
        }

        var simple = service.GetSimpleText();
        var detailed = service.GetDetailedText();
        var match = service.GetCurrent();
        var league = match?.League ?? "";

        var hasData = service.Count > 0;
        var body = !hasData
            ? "暂无赛事数据，可在设置中填写手动数据或检查网络。"
            : league.Length > 0
                ? $"【{league}】{detailed}"
                : detailed;

        await Dispatcher.UIThread.InvokeAsync(() => ActionNotificationProvider.ShowNotificationAsync(
            new NotificationRequest
            {
                MaskContent = NotificationContent.CreateTwoIconsMask(
                    "体育赛事", hasRightIcon: false,
                    factory: content => content.Duration = TimeSpan.FromSeconds(3)),
                OverlayContent = NotificationContent.CreateSimpleTextContent(
                    body,
                    factory: content => content.Duration = TimeSpan.FromSeconds(10))
            }));
    }
}
