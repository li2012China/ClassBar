using System.Threading;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using FancyAnimaForLinux.Overlay.Platform;
using FancyAnimaForLinux.Settings;
using SkiaSharp;

namespace FancyAnimaForLinux.Overlay;

/// <summary>
/// 涟漪特效覆盖层 —— 跨平台后端（Avalonia 窗口 + SkiaSharp 绘制，v2.0.0.0）。
///
/// 渲染链路（与 GDI 后端同构，保证低端机性能）：
///   独立渲染线程逐帧把圆画进 SKBitmap（BGRA 预乘）→ 按圆外接矩形拷贝到
///   WriteableBitmap → Dispatcher.Post 通知 UI 线程合成（GPU 位图 blit）。
///   像素级绘制全部在线程外完成，UI 线程每帧只做一次合成，不参与绘制。
///
/// 与 GDI 版一致的性能设计：
///   - 窗口池：单窗口复用，动画结束隐藏，下次播放重新定位 + 显示；
///   - 同心扩散：新圆完全覆盖旧圆 → 每帧无需清屏，只画当前圆；
///     窗口重新显示后第一帧清一次透明 + 全量拷贝（清掉上一轮残留）；
///   - 帧率限制 + timeBeginPeriod（Windows）精确帧间隔；
///   - 鼠标穿透：Windows = WS_EX_TRANSPARENT，Linux = XFixes 空输入形状。
///
/// 线程模型：Avalonia Window 必须在 UI 线程创建/操作 —— 公开方法内部自动
/// marshal 到 Dispatcher.UIThread；渲染线程只碰 SKBitmap / WriteableBitmap 缓冲。
/// </summary>
public class SkiaRippleOverlay : IRippleOverlay
{
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;

    // ---- UI 线程资源 ----
    private RippleWindow? _window;
    private WriteableBitmap? _target;
    private int _targetW;
    private int _targetH;

    // ---- 触发参数交接（UI 线程写入，渲染线程消费）----
    private bool _hasPendingTrigger;
    private Trigger _pendingTrigger;
    private TaskCompletionSource? _pendingTcs;
    private volatile bool _cancelRequested;

    // ---- 渲染线程资源/状态 ----
    private SKBitmap? _surface;
    private bool _animating;
    private TaskCompletionSource? _activeTcs;
    private readonly Stopwatch _animClock = new();
    private float _centerX;
    private float _centerY;
    private float _maxRadius;
    private float _scale = 1f;
    private Color _rippleColor;
    private float _baseAlpha;
    private int _durationMs;
    private int _frameIntervalMs = 33;
    private float _nextFrameMs;
    private bool _firstFrameAfterShow;

    // ---- 帧耗时统计 ----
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
    //  对外 API
    // ============================================================

    /// <inheritdoc />
    public void Prewarm()
    {
        if (Dispatcher.UIThread.CheckAccess())
            EnsureWindow();
        else
            Dispatcher.UIThread.Post(EnsureWindow);
        EnsureThread();
    }

