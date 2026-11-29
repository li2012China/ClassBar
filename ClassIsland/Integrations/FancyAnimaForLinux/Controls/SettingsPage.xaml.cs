using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using FluentAvalonia.UI.Controls;
using FancyAnimaForLinux.Services;

namespace FancyAnimaForLinux.Controls;

[SettingsPageInfo("fancy_anima_linux", "高性能提醒特效", "\uE9B0", "\uE9B0")]
[Group("classbar.integrations")]
public class SettingsPage : SettingsPageBase
{
    private readonly Settings.Settings _settings;
    private readonly FirstRunGuideService _guideService;
    private readonly ToggleSwitch _enableSwitch;
    private readonly ToggleSwitch _manualOverrideSwitch;
    private readonly ComboBox _fpsCombo;
    private readonly ComboBox _qualityCombo;
    private readonly ComboBox _colorModeCombo;
    private readonly ColorPicker _colorPicker;
    private bool _loading;

    public SettingsPage(Settings.Settings settings, FirstRunGuideService guideService)
    {
        _settings = settings;
        _guideService = guideService;

        var scroll = new ScrollViewer { MaxWidth = 960 };
        var root = new StackPanel { Spacing = 16, Margin = new Thickness(24, 20) };

        // ---- 页面标题 ----
        root.Children.Add(new TextBlock
        {
            Text = "FancyAnimaForLinux — 高性能提醒动画",
            FontSize = 22,
            FontWeight = FontWeight.Bold
        });
        root.Children.Add(new TextBlock
        {
            Text = "基于 Composition Animations 技术，在提醒触发时从主界面中心播放平滑的全屏扩散特效。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.65,
            FontSize = 13,
            Margin = new Thickness(0, -8, 0, 8)
        });

        // ---- 启用（卡片）----
        {
            var inner = new StackPanel { Spacing = 6 };
            inner.Children.Add(MakeSectionTitle("启用 FancyAnimaForLinux 提醒特效"));
            inner.Children.Add(MakeSectionDesc("开启后，提醒触发时播放全屏扩散动画。"));
            _enableSwitch = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Left };
            inner.Children.Add(_enableSwitch);
            root.Children.Add(MakeCard(inner));
        }

