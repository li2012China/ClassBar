using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Integrations.EntertainingIsland.Services;
using ClassIsland.Services;
using ClassIsland.Shared;
using ClassIsland.Integrations.EntertainingIsland.Models;

namespace ClassIsland.Integrations.EntertainingIsland.Views;

/// <summary>
/// 全屏新闻窗口：真全屏（盖住任务栏），背景与主界面幕布同色。
/// 整窗从左侧滑入，入场完成后文字层再淡入上浮；出场时文字层先淡出下沉，整窗再向右侧滑出。
/// 每条新闻为粗体标题 + 正文，按设置间隔轮播，切换带滑入/滑出动画。
/// </summary>
public partial class FullscreenNewsWindow : Window
{
    private readonly string _sourceName;
    private readonly List<RssFeedService.RssItem> _items;
    private readonly int _intervalSeconds;
    private readonly bool _previewIntroOnly;
    private readonly TranslateTransform _slideTransform;
    private readonly TranslateTransform _textTransform;
    private readonly TranslateTransform _itemTransform;
    private bool _exiting;
    private CancellationTokenSource? _itemWaitCts;
    private readonly List<Action> _cancelAnimators = new();

    private static SettingsService SettingsService =>
        IAppHost.GetService<SettingsService>()
        ?? throw new InvalidOperationException("设置服务尚未初始化");

