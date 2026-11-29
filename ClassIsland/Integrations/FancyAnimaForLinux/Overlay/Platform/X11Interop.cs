using System.Runtime.InteropServices;

namespace FancyAnimaForLinux.Overlay.Platform;

/// <summary>
/// X11 窗口互操作（Skia 后端 Linux 专用）：鼠标穿透（XFixes 输入形状）。
///
/// 原理：
///   X11 资源是服务器端的，任何连接到同一 X server 的客户端都可以操作
///   其他客户端创建的窗口。Avalonia 窗口的 XID 可通过 TryGetPlatformHandle()
///   拿到，这里另开一条 X 连接（XOpenDisplay(null)），用 XFixes 扩展把窗口的
///   ShapeInput 形状设为空区域 → 整个窗口对鼠标完全透明（点击穿透）。
///
/// 依赖（Debian 10+ / UOS 均自带）：
///   libX11.so.6（libx11-6）、libXfixes.so.3（libxfixes3）。
///
/// 线程安全：display 连接只创建一次，进程生命周期内复用；Xlib 调用由
/// UI 线程串行触发，无需额外加锁。
/// </summary>
internal static class X11Interop
{
    /// <summary>XFixesShapeKind：ShapeInput（输入形状，0=bounding 1=clip 2=input）。</summary>
    private const int ShapeInput = 2;

    private static IntPtr _display;

    [DllImport("libX11.so.6", EntryPoint = "XOpenDisplay")]
    private static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport("libX11.so.6", EntryPoint = "XFlush")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libXfixes.so.3", EntryPoint = "XFixesCreateRegion")]
    private static extern IntPtr XFixesCreateRegion(IntPtr display, IntPtr rects, int nrects);

    [DllImport("libXfixes.so.3", EntryPoint = "XFixesDestroyRegion")]
    private static extern int XFixesDestroyRegion(IntPtr display, IntPtr region);

    [DllImport("libXfixes.so.3", EntryPoint = "XFixesSetWindowShapeRegion")]
    private static extern int XFixesSetWindowShapeRegion(
        IntPtr display, IntPtr window, int shapeKind,
        int xOffset, int yOffset, IntPtr region,
        int xRegionOffset, int yRegionOffset);

    /// <summary>
    /// 让 X11 窗口鼠标穿透：把 ShapeInput 形状置空。
    /// 任何一步失败都静默忽略（最坏情况是特效窗口挡住鼠标，不影响插件其余功能）。
    /// </summary>
    public static void MakeInputTransparent(IntPtr xid)
    {
        if (xid == IntPtr.Zero) return;
        try
        {
            EnsureDisplay();
            if (_display == IntPtr.Zero) return;

            // 空区域（XFixesCreateRegion with null rects, 0 count）
            var region = XFixesCreateRegion(_display, IntPtr.Zero, 0);
            if (region == IntPtr.Zero) return;

            XFixesSetWindowShapeRegion(_display, xid, ShapeInput, 0, 0, region, 0, 0);
            XFixesDestroyRegion(_display, region);
            XFlush(_display);
        }
        catch
        {
            // 无 X11 / 库缺失：静默降级
        }
    }

    private static void EnsureDisplay()
    {
        if (_display != IntPtr.Zero) return;
        try
        {
            _display = XOpenDisplay(null);
        }
        catch
        {
            _display = IntPtr.Zero;
        }
    }
}
