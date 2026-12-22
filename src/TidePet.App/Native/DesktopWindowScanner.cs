using System.Runtime.InteropServices;
using System.Text;
using TidePet.Geometry;
using TidePet.Simulation;

namespace TidePet.Native;

internal sealed record MonitorSnapshot(IntPtr Handle, PixelRect Bounds, PixelRect WorkArea, uint Dpi);

internal sealed record DesktopScanResult(
    DesktopContourResult Contour,
    IReadOnlyList<MonitorSnapshot> Monitors,
    IntPtr ForegroundHwnd,
    double ActiveScreenScale,
    bool IsFullscreenActive);

/// <summary>
/// 可见窗口扫描、幽灵窗过滤、全屏识别、显示器与 DPI（方案 §A3 / §A4 / §H1）。
/// 在后台线程调用，结果作为快照交付 UI 线程。
/// </summary>
internal sealed class DesktopWindowScanner
{
    private const int MinWidthPx = 80;

    private const int MinHeightPx = 50;

    private const int MinIntersectionPx = 30;

    private static readonly string[] ShellClassBlacklist =
    [
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    ];

    public DesktopScanResult Scan(IntPtr ownHwnd, double visibleHeightPx, string boundaryMode)
    {
        IReadOnlyList<MonitorSnapshot> monitors = EnumerateMonitors();
        uint ownPid = Win32Api.GetCurrentProcessId();
        List<TrackedWindow> windows = [];
        int order = 0;

        _ = Win32Api.EnumWindows(
            (IntPtr hwnd, IntPtr _) =>
            {
                order++;
                if (IsCandidate(hwnd, ownHwnd, ownPid, monitors, out PixelRect bounds))
                {
                    // EnumWindows 自上而下遍历：先出现者更靠前，故 ZOrder 取负计数。
                    windows.Add(new TrackedWindow
                    {
                        Hwnd = hwnd,
                        Bounds = bounds,
                        ZOrder = -order,
                    });
                }

                return true;
            },
            IntPtr.Zero);

        IntPtr foreground = Win32Api.GetForegroundWindow();
        bool fullscreen = IsFullscreenActive(foreground, monitors);

        IReadOnlyList<PixelRect> workAreas = [.. monitors.Select(m => m.WorkArea)];
        IReadOnlyList<TrackedWindow> usedWindows = windows;

        if (string.Equals(boundaryMode, "foreground", StringComparison.OrdinalIgnoreCase))
        {
            // foreground 模式：只看当前前台（焦点）窗口 + 屏幕工作区；
            // 取不到合法前台窗时退化为工作区四边（usedWindows 为空）。
            TrackedWindow? focused = windows.FirstOrDefault(w => w.Hwnd == foreground);
            usedWindows = focused is null ? [] : [focused];
        }

        double gapThreshold = InteractionRules.GapThresholdPx(visibleHeightPx);
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(workAreas, usedWindows, gapThreshold);
        MonitorSnapshot active = ResolveActiveMonitor(foreground, monitors);
        // 物理像素网格里的「逻辑像素 → 物理像素」倍率：PetHeightPx / 速度 / 阈值等逻辑单位都乘它。
        // 以 96 DPI 为 1.0 基准，使 200% 缩放屏上 160 DIP 的桌宠占 320 物理像素，与视觉尺寸一致。
        double scale = active.Dpi > 0 ? active.Dpi / 96.0 : 1.0;

        return new DesktopScanResult(contour, monitors, foreground, scale, fullscreen);
    }

    private static bool IsCandidate(
        IntPtr hwnd,
        IntPtr ownHwnd,
        uint ownPid,
        IReadOnlyList<MonitorSnapshot> monitors,
        out PixelRect bounds)
    {
        bounds = default;
        if (hwnd == IntPtr.Zero || hwnd == ownHwnd)
        {
            return false;
        }

        _ = Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == ownPid)
        {
            return false;
        }

        if (!Win32Api.IsWindowVisible(hwnd) || Win32Api.IsIconic(hwnd))
        {
            return false;
        }

