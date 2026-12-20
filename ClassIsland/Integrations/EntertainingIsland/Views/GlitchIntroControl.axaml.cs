using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Integrations.EntertainingIsland.Models;
using ClassIsland.Services;
using ClassIsland.Shared;

namespace ClassIsland.Integrations.EntertainingIsland.Views;

/// <summary>
/// 全屏新闻片头动画控制器。
/// 第一段（前奏）：深蓝科技背景 + HUD 细线 + 世界地图/光带，两个超大词从屏幕左右外飞入，
/// 镜头扫过巨大字母后两行文字收拢成一行并垫上半透明黑条。
/// 第二段（故障收敛）：两个词逐字母随机变换字体、字重、大小写、斜体、字号，
/// 随时间推进逐步收敛到配置的统一终态（就像截图里 WEEKEND UPDATE 的片头）。
/// </summary>
public partial class GlitchIntroControl : UserControl
{
    /// <summary>片头文字颜色始终跟随主界面字体色（含节日彩蛋生效色），不再单独配置。</summary>
    private static Color IntroForeground
    {
        get
        {
            try
            {
                return IAppHost.GetService<SettingsService>()?.Settings.EffectiveMainWindowFontColor ?? Colors.White;
            }
            catch
            {
                return Colors.White;
            }
        }
    }

    private sealed class Letter
    {
        public TextBlock Block { get; init; } = null!;
        public char BaseChar { get; init; }
        public double TargetFontSize { get; init; }
        public string TargetFontFamily { get; init; } = "Arial";
        public FontWeight TargetWeight { get; init; }
        public FontStyle TargetStyle { get; init; }
        public Color Foreground { get; init; }
        /// <summary>该字母开始稳定下来的进度阈值（0-1）。</summary>
        public double SettleAt { get; set; }
        public bool Settled { get; set; }
    }

    private sealed class Movable
    {
        public ScaleTransform Scale { get; init; } = null!;
        public TranslateTransform Move { get; init; } = null!;
    }

    // 用于随机抖动的字体池（跨平台常见字体；缺失字体 Avalonia 会自动回退）
    private static readonly string[] JitterFonts =
    {
        "Arial", "Times New Roman", "Courier New", "Georgia", "Verdana",
        "Tahoma", "Comic Sans MS", "Impact", "Segoe UI", "Consolas"
    };

    private static readonly FontWeight[] JitterWeights =
    {
        FontWeight.Thin, FontWeight.ExtraLight, FontWeight.Light, FontWeight.Normal,
        FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold, FontWeight.ExtraBold, FontWeight.Black
    };

    private readonly List<Letter> _letters = new();
    private CancellationTokenSource? _animationCts;
    private TaskCompletionSource? _completion;
    private readonly Random _random = new();
    private readonly Movable _giant1;
    private readonly Movable _giant2;

    public GlitchIntroControl()
    {
        InitializeComponent();
        BuildScanlines();
        _giant1 = SetupTransform(GiantWord1);
        _giant2 = SetupTransform(GiantWord2);
    }

    /// <summary>播放一次完整片头（前奏 + 故障收敛）。可重复调用；返回在播放完成或被取消时结束。</summary>
    public Task PlayAsync(FullscreenIntroSettings settings)
    {
        Cancel();
        _animationCts = new CancellationTokenSource();
        _completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = _animationCts.Token;
        _ = RunAsync(settings, token);
        return _completion.Task;
    }

    private async Task RunAsync(FullscreenIntroSettings settings, CancellationToken token)
    {
        BuildLetters(settings);
        ResetVisualState();
        try
        {
            if (settings.IsAssembleEnabled)
            {
                await PlayAssembleAsync(settings, token);
            }

            if (!token.IsCancellationRequested)
            {
                await PlayGlitchAsync(settings, token);
            }
        }
        catch (Exception)
        {
            // 动画异常不应影响新闻播放，终态由 ResetVisualState / FinishAssemble 保证
        }
        finally
        {
            if (token.IsCancellationRequested)
            {
                ResetVisualState();
            }

            _completion?.TrySetResult();
        }
    }

    // ---------------------------------------------------------------------
    // 第一段：大字组装前奏
    // ---------------------------------------------------------------------

    private Task PlayAssembleAsync(FullscreenIntroSettings settings, CancellationToken token)
    {
        PrepareAssemble(settings);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var durationMs = Math.Clamp(settings.AssembleDurationSeconds, 1, 8) * 1000.0;
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        var stopwatch = Stopwatch.StartNew();
        var width = Bounds.Width > 100 ? Bounds.Width : 1280;
        var height = Bounds.Height > 100 ? Bounds.Height : 720;

        void Cleanup()
        {
            timer.Stop();
        }

        timer.Tick += (_, _) =>
        {
            if (token.IsCancellationRequested)
            {
                Cleanup();
                tcs.TrySetResult();
                return;
            }

            var progress = Math.Min(1.0, stopwatch.Elapsed.TotalMilliseconds / durationMs);
            ApplyAssembleFrame(progress, width, height);

            if (progress >= 1.0)
            {
                FinishAssemble();
                Cleanup();
                tcs.TrySetResult();
            }
        };

        ApplyAssembleFrame(0.0, width, height);
        timer.Start();
        return tcs.Task;
    }

