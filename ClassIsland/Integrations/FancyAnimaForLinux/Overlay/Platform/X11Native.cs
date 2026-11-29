using System.Runtime.InteropServices;

namespace FancyAnimaForLinux.Overlay.Platform;

/// <summary>
/// X11 原生互操作（Xlib）—— 纯 X11 渲染后端（X11RippleOverlay）专用。
///
/// 设计目标：Linux 下与 Windows GDI 对等的"内存画像素 + 一次提交"路径，
/// 不依赖 SkiaSharp / Cairo 等任何图形库。只依赖：
///   - libX11.so.6（libx11-6）
///   - libXfixes.so.3（libxfixes3，鼠标穿透）
/// 均为 Debian 10+ / 统信 UOS 等主流发行版自带。
///
/// 调用约定：
///   - 所有函数仅由 X11RippleOverlay 的渲染线程串行调用（Xlib 非线程安全，
///     单线程串行访问即安全）；
///   - 库缺失 / 调用失败返回空或 0，由调用方静默降级（不影响插件其余功能）。
///
/// 像素格式约定：ARGB visual（0xAARRGGBB，little-endian 内存序 = B,G,R,A），
/// 与现代 x86/ARM Linux X server（LSBFirst）一致；创建窗口前会校验
/// visual 的 RGB mask，不匹配则拒绝初始化。
/// </summary>
internal static class X11Native
{
    private const string X11 = "libX11.so.6";
    private const string XFixes = "libXfixes.so.3";

    // ---- 常量 ----
    public const int InputOutput = 1;
    public const int TrueColor = 4;
    public const int ZPixmap = 2;
    public const int False_ = 0;
    public const int AllocNone = 0;

    /// <summary>XSetWindowAttributes 的 valuemask 位（X11 标准：BitGravity=4 起，OverrideRedirect=9，Colormap=13，Cursor=14）。</summary>
    public const ulong CWBackPixmap = 1UL << 0;
    public const ulong CWBackPixel = 1UL << 1;
    public const ulong CWBorderPixmap = 1UL << 2;
    public const ulong CWBorderPixel = 1UL << 3;
    public const ulong CWBitGravity = 1UL << 4;
    public const ulong CWWinGravity = 1UL << 5;
    public const ulong CWBackingStore = 1UL << 6;
    public const ulong CWBackingPlanes = 1UL << 7;
    public const ulong CWBackingPixel = 1UL << 8;
    public const ulong CWOverrideRedirect = 1UL << 9;
    public const ulong CWSaveUnder = 1UL << 10;
    public const ulong CWEventMask = 1UL << 11;
    public const ulong CWDontPropagate = 1UL << 12;
    public const ulong CWColormap = 1UL << 13;
    public const ulong CWCursor = 1UL << 14;

    /// <summary>XFixesShapeKind：输入形状（0=bounding 1=clip 2=input）。</summary>
    public const int ShapeInput = 2;

    // ============================================================
    //  结构（LP64 布局）
    // ============================================================

    [StructLayout(LayoutKind.Sequential)]
    public struct XVisualInfo
    {
        public IntPtr Visual;
        public ulong VisualId;
        public int Screen;
        public int Depth;
        public int Class_;
        public ulong RedMask;
        public ulong GreenMask;
        public ulong BlueMask;
        public int ColormapSize;
        public int BitsPerRgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XSetWindowAttributes
    {
        public IntPtr BackgroundPixmap;   // Pixmap（XID）
        public ulong BackgroundPixel;     // unsigned long
        public IntPtr BorderPixmap;       // Pixmap
        public ulong BorderPixel;         // unsigned long
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public ulong BackingPlanes;
        public ulong BackingPixel;
        public int SaveUnder;             // Bool
        public long EventMask;
        public long DoNotPropagateMask;
        public int OverrideRedirect;      // Bool
        public IntPtr Colormap;           // Colormap（XID）
        public IntPtr Cursor;             // Cursor（XID）
    }

    /// <summary>XErrorEvent（Xlib 异步错误事件，LP64 布局）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XErrorEvent
    {
        public int Type;
        public IntPtr Display;
        public IntPtr ResourceId;         // XID
        public ulong Serial;
        public byte ErrorCode;
        public byte RequestCode;
        public byte MinorCode;
    }

    /// <summary>XWindowAttributes（XGetWindowAttributes 输出，LP64 布局）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XWindowAttributes
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int BorderWidth;
        public int Depth;
        public IntPtr Visual;
        public IntPtr Root;
        public int Class_;
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public ulong BackingPlanes;
        public ulong BackingPixel;
        public int SaveUnder;
        public IntPtr Colormap;
        public int MapInstalled;
        public int MapState;              // 0=IsUnmapped 1=IsUnviewable 2=IsViewable
        public long AllEventMasks;
        public long YourEventMask;
        public long DoNotPropagateMask;
        public int OverrideRedirect;
        public IntPtr Screen;
    }

    /// <summary>MapState 常量：IsViewable（窗口已映射且可见）。</summary>
    public const int IsViewable = 2;

