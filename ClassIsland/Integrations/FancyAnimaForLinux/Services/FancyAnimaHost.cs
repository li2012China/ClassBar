using System.IO;
using System.Threading;
using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using FancyAnimaForLinux.Overlay;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FancyAnimaForLinux.Services;

/// <summary>
/// FancyAnimaForLinux 宿主服务 —— 订阅提醒播放状态，触发涟漪特效。
///
/// 架构：
/// - 订阅 INotificationHostService.IsNotificationsPlaying 属性变化
/// - 任何提醒开始播放（无论走什么路径）都会触发，与官方文字提醒并行
/// - 渲染由 Overlay 后端完成（v2.0.0.0 起双后端）：
///   Windows = GdiRippleOverlay（Win32 + UpdateLayeredWindow，独立线程渲染，
///   与 1.0.1.0 行为一致）；Linux = SkiaRippleOverlay（Avalonia 窗口 + SkiaSharp）
/// - 后端选择见 RippleOverlayFactory（平台默认 + FANCYANIMA_RENDERER 环境变量覆盖）
/// - 窗口池：渲染窗口只创建一次，动画结束隐藏复用，避免资源累积卡顿
/// </summary>
public class FancyAnimaForLinuxHost : IHostedService
{
    private readonly Settings.Settings _settings;
    private readonly INotificationHostService _hostService;
    private readonly ILogger<FancyAnimaForLinuxHost> _logger;
    private IRippleOverlay? _overlay;
    private bool _isRipplePlaying;
    private bool _lastPlayingState;
    private bool _subscribed;

    public FancyAnimaForLinuxHost(
        Settings.Settings settings,
        INotificationHostService hostService,
        ILogger<FancyAnimaForLinuxHost> logger)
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
                    "[FancyAnimaForLinux] 已订阅提醒播放状态，Direct2D 涟漪特效就绪\n" +
                    "============================================");
            }
            else
            {
                _logger.LogWarning("[FancyAnimaForLinux] 无法订阅提醒状态（INotifyPropertyChanged 不可用）");
            }

            // 预热涟漪窗口：插件启动时就创建好窗口 + 渲染资源，
            // 提醒响起时直接播放，首播不再有"现建窗口"的卡顿。
            if (_settings.EnableHighPerformanceAnimation)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        _overlay ??= RippleOverlayFactory.Create();
                        // 渲染线程日志接入 ClassIsland 日志系统（Console 输出在宿主内会丢失）
                        _overlay.Log = msg => _logger.LogInformation(msg);
                        _overlay.Prewarm();
                        _logger.LogInformation("[FancyAnimaForLinux] 涟漪窗口已预热（后端={Backend}）",
                            _overlay.GetType().Name);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[FancyAnimaForLinux] 涟漪窗口预热失败（首播将走兜底路径）");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[FancyAnimaForLinux] 订阅提醒状态失败");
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
            _logger.LogDebug("[FancyAnimaForLinux] 官方特效开启，跳过涟漪（避免双重特效）");
            return;
        }

        _isRipplePlaying = true;
        _logger.LogInformation("[FancyAnimaForLinux] 提醒开始播放 → 触发涟漪特效");

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var mainWindow = FindMainWindow();
                if (mainWindow is null)
                {
                    _logger.LogWarning("[FancyAnimaForLinux] 未找到主窗口，跳过本次涟漪");
                    return;
                }

                // 窗口池：只创建一次，之后复用
                _overlay ??= RippleOverlayFactory.Create();
                _overlay.Log = msg => _logger.LogInformation(msg);

                // 主题色跟随 ClassIsland：每次播放前重新解析
                var color = ResolveThemeColor();

                // 播放（GDI 后端在独立线程渲染；Skia 后端走 UI 线程帧循环）
                await _overlay.PlayAsync(mainWindow, color, _settings.FpsLimit, _settings.Quality);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FancyAnimaForLinux] 涟漪特效异常");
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
    /// （与 MainWindowLine 渲染门控同源，实时准确），不再解析 Settings.json，
    /// 也无需"等待重启生效"的保守分支——内存直改立即生效。
    /// </summary>
    public bool IsOfficialEffectEnabled()
    {
        var enabled = ClassIslandSettingsHelper.IsOfficialEffectEnabled(
            out _, msg => _logger.LogInformation("{Message}", msg));
        return enabled;
    }

    // ============================================================
    //  主窗口定位 & 主题色
    // ============================================================

    /// <summary>ClassIsland 主窗口（涟漪中心与所在显示器的定位依据）。</summary>
    private static Window? FindMainWindow()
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
                        return w;
                    }
                }

                return lifetime.MainWindow;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// 解析涟漪颜色 —— v1.0.1.0 起支持两种来源（FR-06）：
    ///   自定义颜色：直接使用设置里的 CustomReminderColor；
    ///   跟随主题（默认）：解析 ClassIsland 当前主题主色，而不是固定颜色。
    ///
    /// ClassIsland 使用 FluentAvalonia 主题，主色（自定义强调色或系统强调色）
    /// 会注入到 FluentAvalonia 的 Accent* 系列资源里。官方 ThemeService 自己
    /// 就是从 "AccentFillColorSelectedTextBackgroundBrush" 读回主色的，
    /// 所以我们优先从这些资源取，取不到再退到 Settings.json，最后才是固定色。
    /// </summary>
    private Color ResolveThemeColor()
    {
        // ---- 0. 自定义颜色（FR-06）----
        if (_settings.ReminderColorMode == Settings.ReminderColorMode.Custom)
        {
            if (TryParseColor(_settings.CustomReminderColor, out var custom))
                return custom;
            _logger.LogWarning("[FancyAnimaForLinux] 自定义颜色解析失败，回退主题色：{Value}",
                _settings.CustomReminderColor);
        }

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

        // ---- 2. 兜底：读 ClassIsland Settings.json（顶层 + 常见嵌套段）----
        try
        {
            // 便携版与安装版都覆盖：
            //   便携版：<程序目录>\..\..\data\Settings.json（app-x.y.z\ 与 data\ 同级）
            //   安装版：%APPDATA%\ClassIsland\Settings.json
            var candidates = new[]
            {
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ClassIsland", "Settings.json"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "data", "Settings.json"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "data", "Settings.json"),
            };

            foreach (var settingsPath in candidates)
            {
                if (!File.Exists(settingsPath))
                    continue;

                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));

                // ClassIsland 实际字段：PrimaryColor / SecondaryColor（#AARRGGBB）
                foreach (var name in new[]
                {
                    "PrimaryColor", "SecondaryColor",
                    "accentColor", "primaryColor", "customAccentColor", "themeColor", "accent", "primary"
                })
                {
                    if (doc.RootElement.TryGetProperty(name, out var p) &&
                        TryParseColor(p.GetString(), out var col))
                        return col;
                }

                foreach (var section in new[] { "appSettings", "themeSettings" })
                {
                    if (doc.RootElement.TryGetProperty(section, out var sec) &&
                        sec.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var name in new[]
                        {
                            "PrimaryColor", "SecondaryColor",
                            "accentColor", "primaryColor", "customAccentColor", "themeColor", "accent", "primary"
                        })
                        {
                            if (sec.TryGetProperty(name, out var p) &&
                                TryParseColor(p.GetString(), out var col))
                                return col;
                        }
                    }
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