    private void PrepareAssemble(FullscreenIntroSettings settings)
    {
        GiantWord1.Text = settings.Word1.Text;
        GiantWord2.Text = settings.Word2.Text;
        GiantWord1.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(settings.Word1.FontFamily)
            ? "Arial" : settings.Word1.FontFamily);
        GiantWord2.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(settings.Word2.FontFamily)
            ? "Arial" : settings.Word2.FontFamily);
        var introForeground = new SolidColorBrush(IntroForeground);
        GiantWord1.Foreground = introForeground;
        GiantWord2.Foreground = introForeground;

        AssembleLayer.IsVisible = true;
        AssembleTitleBar.IsVisible = true;
        GiantWordsRoot.IsVisible = true;
        GiantWordsRoot.Opacity = 1;
        WordsHost.Opacity = 0;
        MapPaths.Opacity = 0;
        TechArt.Opacity = 0;
        HudArt.Opacity = 0;
        ScanlineGrid.Opacity = 0;
        EdgeBars.Opacity = 1;
    }

    private void FinishAssemble()
    {
        AssembleLayer.IsVisible = false;
        AssembleTitleBar.IsVisible = false;
        GiantWordsRoot.IsVisible = false;
        WordsHost.Opacity = 1;
    }

    private void ApplyAssembleFrame(double p, double width, double height)
    {
        // 背景与 HUD 淡入；边缘白块最先闪现然后迅速淡出
        AssembleLayer.Opacity = Clamp01(p / 0.14);
        EdgeBars.Opacity = 1 - Smooth(0.04, 0.26, p);
        HudArt.Opacity = Clamp01(p / 0.18);
        ScanlineGrid.Opacity = Smooth(0.10, 0.45, p) * 0.9;
        MapPaths.Opacity = Smooth(0.24, 0.70, p) * 0.85;
        TechArt.Opacity = Smooth(0.34, 0.78, p) * 0.9;

        // 两个词从屏幕左右外飞入；很大的初始字号带来“镜头扫过巨大字母”的感觉
        var fly1 = EaseOutCubic(Clamp01((p - 0.04) / 0.62));
        _giant1.Scale.ScaleX = _giant1.Scale.ScaleY = Lerp(2.05, 1.18, fly1);
        _giant1.Move.X = Lerp(-width * 0.98, -width * 0.17, fly1);
        _giant1.Move.Y = Lerp(height * 0.04, height * 0.20, fly1);

        var fly2 = EaseOutCubic(Clamp01((p - 0.09) / 0.62));
        _giant2.Scale.ScaleX = _giant2.Scale.ScaleY = Lerp(2.15, 1.18, fly2);
        _giant2.Move.X = Lerp(width * 0.96, width * 0.12, fly2);
        _giant2.Move.Y = Lerp(height * 0.50, height * 0.44, fly2);

        // 收拢阶段：超大字缩小淡出，正式文字层带上黑条淡入
        var settle = Smooth(0.62, 0.94, p);
        _giant1.Scale.ScaleX = _giant1.Scale.ScaleY = Lerp(1.18, 1.0, settle);
        _giant2.Scale.ScaleX = _giant2.Scale.ScaleY = Lerp(1.18, 1.0, settle);
        GiantWordsRoot.Opacity = 1 - settle;
        AssembleTitleBar.Opacity = settle * 0.85;
        WordsHost.Opacity = Smooth(0.68, 0.98, p);
    }

    private void BuildScanlines()
    {
        ScanlineGrid.Children.Clear();
        ScanlineGrid.RowDefinitions.Clear();
        const int rows = 48;
        for (var i = 0; i < rows; i++)
        {
            ScanlineGrid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            if (i % 2 != 0)
            {
                continue;
            }

            var line = new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            Grid.SetRow(line, i);
            ScanlineGrid.Children.Add(line);
        }
    }

    private static Movable SetupTransform(TextBlock block)
    {
        var scale = new ScaleTransform(1, 1);
        var move = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(move);
        block.RenderTransform = group;
        return new Movable { Scale = scale, Move = move };
    }

    // ---------------------------------------------------------------------
    // 第二段：字体故障收敛
    // ---------------------------------------------------------------------

    private Task PlayGlitchAsync(FullscreenIntroSettings settings, CancellationToken token)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var durationMs = Math.Clamp(settings.DurationSeconds, 1, 20) * 1000.0;
        var intervalMs = Math.Clamp(settings.JitterMilliseconds, 20, 500);
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(intervalMs)
        };
        var stopwatch = Stopwatch.StartNew();

        // 每个字母在动画早期随机设置一个稳定时刻，越靠后越集中收敛到终态
        foreach (var letter in _letters)
        {
            letter.SettleAt = 0.45 + _random.NextDouble() * 0.45;
            letter.Settled = false;
        }

        timer.Tick += (_, _) =>
        {
            if (token.IsCancellationRequested)
            {
                timer.Stop();
                tcs.TrySetResult();
                return;
            }

            var progress = Math.Min(1.0, stopwatch.Elapsed.TotalMilliseconds / durationMs);
            ApplyFrame(progress);

            if (progress >= 1.0)
            {
                timer.Stop();
                SetFinalLetters();
                tcs.TrySetResult();
            }
        };

        ApplyFrame(0.0);
        timer.Start();
        return tcs.Task;
    }

    private void ApplyFrame(double progress)
    {
        foreach (var letter in _letters)
        {
            if (letter.Settled || progress >= letter.SettleAt)
            {
                // 已到该字母的稳定时刻：直接显示终态
                letter.Settled = true;
                ApplyFinalLetter(letter);
                continue;
            }

            // 抖动阶段：随机变换字体 / 字重 / 大小写 / 斜体 / 字号
            letter.Block.FontFamily = new FontFamily(JitterFonts[_random.Next(JitterFonts.Length)]);
            letter.Block.FontWeight = JitterWeights[_random.Next(JitterWeights.Length)];
            letter.Block.FontStyle = (FontStyle)_random.Next(3);
            letter.Block.FontSize = letter.TargetFontSize * (0.72 + _random.NextDouble() * 0.52);
            letter.Block.Text = _random.Next(3) switch
            {
                0 => char.ToUpperInvariant(letter.BaseChar).ToString(),
                1 => char.ToLowerInvariant(letter.BaseChar).ToString(),
                _ => letter.BaseChar.ToString()
            };
        }
    }

    private void SetFinalLetters()
    {
        foreach (var letter in _letters)
        {
            letter.Settled = true;
            ApplyFinalLetter(letter);
        }
    }

    private static void ApplyFinalLetter(Letter letter)
    {
        letter.Block.FontFamily = new FontFamily(letter.TargetFontFamily);
        letter.Block.FontWeight = letter.TargetWeight;
        letter.Block.FontStyle = letter.TargetStyle;
        letter.Block.FontSize = letter.TargetFontSize;
        letter.Block.Text = letter.BaseChar.ToString();
    }

    private void BuildLetters(FullscreenIntroSettings settings)
    {
        _letters.Clear();
        WordsHost.Children.Clear();

        AddWord(settings.Word1);
        AddWord(settings.Word2);
    }

    private void AddWord(IntroWordSettings word)
    {
        var text = string.IsNullOrEmpty(word.Text) ? " " : word.Text;
        var foreground = IntroForeground;
        var background = Colors.Transparent;
        var targetFamily = string.IsNullOrWhiteSpace(word.FontFamily) ? "Arial" : word.FontFamily;
        var targetWeight = ParseWeight(word.FontWeight, FontWeight.Black);
        var fontSize = word.FontSize > 0 ? word.FontSize : 110;

        var wordPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Background = new SolidColorBrush(background)
        };

        foreach (var ch in text)
        {
            var block = new TextBlock
            {
                Text = ch.ToString(),
                Foreground = new SolidColorBrush(foreground),
                FontFamily = new FontFamily(targetFamily),
                FontWeight = targetWeight,
                FontSize = fontSize,
                Padding = new Thickness(2, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            _letters.Add(new Letter
            {
                Block = block,
                BaseChar = ch,
                TargetFontSize = fontSize,
                TargetFontFamily = targetFamily,
                TargetWeight = targetWeight,
                TargetStyle = FontStyle.Normal,
                Foreground = foreground
            });
            wordPanel.Children.Add(block);
        }

        WordsHost.Children.Add(wordPanel);
    }

    // ---------------------------------------------------------------------
    // 工具
    // ---------------------------------------------------------------------

    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double Smooth(double a, double b, double x)
    {
        var t = Clamp01((x - a) / (b - a));
        return t * t * (3 - 2 * t);
    }

    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    private static FontWeight ParseWeight(string? value, FontWeight fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value switch
        {
            "Thin" => FontWeight.Thin,
            "ExtraLight" => FontWeight.ExtraLight,
            "Light" => FontWeight.Light,
            "Normal" => FontWeight.Normal,
            "Medium" => FontWeight.Medium,
            "SemiBold" => FontWeight.SemiBold,
            "Bold" => FontWeight.Bold,
            "ExtraBold" => FontWeight.ExtraBold,
            "Black" => FontWeight.Black,
            _ => fallback
        };
    }

    private void ResetVisualState()
    {
        AssembleLayer.IsVisible = false;
        AssembleTitleBar.IsVisible = false;
        GiantWordsRoot.IsVisible = false;
        WordsHost.IsVisible = true;
        WordsHost.Opacity = 1;
    }

    /// <summary>取消当前动画（提前退出时调用）。</summary>
    public void Cancel()
    {
        _animationCts?.Cancel();
        _animationCts?.Dispose();
        _animationCts = null;
        ResetVisualState();
        _completion?.TrySetResult();
        _completion = null;
    }
}