    // ============================================================
    //  MIT-SHM（libXext.so.6 + libc.so.6）：共享内存快路径，
    //  X server 直接读共享内存，省掉 XPutImage 每帧 ~8MB 的协议传输。
    // ============================================================

    private const string XExt = "libXext.so.6";
    private const string LibC = "libc.so.6";

    /// <summary>IPC_PRIVATE（新建匿名共享内存段）。</summary>
    public const int IpcPrivate = 0;
    /// <summary>IPC_CREAT（八进制 01000）。</summary>
    public const int IpcCreate = 0x200;
    /// <summary>IPC_RMID（标记删除，段在最后一个 detach 后销毁）。</summary>
    public const int IpcRmid = 0;
    /// <summary>共享内存权限 0666（八进制）。</summary>
    public const int ShmMode0666 = 0x1B6;

    /// <summary>XShmSegmentInfo（XShmAttach 用，LP64 布局）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XShmSegmentInfo
    {
        public ulong Shmid;      // ShmSeg（XID）
        public IntPtr Shmaddr;   // char *
        public int ReadOnly;     // Bool
    }

    [DllImport(XExt, EntryPoint = "XShmQueryExtension")]
    public static extern int XShmQueryExtension(IntPtr display);

    [DllImport(XExt, EntryPoint = "XShmCreateImage")]
    public static extern IntPtr XShmCreateImage(
        IntPtr display, IntPtr visual, uint depth, int format,
        IntPtr data, ref XShmSegmentInfo shminfo,
        uint width, uint height);

    [DllImport(XExt, EntryPoint = "XShmAttach")]
    public static extern int XShmAttach(IntPtr display, ref XShmSegmentInfo shminfo);

    [DllImport(XExt, EntryPoint = "XShmDetach")]
    public static extern int XShmDetach(IntPtr display, ref XShmSegmentInfo shminfo);

    [DllImport(XExt, EntryPoint = "XShmPutImage")]
    public static extern int XShmPutImage(
        IntPtr display, IntPtr drawable, IntPtr gc, IntPtr image,
        int srcX, int srcY, int dstX, int dstY,
        uint width, uint height, int sendEvent);

    // System V 共享内存（libc）
    [DllImport(LibC, EntryPoint = "shmget", SetLastError = true)]
    public static extern int ShmGet(int key, ulong size, int shmflg);

    [DllImport(LibC, EntryPoint = "shmat", SetLastError = true)]
    public static extern IntPtr ShmAt(int shmid, IntPtr shmaddr, int shmflg);

    [DllImport(LibC, EntryPoint = "shmdt", SetLastError = true)]
    public static extern int ShmDt(IntPtr shmaddr);

    [DllImport(LibC, EntryPoint = "shmctl", SetLastError = true)]
    public static extern int ShmCtl(int shmid, int cmd, IntPtr buf);

    // ============================================================
    //  显示 / 屏幕
    // ============================================================