    public FullscreenNewsWindow(string sourceName, List<RssFeedService.RssItem> items, int intervalSeconds,
        bool previewIntroOnly = false)
    {
        InitializeComponent();
        _sourceName = sourceName;
        _items = items;
        _intervalSeconds = Math.Clamp(intervalSeconds, 2, 120);
        _previewIntroOnly = previewIntroOnly;
        _slideTransform = (TranslateTransform)SlideRoot.RenderTransform!;
        _textTransform = (TranslateTransform)TextRoot.RenderTransform!;
        _itemTransform = (TranslateTransform)ContentRoot.RenderTransform!;

        // 颜色与主界面一致：内容背景 = 主界面幕布色，所有文字 = 主界面字体色（含节日彩蛋生效色）
        SlideRoot.Background = new SolidColorBrush(SettingsService.Settings.EffectiveMainWindowCurtainColor);
        var fontBrush = new SolidColorBrush(SettingsService.Settings.EffectiveMainWindowFontColor);
        SourceText.Foreground = fontBrush;
        IndexText.Foreground = fontBrush;
        HeadlineText.Foreground = fontBrush;
        BodyText.Foreground = fontBrush;
        HintText.Foreground = fontBrush;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                RequestExit();
            }
        };
    }

    /// <summary>显示窗口并等待播放完成（含出场动画）。必须在 UI 线程调用。</summary>
    public static async Task PlayAsync(string sourceName, List<RssFeedService.RssItem> items, int intervalSeconds)
    {
        if (items.Count == 0)
        {
            return;
        }

        var window = new FullscreenNewsWindow(sourceName, items, intervalSeconds);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        window.Activate();
        await closed.Task;
    }

    /// <summary>仅预览片头动画（设置页测试用），播完直接退出。</summary>
    public static async Task PreviewIntroAsync()
    {
        var window = new FullscreenNewsWindow("", new List<RssFeedService.RssItem>(), 8, previewIntroOnly: true);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        window.Activate();
        await closed.Task;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        var width = ScreenWidth();
        SourceText.Text = _sourceName;

        // 初始状态：整窗在屏幕左侧外，文字层隐藏
        _slideTransform.X = -width;
        TextRoot.Opacity = 0;
        _textTransform.Y = 60;

        // 等窗口真正呈现，避免动画在窗口可见前就播完
        await Task.Delay(250);

        // 1. 整窗从左侧滑入
        await SlideAsync(v => _slideTransform.X = v, -width, 0,
            TimeSpan.FromMilliseconds(600), TimeSpan.Zero, new CubicEaseOut());

        // 2. 文字层入场后开始轮播
        _ = PlayLoopAfterTextEntrance();
    }

    private async Task PlayLoopAfterTextEntrance()
    {
        // 文字层入场：淡入 + 上浮
        await SlideAsync(v => TextRoot.Opacity = v, 0, 1,
            TimeSpan.FromMilliseconds(450), TimeSpan.Zero, new CubicEaseOut());
        await SlideAsync(v => _textTransform.Y = v, 60, 0,
            TimeSpan.FromMilliseconds(450), TimeSpan.Zero, new CubicEaseOut());

        // 片头故障风文字动画（可配置关闭）
        var introSettings = IAppHost.GetService<EntertainingIslandSettingsStore>().Rss.Intro;
        if (introSettings != null && (introSettings.IsEnabled || _previewIntroOnly) && !_exiting)
        {
            TextRoot.IsVisible = false;
            IntroLayer.IsVisible = true;
            try
            {
                await IntroControl.PlayAsync(introSettings);
            }
            finally
            {
                IntroLayer.IsVisible = false;
                TextRoot.IsVisible = true;
            }
        }

        if (_previewIntroOnly)
        {
            await ExitAsync();
            return;
        }

        if (_exiting)
        {
            await ExitAsync();
            return;
        }

        await PlayLoop();
    }

    private double ScreenWidth() =>
        Bounds.Width > 100 ? Bounds.Width : (Screens.Primary?.Bounds.Width ?? 1920);

    private async Task PlayLoop()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (_exiting)
            {
                break;
            }

            SetItem(i);
            await AnimateContentIn();

            if (!await WaitInterval() || _exiting)
            {
                break;
            }

            if (i < _items.Count - 1)
            {
                await AnimateContentOut();
            }
        }

        await ExitAsync();
    }

    private void SetItem(int index)
    {
        var item = _items[index];
        HeadlineText.Text = item.Title;
        BodyText.Text = item.Description;
        BodyText.IsVisible = !string.IsNullOrEmpty(item.Description);
        IndexText.Text = $"{index + 1}/{_items.Count}";
        if (!string.IsNullOrEmpty(_sourceName))
        {
            SourceText.Text = _sourceName;
        }
    }

    /// <summary>等待当前条目播放间隔；被双击提前退出打断时返回 false。</summary>
    private async Task<bool> WaitInterval()
    {
        _itemWaitCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(_intervalSeconds), _itemWaitCts.Token);
            return true;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
        finally
        {
            _itemWaitCts.Dispose();
            _itemWaitCts = null;
        }
    }

    private void RequestExit()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        foreach (var cancel in _cancelAnimators.ToList())
        {
            cancel();
        }

        IntroControl?.Cancel();
        _itemWaitCts?.Cancel();
    }

    private async Task ExitAsync()
    {
        RequestExit();
        var width = ScreenWidth();
        try
        {
            // 1. 文字层出场：淡出 + 下沉
            await SlideAsync(v => TextRoot.Opacity = v, TextRoot.Opacity, 0,
                TimeSpan.FromMilliseconds(300), TimeSpan.Zero, new CubicEaseIn());
            await SlideAsync(v => _textTransform.Y = v, _textTransform.Y, 60,
                TimeSpan.FromMilliseconds(300), TimeSpan.Zero, new CubicEaseIn());

            // 2. 整窗向右侧滑出
            await SlideAsync(v => _slideTransform.X = v, _slideTransform.X, width,
                TimeSpan.FromMilliseconds(500), TimeSpan.Zero, new CubicEaseIn());
        }
        catch
        {
            // 出场动画失败也照常关闭
        }

        Close();
    }

    private async Task AnimateContentIn()
    {
        ContentRoot.IsVisible = true;
        await Task.WhenAll(
            SlideAsync(v => _itemTransform.X = v, -90, 0, TimeSpan.FromMilliseconds(320), TimeSpan.Zero, new CubicEaseOut()),
            SlideAsync(v => ContentRoot.Opacity = v, 0, 1, TimeSpan.FromMilliseconds(320), TimeSpan.Zero, new CubicEaseOut()));
    }

    private async Task AnimateContentOut()
    {
        await Task.WhenAll(
            SlideAsync(v => _itemTransform.X = v, _itemTransform.X, 90, TimeSpan.FromMilliseconds(240), TimeSpan.Zero, new CubicEaseIn()),
            SlideAsync(v => ContentRoot.Opacity = v, ContentRoot.Opacity, 0, TimeSpan.FromMilliseconds(240), TimeSpan.Zero, new CubicEaseIn()));
        ContentRoot.IsVisible = false;
    }

    /// <summary>
    /// 手写缓动动画：每帧调用 apply(easedValue)。提前退出（RequestExit）会立即跳到终值并完成。
    /// </summary>
    private Task SlideAsync(Action<double> apply, double from, double to, TimeSpan duration, TimeSpan begin, Easing easing)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        Stopwatch? stopwatch = null;
        var remainingDelay = begin;
        var finished = false;

        void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            timer.Stop();
            apply(to);
            _cancelAnimators.Remove(Finish);
            tcs.TrySetResult();
        }

        _cancelAnimators.Add(Finish);
        timer.Tick += (_, _) =>
        {
            if (remainingDelay > TimeSpan.Zero)
            {
                remainingDelay -= TimeSpan.FromMilliseconds(16);
                return;
            }

            stopwatch ??= Stopwatch.StartNew();
            var progress = duration.TotalMilliseconds <= 0
                ? 1.0
                : Math.Min(1.0, stopwatch.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
            apply(from + (to - from) * easing.Ease(progress));
            if (progress >= 1.0)
            {
                Finish();
            }
        };
        apply(from);
        timer.Start();
        return tcs.Task;
    }

    private void Root_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            RequestExit();
        }
    }
}
