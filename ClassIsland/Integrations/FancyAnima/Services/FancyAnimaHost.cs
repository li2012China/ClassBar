using System.IO;
using System.Threading;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Integrations;
using ClassIsland.Services;
using ClassIsland.Shared;
using FancyAnima.Overlay;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FancyAnima.Services;

/// <summary>
/// FancyAnima 宿主服务 —— 订阅提醒播放状态，触发涟漪特效。
///
/// 架构：
/// - 订阅 INotificationHostService.IsNotificationsPlaying 属性变化
/// - 任何提醒开始播放（无论走什么路径）都会触发，与官方文字提醒并行
/// - 渲染由 Overlay.FancyAnimaRippleOverlay 完成：Direct2D 原生窗口，
///   独立线程渲染，完全脱离 Avalonia 渲染管线与 UI 线程
/// - 窗口池：渲染窗口只创建一次，动画结束移到屏幕外复用，避免资源累积卡顿
/// </summary>
public class FancyAnimaHost : IHostedService
{
    private readonly Settings.Settings _settings;
    private readonly INotificationHostService _hostService;
    private readonly ILogger<FancyAnimaHost> _logger;
    private FancyAnimaRippleOverlay? _overlay;
    private bool _isRipplePlaying;
    private bool _lastPlayingState;
    private bool _subscribed;

    public FancyAnimaHost(
        Settings.Settings settings,
        INotificationHostService hostService,
        ILogger<FancyAnimaHost> logger)
    {
        _settings = settings;
        _hostService = hostService;
        _logger = logger;
    }

    // ============================================================
    //  IHostedService
    // ============================================================

    public Task StartAsync(CancellationToken ct)
    {
        try
        {
            if (_hostService is INotifyPropertyChanged npc)
            {
                npc.PropertyChanged += OnHostPropertyChanged;
                _subscribed = true;
                _logger.LogInformation(
                    "============================================\n" +
                    "[FancyAnima] 已订阅提醒播放状态，Direct2D 涟漪特效就绪\n" +
                    "============================================");
            }
            else
            {
                _logger.LogWarning("[FancyAnima] 无法订阅提醒状态（INotifyPropertyChanged 不可用）");
            }

            // 预热涟漪窗口：插件启动时就创建好原生窗口 + GPU 资源，
            // 提醒响起时直接播放，首播不再有"现建窗口"的卡顿。
            if (_settings.EnableHighPerformanceAnimation)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        _overlay ??= new FancyAnimaRippleOverlay(
                            _settings.FpsLimit, _settings.Quality);
                        // 渲染线程日志接入 ClassIsland 日志系统（Console 输出在宿主内会丢失）
                        _overlay.Log = msg => _logger.LogInformation(msg);
                        _overlay.Prewarm();
                        _logger.LogInformation("[FancyAnima] Direct2D 涟漪窗口已预热");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[FancyAnima] 涟漪窗口预热失败（首播将走兜底路径）");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[FancyAnima] 订阅提醒状态失败");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        if (_subscribed && _hostService is INotifyPropertyChanged npc)
        {
            npc.PropertyChanged -= OnHostPropertyChanged;
        }
        // 真正销毁渲染窗口与 GPU 资源（插件卸载无残留）
        _overlay?.Shutdown();
        _overlay = null;
        return Task.CompletedTask;
    }

    // ============================================================
    //  提醒状态监听
    // ============================================================

