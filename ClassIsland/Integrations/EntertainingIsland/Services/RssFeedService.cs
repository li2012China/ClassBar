using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ClassIsland.Integrations.EntertainingIsland.Services;

/// <summary>
/// RSS/Atom 订阅源拉取与解析。
/// </summary>
public static class RssFeedService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new("\\s+", RegexOptions.Compiled);

    public record RssItem(string Title, string Url, string Description);

    /// <summary>拉取并解析订阅源。解析失败时返回空列表。</summary>
    public static async Task<(string SourceName, List<RssItem> Items)> LoadAsync(string url)
    {
        try
        {
            var xml = await Http.GetStringAsync(url);
            return Parse(xml);
        }
        catch (Exception)
        {
            return ("", new List<RssItem>());
        }
    }

    public static (string SourceName, List<RssItem> Items) Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        var items = new List<RssItem>();
        string sourceName;

        // RSS 2.0
        var channel = doc.Root?.Element("channel");
        if (channel != null)
        {
            sourceName = channel.Element("title")?.Value ?? "RSS";
            items = channel.Elements("item")
                .Select(e => new RssItem(
                    e.Element("title")?.Value ?? "",
                    e.Element("link")?.Value ?? "",
                    CleanHtml(e.Element("description")?.Value)))
                .Where(i => !string.IsNullOrWhiteSpace(i.Title))
                .ToList();
        }
        // Atom
        else if (doc.Root?.Name.LocalName == "feed")
        {
            var ns = doc.Root.Name.NamespaceName;
            sourceName = doc.Root.Element(XName.Get("title", ns))?.Value ?? "Atom";
            items = doc.Root.Elements(XName.Get("entry", ns))
                .Select(e => new RssItem(
                    e.Element(XName.Get("title", ns))?.Value ?? "",
                    e.Elements(XName.Get("link", ns))
                        .FirstOrDefault(l => l.Attribute("href") != null)?
                        .Attribute("href")?.Value ?? "",
                    CleanHtml(e.Element(XName.Get("summary", ns))?.Value
                              ?? e.Element(XName.Get("content", ns))?.Value)))
                .Where(i => !string.IsNullOrWhiteSpace(i.Title))
                .ToList();
        }
        else
        {
            return ("", new List<RssItem>());
        }

        return (sourceName, items);
    }

    /// <summary>去除正文中的 HTML 标签并解码实体，压缩空白。</summary>
    public static string CleanHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return "";
        }

        var text = WebUtility.HtmlDecode(html);
        text = HtmlTagRegex.Replace(text, " ");
        text = WhitespaceRegex.Replace(text, " ").Trim();
        return text.Length > 1500 ? text[..1500] + "..." : text;
    }
}
