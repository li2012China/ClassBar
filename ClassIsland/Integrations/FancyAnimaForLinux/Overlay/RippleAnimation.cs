using FancyAnimaForLinux.Settings;

namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 涟漪动画参数（纯数学，跨平台共享，两个渲染后端共用同一套参数，
/// 保证 Windows / Linux 特效观感完全一致）。
///
/// 单个实心圆涟漪（模仿 ClassIsland 官方特效）：
///   - 形态：单个实心圆（非圆环、非多层圆），从主窗口几何中心扩散；
///   - 半径：ease-out cubic（由快到慢）扩散，最大半径盖满整个显示器；
///   - 透明度：前 35% 时长保持满浓度（视觉"实"），随后 ease-out
///     淡出（1.5 次幂，由快到慢），t=1 时完全透明消失；
///   - 时长：三档精度统一 750ms（档位只区分透明度浓度）；
///   - 起始透明度 1.0，精度系数：简化 0.7 / 标准 0.85 / 精细 1.0。
/// </summary>
public static class RippleAnimation
{
    /// <summary>动画总时长（毫秒），三档精度统一。</summary>
    public const int DurationMs = 750;

    /// <summary>起始透明度。</summary>
    public const float BaseAlpha = 1.0f;

    /// <summary>t ∈ [0,1] → 当前半径（ease-out cubic，由快到慢）。</summary>
    public static float GetRadius(float t, float maxRadius)
        => MathF.Max(1f, maxRadius * (1f - MathF.Pow(1f - t, 3f)));

    /// <summary>
    /// t ∈ [0,1] → 当前整体透明度。
    /// 前 35% 时长（约 260ms）保持满浓度（视觉"实"，不透明），
    /// 之后 ease-out 淡出（1.5 次幂，由快到慢），t=1 完全透明。
    /// 淡出太早会让圆全程半透明、观感"浅"——这是浓度问题的真正根因。
    /// </summary>
    public static float GetAlpha(float t, float baseAlpha)
    {
        const float hold = 0.35f;               // 满浓度保持段（占动画前 35%）
        if (t <= hold) return baseAlpha;
        var u = (t - hold) / (1f - hold);       // 淡出段归一化到 [0,1]
        return baseAlpha * MathF.Pow(1f - u, 1.5f);
    }

    /// <summary>精度档位 → 透明度浓度系数（简化=淡，精细=浓）。</summary>
    public static float GetQualityAlphaScale(AnimationQuality quality) => quality switch
    {
        AnimationQuality.Simplified => 0.7f,
        AnimationQuality.Fine => 1.0f,
        _ => 0.85f,
    };

    /// <summary>精度档位 → 实际起始透明度。</summary>
    public static float GetBaseAlpha(AnimationQuality quality)
        => BaseAlpha * GetQualityAlphaScale(quality);
}