    /// <inheritdoc />
    public Task PlayAsync(
        Window mainWindow,
        Color color,
        int fpsLimit,
        AnimationQuality quality,
        CancellationToken ct = default)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            // Avalonia Dispatcher.InvokeAsync(Func<Task>) 返回的 Task 已内层展开
            return Dispatcher.UIThread.InvokeAsync(
                () => PlayAsync(mainWindow, color, fpsLimit, quality, ct));
        }

        EnsureWindow();
        EnsureThread();
        if (_window is null)
        {
            Trace("[FancyAnimaForLinux] Skia 后端窗口创建失败，跳过本次涟漪");
            return Task.CompletedTask;
        }

        // ---- 定位：主窗口所在显示器 + 主窗口几何中心 ----
        var screen = mainWindow.Screens.ScreenFromWindow(mainWindow) ?? mainWindow.Screens.Primary;
        if (screen is null)
        {
            Trace("[FancyAnimaForLinux] 无法获取显示器信息，跳过本次涟漪");
            return Task.CompletedTask;
        }

        var scale = (float)screen.Scaling;
        var w = screen.Bounds.Width / scale;
        var h = screen.Bounds.Height / scale;

        // 主窗口最小化/隐藏时 Position 会变为 (-32000,-32000)，回退到显示器中心
        var valid = mainWindow.WindowState != WindowState.Minimized &&
                    mainWindow.Position.X > -30000 && mainWindow.Position.Y > -30000;

        float localX, localY;
        if (valid)
        {
            var cxPx = mainWindow.Position.X + (float)(mainWindow.Width * scale / 2);
            var cyPx = mainWindow.Position.Y + (float)(mainWindow.Height * scale / 2);
            localX = (cxPx - screen.Bounds.X) / scale;
            localY = (cyPx - screen.Bounds.Y) / scale;
        }
        else
        {
            localX = w / 2f;
            localY = h / 2f;
        }

        // 中心越界（主窗口跨屏/部分在屏外）时收进屏内
        localX = Math.Clamp(localX, 0f, w);
        localY = Math.Clamp(localY, 0f, h);

        var dx = Math.Max(localX, w - localX);
        var dy = Math.Max(localY, h - localY);
        var maxRadius = MathF.Sqrt(dx * dx + dy * dy);

        // ---- 帧缓冲：按屏幕物理像素尺寸重建 ----
        var pxW = Math.Max(1, (int)Math.Ceiling(w * scale));
        var pxH = Math.Max(1, (int)Math.Ceiling(h * scale));
        if (_target is null || _targetW != pxW || _targetH != pxH)
        {
            _target?.Dispose();
            _target = new WriteableBitmap(
                new PixelSize(pxW, pxH),
                new Vector(scale * 96.0, scale * 96.0),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            _targetW = pxW;
            _targetH = pxH;
            _window.SetBitmap(_target);
        }

        // ---- 窗口定位 + 显示 ----
        _window.Position = screen.Bounds.Position;
        _window.Width = w;
        _window.Height = h;
        _window.Show();

        // 透明级别检查：X11 无合成器时透明不可用，黑底全屏会闪瞎 —— 直接跳过
        if (_window.ActualTransparencyLevel == WindowTransparencyLevel.None)
        {
            Trace("[FancyAnimaForLinux] 当前环境不支持窗口透明（X11 无合成器？），跳过本次涟漪");
            _window.Hide();
            return Task.CompletedTask;
        }

        // ---- 交接给渲染线程 ----
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            // 防御：上一个触发还没被消费时先完成旧的（与"打断式播放"语义一致，绝不悬挂调用方）
            if (_hasPendingTrigger)
            {
                _pendingTcs?.TrySetResult();
                _pendingTcs = null;
            }

            _pendingTrigger = new Trigger(localX, localY, maxRadius, color, fpsLimit, quality, scale, pxW, pxH);
            _pendingTcs = tcs;
            _hasPendingTrigger = true;
            _cancelRequested = false;
        }

        if (ct.CanBeCanceled)
        {
            ct.Register(() => _cancelRequested = true);
        }

        Trace($"[FancyAnimaForLinux] Skia 涟漪开始: {pxW}x{pxH}px @ 中心({localX:F0},{localY:F0}) {fpsLimit}FPS {quality}");
        return tcs.Task;
    }

    /// <inheritdoc />
    public void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        _thread?.Join(2000);
        _thread = null;

        if (Dispatcher.UIThread.CheckAccess())
            ShutdownCore();
        else
            Dispatcher.UIThread.Post(ShutdownCore);
    }

    public void Dispose() => Shutdown();

    // ============================================================
    //  UI 线程：窗口管理
    // ============================================================

    private void EnsureWindow()
    {
        if (_window is not null || _disposed) return;
        try
        {
            _window = new RippleWindow();
            _window.Opened += (_, _) => ApplyPlatformWindowStyles();
            Trace("[FancyAnimaForLinux] Skia 涟漪窗口已创建");
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] Skia 涟漪窗口创建失败: {ex.Message}");
            _window = null;
        }
    }

    /// <summary>窗口每次显示后应用平台穿透样式（Win32 样式 / X11 输入形状）。</summary>
    private void ApplyPlatformWindowStyles()
    {
        try
        {
            var handle = _window?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;

            if (OperatingSystem.IsWindows())
                Win32Interop.MakeClickThrough(handle);
            else if (OperatingSystem.IsLinux())
                X11Interop.MakeInputTransparent(handle);
        }
        catch (Exception ex)
        {
            Trace($"[FancyAnimaForLinux] 窗口穿透样式应用失败: {ex.Message}");
        }
    }

    private void ShutdownCore()
    {
        _window?.Close();
        _window = null;
        _target?.Dispose();
        _target = null;
    }

    // ============================================================
    //  渲染线程
    // ============================================================

    private void EnsureThread()
    {
        lock (_gate)
        {
            if (_disposed) return;   // 已释放：不重启渲染线程
            if (_thread is not null) return;
            _running = true;
            _thread = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "FancyAnimaForLinuxSkia",
            };
            _thread.Start();
        }
    }

    private void RenderLoop()
    {
        try
        {
            while (_running)
            {
                // ---- 取触发任务 ----
                Trigger? pending = null;
                lock (_gate)
                {
                    if (_hasPendingTrigger)
                    {
                        pending = _pendingTrigger;
                        _activeTcs = _pendingTcs;
                        _pendingTcs = null;
                        _hasPendingTrigger = false;
                    }
                }

                if (pending.HasValue)
                {
                    if (_animating) EndAnimation();          // 上一段还没放完：立即收尾
                    if (!BeginAnimation(pending.Value))      // 定位失败：直接完成
                        CompleteActiveTask();
                }

                // ---- 取消请求 → 提前结束 ----
                if (_cancelRequested && _animating)
                    EndAnimation();

                // ---- 帧循环 ----
                if (_animating)
                {
                    var nowMs = (float)_animClock.ElapsedMilliseconds;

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
                            Trace($"[FancyAnimaForLinux] Skia 渲染帧异常：{ex}");
                            EndAnimation();
                        }
                    }

                    if (_animClock.ElapsedMilliseconds >= _durationMs)
                    {
                        EndAnimation();
                    }
                    else
                    {
                        // 精确等待到下一帧时刻（Windows 上 timeBeginPeriod 后 Sleep 精度 1ms）
                        var waitMs = _nextFrameMs - (float)_animClock.ElapsedMilliseconds;
                        if (waitMs > 1.5f)
                            Thread.Sleep((int)MathF.Ceiling(waitMs - 0.5f));
                        else
                            Thread.Yield();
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
            Trace($"[FancyAnimaForLinux] Skia 渲染线程异常：{ex}");
            CompleteActiveTask();
            CompletePendingTask();
        }
        finally
        {
            _surface?.Dispose();
            _surface = null;
            // 正常退出（Dispose 打断动画）也要完成挂起任务，否则调用方 await 永久挂起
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
    //  动画（渲染线程）
    // ============================================================

    private bool BeginAnimation(Trigger t)
    {
        if (_target is null || t.PixelW <= 0 || t.PixelH <= 0)
            return false;

        // SKBitmap 与 WriteableBitmap 同尺寸（物理像素）
        if (_surface is null || _surface.Width != t.PixelW || _surface.Height != t.PixelH)
        {
            _surface?.Dispose();
            _surface = new SKBitmap(new SKImageInfo(
                t.PixelW, t.PixelH, SKColorType.Bgra8888, SKAlphaType.Premul));
        }

        _scale = t.Scale;
        _centerX = t.CenterX;
        _centerY = t.CenterY;
        _maxRadius = t.MaxRadius;
        _rippleColor = t.Color;
        _baseAlpha = RippleAnimation.GetBaseAlpha(t.Quality);
        _durationMs = RippleAnimation.DurationMs;
        _frameIntervalMs = 1000 / Math.Max(1, t.Fps);
        _nextFrameMs = 0;
        _firstFrameAfterShow = true;
        _frameCount = 0;
        _frameMsSum = 0f;
        _frameMsMax = 0f;

        // 提升系统时钟精度（1ms），保证 Sleep 精确、帧间隔均匀
        if (OperatingSystem.IsWindows())
            Win32Interop.EnableHighResTiming();

        _animClock.Restart();
        _animating = true;
        return true;
    }

    private void RenderFrame(float nowMs)
    {
        if (_surface is null || _target is null)
            return;

        _frameSw.Restart();

        // t ∈ [0,1]
        var t = Math.Clamp(nowMs / _durationMs, 0f, 1f);
        // 半径：由快到慢（ease-out cubic）
        var radius = RippleAnimation.GetRadius(t, _maxRadius);
        // 透明度：由快到慢淡出（ease-out quadratic）
        var alpha = RippleAnimation.GetAlpha(t, _baseAlpha);

        var cxPx = _centerX * _scale;
        var cyPx = _centerY * _scale;
        var radiusPx = radius * _scale;

        // ---- 脏矩形：当前圆外接矩形（物理像素；同心扩散，上一帧圆完全在其内部）----
        var bx0 = (int)Math.Clamp(cxPx - radiusPx, 0, _surface.Width);
        var by0 = (int)Math.Clamp(cyPx - radiusPx, 0, _surface.Height);
        var bx1 = (int)Math.Clamp(cxPx + radiusPx + 1f, 0, _surface.Width);
        var by1 = (int)Math.Clamp(cyPx + radiusPx + 1f, 0, _surface.Height);

        using var canvas = new SKCanvas(_surface);

        if (_firstFrameAfterShow)
        {
            // 窗口重新显示后第一帧：整幅清透明（清掉上一轮动画残留）
            _firstFrameAfterShow = false;
            canvas.Clear(SKColors.Transparent);
            // 全量拷贝（目标缓冲里可能还是上一轮内容）
            bx0 = 0; by0 = 0; bx1 = _surface.Width; by1 = _surface.Height;
        }
        else
        {
            // 关键：先清掉上一帧的圆（clip 限制下只清脏矩形），
            // 否则半透明圆逐帧 SRC_OVER 叠加 → 视觉上变成"多层圆"且永不淡出
            canvas.Save();
            canvas.ClipRect(new SKRect(bx0, by0, bx1, by1));
            canvas.Clear(SKColors.Transparent);
            canvas.Restore();
        }

        // ---- 单个实心圆（模仿官方特效）----
        using var paint = new SKPaint
        {
            Color = new SKColor(
                _rippleColor.R, _rippleColor.G, _rippleColor.B,
                (byte)Math.Clamp(alpha * 255f, 0, 255)),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
        };
        canvas.DrawCircle(cxPx, cyPx, radiusPx, paint);

        // ---- 拷贝到 WriteableBitmap（仅脏矩形）----
        if (bx1 > bx0 && by1 > by0)
            CopyRegion(bx0, by0, bx1, by1);

        var elapsed = (float)_frameSw.Elapsed.TotalMilliseconds;
        _frameCount++;
        _frameMsSum += elapsed;
        if (elapsed > _frameMsMax) _frameMsMax = elapsed;
    }

    /// <summary>把 SKBitmap 的 [x0,x1)×[y0,y1) 区域拷贝进 WriteableBitmap 并请求合成。</summary>
    private void CopyRegion(int x0, int y0, int x1, int y1)
    {
        if (_surface is null || _target is null)
            return;

        using var fb = _target.Lock();
        var dstBase = fb.Address;
        var dstRow = fb.RowBytes;
        var srcBase = _surface.GetPixels();
        var srcRow = _surface.RowBytes;
        var bytesPerRow = (x1 - x0) * 4;

        unsafe
        {
            for (var y = y0; y < y1; y++)
            {
                Buffer.MemoryCopy(
                    (byte*)srcBase + y * srcRow + x0 * 4,
                    (byte*)dstBase + y * dstRow + x0 * 4,
                    bytesPerRow, bytesPerRow);
            }
        }

        Dispatcher.UIThread.Post(() => _window?.InvalidateImage());
    }

    private void EndAnimation()
    {
        _animating = false;

        if (_frameCount > 0)
        {
            Trace($"[FancyAnimaForLinux] Skia 本次动画 {_frameCount} 帧，平均 {_frameMsSum / _frameCount:F1}ms/帧，最大 {_frameMsMax:F1}ms/帧");
        }

        // 还原系统时钟精度
        if (OperatingSystem.IsWindows())
            Win32Interop.DisableHighResTiming();

        Dispatcher.UIThread.Post(() =>
        {
            // 窗口池：隐藏复用（帧数据由下一轮第一帧全量清空）
            _window?.Hide();
            CompleteActiveTask();
        });
    }

    private readonly record struct Trigger(
        float CenterX,
        float CenterY,
        float MaxRadius,
        Color Color,
        int Fps,
        AnimationQuality Quality,
        float Scale,
        int PixelW,
        int PixelH);
}
