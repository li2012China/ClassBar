using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;
using FancyAnimaForLinux.Overlay.Platform;
using FancyAnimaForLinux.Settings;
using static FancyAnimaForLinux.Overlay.Platform.X11Native;

namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 涟漪特效覆盖窗口 —— Linux（X11）纯原生后端（内存像素 + XPutImage，dev1.5）。
///
/// 与 Windows GDI 后端完全同构的"CPU 画像素 + 一次性提交"路径：
///   - CPU 在内存里画好像素：自己维护一块 byte[]（BGRA，宽×高×4），
///     每帧用纯 C# 逐行算法把实心圆写进去（零图形库）；
///   - XPutImage 把整块内存（或脏矩形）一次性推到 X11 窗口；
///   - 中间没有 SkiaSharp / Cairo 等任何图形库的额外开销，
///     和 Windows GDI（DIB + UpdateLayeredWindow）的原理一一对应。
///
/// 性能设计（与 GDI 后端一致）：
///   - 独立渲染线程 + 窗口池（只建一次，动画结束 XUnmapWindow 隐藏复用）；
///   - 脏矩形：同心扩散，新圆完全覆盖旧圆 → 每帧只写+提交当前圆外接矩形；
///   - 预乘 alpha（BGRA），与合成器的 ARGB visual 逐像素混合；
///   - 帧率上限 30/60fps，动画仅 750ms。
///
/// 透明与置顶：
///   - 透明依赖 ARGB visual（32-bit）+ 合成器（_NET_WM_CM_S0 拥有者检测）；
///     无合成器时透明不可用 → 初始化失败，播放时直接跳过（避免黑屏）；
///   - override-redirect 窗口（不抢焦点、无 WM 装饰）+ 动画期间周期性
///     XRaiseWindow 置顶（对应 GDI 版的周期性 SetWindowPos）；
///   - 鼠标穿透：XFixes ShapeInput 空区域（libxfixes3）。
/// </summary>
public class X11RippleOverlay : IRippleOverlay
{
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;
    private volatile bool _initFailed;

    // ---- 跨线程传递的触发参数（UI 线程写入，渲染线程消费）----
    private float _pendingCenterX = float.NaN;
    private float _pendingCenterY = float.NaN;
    private Color _pendingColor;
    private int _pendingFps;
    private AnimationQuality _pendingQuality;
    private TaskCompletionSource? _pendingTcs;
    private bool _hasPendingTrigger;
    private bool _cancelRequested;

    // ---- 渲染线程资源（只在渲染线程上访问）----
    private IntPtr _display;
    private IntPtr _root;
    private IntPtr _visual;
    private IntPtr _window;
    private IntPtr _gc;
    private IntPtr _image;
    private IntPtr _buffer;
    private int _bufferW;
    private int _bufferH;

    // ---- MIT-SHM 快路径（dev2.3 加）：共享内存 → X server 直读，省掉每帧 ~8MB 协议传输 ----
    // 注意：XShmCreateImage 会把 shminfo 指针存入 XImage.obdata，XShmPutImage 每帧读取。
    // 因此 shminfo 必须放在被 GCHandle 钉住的数组里（GC 压缩不会移动 pin 对象），
    // 否则 GC 移动字段后 obdata 悬空 → 野指针崩溃。
    private bool _useShm;
    private bool _shmAttached;   // 段是否已成功 attach（清理依据；降级后仍为 true，段照常清理）
    private readonly XShmSegmentInfo[] _shmSegArr = new XShmSegmentInfo[1];
    private GCHandle _shmPin;
    private int _shmShmid = -1;   // -1 = 未创建（shmid 可能为 0，不能用 >0 判断）

    // ---- 动画状态（渲染线程）----
    private readonly Stopwatch _animClock = new();
    private bool _animating;
    private bool _firstFrameAfterShow;
    private float _centerX;
    private float _centerY;
    private float _maxRadius;
    private int _durationMs;
    private int _frameIntervalMs = 33;
    private float _nextFrameMs;
    private float _lastRaiseMs;
    private byte _rippleR;
    private byte _rippleG;
    private byte _rippleB;
    private AnimationQuality _quality;
    private float _baseAlpha;
    private TaskCompletionSource? _activeTcs;

