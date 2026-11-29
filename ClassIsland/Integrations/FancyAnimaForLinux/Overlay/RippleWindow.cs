using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 涟漪渲染窗口 —— Avalonia 原生窗口 + WriteableBitmap（跨平台，v2.0.0.0）。
///
/// 窗口属性：
///   - 透明：TransparencyLevelHint = Transparent（X11 下需要合成器，WSLg/UOS 桌面均满足；
///     实际透明级别以 ActualTransparencyLevel 为准，不支持时由调用方决定跳过）；
///   - 置顶：Topmost（动画期间 Windows 侧额外周期性 SetWindowPos 维持）；
///   - 鼠标穿透：由 SkiaRippleOverlay 在 Opened 后按平台应用
///     （Win32 WS_EX_TRANSPARENT / X11 XFixes 空输入形状）；
///   - 无任务栏/Alt-Tab 条目：ShowInTaskbar=false + Win32 WS_EX_TOOLWINDOW。
///
/// 渲染链路：渲染线程把每帧画进 SKBitmap → 拷贝到 WriteableBitmap（Premul）→
/// UI 线程仅做一次位图合成（GPU 加速，不参与像素级绘制）。
/// </summary>
internal sealed class RippleWindow : Window
{
    private readonly Image _image = new()
    {
        Stretch = Stretch.Fill,
        IsHitTestVisible = false,
    };

    public RippleWindow()
    {
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Content = _image;
    }

    /// <summary>设置帧缓冲位图（按屏幕尺寸重建时调用，UI 线程）。</summary>
    public void SetBitmap(WriteableBitmap bitmap) => _image.Source = bitmap;

    /// <summary>请求 UI 线程重新合成一帧（渲染线程调用，线程安全）。</summary>
    public void InvalidateImage() => _image.InvalidateVisual();
}