        // cloaked：UWP 挂起窗口 / 其它虚拟桌面上的窗口。
        if (Win32Api.DwmGetWindowAttributeInt(hwnd, Win32Api.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        long exStyle = Win32Api.GetWindowLongPtrSafe(hwnd, Win32Api.GwlExStyle).ToInt64();
        if ((exStyle & Win32Api.WsExToolWindow) != 0 || (exStyle & Win32Api.WsExNoActivate) != 0)
        {
            // 工具窗与 NOACTIVATE 浮层（含本程序自身的透明覆盖层）不作为可爬宿主。
            return false;
        }

        string className = ReadClassName(hwnd);
        if (ShellClassBlacklist.Any(c => string.Equals(c, className, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        PixelRect rect;
        if (Win32Api.DwmGetWindowAttributeRect(
                hwnd,
                Win32Api.DwmwaExtendedFrameBounds,
                out Win32Api.Rect dwmRect,
                Marshal.SizeOf<Win32Api.Rect>()) == 0)
        {
            rect = new PixelRect(dwmRect.Left, dwmRect.Top, dwmRect.Right, dwmRect.Bottom);
        }
        else if (Win32Api.GetWindowRect(hwnd, out Win32Api.Rect windowRect))
        {
            rect = new PixelRect(windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom);
        }
        else
        {
            return false;
        }

        if (rect.Width < MinWidthPx || rect.Height < MinHeightPx)
        {
            return false;
        }

        bool intersectsWorkArea = monitors.Any(m =>
        {
            PixelRect overlap = rect.Intersect(m.WorkArea);
            return overlap.Width >= MinIntersectionPx && overlap.Height >= MinIntersectionPx;
        });
        if (!intersectsWorkArea)
        {
            return false;
        }

        bounds = rect;
        return true;
    }

    internal static bool IsFullscreenActive(IntPtr foreground, IReadOnlyList<MonitorSnapshot> monitors)
    {
        if (Win32Api.SHQueryUserNotificationState(out int state) == 0
            && (state == Win32Api.QunsRunningD3dFullScreen || state == Win32Api.QunsPresentationMode))
        {
            return true;
        }

        if (foreground == IntPtr.Zero || !Win32Api.GetWindowRect(foreground, out Win32Api.Rect rect))
        {
            return false;
        }

        PixelRect fg = new(rect.Left, rect.Top, rect.Right, rect.Bottom);
        MonitorSnapshot? monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(fg.Left + 1, fg.Top + 1));
        if (monitor is null)
        {
            return false;
        }

        // 必须覆盖整屏，且无标准标题框；普通最大化窗口带标题框，不触发。
        if (fg.Left > monitor.Bounds.Left || fg.Top > monitor.Bounds.Top
            || fg.Right < monitor.Bounds.Right || fg.Bottom < monitor.Bounds.Bottom)
        {
            return false;
        }

        long style = Win32Api.GetWindowLongPtrSafe(foreground, Win32Api.GwlStyle).ToInt64();
        return (style & 0x00C00000) == 0;
    }

    internal static MonitorSnapshot ResolveActiveMonitor(IntPtr foreground, IReadOnlyList<MonitorSnapshot> monitors)
    {
        if (monitors.Count == 0)
        {
            return new MonitorSnapshot(IntPtr.Zero, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), 96);
        }

        if (foreground != IntPtr.Zero)
        {
            IntPtr handle = Win32Api.MonitorFromWindow(foreground, Win32Api.MonitorDefaultToNearest);
            MonitorSnapshot? match = monitors.FirstOrDefault(m => m.Handle == handle);
            if (match is not null)
            {
                return match;
            }
        }

        return monitors[0];
    }

    internal static IReadOnlyList<MonitorSnapshot> EnumerateMonitors()
    {
        List<MonitorSnapshot> result = [];

        _ = Win32Api.EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr monitor, IntPtr hdc, ref Win32Api.Rect rect, IntPtr data) =>
            {
                Win32Api.MonitorInfo info = default;
                info.CbSize = Marshal.SizeOf<Win32Api.MonitorInfo>();
                if (Win32Api.GetMonitorInfo(monitor, ref info))
                {
                    uint dpi = 96;
                    if (Win32Api.GetDpiForMonitor(monitor, Win32Api.MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                    {
                        dpi = dpiX;
                    }

                    result.Add(new MonitorSnapshot(
                        monitor,
                        new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom),
                        new PixelRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom),
                        dpi));
                }

                return true;
            },
            IntPtr.Zero);

        return result;
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        StringBuilder builder = new(256);
        _ = Win32Api.GetClassName(hwnd, builder, builder.Capacity);
        return builder.ToString();
    }
}