        // ---- 手动覆盖（卡片）----
        {
            var inner = new StackPanel { Spacing = 6 };
            inner.Children.Add(MakeSectionTitle("手动覆盖：官方特效已关闭"));
            inner.Children.Add(MakeSectionDesc("自动检测无法判断官方特效状态时，开启此项可强制让 FancyAnimaForLinux 接管。"));
            _manualOverrideSwitch = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Left };
            inner.Children.Add(_manualOverrideSwitch);
            root.Children.Add(MakeCard(inner));
        }

        // ---- 帧率限制（卡片）----
        {
            var inner = new StackPanel { Spacing = 6 };
            inner.Children.Add(MakeSectionTitle("帧率限制"));
            inner.Children.Add(MakeSectionDesc("低端设备建议选择 30 FPS，可显著降低 GPU 占用。"));
            _fpsCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240
            };
            _fpsCombo.Items.Add(new ComboBoxItem { Tag = "60", Content = "60 FPS — 流畅模式（推荐）" });
            _fpsCombo.Items.Add(new ComboBoxItem { Tag = "30", Content = "30 FPS — 省电模式" });
            inner.Children.Add(_fpsCombo);
            root.Children.Add(MakeCard(inner));
        }

        // ---- 动画精度（卡片）----
        {
            var inner = new StackPanel { Spacing = 6 };
            inner.Children.Add(MakeSectionTitle("动画精度"));
            inner.Children.Add(MakeSectionDesc("精度越高动画越细腻，但 GPU 占用也相应增加。"));
            _qualityCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240
            };
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Simplified", Content = "简化 — 最低 GPU 占用" });
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Standard", Content = "标准 — 平衡模式（推荐）" });
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Fine", Content = "精细 — 最佳视觉效果" });
            inner.Children.Add(_qualityCombo);
            root.Children.Add(MakeCard(inner));
        }

        // ---- 提醒颜色（FR-06，卡片）----
        {
            var inner = new StackPanel { Spacing = 6 };
            inner.Children.Add(MakeSectionTitle("提醒颜色"));
            inner.Children.Add(MakeSectionDesc("涟漪特效的颜色：跟随 ClassIsland 主题色，或使用自定义颜色。"));
            _colorModeCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240
            };
            _colorModeCombo.Items.Add(new ComboBoxItem { Tag = "FollowTheme", Content = "跟随 ClassIsland 主题色（推荐）" });
            _colorModeCombo.Items.Add(new ComboBoxItem { Tag = "Custom", Content = "自定义颜色" });
            inner.Children.Add(_colorModeCombo);
            _colorPicker = new ColorPicker
            {
                MinWidth = 320,
                Margin = new Thickness(0, 8, 0, 0)
            };
            inner.Children.Add(_colorPicker);
            root.Children.Add(MakeCard(inner));
        }

        scroll.Content = root;
        Content = scroll;

        LoadUi();
        WireEvents();

        // ---- 官方特效自动检测引导：每次进入设置页都检测，官方特效开启则弹出 ----
        // （首次运行 / 用户手动重新打开官方特效 / 上次未关干净，都会被检测到）
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _guideService.ShowIfOfficialEffectEnabled();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // ============================================================
    //  UI 构建辅助（官方原生卡片样式：FluentAvalonia Card，
    //  背景/圆角自动适配 ClassIsland 深浅色主题）
    // ============================================================

    /// <summary>
    /// 卡片容器：与 ConvenientText 设置页完全同款（反编译实证）——
    /// 圆角 8 Border + 1px 边框 + Padding 16；
    /// 颜色直接采用其 ThemeDictionaries 定义（ClassIsland 全局无这些资源键）：
    /// 浅色 = 白底 + 半透明黑边框；深色 = 淡蓝底 + 淡蓝边框。
    /// </summary>
    private static Border MakeCard(Control content)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = content
        };
        void Apply()
        {
            var dark = card.ActualThemeVariant == ThemeVariant.Dark;
            card.Background = new SolidColorBrush(dark
                ? Color.FromUInt32(352321535u)     // #150000FF 淡蓝（8%）
                : Color.FromUInt32(uint.MaxValue)); // #FFFFFFFF 白
            card.BorderBrush = new SolidColorBrush(dark
                ? Color.FromUInt32(654311423u)     // #270000FF 淡蓝（15%）
                : Color.FromUInt32(520093696u));   // #1F000000 半透明黑（12%）
        }
        card.AttachedToVisualTree += (_, _) =>
        {
            Apply();
            card.ActualThemeVariantChanged += (_, _) => Apply();
        };
        return card;
    }

    private static TextBlock MakeSectionTitle(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = 15
    };

    private static TextBlock MakeSectionDesc(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.6,
        FontSize = 13
    };

    // ============================================================
    //  UI ↔ Settings
    // ============================================================

    private void LoadUi()
    {
        _loading = true;
        _enableSwitch.IsChecked = _settings.EnableHighPerformanceAnimation;
        _manualOverrideSwitch.IsChecked = _settings.ManualOverrideOfficialEffectsDisabled;
        _fpsCombo.SelectedIndex = _settings.FpsLimit == 30 ? 1 : 0;
        _qualityCombo.SelectedIndex = _settings.Quality switch
        {
            Settings.AnimationQuality.Simplified => 0,
            Settings.AnimationQuality.Standard => 1,
            Settings.AnimationQuality.Fine => 2,
            _ => 1
        };
        var customColor = _settings.ReminderColorMode == Settings.ReminderColorMode.Custom;
        _colorModeCombo.SelectedIndex = customColor ? 1 : 0;
        _colorPicker.IsVisible = customColor;
        if (ParseHexColor(_settings.CustomReminderColor) is { } c)
            _colorPicker.Color = c;
        _loading = false;
    }

    private void WireEvents()
    {
        _enableSwitch.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.EnableHighPerformanceAnimation = _enableSwitch.IsChecked ?? true;
        };
        _manualOverrideSwitch.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.ManualOverrideOfficialEffectsDisabled = _manualOverrideSwitch.IsChecked ?? false;
        };
        _fpsCombo.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_fpsCombo.SelectedItem is ComboBoxItem { Tag: string t } && int.TryParse(t, out int fps))
                _settings.FpsLimit = fps;
        };
        _qualityCombo.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.Quality = _qualityCombo.SelectedIndex switch
            {
                0 => Settings.AnimationQuality.Simplified,
                2 => Settings.AnimationQuality.Fine,
                _ => Settings.AnimationQuality.Standard
            };
        };
        _colorModeCombo.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var custom = _colorModeCombo.SelectedIndex == 1;
            _settings.ReminderColorMode = custom
                ? Settings.ReminderColorMode.Custom
                : Settings.ReminderColorMode.FollowTheme;
            _colorPicker.IsVisible = custom;
        };
        _colorPicker.ColorChanged += (_, e) =>
        {
            if (_loading) return;
            var rgb = e.NewColor;
            _settings.CustomReminderColor =
                $"#{rgb.A:X2}{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";
        };
    }

    /// <summary>解析 #RRGGBB / #AARRGGBB 十六进制颜色，失败返回 null。</summary>
    private static Color? ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6) return Color.Parse("#FF" + s);
            if (s.Length == 8) return Color.Parse("#" + s);
        }
        catch { }
        return null;
    }
}