    // ---- 帧耗时统计（动画结束时打印，用于性能诊断）----
    private readonly Stopwatch _frameSw = new();
    private int _frameCount;
    private float _frameMsSum;
    private float _frameMsMax;

    /// <inheritdoc />
    public Action<string>? Log { get; set; }

    private void Trace(string msg)
    {
        Log?.Invoke(msg);
        Console.WriteLine(msg);
    }

    // ============================================================
    //  X 异步错误诊断（dev2.0 加）：X server 的异步错误默认静默丢失
    //  （XFlush 不等待响应），这里挂一个错误处理器把错误打印出来，
    //  并保存旧处理器（恢复 Avalonia 自己的 handler）。
    // ============================================================

    private static IntPtr _previousErrorHandler;
    private static bool _errorHandlerInstalled;

    private static int OnXError(IntPtr display, ref XErrorEvent error)
    {
        // SHM 扩展请求：request=132（SHM opcode），minor=1=XShmAttach / 3=XShmPutImage
        if (error.RequestCode == 132)
        {
            if (error.MinorCode == 1)
            {
                // XShmAttach 被 X server 拒绝（BadAccess=10，常见于 sudo 运行的 root 段）
                s_shmAttachRejected = true;
            }
            else if (error.MinorCode == 3 && ++s_shmPutImageErrors > 5)
            {
                // XShmPutImage 连续 BadShmSeg：段已失效，请求降级到 XPutImage
                s_shmDegradeRequested = true;
            }
        }

        // 打印到 stderr 兜底 + 触发方 Trace（通过宿主日志能看到）
        Console.Error.WriteLine(
            $"[FancyAnimaForLinux] X11 异步错误: error_code={error.ErrorCode} " +
            $"request={error.RequestCode} minor={error.MinorCode} resource=0x{error.ResourceId.ToInt64():X} " +
            $"serial={error.Serial}");
        return 0;
    }

    private static volatile bool s_shmAttachRejected;
    private static volatile bool s_shmDegradeRequested;
    private static int s_shmPutImageErrors;

    /// <summary>安装 X 错误处理器（幂等；保存旧 handler，Dispose 时恢复）。</summary>
    private void EnsureErrorHandler()
    {
        if (_errorHandlerInstalled || _display == IntPtr.Zero) return;
        _errorHandlerInstalled = true;
        try
        {
            _previousErrorHandler = XSetErrorHandler(
                Marshal.GetFunctionPointerForDelegate(s_errorHandlerDelegate));
        }
        catch
        {
            _errorHandlerInstalled = false;
        }
    }

    private static readonly XErrorHandlerDelegate s_errorHandlerDelegate = OnXError;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XErrorHandlerDelegate(IntPtr display, ref XErrorEvent error);

    // ============================================================
    //  对外 API（线程安全）
    // ============================================================

