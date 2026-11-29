using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;

namespace FancyAnima.Controls;

[SettingsPageInfo("fancy_anima", "高性能提醒特效", "\uE9B0", "\uE9B0")]
[Group("classbar.integrations")]
public class SettingsPage : SettingsPageBase
{
    private readonly Settings.Settings _settings;
    private readonly ToggleSwitch _enableSwitch;
    private readonly ToggleSwitch _manualOverrideSwitch;
    private readonly ComboBox _fpsCombo;
    private readonly ComboBox _qualityCombo;
    private bool _loading;

    public SettingsPage(Settings.Settings settings)
    {
        _settings = settings;

        var scroll = new ScrollViewer { MaxWidth = 1010 };
        var root = new StackPanel { Spacing = 24, Margin = new Thickness(24, 20) };

        // ---- 标题 ----
        root.Children.Add(new TextBlock
        {
            Text = "FancyAnima — 高性能提醒动画",
            FontSize = 22,
            FontWeight = FontWeight.Bold
        });
        root.Children.Add(new TextBlock
        {
            Text = "基于 Composition Animations 技术，在提醒触发时从主界面中心播放平滑的全屏扩散特效。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.65,
            FontSize = 13
        });

        // ---- 启用 ----
        {
            var s = new StackPanel { Spacing = 6 };
            s.Children.Add(MakeSectionTitle("启用 FancyAnima 提醒特效"));
            s.Children.Add(MakeSectionDesc("开启后，提醒触发时播放全屏扩散动画。"));
            _enableSwitch = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Left };
            s.Children.Add(_enableSwitch);
            root.Children.Add(s);
        }

        // ---- 手动覆盖 ----
        {
            var s = new StackPanel { Spacing = 6 };
            s.Children.Add(MakeSectionTitle("手动覆盖：官方特效已关闭"));
            s.Children.Add(MakeSectionDesc("自动检测无法判断官方特效状态时，开启此项可强制让 FancyAnima 接管。"));
            _manualOverrideSwitch = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Left };
            s.Children.Add(_manualOverrideSwitch);
            root.Children.Add(s);
        }

        // ---- 帧率限制 ----
        {
            var s = new StackPanel { Spacing = 6 };
            s.Children.Add(MakeSectionTitle("帧率限制"));
            s.Children.Add(MakeSectionDesc("低端设备建议选择 30 FPS，可显著降低 GPU 占用。"));
            _fpsCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240
            };
            _fpsCombo.Items.Add(new ComboBoxItem { Tag = "60", Content = "60 FPS — 流畅模式（推荐）" });
            _fpsCombo.Items.Add(new ComboBoxItem { Tag = "30", Content = "30 FPS — 省电模式" });
            s.Children.Add(_fpsCombo);
            root.Children.Add(s);
        }

        // ---- 动画精度 ----
        {
            var s = new StackPanel { Spacing = 6 };
            s.Children.Add(MakeSectionTitle("动画精度"));
            s.Children.Add(MakeSectionDesc("精度越高动画越细腻，但 GPU 占用也相应增加。"));
            _qualityCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240
            };
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Simplified", Content = "简化 — 最低 GPU 占用" });
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Standard", Content = "标准 — 平衡模式（推荐）" });
            _qualityCombo.Items.Add(new ComboBoxItem { Tag = "Fine", Content = "精细 — 最佳视觉效果" });
            s.Children.Add(_qualityCombo);
            root.Children.Add(s);
        }

        scroll.Content = root;
        Content = scroll;

        LoadUi();
        WireEvents();

        // ---- 首次运行引导：官方 ContentDialog，样式/深浅色自动适配 ----
        if (!_settings.FirstRunComplete)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                Services.FirstRunGuideService.ShowIfNeeded(_settings);
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    // ============================================================
    //  UI 构建辅助（无卡片，纯文本 + 控件）
    // ============================================================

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
    }
}
