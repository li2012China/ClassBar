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
/// 显示 RSS 新闻提醒：从设置页配置的订阅源拉取新闻，并通过“行动提醒”显示。
/// </summary>
[ActionInfo("classbar.entertainment.rss", "显示RSS新闻提醒", "\uEEAD", defaultGroupToMenu: "娱乐")]
public class RssNotificationAction : ActionBase
{
    static ActionNotificationProvider ActionNotificationProvider { get; } =
        IAppHost.Host.Services.GetServices<IHostedService>().OfType<ActionNotificationProvider>().First();

    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await ShowRssNotificationCore();
    }

    /// <summary>拉取新闻并显示提醒，可由设置页的测试按钮调用。</summary>
    public static async Task ShowRssNotificationCore()
    {
        var rss = IAppHost.GetService<EntertainingIslandSettingsStore>().Rss;

        var (sourceName, items) = string.IsNullOrWhiteSpace(rss.RssFeedUrl)
            ? ("", new List<RssFeedService.RssItem>())
            : await RssFeedService.LoadAsync(rss.RssFeedUrl);

        var maxLen = Math.Max(10, rss.RssMaxTitleLength);
        var count = Math.Max(1, rss.RssDisplayCount);
        var lines = items.Take(count)
            .Select(i => i.Title.Length > maxLen ? i.Title[..maxLen] + "..." : i.Title)
            .ToList();
        var text = lines.Count > 0
            ? string.Join("\n", lines)
            : "暂时无法获取新闻，请检查网络或订阅源地址。";

        await Dispatcher.UIThread.InvokeAsync(() => ActionNotificationProvider.ShowNotificationAsync(
            new NotificationRequest
            {
                MaskContent = NotificationContent.CreateTwoIconsMask(
                    string.IsNullOrEmpty(sourceName) ? "RSS 新闻" : sourceName,
                    hasRightIcon: false,
                    factory: content => content.Duration = TimeSpan.FromSeconds(3)),
                OverlayContent = NotificationContent.CreateSimpleTextContent(
                    text,
                    factory: content => content.Duration = TimeSpan.FromSeconds(6 + 4 * Math.Max(1, lines.Count)))
            }));
    }
}