    private void OnHostPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(INotificationHostService.IsNotificationsPlaying)) return;

        bool playing = _hostService.IsNotificationsPlaying;
        bool rising = playing && !_lastPlayingState;
        _lastPlayingState = playing;

        if (!rising || _isRipplePlaying) return;

        // ---- 条件检查 ----
        if (!_settings.EnableHighPerformanceAnimation) return;
        if (!_settings.ManualOverrideOfficialEffectsDisabled && IsOfficialEffectEnabled())
        {
            _logger.LogDebug("[FancyAnima] 官方特效开启，跳过涟漪（避免双重特效）");
            return;
        }

        _isRipplePlaying = true;
        _logger.LogInformation("[FancyAnima] 提醒开始播放 → 触发 Direct2D 涟漪特效");

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var hwnd = FindMainWindowHwnd();
                if (hwnd == IntPtr.Zero)
                {
                    _logger.LogWarning("[FancyAnima] 未找到主窗口 HWND，跳过本次涟漪");
                    return;
                }

                // 窗口池：只创建一次，之后复用
                _overlay ??= new FancyAnimaRippleOverlay(
                    _settings.FpsLimit, _settings.Quality);

                // 主题色跟随 ClassIsland：每次播放前重新解析
                var color = ResolveThemeColor();

                // 播放（渲染在独立线程完成，不占用 UI 线程）
                await _overlay.PlayAsync(hwnd, color, _settings.FpsLimit, _settings.Quality);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FancyAnima] 涟漪特效异常");
            }
            finally
            {
                _isRipplePlaying = false;
            }
        });
    }

    // ============================================================
    //  官方特效检测
    // ============================================================

    /// <summary>
    /// 官方特效是否开启。已内置化：直接读取 SettingsService 的内存设置
    /// （与 MainWindowLine 渲染门控同源，实时准确），不再解析 Settings.json。
    /// </summary>
    public bool IsOfficialEffectEnabled()
    {
        try
        {
            var enabled = OfficialNotificationEffectState.IsEnabled();
            _logger.LogInformation("[FancyAnima] 官方特效状态（运行时直读）: 开启={Value}", enabled);
            return enabled;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[FancyAnima] 读取官方特效状态失败，保守视为开启");
            return true;
        }
    }

    // ============================================================
    //  主窗口定位 & 主题色
    // ============================================================

    /// <summary>ClassIsland 主窗口的 HWND（用于定位涟漪中心与所在显示器）</summary>
    private static IntPtr FindMainWindowHwnd()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            {
                foreach (var w in lifetime.Windows)
                {
                    var typeName = w.GetType().Name;
                    if (typeName.Contains("Main") && !typeName.Contains("Overlay")
                        && !typeName.Contains("Settings") && !typeName.Contains("Guide"))
                    {
                        return w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    }
                }

                return lifetime.MainWindow?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 解析当前主题主色 —— 跟随 ClassIsland，而不是固定颜色。
    ///
    /// ClassIsland 使用 FluentAvalonia 主题，主色（自定义强调色或系统强调色）
    /// 会注入到 FluentAvalonia 的 Accent* 系列资源里。官方 ThemeService 自己
    /// 就是从 "AccentFillColorSelectedTextBackgroundBrush" 读回主色的，
    /// 所以我们优先从这些资源取，取不到再退到 Settings.json，最后才是固定色。
    /// </summary>
    private static Color ResolveThemeColor()
    {
        // ---- 1. 主题资源（FluentAvalonia 强调色 + 常见自定义键）----
        try
        {
            var app = Application.Current;
            if (app != null)
            {
                // 关键：必须用 TryFindResource（连样式资源一起搜）。
                // FluentAvalonia 的资源挂在主题样式里，Resources.TryGetResource 搜不到。
                // 官方 ThemeService 也是这么读的：TryFindResource(key, ThemeVariant.Default, ...)
                var variants = new ThemeVariant?[] { ThemeVariant.Default, app.RequestedThemeVariant, null };

                foreach (var key in new[]
                {
                    // FluentAvalonia 强调色资源 —— ClassIsland 主题主色的实际载体
                    "AccentFillColorSelectedTextBackgroundBrush",
                    "AccentFillColorDefaultBrush",
                    "AccentTextFillColorPrimaryBrush",
                    "SystemControlHighlightAccentBrush",
                    "SystemAccentColor",
                    // 通用自定义键（兜底）
                    "PrimaryColor", "AccentColor", "ThemePrimaryColor",
                    "PrimaryBrush", "AccentBrush"
                })
                {
                    foreach (var variant in variants)
                    {
                        if (app.TryFindResource(key, variant, out var value))
                        {
                            if (value is Color c && c.A > 0) return c;
                            if (value is SolidColorBrush b && b.Color.A > 0) return b.Color;
                        }
                    }
                }
            }
        }
        catch { }

        // ---- 2. 兜底：直接读取运行时设置中的主题色（内置化后不再解析 Settings.json）----
        try
        {
            var settings = IAppHost.TryGetService<SettingsService>()?.Settings;
            if (settings != null)
            {
                var primary = settings.PrimaryColor;
                if (primary.R != 0 || primary.G != 0 || primary.B != 0)
                {
                    return Color.FromRgb(primary.R, primary.G, primary.B);
                }
                var secondary = settings.SecondaryColor;
                if (secondary.R != 0 || secondary.G != 0 || secondary.B != 0)
                {
                    return Color.FromRgb(secondary.R, secondary.G, secondary.B);
                }
            }
        }
        catch { }

        // ---- 3. 最后兜底：固定颜色 ----
        return Color.FromRgb(120, 180, 255);
    }

    private static bool TryParseColor(string? s, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        try
        {
            if (s.StartsWith('#'))
            {
                var hex = s.TrimStart('#');
                if (hex.Length == 6) { color = Color.Parse("#FF" + hex); return true; }
                if (hex.Length == 8) { color = Color.Parse("#" + hex); return true; }
            }
        }
        catch { }
        return false;
    }
}
