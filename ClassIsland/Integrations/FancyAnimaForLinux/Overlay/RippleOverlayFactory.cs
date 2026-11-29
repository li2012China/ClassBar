namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 渲染后端工厂 —— 按平台 + 环境变量选择实现。
///
/// 选择规则：
///   1. 环境变量 FANCYANIMA_RENDERER=x11|skia|gdi 显式指定（优先，用于跨平台自测）；
///   2. Windows 默认 GDI 后端（Win32 + DIB + UpdateLayeredWindow，零回归）；
///   3. Linux 默认 X11 后端（dev1.5 起：纯 Xlib 内存像素 + XPutImage，
///      与 Windows GDI 同构，无 SkiaSharp/Cairo 等图形库开销）；
///      Skia 后端保留为可选（环境变量 FANCYANIMA_RENDERER=skia 强制启用，
///      用于对照调试，不再作为默认路径）。
///
/// 日志会打印实际使用的后端（宿主启动时）。
/// </summary>
public static class RippleOverlayFactory
{
    public static IRippleOverlay Create()
    {
        var force = Environment.GetEnvironmentVariable("FANCYANIMA_RENDERER")?
            .Trim().ToLowerInvariant();

        if (force == "x11") return new X11RippleOverlay();
        if (force == "skia") return new SkiaRippleOverlay();
        if (force == "gdi") return new GdiRippleOverlay();

        return OperatingSystem.IsWindows()
            ? new GdiRippleOverlay()
            : new X11RippleOverlay();
    }
}
