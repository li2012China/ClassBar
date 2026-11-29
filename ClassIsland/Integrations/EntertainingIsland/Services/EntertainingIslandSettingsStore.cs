using System.IO;
using System.ComponentModel;
using System.Text.Json;
using ClassIsland.Integrations.EntertainingIsland.Models;
using Microsoft.Extensions.Logging;

namespace ClassIsland.Integrations.EntertainingIsland.Services;

/// <summary>
/// 娱乐资讯（RSS 新闻 / 体育赛事）全局设置存储。
/// </summary>
public sealed class EntertainingIslandSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ILogger<EntertainingIslandSettingsStore> _logger;
    private readonly string _settingsPath;
    private readonly object _saveLock = new();

    public RssSettings Rss { get; }

    public SportsSettings Sports { get; }

    public EntertainingIslandSettingsStore(
        string configFolder,
        ILogger<EntertainingIslandSettingsStore> logger)
    {
        _logger = logger;
        _settingsPath = Path.Combine(configFolder, "settings.json");
        (Rss, Sports) = Load();
        Rss.PropertyChanged += OnSettingsChanged;
        Sports.PropertyChanged += OnSettingsChanged;
        HookIntro(Rss.Intro);
        Rss.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RssSettings.Intro))
            {
                HookIntro(Rss.Intro);
                Save();
            }
        };
    }

    /// <summary>监听片头动画及其两个词的变更，确保修改后持久化。</summary>
    private void HookIntro(FullscreenIntroSettings intro)
    {
        if (intro == null)
        {
            return;
        }

        intro.PropertyChanged += OnSettingsChanged;
        HookWord(intro.Word1);
        HookWord(intro.Word2);
        intro.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FullscreenIntroSettings.Word1))
            {
                HookWord(intro.Word1);
            }
            else if (args.PropertyName == nameof(FullscreenIntroSettings.Word2))
            {
                HookWord(intro.Word2);
            }
        };
    }

    private void HookWord(IntroWordSettings? word)
    {
        if (word != null)
        {
            word.PropertyChanged += OnSettingsChanged;
        }
    }

    private (RssSettings, SportsSettings) Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return (new RssSettings(), new SportsSettings());
            }

            var json = File.ReadAllText(_settingsPath);
            using var document = JsonDocument.Parse(json);
            var rss = document.RootElement.TryGetProperty(nameof(Rss), out var rssElement)
                ? rssElement.Deserialize<RssSettings>(JsonOptions) ?? new RssSettings()
                : new RssSettings();
            var sports = document.RootElement.TryGetProperty(nameof(Sports), out var sportsElement)
                ? sportsElement.Deserialize<SportsSettings>(JsonOptions) ?? new SportsSettings()
                : new SportsSettings();
            return (rss, sports);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法读取娱乐资讯设置，将使用默认设置。");
            return (new RssSettings(), new SportsSettings());
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs eventArgs) => Save();

    private void Save()
    {
        lock (_saveLock)
        {
            try
            {
                var directory = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var temporaryPath = $"{_settingsPath}.tmp";
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new SettingsSnapshot(Rss, Sports), JsonOptions));
                File.Move(temporaryPath, _settingsPath, true);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "无法保存娱乐资讯设置。");
            }
        }
    }

    private record SettingsSnapshot(RssSettings Rss, SportsSettings Sports);
}
