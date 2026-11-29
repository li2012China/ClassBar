using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace FancyAnimaForLinux.Settings;

/// <summary>
/// 插件配置模型 —— 实现 INotifyPropertyChanged 以支持自动保存
/// </summary>
public class Settings : INotifyPropertyChanged
{
    private bool _enableHighPerformanceAnimation = true;
    private int _fpsLimit = 60;
    private AnimationQuality _quality = AnimationQuality.Standard;
    private bool _firstRunComplete = false;
    private bool _manualOverrideOfficialEffectsDisabled = false;
    private ReminderColorMode _reminderColorMode = ReminderColorMode.FollowTheme;
    private string _customReminderColor = "#FF78B4FF";

    /// <summary>是否启用高性能合成动画</summary>
    [JsonPropertyName("enableHighPerformanceAnimation")]
    public bool EnableHighPerformanceAnimation
    {
        get => _enableHighPerformanceAnimation;
        set => SetField(ref _enableHighPerformanceAnimation, value);
    }

    /// <summary>帧率限制：30 或 60</summary>
    [JsonPropertyName("fpsLimit")]
    public int FpsLimit
    {
        get => _fpsLimit;
        set => SetField(ref _fpsLimit, value);
    }

    /// <summary>动画精度等级</summary>
    [JsonPropertyName("quality")]
    public AnimationQuality Quality
    {
        get => _quality;
        set => SetField(ref _quality, value);
    }

    /// <summary>是否已完成首次运行引导</summary>
    [JsonPropertyName("firstRunComplete")]
    public bool FirstRunComplete
    {
        get => _firstRunComplete;
        set => SetField(ref _firstRunComplete, value);
    }

    /// <summary>
    /// 手动覆盖：用户告知插件"官方特效已关闭"。
    /// 当自动检测失效时，用户可手动开启此选项。
    /// </summary>
    [JsonPropertyName("manualOverrideOfficialEffectsDisabled")]
    public bool ManualOverrideOfficialEffectsDisabled
    {
        get => _manualOverrideOfficialEffectsDisabled;
        set => SetField(ref _manualOverrideOfficialEffectsDisabled, value);
    }

    /// <summary>提醒颜色来源：跟随 ClassIsland 主题色 / 自定义颜色</summary>
    [JsonPropertyName("reminderColorMode")]
    public ReminderColorMode ReminderColorMode
    {
        get => _reminderColorMode;
        set => SetField(ref _reminderColorMode, value);
    }

    /// <summary>自定义提醒颜色（#AARRGGBB 或 #RRGGBB）</summary>
    [JsonPropertyName("customReminderColor")]
    public string CustomReminderColor
    {
        get => _customReminderColor;
        set => SetField(ref _customReminderColor, value);
    }

    // ============================================================
    //  INotifyPropertyChanged
    // ============================================================

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

/// <summary>
/// 动画精度 —— 越精细 GPU 占用越高
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AnimationQuality
{
    /// <summary>简化：动画时长减半，关键帧简化，最低 GPU 占用</summary>
    Simplified,

    /// <summary>标准：默认动画参数，平衡流畅度与性能</summary>
    Standard,

    /// <summary>精细：动画时长延长，更细腻的缓动，最佳视觉效果</summary>
    Fine
}

/// <summary>
/// 提醒颜色来源
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReminderColorMode
{
    /// <summary>跟随 ClassIsland 主题色（自动解析主色/强调色）</summary>
    FollowTheme,

    /// <summary>使用自定义颜色（CustomReminderColor）</summary>
    Custom
}
