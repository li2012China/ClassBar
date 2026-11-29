using System.Threading;
using Avalonia.Controls;
using Avalonia.Media;
using FancyAnimaForLinux.Settings;

namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 涟漪特效覆盖层接口 —— 跨平台渲染后端抽象。
///
/// 实现：
///   - <see cref="GdiRippleOverlay"/>：Windows 后端（Win32 + DIB + UpdateLayeredWindow，
///     独立 STA 渲染线程），Windows 上默认使用，与 1.0.1.0 行为完全一致（零回归）；
///   - <see cref="X11RippleOverlay"/>：Linux（X11）后端（纯 Xlib：内存像素 + XPutImage，
///     无图形库），Linux 上默认使用，与 GDI 后端同构；
///   - <see cref="SkiaRippleOverlay"/>：跨平台 Skia 后端（Avalonia 窗口 + SkiaSharp），
///     保留为可选（环境变量 FANCYANIMA_RENDERER=skia 强制启用，对照调试用）。
///
/// 选择逻辑见 <see cref="RippleOverlayFactory"/>。
/// </summary>
public interface IRippleOverlay : IDisposable
{
    /// <summary>日志回调（由宿主接入 ClassIsland 日志系统；不设置则退回 Console）。</summary>
    Action<string>? Log { get; set; }

    /// <summary>预热：提前创建窗口与渲染资源（幂等）。</summary>
    void Prewarm();

    /// <summary>
    /// 播放一次涟漪特效。返回的 Task 在动画结束时完成。
    /// </summary>
    /// <param name="mainWindow">ClassIsland 主窗口（涟漪中心与所在显示器的定位依据）。</param>
    /// <param name="color">涟漪颜色（ARGB）。</param>
    /// <param name="fpsLimit">帧率上限（30 / 60）。</param>
    /// <param name="quality">动画精度（简化 / 标准 / 精细）。</param>
    Task PlayAsync(
        Window mainWindow,
        Color color,
        int fpsLimit,
        AnimationQuality quality,
        CancellationToken ct = default);

    /// <summary>插件卸载时调用：取消播放并真正销毁窗口与资源。</summary>
    void Shutdown();
}
