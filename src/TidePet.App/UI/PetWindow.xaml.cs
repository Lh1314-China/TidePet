using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TidePet.Content;
using TidePet.Geometry;
using TidePet.Native;
using TidePet.Simulation;

namespace TidePet.UI;

/// <summary>
/// 透明置顶无焦点分层窗 + VSync 渲染循环（方案 §A1 / §A2）。
/// 每帧只移动固定尺寸方形包围盒；分层窗尺寸只增不频改（+48px 余量、220ms 后收缩）。
/// </summary>
public partial class PetWindow : Window
{
    private const double BoundsMarginPx = 48d;

    private const double ShrinkDelayMs = 220d;

    private readonly App _app;

    private readonly PetController _controller;

    private readonly DesktopWindowScanner _scanner = new();

    private readonly WindowMotionTracker _motionTracker = new();

    private readonly ClipImageCache _clipCache = new();

    private readonly DispatcherTimer _scanTimer;

    private readonly DispatcherTimer _shrinkTimer;

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private DesktopScanResult _scan = new(DesktopContourResult.Empty, [], IntPtr.Zero, 1.0, false);

    private WindowMotionSnapshot? _motion;

    private double _lastFrameSeconds;

    // 物理像素尺寸；DIP 换算只在窗口内绘制层（PetCanvas）按 DPI 还原。
    private double _desiredWidth = 340d;

    private double _desiredHeight = 440d;

    private double _windowWidthPx;

    private double _windowHeightPx;

    private IntPtr _hwnd;

    private bool _scanInFlight;

    // 鼠标事件走 Win32 子类化（WndProc Hook）而非 WPF 的 MouseLeftButtonDown/Move/Up：
    // 本窗口是 WS_EX_NOACTIVATE 的无焦点分层窗，WPF 输入系统不把鼠标消息派发给未激活窗口（真机实测点击完全收不到），
    // 且窗口很小，拖拽一动就出界，必须自己 SetCapture 才能持续拿到 WM_MOUSEMOVE。
    private bool _leftDown;
    private bool _pollPrevLeftDown;
    private bool _pollPrevRightDown;
    private bool _rightPressOnBody;
    private bool _menuOpen;

    // 最近一帧角色本体（旋转/压扁后的包围盒）在屏幕物理像素里的位置。
    // 命中测试直接用它，而不是“窗口矩形内缩 margin”：窗口被 WorkArea 夹紧后，
    // 底部/左右透明余量会被裁掉，再按固定 margin 内缩会把靠近边缘的身体误判成穿透。
    private double _bodyLeft;
    private double _bodyTop;
    private double _bodyRight;
    private double _bodyBottom;
    private bool _hasBodyBounds;

    private HwndSource? _source;

    private string? _surfaceClipId;

    private ImageSource? _surfaceSource;

    private TrayManager? _tray;

    private LiveCaptureWindow? _liveWindow;

    private bool _exitRequested;

