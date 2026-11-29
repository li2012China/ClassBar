using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClassIsland.Integrations.EntertainingIsland.Models;

/// <summary>
/// RSS 新闻提醒设置
/// </summary>
public partial class RssSettings : ObservableObject
{
    [ObservableProperty]
    private string _rssFeedUrl = "https://www.zhihu.com/rss";

    /// <summary>提醒中显示的新闻条数</summary>
    [ObservableProperty]
    private int _rssDisplayCount = 3;

    /// <summary>单条标题最大长度</summary>
    [ObservableProperty]
    private int _rssMaxTitleLength = 50;

    /// <summary>全屏新闻：每条新闻停留秒数</summary>
    [ObservableProperty]
    private int _fullscreenIntervalSeconds = 8;

    /// <summary>全屏新闻：最多显示的新闻条数</summary>
    [ObservableProperty]
    private int _fullscreenMaxCount = 10;

    /// <summary>全屏新闻：进场后的片头文字动画</summary>
    [ObservableProperty]
    private FullscreenIntroSettings _intro = new();
}

/// <summary>
/// RSS 预设源
/// </summary>
public static class RssPresets
{
    public static ReadOnlyCollection<(string Name, string Url)> Feeds { get; } = new(
        new List<(string, string)>
        {
            ("少数派", "https://sspai.com/feed"),
            ("V2EX 最新", "https://www.v2ex.com/feed/tab/tech.xml"),
            ("Hacker News", "https://news.ycombinator.com/rss"),
            ("36氪", "https://36kr.com/feed"),
            ("TechCrunch", "http://feeds.feedburner.com/TechCrunch/"),
            ("The Verge", "https://www.theverge.com/rss/index.xml"),
            ("Ars Technica", "http://feeds.arstechnica.com/arstechnica/index/"),
        }
    );
}