    /// <inheritdoc />
    public void Prewarm()
    {
        lock (_gate)
        {
            if (_disposed) return;          // 已释放：不重启渲染线程
            if (_thread is not null) return;
            _running = true;
            _thread = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "FancyAnimaX11",
            };
            _thread.Start();
        }
    }

    /// <inheritdoc />
    public Task PlayAsync(
        Window mainWindow,
        Color color,
        int fpsLimit,
        AnimationQuality quality,
        CancellationToken ct = default)
    {
        // 防御：没预热过也能播（首帧会现建，略卡但不会挂）
        Prewarm();

        // ---- UI 线程：主窗口几何中心（root 坐标，物理像素）----
        var cx = float.NaN;
        var cy = float.NaN;
        try
        {
            var valid = mainWindow.WindowState != WindowState.Minimized &&
                        mainWindow.Position.X > -30000 && mainWindow.Position.Y > -30000;
            if (valid)
            {
                var scale = (float)(mainWindow.Screens.ScreenFromWindow(mainWindow)?.Scaling ?? 1.0);
                cx = mainWindow.Position.X + (float)(mainWindow.Width * scale / 2f);
                cy = mainWindow.Position.Y + (float)(mainWindow.Height * scale / 2f);
            }
            // 无效（最小化/隐藏）→ 渲染线程回退 root 中心
        }
        catch
        {
            // 保持 NaN → 回退 root 中心
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_initFailed)
            {
                // 渲染线程初始化失败（无合成器 / X11 不可用等），立即完成，避免调用方永久挂起
                return Task.CompletedTask;
            }

            // 防御：若上一个触发还没被渲染线程消费（理论：宿主/预览器都有防重入，
            // 正常不会发生），先完成旧的再让位——与"打断式播放"语义一致，绝不悬挂调用方
            if (_hasPendingTrigger)
            {
                _pendingTcs?.TrySetResult();
                _pendingTcs = null;
            }

            _pendingCenterX = cx;
            _pendingCenterY = cy;
            _pendingColor = color;
            _pendingFps = Math.Clamp(fpsLimit, 1, 120);
            _pendingQuality = quality;
            _pendingTcs = tcs;
            _hasPendingTrigger = true;
        }

        if (ct.CanBeCanceled)
        {
            ct.Register(() =>
            {
                lock (_gate) { _cancelRequested = true; }
            });
        }

        return tcs.Task;
    }

    /// <inheritdoc />
    public void Shutdown() => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        _thread?.Join(2000);
        _thread = null;
    }

    // ============================================================
    //  渲染线程
    // ============================================================

    private void RenderLoop()
    {
        try
        {
            InitializeResources();
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] X11 渲染资源初始化失败：{ex.Message}");
            CleanupResources();   // 防泄漏：SHM 段 / XImage / buffer / 窗口（异常可能发生在任意步骤之后）
            lock (_gate) { _initFailed = true; }
            CompleteActiveTask();
            CompletePendingTask();
            return;
        }

        try
        {
            while (_running)
            {
                // ---- 取触发任务 ----
                PendingTrigger? pending = null;
                lock (_gate)
                {
                    if (_hasPendingTrigger)
                    {
                        pending = new PendingTrigger(
                            _pendingCenterX, _pendingCenterY,
                            _pendingColor, _pendingFps, _pendingQuality);
                        _activeTcs = _pendingTcs;
                        _pendingTcs = null;
                        _hasPendingTrigger = false;
                        _cancelRequested = false;
                    }
                }

                if (pending.HasValue)
                {
                    if (_animating) EndAnimation();          // 上一段还没放完：立即收尾
                    if (!BeginAnimation(pending.Value))      // 定位失败：直接完成
                        CompleteActiveTask();
                }

                // ---- 取消请求 → 提前结束 ----
                bool cancel;
                lock (_gate) { cancel = _cancelRequested; }
                if (cancel && _animating) EndAnimation();

                // ---- 帧循环 ----
                if (_animating)
                {
                    var nowMs = (float)_animClock.ElapsedMilliseconds;

                    // 动画期间周期性置顶，防止被其他窗口盖住
                    if (nowMs - _lastRaiseMs >= 300f)
                    {
                        _lastRaiseMs = nowMs;
                        XRaiseWindow(_display, _window);
                    }

                    if (nowMs >= _nextFrameMs)
                    {
                        _nextFrameMs = nowMs + _frameIntervalMs;
                        try
                        {
                            RenderFrame(nowMs);
                        }
                        catch (Exception ex)
                        {
                            // 单帧失败不杀线程：记日志并收尾本次动画，线程继续待命
                            Trace($"[FancyAnimaForLinux] X11 渲染帧异常：{ex.Message}");
                            EndAnimation();
                        }
                    }

                    if (_animClock.ElapsedMilliseconds >= _durationMs)
                    {
                        EndAnimation();
                    }
                    else
                    {
                        // 混合等待（dev2.6）：虚拟机里 Thread.Sleep 精度差（可能睡 1~15ms 不止），
                        // 帧间隔抖动直接造成"掉帧感"。策略：
                        //   - 离下一帧还远（>4ms）：Sleep 省 CPU，但留 3ms 余量；
                        //   - 最后 4ms：自旋（SpinWait 先自旋后让出）精确对齐帧时刻，帧间隔均匀。
                        //     （注意：Sleep(1) 在 VM 里可能睡 5~15ms，所以 (0,4] 一律自旋，
                        //       最坏 4ms×45帧≈180ms 自旋/动画，可接受）
                        var waitMs = _nextFrameMs - (float)_animClock.ElapsedMilliseconds;
                        if (waitMs > 4f)
                        {
                            Thread.Sleep(Math.Max(1, (int)MathF.Floor(waitMs - 3f)));
                        }
                        else if (waitMs > 0f)
                        {
                            var spin = new SpinWait();
                            while (_animClock.ElapsedMilliseconds < _nextFrameMs)
                                spin.SpinOnce();
                        }
                        // waitMs <= 0：已到帧时刻，直接进入下一帧
                    }
                }
                else
                {
                    Thread.Sleep(15); // 空闲时降低 CPU 占用
                }
            }
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] X11 渲染线程异常：{ex.Message}");
            CompleteActiveTask();
            CompletePendingTask();
        }
        finally
        {
            CleanupResources();
            // 异常退出时兜底完成所有挂起任务，防止调用方永久等待
            CompleteActiveTask();
            CompletePendingTask();
        }
    }

    private void CompleteActiveTask()
    {
        TaskCompletionSource? tcs;
        lock (_gate) { tcs = _activeTcs; _activeTcs = null; }
        tcs?.TrySetResult();
    }

    private void CompletePendingTask()
    {
        TaskCompletionSource? tcs;
        lock (_gate)
        {
            tcs = _pendingTcs;
            _pendingTcs = null;
            _hasPendingTrigger = false;
        }
        tcs?.TrySetResult();
    }

    // ============================================================
    //  资源初始化（预热）
    // ============================================================

    private void InitializeResources()
    {
        // 1. 打开 X 连接
        _display = XOpenDisplay(null);
        if (_display == IntPtr.Zero)
            throw new InvalidOperationException("XOpenDisplay 失败（无 X11 环境）");

        // 1.5 安装 X 异步错误处理器（X server 的报错从此可见，不再静默丢失）
        EnsureErrorHandler();

        // 2. 合成器检测：无合成器时 ARGB 透明不可用，黑底全屏会闪瞎 → 直接放弃
        if (!HasCompositor(_display))
        {
            Trace("[FancyAnimaForLinux] 未检测到合成器（_NET_WM_CM_S0），透明特效不可用，X11 后端停用");
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
            throw new InvalidOperationException("无合成器（X11 透明不可用）");
        }

        // 3. ARGB visual + root 尺寸
        var screen = XDefaultScreen(_display);
        _visual = FindArgbVisual(_display, screen);
        if (_visual == IntPtr.Zero)
            throw new InvalidOperationException("未找到 32-bit ARGB visual");

        _root = XDefaultRootWindow(_display);
        XGetGeometry(_display, _root, out _, out _, out _,
            out var rootW, out var rootH, out _, out _);
        if (rootW == 0 || rootH == 0)
            throw new InvalidOperationException("root 窗口尺寸无效");
        _bufferW = (int)rootW;
        _bufferH = (int)rootH;

        // 4. 创建覆盖窗口：override-redirect（不抢焦点/无装饰/直达屏幕）+ ARGB visual
        var colormap = XCreateColormap(_display, _root, _visual, AllocNone);
        if (colormap == IntPtr.Zero)
            throw new InvalidOperationException("XCreateColormap 失败");
        var attrs = new XSetWindowAttributes
        {
            OverrideRedirect = 1,
            BackgroundPixel = 0,
            BorderPixel = 0,
            EventMask = 0,
            Colormap = colormap,
        };
        var valueMask = CWOverrideRedirect | CWBackPixel | CWBorderPixel | CWColormap | CWEventMask;
        _window = XCreateWindow(
            _display, _root, 0, 0, rootW, rootH, 0, 32,
            InputOutput, _visual, valueMask, ref attrs);
        if (_window == IntPtr.Zero)
            throw new InvalidOperationException("XCreateWindow 失败");

        // 5. GC + 像素缓冲
        _gc = XCreateGC(_display, _window, 0, IntPtr.Zero);

        // 5.5 MIT-SHM 快路径：尝试共享内存；失败自动回退 XPutImage
        _useShm = TryInitShm();
        if (!_useShm)
        {
            _buffer = Marshal.AllocHGlobal(_bufferW * _bufferH * 4);
            // XImage 指向我们的 buffer（Xlib 不拥有 data；释放用 XFree(image)）
            _image = XCreateImage(
                _display, _visual, 32, ZPixmap, 0, _buffer,
                (uint)_bufferW, (uint)_bufferH, 32, 0);
        }
        if (_image == IntPtr.Zero)
            throw new InvalidOperationException("XCreateImage 失败");

        // 7. 鼠标穿透（XFixes 空输入形状）
        MakeInputTransparent(_display, _window);

        // 8. 初始全透明 + 保持隐藏（动画开始时才 Map）
        unsafe
        {
            new Span<byte>((void*)_buffer, _bufferW * _bufferH * 4).Clear();
        }

        Trace($"[FancyAnimaForLinux] X11 覆盖窗口与像素缓冲已预热完成: {_bufferW}x{_bufferH} @ ARGB visual" +
              (_useShm ? "（MIT-SHM 快路径）" : "（XPutImage 路径）"));
    }

    /// <summary>
    /// MIT-SHM 初始化：创建共享内存段 + XShmCreateImage + XShmAttach。
    /// 成功时 _buffer 指向共享内存（渲染代码零改动），_image 由 Xlib 创建。
    /// 任何一步失败都清理干净并返回 false（调用方回退 XPutImage）。
    /// </summary>
    private bool TryInitShm()
    {
        try
        {
            if (XShmQueryExtension(_display) == 0)
            {
                Trace("[FancyAnimaForLinux] X11 MIT-SHM 扩展不可用，使用 XPutImage 路径");
                return false;
            }

            var size = (ulong)_bufferW * (ulong)_bufferH * 4;
            var aligned = (size + 4095UL) & ~4095UL;   // 页对齐（shmget 按页分配）
            var shmid = ShmGet(IpcPrivate, aligned, IpcCreate | ShmMode0666);
            if (shmid < 0)
            {
                Trace($"[FancyAnimaForLinux] X11 shmget 失败（errno={Marshal.GetLastWin32Error()}），使用 XPutImage 路径");
                return false;
            }

            var addr = ShmAt(shmid, IntPtr.Zero, 0);
            if (addr == IntPtr.Zero || addr == new IntPtr(-1))
            {
                Trace($"[FancyAnimaForLinux] X11 shmat 失败（errno={Marshal.GetLastWin32Error()}），使用 XPutImage 路径");
                ShmCtl(shmid, IpcRmid, IntPtr.Zero);
                return false;
            }

            _shmShmid = shmid;
            _shmSegArr[0] = new XShmSegmentInfo { Shmid = (ulong)shmid, Shmaddr = addr, ReadOnly = 0 };

            // 先钉住数组，再交给 Xlib（XShmCreateImage 会保存 shminfo 指针到 image->obdata）
            _shmPin = GCHandle.Alloc(_shmSegArr, GCHandleType.Pinned);

            // data 传 NULL：Xlib 把 image->data 指向 shminfo.shmaddr
            _image = XShmCreateImage(
                _display, _visual, 32, ZPixmap, IntPtr.Zero, ref _shmSegArr[0],
                (uint)_bufferW, (uint)_bufferH);
            if (_image == IntPtr.Zero)
            {
                Trace("[FancyAnimaForLinux] X11 XShmCreateImage 失败，使用 XPutImage 路径");
                if (_shmPin.IsAllocated) _shmPin.Free();
                ShmDt(addr);
                ShmCtl(shmid, IpcRmid, IntPtr.Zero);
                _shmSegArr[0] = default;
                _shmShmid = -1;
                return false;
            }

            if (XShmAttach(_display, ref _shmSegArr[0]) == 0)
            {
                Trace("[FancyAnimaForLinux] X11 XShmAttach 失败，使用 XPutImage 路径");
                XFree(_image);
                _image = IntPtr.Zero;
                if (_shmPin.IsAllocated) _shmPin.Free();
                ShmDt(addr);
                ShmCtl(shmid, IpcRmid, IntPtr.Zero);
                _shmSegArr[0] = default;
                _shmShmid = -1;
                return false;
            }

            // ★ dev2.8：XShmAttach 是异步请求（立即返回不代表成功），
            //   X server 可能拒绝（BadAccess，sudo 运行 / 安全策略）。
            //   XSync 让 server 处理完 attach 请求，错误处理器会置位标志。
            s_shmAttachRejected = false;
            XSync(_display, False_);
            if (s_shmAttachRejected)
            {
                Trace("[FancyAnimaForLinux] X11 XShmAttach 被 X server 拒绝（BadAccess，常见于 sudo 运行或安全策略），回退 XPutImage 路径");
                XFree(_image);
                _image = IntPtr.Zero;
                if (_shmPin.IsAllocated) _shmPin.Free();
                ShmDt(addr);
                ShmCtl(shmid, IpcRmid, IntPtr.Zero);
                _shmSegArr[0] = default;
                _shmShmid = -1;
                return false;
            }

            _shmAttached = true;
            _buffer = addr;   // 渲染代码继续写 _buffer，只是地址变成了共享内存
            // 重置静态诊断标志（防上一个实例的降级残留导致本实例误降级）
            s_shmPutImageErrors = 0;
            s_shmDegradeRequested = false;
            Trace($"[FancyAnimaForLinux] X11 已启用 MIT-SHM 快路径（共享内存 {size / 1024.0 / 1024.0:F1}MB）");
            return true;
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] X11 MIT-SHM 初始化异常，回退 XPutImage：{ex.Message}");
            if (_image != IntPtr.Zero) { try { XFree(_image); } catch { } _image = IntPtr.Zero; }
            if (_shmPin.IsAllocated) { try { _shmPin.Free(); } catch { } }
            if (_shmSegArr[0].Shmaddr != IntPtr.Zero) { try { ShmDt(_shmSegArr[0].Shmaddr); } catch { } }
            if (_shmShmid >= 0) { try { ShmCtl(_shmShmid, IpcRmid, IntPtr.Zero); } catch { } }
            _shmSegArr[0] = default;
            _shmShmid = -1;
            _buffer = IntPtr.Zero;
            return false;
        }
    }

    /// <summary>提交图像区域：SHM 路径用 XShmPutImage + XSync（等 server 读完共享内存再写下一帧，防撕裂）；普通路径 XPutImage + XFlush。</summary>
    private void SubmitImage(int x, int y, int w, int h)
    {
        // dev2.8：运行中检测到 BadShmSeg 持续报错 → 自动降级 XPutImage（特效保底）
        if (_useShm && s_shmDegradeRequested)
            DegradeToXPutImage();

        if (_useShm && _image != IntPtr.Zero)
        {
            XShmPutImage(_display, _window, _gc, _image,
                x, y, x, y, (uint)w, (uint)h, 0);
            XSync(_display, False_);
        }
        else if (_image != IntPtr.Zero)
        {
            XPutImage(_display, _window, _gc, _image,
                x, y, x, y, (uint)w, (uint)h);
            XFlush(_display);
        }
        // _image == IntPtr.Zero（降级失败等极端情况）：跳过本帧，不崩溃，动画继续
    }

    /// <summary>
    /// 降级到 XPutImage：重建普通 XImage（data 仍指向共享内存地址，
    /// 客户端 attach 有效，无需重新分配 buffer），此后提交走 XPutImage。
    /// 共享内存段保留到 CleanupResources 统一清理（_shmAttached 仍为 true）。
    /// </summary>
    private void DegradeToXPutImage()
    {
        Trace("[FancyAnimaForLinux] X11 检测到共享内存提交持续失败，自动降级 XPutImage 路径");
        s_shmDegradeRequested = false;
        try
        {
            if (_image != IntPtr.Zero)
            {
                XFree(_image);
                _image = IntPtr.Zero;
            }
            _image = XCreateImage(
                _display, _visual, 32, ZPixmap, 0, _buffer,
                (uint)_bufferW, (uint)_bufferH, 32, 0);
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] X11 降级失败：{ex.Message}");
            _image = IntPtr.Zero;
        }
        _useShm = false;
    }

    // ============================================================
    //  动画
    // ============================================================

    private bool BeginAnimation(PendingTrigger state)
    {
        // 中心点：UI 线程算好的 root 坐标；无效（NaN）时回退 root 中心
        var cx = float.IsNaN(state.CenterX) ? _bufferW / 2f : state.CenterX;
        var cy = float.IsNaN(state.CenterY) ? _bufferH / 2f : state.CenterY;
        cx = Math.Clamp(cx, 0f, _bufferW);
        cy = Math.Clamp(cy, 0f, _bufferH);

        var dx = Math.Max(cx, _bufferW - cx);
        var dy = Math.Max(cy, _bufferH - cy);
        var maxRadius = MathF.Sqrt(dx * dx + dy * dy);

        _centerX = cx;
        _centerY = cy;
        _maxRadius = maxRadius;
        _rippleR = state.Color.R;
        _rippleG = state.Color.G;
        _rippleB = state.Color.B;
        _quality = state.Quality;
        _durationMs = RippleAnimation.DurationMs;
        _baseAlpha = RippleAnimation.GetBaseAlpha(state.Quality);
        _frameIntervalMs = 1000 / Math.Max(1, state.Fps);
        _nextFrameMs = 0;
        _lastRaiseMs = -1000f;
        _firstFrameAfterShow = true;
        _frameCount = 0;
        _frameMsSum = 0f;
        _frameMsMax = 0f;

        // 显示并置顶（不抢焦点：override-redirect 窗口不参与焦点管理）
        XMapWindow(_display, _window);
        XRaiseWindow(_display, _window);
        XSync(_display, False_);   // 同步等响应：映射失败等异步错误立即触发 error handler

        // 诊断：确认窗口实际映射状态（IsViewable=2 才是真的可见）
        try
        {
            if (XGetWindowAttributes(_display, _window, out var wa) != 0)
            {
                Trace($"[FancyAnimaForLinux] X11 窗口映射状态: MapState={wa.MapState} " +
                      $"(2=可见) 尺寸={wa.Width}x{wa.Height} 深度={wa.Depth} overrideRedirect={wa.OverrideRedirect}");
            }
            else
            {
                Trace("[FancyAnimaForLinux] X11 XGetWindowAttributes 失败");
            }
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] X11 窗口属性读取异常: {ex.Message}");
        }

        Trace($"[FancyAnimaForLinux] X11 涟漪开始: {_bufferW}x{_bufferH}px @ 中心({cx:F0},{cy:F0}) 半径上限 {maxRadius:F0} {state.Fps}FPS {state.Quality}");

        _animClock.Restart();
        _animating = true;
        return true;
    }

    private void RenderFrame(float nowMs)
    {
        if (_buffer == IntPtr.Zero)
            return;

        _frameSw.Restart();

        // t ∈ [0,1]
        var t = Math.Clamp(nowMs / _durationMs, 0f, 1f);
        // 半径：由快到慢（ease-out cubic）
        var radius = RippleAnimation.GetRadius(t, _maxRadius);
        // 透明度：由快到慢淡出（ease-out quadratic）
        var alpha = RippleAnimation.GetAlpha(t, _baseAlpha);

        var cx = _centerX;
        var cy = _centerY;

        // ---- 脏矩形（同心扩散：新圆完全覆盖旧圆，无需清屏，只需画新圆）----
        var bx0 = (int)Math.Clamp(cx - radius, 0, _bufferW);
        var by0 = (int)Math.Clamp(cy - radius, 0, _bufferH);
        var bx1 = (int)Math.Clamp(cx + radius + 1f, 0, _bufferW);
        var by1 = (int)Math.Clamp(cy + radius + 1f, 0, _bufferH);

        if (_firstFrameAfterShow)
        {
            // 窗口刚显示：整幅清透明一次，避免残留上一轮内容
            _firstFrameAfterShow = false;
            unsafe
            {
                new Span<byte>((void*)_buffer, _bufferW * _bufferH * 4).Clear();
            }
            SubmitImage(0, 0, _bufferW, _bufferH);
        }

        if (bx1 <= bx0 || by1 <= by0)
        {
            XFlush(_display);
            return;
        }

        // ---- 预乘 alpha（合成器 AC 混合要求）：r/g/b 已乘 alpha ----
        var a = (int)(alpha * 255f);
        var r = _rippleR * a / 255;
        var g = _rippleG * a / 255;
        var b = _rippleB * a / 255;
        // 内存序 = B,G,R,A（little-endian，ARGB visual 0xAARRGGBB）
        var color = (uint)((a << 24) | (r << 16) | (g << 8) | b);   // BGRA

        var r2 = radius * radius;
        var yMin = Math.Max(by0, (int)(cy - radius));
        var yMax = Math.Min(by1, (int)(cy + radius + 1f));
        var stride = _bufferW * 4;

        unsafe
        {
            var dstBase = (byte*)_buffer;
            for (var y = yMin; y < yMax; y++)
            {
                var dy = y + 0.5f - cy;                             // 像素中心
                var dx = MathF.Sqrt(Math.Max(0f, r2 - dy * dy));
                var x0 = (int)MathF.Ceiling(cx - dx);
                var x1 = (int)MathF.Floor(cx + dx);
                if (x1 < x0) continue;
                if (x0 < 0) x0 = 0;
                if (x1 >= _bufferW) x1 = _bufferW - 1;
                if (x1 < x0) continue;

                var p = (uint*)(dstBase + y * stride + x0 * 4);
                var len = x1 - x0 + 1;
                for (var i = 0; i < len; i++)
                    p[i] = color;
            }
        }

        // ---- 提交脏矩形（同心扩散：每帧只需提交当前圆的外接矩形）----
        SubmitImage(bx0, by0, bx1 - bx0, by1 - by0);

        var elapsed = (float)_frameSw.Elapsed.TotalMilliseconds;
        _frameCount++;
        _frameMsSum += elapsed;
        if (elapsed > _frameMsMax) _frameMsMax = elapsed;
    }

    private void EndAnimation()
    {
        _animating = false;

        if (_frameCount > 0)
        {
            Trace($"[FancyAnimaForLinux] X11 本次动画 {_frameCount} 帧，平均 {_frameMsSum / _frameCount:F1}ms/帧，最大 {_frameMsMax:F1}ms/帧");
        }

        // 窗口池：不销毁窗口，隐藏复用（帧数据由下一轮第一帧全量清空）
        XUnmapWindow(_display, _window);
        XFlush(_display);

        CompleteActiveTask();
    }

    private void CleanupResources()
    {
        if (_window != IntPtr.Zero)
        {
            XDestroyWindow(_display, _window);
            _window = IntPtr.Zero;
        }
        if (_gc != IntPtr.Zero)
        {
            XFreeGC(_display, _gc);
            _gc = IntPtr.Zero;
        }
        if (_image != IntPtr.Zero)
        {
            XFree(_image);          // 只释放 XImage 结构，data 是共享内存或我们的 buffer
            _image = IntPtr.Zero;
        }
        if (_shmAttached && _shmSegArr[0].Shmaddr != IntPtr.Zero)
        {
            try { XShmDetach(_display, ref _shmSegArr[0]); } catch { }
            try { ShmDt(_shmSegArr[0].Shmaddr); } catch { }
            try { ShmCtl(_shmShmid, IpcRmid, IntPtr.Zero); } catch { }
            if (_shmPin.IsAllocated) _shmPin.Free();
            _shmSegArr[0] = default;
            _shmShmid = -1;
            _shmAttached = false;
        }
        if (_buffer != IntPtr.Zero)
        {
            if (!_shmAttached) Marshal.FreeHGlobal(_buffer);   // SHM 路径的 buffer 是共享内存地址，不 FreeHGlobal
            _buffer = IntPtr.Zero;
        }
        if (_display != IntPtr.Zero)
        {
            // 恢复 Avalonia 自己的 X 错误处理器
            if (_errorHandlerInstalled)
            {
                try { XSetErrorHandler(_previousErrorHandler); } catch { }
                _errorHandlerInstalled = false;
            }
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
        }
        _useShm = false;
    }

    private readonly record struct PendingTrigger(
        float CenterX,
        float CenterY,
        Color Color,
        int Fps,
        AnimationQuality Quality);
}