    [DllImport(X11, EntryPoint = "XOpenDisplay")]
    public static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport(X11, EntryPoint = "XCloseDisplay")]
    public static extern int XCloseDisplay(IntPtr display);

    [DllImport(X11, EntryPoint = "XDefaultScreen")]
    public static extern int XDefaultScreen(IntPtr display);

    [DllImport(X11, EntryPoint = "XDefaultRootWindow")]
    public static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport(X11, EntryPoint = "XGetGeometry")]
    public static extern int XGetGeometry(
        IntPtr display, IntPtr drawable, out IntPtr root,
        out int x, out int y, out uint width, out uint height,
        out uint borderWidth, out uint depth);

    // ============================================================
    //  原子 / 合成器检测
    // ============================================================

    [DllImport(X11, EntryPoint = "XInternAtom")]
    public static extern IntPtr XInternAtom(IntPtr display, string name, int onlyIfExists);

    [DllImport(X11, EntryPoint = "XGetSelectionOwner")]
    public static extern IntPtr XGetSelectionOwner(IntPtr display, IntPtr selection);

    /// <summary>检测合成器：_NET_WM_CM_S0 的拥有者非空 → 有合成器在运行。</summary>
    public static bool HasCompositor(IntPtr display)
    {
        if (display == IntPtr.Zero) return false;
        try
        {
            var atom = XInternAtom(display, "_NET_WM_CM_S0", False_);
            if (atom == IntPtr.Zero) return false;
            return XGetSelectionOwner(display, atom) != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    // ============================================================
    //  Visual
    // ============================================================

    [DllImport(X11, EntryPoint = "XMatchVisualInfo")]
    public static extern int XMatchVisualInfo(
        IntPtr display, int screen, int depth, int cls, out XVisualInfo vinfo);

    /// <summary>
    /// 查找 32-bit ARGB visual（0xAARRGGBB 布局）。
    /// 找不到 / mask 不匹配返回 IntPtr.Zero。
    /// </summary>
    public static IntPtr FindArgbVisual(IntPtr display, int screen)
    {
        if (display == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            if (XMatchVisualInfo(display, screen, 32, TrueColor, out var vinfo) == 0)
                return IntPtr.Zero;
            // 校验 8-8-8 RGB 布局（配合最高字节 alpha = 0xAARRGGBB，内存序 BGRA）
            if (vinfo.RedMask != 0x00FF0000UL ||
                vinfo.GreenMask != 0x0000FF00UL ||
                vinfo.BlueMask != 0x000000FFUL)
                return IntPtr.Zero;
            return vinfo.Visual;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    // ============================================================
    //  窗口
    // ============================================================

    [DllImport(X11, EntryPoint = "XCreateColormap")]
    public static extern IntPtr XCreateColormap(IntPtr display, IntPtr window, IntPtr visual, int alloc);

    [DllImport(X11, EntryPoint = "XCreateWindow")]
    public static extern IntPtr XCreateWindow(
        IntPtr display, IntPtr parent, int x, int y,
        uint width, uint height, uint borderWidth, int depth,
        uint cls, IntPtr visual, ulong valueMask, ref XSetWindowAttributes attrs);

    [DllImport(X11, EntryPoint = "XDestroyWindow")]
    public static extern int XDestroyWindow(IntPtr display, IntPtr window);

    [DllImport(X11, EntryPoint = "XMapWindow")]
    public static extern int XMapWindow(IntPtr display, IntPtr window);

    [DllImport(X11, EntryPoint = "XUnmapWindow")]
    public static extern int XUnmapWindow(IntPtr display, IntPtr window);

    [DllImport(X11, EntryPoint = "XRaiseWindow")]
    public static extern int XRaiseWindow(IntPtr display, IntPtr window);

    [DllImport(X11, EntryPoint = "XGetWindowAttributes")]
    public static extern int XGetWindowAttributes(
        IntPtr display, IntPtr window, out XWindowAttributes attrs);

    [DllImport(X11, EntryPoint = "XSetErrorHandler")]
    public static extern IntPtr XSetErrorHandler(IntPtr handler);

    // ============================================================
    //  GC / XImage / 像素提交
    // ============================================================

    [DllImport(X11, EntryPoint = "XCreateGC")]
    public static extern IntPtr XCreateGC(IntPtr display, IntPtr drawable, ulong valueMask, IntPtr values);

    [DllImport(X11, EntryPoint = "XFreeGC")]
    public static extern int XFreeGC(IntPtr display, IntPtr gc);

    /// <summary>
    /// 创建 XImage（data 指向我们自己的 buffer，Xlib 不拥有该内存；
    /// 释放时用 XFree(image) 只释放结构，buffer 由调用方 FreeHGlobal）。
    /// </summary>
    [DllImport(X11, EntryPoint = "XCreateImage")]
    public static extern IntPtr XCreateImage(
        IntPtr display, IntPtr visual, uint depth, int format,
        int offset, IntPtr data, uint width, uint height,
        int bitmapPad, int bytesPerLine);

    /// <summary>把 XImage 的 [srcX,srcY,width,height] 区域提交到窗口 [dstX,dstY]。支持脏矩形。</summary>
    [DllImport(X11, EntryPoint = "XPutImage")]
    public static extern int XPutImage(
        IntPtr display, IntPtr drawable, IntPtr gc, IntPtr image,
        int srcX, int srcY, int dstX, int dstY, uint width, uint height);

    /// <summary>释放 Xlib 分配的结构（XImage / XGetVisualInfo 结果等）。</summary>
    [DllImport(X11, EntryPoint = "XFree")]
    public static extern int XFree(IntPtr data);

    // ============================================================
    //  同步
    // ============================================================

    [DllImport(X11, EntryPoint = "XFlush")]
    public static extern int XFlush(IntPtr display);

    [DllImport(X11, EntryPoint = "XSync")]
    public static extern int XSync(IntPtr display, int discard);

    // ============================================================
    //  XFixes（鼠标穿透）
    // ============================================================

    [DllImport(XFixes, EntryPoint = "XFixesCreateRegion")]
    public static extern IntPtr XFixesCreateRegion(IntPtr display, IntPtr rects, int nrects);

    [DllImport(XFixes, EntryPoint = "XFixesDestroyRegion")]
    public static extern int XFixesDestroyRegion(IntPtr display, IntPtr region);

    [DllImport(XFixes, EntryPoint = "XFixesSetWindowShapeRegion")]
    public static extern int XFixesSetWindowShapeRegion(
        IntPtr display, IntPtr window, int shapeKind,
        int xOffset, int yOffset, IntPtr region,
        int xRegionOffset, int yRegionOffset);

    /// <summary>把窗口输入形状置空 → 鼠标点击穿透（静默失败）。</summary>
    public static void MakeInputTransparent(IntPtr display, IntPtr window)
    {
        if (display == IntPtr.Zero || window == IntPtr.Zero) return;
        try
        {
            var region = XFixesCreateRegion(display, IntPtr.Zero, 0);
            if (region == IntPtr.Zero) return;
            XFixesSetWindowShapeRegion(display, window, ShapeInput, 0, 0, region, 0, 0);
            XFixesDestroyRegion(display, region);
            XFlush(display);
        }
        catch
        {
            // 库缺失：最坏情况是特效窗口挡住鼠标，不影响其余功能
        }
    }
}