    public PetWindow(App app)
    {
        InitializeComponent();

        _app = app;
        _controller = new PetController(app.Pack, startAtBottom: true);

        _scanTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(55),
            DispatcherPriority.Background,
            OnScanTick,
            Dispatcher);
        _shrinkTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(ShrinkDelayMs),
            DispatcherPriority.Background,
            OnShrinkTick,
            Dispatcher);
        _shrinkTimer.Stop();

        SourceInitialized += OnSourceInitialized;
        CompositionTarget.Rendering += OnRendering;
        Closed += OnClosed;
    }

    internal void ApplyPack(CharacterPack pack)
    {
        _controller.ApplyPack(pack);
        _liveWindow?.ApplyPack(pack);
    }

    /// <summary>托盘 / 右键菜单命令：本窗口能自行处理的就地执行，其余转发给 <see cref="App"/>。</summary>
    internal void HandleCommand(TrayManager.TrayCommand command)
    {
        switch (command)
        {
            case TrayManager.TrayCommand.Interact:
                _controller.InteractFromMenu();
                return;
            case TrayManager.TrayCommand.TurnAround:
                _controller.TurnAround();
                return;
            case TrayManager.TrayCommand.RandomRelocate:
                _controller.RandomRelocate();
                return;
            case TrayManager.TrayCommand.ToggleClickThrough:
                _app.Settings.ClickThrough = !_app.Settings.ClickThrough;
                ApplyExtendedStyle();
                _app.ApplySettingsChanged();
                return;
            default:
                CommandRequested?.Invoke(command);
                return;
        }
    }

    /// <summary>设置变更后重新应用窗口样式（穿透 / 置顶 / 托盘提示）。</summary>
    internal void ApplyCurrentSettings()
    {
        ApplyExtendedStyle();
        Topmost = _app.Settings.AlwaysOnTop;
        SyncLiveWindow();
        _tray?.UpdateTooltip($"潮宠 TidePet · {_controller.State}");
    }

    /// <summary>按设置创建 / 销毁直播镜像窗（方案 §I1：关闭即销毁，零开销）。</summary>
    private void SyncLiveWindow()
    {
        bool wanted = _app.Settings.LiveMirrorEnabled;
        if (wanted)
        {
            if (_liveWindow is null)
            {
                LiveCaptureWindow window = new();
                window.ApplyPack(_controller.Pack);
                window.Show();
                _liveWindow = window;
            }
        }
        else if (_liveWindow is not null)
        {
            _liveWindow.Close();
            _liveWindow = null;
        }
    }

    /// <summary>请求退出：先播 Outro，播完由渲染循环回调 App 完成关闭。</summary>
    internal void RequestExitRitual()
    {
        _exitRequested = true;
        _controller.RequestExit();
    }

    /// <summary>
    /// 右键必须等按键抬起后再弹菜单：按住未松时就 TrackPopupMenu，会被同一次按键的抬起消息立刻关掉，表现为菜单一闪而过。
    /// </summary>
    private void ShowContextMenuSafe()
    {
        if (_tray is null || _menuOpen || _leftDown)
        {
            return;
        }

        // 右键有两条触发路径（WndProc 的 WM_RBUTTONUP + 每帧 PollPointer 的释放沿）。
        // 打开前把轮询状态记成“已消费”，否则菜单关闭后的第一帧会把同一只右键再判一次，
        // 表现为菜单刚点完又弹一次 / 一闪一闪不好点。
        _rightPressOnBody = false;
        _pollPrevRightDown = true;
        _menuOpen = true;
        // 不要在当前鼠标消息/渲染回调里直接开模态窗；等这一帧消息处理完再弹出独立 WPF 菜单窗。
        // 菜单打开期间 OnRendering 会直接返回，宠物冻结，不会每帧 SetWindowPos 把菜单压到下面。
        _ = Dispatcher.BeginInvoke(new Action(OpenContextMenu), DispatcherPriority.Normal);
    }

    private void OpenContextMenu()
    {
        TrayManager.TrayCommand command = TrayManager.TrayCommand.None;
        try
        {
            PetMenuWindow menu = new(_app.Settings.ClickThrough);
            _ = menu.ShowDialog();
            command = menu.Command;
        }
        catch (Exception error)
        {
            LogMenuError(error);
        }
        finally
        {
            _menuOpen = false;
            _rightPressOnBody = false;
            _pollPrevRightDown = true;
            // 用于点菜单/点外部关闭的那次左键可能仍按着，同步掉按下沿，避免下一帧误判成新拖拽。
            _pollPrevLeftDown = (Win32Api.GetAsyncKeyState(0x01) & 0x8000) != 0;
            _lastFrameSeconds = _clock.Elapsed.TotalSeconds;
        }

        if (command != TrayManager.TrayCommand.None)
        {
            try
            {
                HandleCommand(command);
            }
            catch (Exception error)
            {
                LogMenuError(error);
            }
        }
    }

    private static void LogMenuError(Exception error)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TidePet");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "menu-error.log"), $"{DateTime.Now:o} {error}\n");
        }
        catch (Exception)
        {
            // 日志失败不能影响桌宠主循环。
        }
    }

    /// <summary>光标是否落在角色本体区域（窗口矩形内缩一个余量；旋转/压扁后的本体总在这个范围内）。</summary>
    private bool IsPointOnBody()
    {
        return TryGetCursor(out double x, out double y) && IsCursorOnBody(x, y);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseMove = 0x0200;
        const int WmLButtonDown = 0x0201;
        const int WmLButtonUp = 0x0202;
        const int WmRButtonUp = 0x0205;
        const int WmTrayCallback = TrayManager.TrayCallbackMessage;
        const int WmNcHitTest = 0x0084;
        const int WmCaptureChanged = 0x0215;

        // 菜单窗口打开期间，宠物窗冻结，也不允许重新进入拖拽状态机；
        // 否则在菜单上/宠物上按住左键会 SetCapture，关闭菜单后宠物位置跳变。
        if (_menuOpen && (msg == WmLButtonDown || msg == WmMouseMove || msg == WmLButtonUp || msg == WmCaptureChanged))
        {
            handled = true;
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WmNcHitTest:
                // 自己接管命中测试：WPF 对 AllowsTransparency 分层窗的默认命中结果会让真实鼠标点击在这类
                // WS_EX_NOACTIVATE 置顶窗上落不到本窗口（真机实测只收到 WM_NCHITTEST，收不到 WM_LBUTTONDOWN）。
                // 规则保持方案 §A1：身体所在的内缩区域返回 HTCLIENT（可点/可拖），四周透明余量返回 HTTRANSPARENT（穿透）。
                handled = true;
                return (IntPtr)(IsPointOnBody() ? 1 : -1);
            case WmLButtonDown:
                if (TryGetCursor(out double downX, out double downY))
                {
                    BeginPointer(downX, downY);
                    _ = Win32Api.SetCapture(hwnd);
                }

                handled = true;
                break;
            case WmMouseMove:
                if (_leftDown && TryGetCursor(out double moveX, out double moveY))
                {
                    _controller.PointerMove(moveX, moveY, _clock.Elapsed.TotalMilliseconds);
                }

                break;
            case WmLButtonUp:
                if (_leftDown && TryGetCursor(out double upX, out double upY))
                {
                    EndPointer(upX, upY);
                    _ = Win32Api.ReleaseCapture();
                }

                handled = true;
                break;
            case WmRButtonUp:
                if (IsPointOnBody())
                {
                    ShowContextMenuSafe();
                }

                handled = true;
                break;
            case WmTrayCallback:
                // 托盘图标回调（Shell_NotifyIcon）与窗口自身的右键抬起是两条不同消息：
                // 光标在托盘上不在角色本体里，不能走 IsPointOnBody 判断，否则托盘菜单会失效。
                if (((int)lParam.ToInt64() & 0xFFFF) == WmRButtonUp)
                {
                    ShowContextMenuSafe();
                }

                handled = true;
                break;
            case WmCaptureChanged:
                if (_leftDown && TryGetCursor(out double lostX, out double lostY))
                {
                    EndPointer(lostX, lostY);
                }

                break;
        }

        return IntPtr.Zero;
    }

    private void BeginPointer(double x, double y)
    {
        if (_leftDown)
        {
            return;
        }

        _leftDown = true;
        _controller.PointerDown(x, y);
    }

    private void EndPointer(double x, double y)
    {
        if (!_leftDown)
        {
            return;
        }

        _leftDown = false;
        _controller.PointerUp(x, y, _clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// 每帧轮询鼠标按键与光标位置驱动交互（拖拽/甩出/右键菜单）。
    /// 原因：WS_EX_NOACTIVATE + AllowsTransparency 分层窗在真机上收不到 WM_LBUTTONDOWN（合成点击与真实鼠标一致），
    /// 改由轮询 GetAsyncKeyState/GetCursorPos 兜底，与 WndProc 路径共用 _leftDown 状态，谁先到谁生效。
    /// </summary>
    private void PollPointer()
    {
        if (_app.Settings.ClickThrough || _hwnd == IntPtr.Zero)
        {
            _pollPrevLeftDown = false;
            _pollPrevRightDown = false;
            return;
        }

        bool leftDown = (Win32Api.GetAsyncKeyState(0x01) & 0x8000) != 0;
        bool rightDown = (Win32Api.GetAsyncKeyState(0x02) & 0x8000) != 0;
        if (!TryGetCursor(out double cx, out double cy))
        {
            return;
        }

        if (leftDown && !_pollPrevLeftDown && !_leftDown && IsCursorOnBody(cx, cy))
        {
            BeginPointer(cx, cy);
        }

        if (leftDown && _leftDown)
        {
            _controller.PointerMove(cx, cy, _clock.Elapsed.TotalMilliseconds);
        }

        if (!leftDown && _leftDown)
        {
            EndPointer(cx, cy);
        }

        if (_menuOpen)
        {
            // 菜单模态循环期间不再触发其它指针逻辑，等菜单关闭后再恢复。
            _pollPrevLeftDown = leftDown;
            _pollPrevRightDown = rightDown;
            return;
        }

        if (rightDown && !_pollPrevRightDown)
        {
            _rightPressOnBody = IsCursorOnBody(cx, cy);
        }
        else if (!rightDown && _pollPrevRightDown && _rightPressOnBody)
        {
            _rightPressOnBody = false;
            ShowContextMenuSafe();
            _pollPrevLeftDown = leftDown;
            _pollPrevRightDown = rightDown;
            return;
        }
        else if (!rightDown)
        {
            _rightPressOnBody = false;
        }

        _pollPrevLeftDown = leftDown;
        _pollPrevRightDown = rightDown;
    }

    private bool IsCursorOnBody(double x, double y)
    {
        if (!_hasBodyBounds)
        {
            return false;
        }

        if (!Win32Api.GetWindowRect(_hwnd, out Win32Api.Rect rect))
        {
            return false;
        }

        // 只认窗口内可见的本体部分：窗口在虚拟桌面边缘被夹紧时，超出的包围盒不能触发全局轮询。
        double left = Math.Max(_bodyLeft, rect.Left);
        double right = Math.Min(_bodyRight, rect.Right);
        double top = Math.Max(_bodyTop, rect.Top);
        double bottom = Math.Min(_bodyBottom, rect.Bottom);
        return x >= left && x <= right && y >= top && y <= bottom;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        ApplyExtendedStyle();
        _tray = new TrayManager(_hwnd);
        _tray.Attach("潮宠 TidePet");
        _lastFrameSeconds = _clock.Elapsed.TotalSeconds;
        _scanTimer.Start();
    }

    private void ApplyExtendedStyle()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        long value = Win32Api.GetWindowLongPtrSafe(_hwnd, Win32Api.GwlExStyle).ToInt64();
        value |= Win32Api.WsExToolWindow | Win32Api.WsExNoActivate;
        if (_app.Settings.ClickThrough)
        {
            value |= Win32Api.WsExTransparent;
        }
        else
        {
            value &= ~(long)Win32Api.WsExTransparent;
        }

        Win32Api.SetWindowLongPtrSafe(_hwnd, Win32Api.GwlExStyle, new IntPtr(value));
    }

    private void OnScanTick(object? sender, EventArgs e)
    {
        if (_scanInFlight || _hwnd == IntPtr.Zero)
        {
            return;
        }

        _scanInFlight = true;
        // 身高阈值同样换算到物理像素，与扫描器的物理像素网格一致。
        double visibleHeight = _app.Settings.PetHeightPx * _scan.ActiveScreenScale;
        string boundaryMode = _app.Settings.BoundaryMode;
        IntPtr ownHwnd = _hwnd;

        _ = Task.Run(() =>
        {
            DesktopScanResult? result = null;
            try
            {
                result = _scanner.Scan(ownHwnd, visibleHeight, boundaryMode);
            }
            catch (Exception)
            {
                // Win32 扫描失败不崩主循环：保留上一次结果。
            }

            Dispatcher.BeginInvoke(() =>
            {
                double motionNowMs = _clock.Elapsed.TotalMilliseconds;
                if (result is not null)
                {
                    _scan = result;
                    // 每次扫描结果到达时推进一帧窗口运动跟踪（位移跟随 / 猛晃检测）。
                    _motion = _motionTracker.Advance(result.Contour.Windows, motionNowMs);
                }

                _scanInFlight = false;
            });
        });
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastFrameSeconds;
        if (dt <= 0d)
        {
            return;
        }

        _lastFrameSeconds = now;

        if (_menuOpen)
        {
            return;
        }

        PollPointer();
        _controller.Tick(dt, BuildEnvironment());

        PetRenderSnapshot snapshot = _controller.Snapshot;
        UpdateSurface(snapshot);
        UpdateWindow(snapshot);
        _liveWindow?.UpdateSnapshot(snapshot);

        if (_exitRequested && _controller.ExitCompleted)
        {
            _app.CompleteShutdown();
            return;
        }

        if (snapshot.Visible)
        {
            if (!IsVisible)
            {
                Show();
            }
        }
        else if (IsVisible)
        {
            Hide();
        }

        _clipCache.EvictIdle(snapshot.ActiveClipId);
    }

    private PetEnvironment BuildEnvironment() => new()
    {
        Contour = _scan.Contour,
        Settings = _app.Settings,
        ActiveScreenScale = _scan.ActiveScreenScale,
        Motion = _motion,
        MusicActive = _app.IsMusicActive,
        Beat = _app.CurrentBeat,
        IsPaused = _app.IsPaused,
        IsHidden = _app.IsHidden || (_app.Settings.HideOnFullscreen && _scan.IsFullscreenActive),
        LocalNow = DateTime.Now,
    };

    private void UpdateSurface(PetRenderSnapshot snapshot)
    {
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        PetSurface.DipPerPixel = dpiScale > 0d ? 1d / dpiScale : 1d;
        ClipVisual? visual = _clipCache.Resolve(_controller.Pack, snapshot.ActiveClipId);
        // 只有素材或当前 clip 真正变化时才重设帧源，避免每帧清掉 PetCanvas 的帧画刷缓存。
        if (_surfaceClipId != snapshot.ActiveClipId || !ReferenceEquals(_surfaceSource, visual?.Source))
        {
            _surfaceClipId = snapshot.ActiveClipId;
            _surfaceSource = visual?.Source;
            PetSurface.SetFrame(
                visual?.Source,
                visual?.FrameWidth ?? 0,
                visual?.FrameHeight ?? 0,
                visual?.FrameCount ?? 0,
                visual is null);
        }

        PetSurface.UpdateSnapshot(snapshot);
    }

    private void UpdateWindow(PetRenderSnapshot snapshot)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        // 全部在「物理像素」里计算：snapshot 的锚点 / 宽高是物理像素网格坐标；
        // WPF 的 Width/Height/Left/Top 是 DIP，直接喂给 SetWindowPos 会在高 DPI 屏上缩成一半，所以这里不混用。
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (dpiScale <= 0d)
        {
            dpiScale = 1d;
        }

        double dipPerPixel = 1d / dpiScale;
        double marginPx = BoundsMarginPx * dpiScale;
        double minPx = 64d * dpiScale;

        // 以锚点为原点，先算「压扁 + 旋转」后的角色本体包围盒（物理像素）。
        // 竖直墙/天花板爬行时角色会旋转 90°/180°，若窗口仍按「底边中心 = 锚点」贴屏幕边缘，
        // 旋转出来的身体会有一大半悬出屏幕（甚至整只消失）。改为按旋转后包围盒定位窗口，
        //再把锚点在窗口内的实际位置交给 PetCanvas 作为旋转/缩放中心。
        double bodyW = Math.Max(1d, snapshot.RenderWidth * Math.Max(0.1d, snapshot.SquashX));
        double bodyH = Math.Max(1d, snapshot.RenderHeight * Math.Max(0.1d, snapshot.SquashY));
        double rad = snapshot.RotationDeg * Math.PI / 180d;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double minX = double.MaxValue;
        double maxX = double.MinValue;
        double minY = double.MaxValue;
        double maxY = double.MinValue;
        Span<(double X, double Y)> corners =
        [
            (-bodyW / 2d, 0d),
            (bodyW / 2d, 0d),
            (bodyW / 2d, -bodyH),
            (-bodyW / 2d, -bodyH),
        ];
        foreach ((double cx, double cy) in corners)
        {
            double rx = (cx * cos) - (cy * sin);
            double ry = (cx * sin) + (cy * cos);
            minX = Math.Min(minX, rx);
            maxX = Math.Max(maxX, rx);
            minY = Math.Min(minY, ry);
            maxY = Math.Max(maxY, ry);
        }

        double wantedWidth = Math.Max(minPx, (maxX - minX) + (marginPx * 2d));
        double wantedHeight = Math.Max(minPx, (maxY - minY) + (marginPx * 2d));

        if (wantedWidth > _windowWidthPx + 1d || wantedHeight > _windowHeightPx + 1d)
        {
            // 只增：避免分层窗尺寸频繁重分配造成闪烁。
            _windowWidthPx = Math.Max(_windowWidthPx, wantedWidth);
            _windowHeightPx = Math.Max(_windowHeightPx, wantedHeight);
        }

        _desiredWidth = wantedWidth;
        _desiredHeight = wantedHeight;
        _shrinkTimer.Stop();
        _shrinkTimer.Start();

        int widthPx = Math.Max(1, (int)Math.Round(_windowWidthPx));
        int heightPx = Math.Max(1, (int)Math.Round(_windowHeightPx));
        int x = (int)Math.Round(snapshot.AnchorX + minX - marginPx);
        int y = (int)Math.Round(snapshot.AnchorY + minY - marginPx);

        // 窗口带透明余量；贴底边时窗口矩形的底边会比角色本体多出 marginPx。
        // 只夹紧“窗口矩形”（不挪锚点）：PetCanvas 用 AnchorDip 反向补偿，角色本体的屏幕坐标不变。
        // 夹紧范围取所有显示器 Bounds 的并集（虚拟桌面）：不能用单显示器 WorkArea——
        // 角色会跨两块屏的接缝爬行，夹到单屏会裁掉另一半身体；夹到 WorkArea 还会裁掉拖到任务栏的腿。
        PixelRect clampArea = default;
        bool hasClampArea = false;
        foreach (MonitorSnapshot monitor in _scan.Monitors)
        {
            if (monitor.Bounds.Width <= 0 || monitor.Bounds.Height <= 0)
            {
                continue;
            }

            clampArea = hasClampArea ? clampArea.Union(monitor.Bounds) : monitor.Bounds;
            hasClampArea = true;
        }

        if (hasClampArea)
        {
            int clampMaxX = Math.Max(clampArea.Left, clampArea.Right - widthPx);
            int clampMaxY = Math.Max(clampArea.Top, clampArea.Bottom - heightPx);
            x = Math.Clamp(x, clampArea.Left, clampMaxX);
            y = Math.Clamp(y, clampArea.Top, clampMaxY);
        }

        PetSurface.AnchorDipX = (snapshot.AnchorX - x) * dipPerPixel;
        PetSurface.AnchorDipY = (snapshot.AnchorY - y) * dipPerPixel;

        _bodyLeft = snapshot.AnchorX + minX;
        _bodyRight = snapshot.AnchorX + maxX;
        _bodyTop = snapshot.AnchorY + minY;
        _bodyBottom = snapshot.AnchorY + maxY;
        _hasBodyBounds = true;

        _ = Win32Api.SetWindowPos(
            _hwnd,
            Win32Api.HwndTopmost,
            x,
            y,
            widthPx,
            heightPx,
            // 不带 SWP_NOZORDER：每一帧都把窗口提到「置顶带」的最上层，
            // 否则后启动的置顶窗口（如工作台/弹窗）会把它压在下面看不见；NOACTIVATE 保证不抢焦点。
            Win32Api.SwpNoActivate | Win32Api.SwpNoOwnerZOrder);
    }

    private void OnShrinkTick(object? sender, EventArgs e)
    {
        _shrinkTimer.Stop();
        if (_windowWidthPx > _desiredWidth + 8d)
        {
            _windowWidthPx = Math.Max(64d, _desiredWidth);
        }

        if (_windowHeightPx > _desiredHeight + 8d)
        {
            _windowHeightPx = Math.Max(64d, _desiredHeight);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnRendering;
        _source?.RemoveHook(WndProc);
        _source = null;
        _scanTimer.Stop();
        _shrinkTimer.Stop();
        _tray?.Dispose();
        _tray = null;
        _liveWindow?.Close();
        _liveWindow = null;
    }

    /// <summary>用 Win32 GetCursorPos 取物理像素坐标，与轮廓网格同坐标系（跨 DPI 屏也一致）。</summary>
    internal event Action<TrayManager.TrayCommand>? CommandRequested;

    private static bool TryGetCursor(out double x, out double y)
    {
        if (Win32Api.GetCursorPos(out Win32Api.Point point))
        {
            x = point.X;
            y = point.Y;
            return true;
        }

        x = 0d;
        y = 0d;
        return false;
    }
}
