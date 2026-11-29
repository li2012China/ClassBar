using CommunityToolkit.Mvvm.ComponentModel;

namespace ClassIsland.Integrations.EntertainingIsland.Models;

/// <summary>
/// 全屏新闻片头动画设置：进场后播放“字母不断变换字体/粗细/大小写/斜体，最后归于统一”的文字动画。
/// 两个词分别可配置。
/// </summary>
public partial class FullscreenIntroSettings : ObservableObject
{
    /// <summary>是否启用片头动画</summary>
    [ObservableProperty]
    private bool _isEnabled = true;

    /// <summary>是否启用大字组装前奏（超大字飞入、科技背景、收拢成一行）</summary>
    [ObservableProperty]
    private bool _isAssembleEnabled = true;

    /// <summary>大字组装前奏时长（秒，1-8）</summary>
    [ObservableProperty]
    private double _assembleDurationSeconds = 2.8;

    /// <summary>动画总时长（秒，1-20）</summary>
    [ObservableProperty]
    private double _durationSeconds = 4.0;

    /// <summary>字母变换间隔（毫秒，20-500）</summary>
    [ObservableProperty]
    private int _jitterMilliseconds = 70;

    /// <summary>第一个词</summary>
    [ObservableProperty]
    private IntroWordSettings _word1 = new()
    {
        Text = "WEEKEND",
        FontFamily = "Arial",
        FontWeight = "Black",
        Foreground = "#FFFFFFFF",
        Background = "#FF000000",
        FontSize = 110
    };

    /// <summary>第二个词</summary>
    [ObservableProperty]
    private IntroWordSettings _word2 = new()
    {
        Text = "UPDATE",
        FontFamily = "Arial",
        FontWeight = "Black",
        Foreground = "#FFFFFFFF",
        Background = "#FFE4007C",
        FontSize = 110
    };
}

/// <summary>片头动画中单个词的样式（收敛后的最终样式）。</summary>
public partial class IntroWordSettings : ObservableObject
{
    /// <summary>显示的文本</summary>
    [ObservableProperty]
    private string _text = "WORD";

    /// <summary>最终统一的字体族</summary>
    [ObservableProperty]
    private string _fontFamily = "Arial";

    /// <summary>最终统一的字重（Thin/ExtraLight/Light/Normal/Medium/SemiBold/Bold/ExtraBold/Black）</summary>
    [ObservableProperty]
    private string _fontWeight = "Black";

    /// <summary>前景色（#AARRGGBB 或 #RRGGBB）</summary>
    [ObservableProperty]
    private string _foreground = "#FFFFFFFF";

    /// <summary>背景色（#AARRGGBB 或 #RRGGBB）</summary>
    [ObservableProperty]
    private string _background = "#00000000";

    /// <summary>字号</summary>
    [ObservableProperty]
    private double _fontSize = 110;
}
