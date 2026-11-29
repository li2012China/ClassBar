using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Attributes;
using ClassIsland.Integrations.EntertainingIsland.Services;
using ClassIsland.Integrations.EntertainingIsland.Views;
using ClassIsland.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace ClassIsland.Integrations.EntertainingIsland.Actions;

/// <summary>
/// 全屏新闻：拉取订阅源后，主界面退场，全屏窗口从左侧入场轮播粗体标题与正文；
/// 播放完或双击提前退出后向右侧出场并恢复主界面。
/// </summary>
[ActionInfo("classbar.entertainment.rss.fullscreen", "全屏新闻", "\uEEAD", defaultGroupToMenu: "娱乐")]
public class FullscreenNewsAction : ActionBase
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();
        await ShowFullscreenNewsCore();
    }

    /// <summary>拉取新闻并播放全屏轮播，可由设置页的测试按钮调用。</summary>
    public static async Task ShowFullscreenNewsCore()
    {
        var rss = IAppHost.GetService<EntertainingIslandSettingsStore>().Rss;

        var (sourceName, items) = string.IsNullOrWhiteSpace(rss.RssFeedUrl)
            ? ("", new List<RssFeedService.RssItem>())
            : await RssFeedService.LoadAsync(rss.RssFeedUrl);

        var maxCount = Math.Clamp(rss.FullscreenMaxCount, 1, 50);
        var list = items.Take(maxCount).ToList();
        if (list.Count == 0)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var mainWindow = App.GetService<MainWindow>();
            try
            {
                await mainWindow.EnterFullscreenOverlayAsync();
                await FullscreenNewsWindow.PlayAsync(
                    sourceName, list, rss.FullscreenIntervalSeconds);
            }
            finally
            {
                await mainWindow.ExitFullscreenOverlayAsync();
            }
        });
    }
}
