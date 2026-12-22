using TidePet.Geometry;

namespace TidePet.Simulation;

/// <summary>某个窗口相对上一帧的几何差量。</summary>
public readonly record struct WindowMotionDelta(IntPtr Hwnd, int DeltaX, int DeltaY, bool Resized);

/// <summary>一帧窗口运动快照（由 UI 线程注入 <see cref="PetEnvironment"/>）。</summary>
public sealed class WindowMotionSnapshot
{
    /// <summary>空快照：无窗口、无差量。</summary>
    public static WindowMotionSnapshot Empty { get; } = new();

    /// <summary>本帧可见窗口矩形（键为窗口句柄）。</summary>
    public IReadOnlyDictionary<IntPtr, PixelRect> VisibleWindows { get; init; } =
        new Dictionary<IntPtr, PixelRect>();

    /// <summary>本帧相对上一帧发生位移/缩放的窗口差量。</summary>
    public IReadOnlyDictionary<IntPtr, WindowMotionDelta> Deltas { get; init; } =
        new Dictionary<IntPtr, WindowMotionDelta>();

    /// <summary>本帧判定为"猛晃"的窗口（300ms 内位移方向反转 ≥3 次）。</summary>
    public IReadOnlyList<IntPtr> ShakenWindows { get; init; } = [];

    public bool IsVisible(IntPtr hwnd) => VisibleWindows.ContainsKey(hwnd);

    public bool TryGetDelta(IntPtr hwnd, out WindowMotionDelta delta) => Deltas.TryGetValue(hwnd, out delta);

    public bool IsShaken(IntPtr hwnd)
    {
        for (int i = 0; i < ShakenWindows.Count; i++)
        {
            if (ShakenWindows[i] == hwnd)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 窗口位移跟随 + 猛晃检测（方案 §D2 / §D3）。纯逻辑：只接受窗口矩形列表，不触碰 Win32。
/// </summary>
public sealed class WindowMotionTracker
{
    /// <summary>猛晃判定时间窗（毫秒，取值与 <see cref="InteractionRules"/> 保持一致）。</summary>
    public static int ShakeWindowMs => (int)InteractionRules.ShakeWindowMs;

    /// <summary>时间窗内需要的位移方向反转次数。</summary>
    public static int ShakeMinReversals => InteractionRules.ShakeReversalCount;

    /// <summary>小于该像素数的位移视为噪声，不计入猛晃判定。</summary>
    public const int ShakeMinMovePx = 3;

    private readonly Dictionary<IntPtr, PixelRect> _previousBounds = [];

    private readonly Dictionary<IntPtr, List<(double TimeMs, int Sign)>> _moveHistory = [];

    /// <summary>用本帧窗口列表推进一帧，返回运动快照（差量相对上一次调用）。</summary>
    public WindowMotionSnapshot Advance(IReadOnlyList<TrackedWindow> windows, double nowMs)
    {
        ArgumentNullException.ThrowIfNull(windows);

        Dictionary<IntPtr, PixelRect> visible = new(windows.Count);
        Dictionary<IntPtr, WindowMotionDelta> deltas = [];
        List<IntPtr> shaken = [];

        for (int i = 0; i < windows.Count; i++)
        {
            TrackedWindow window = windows[i];
            PixelRect bounds = window.Bounds;
            visible[window.Hwnd] = bounds;

            if (!_previousBounds.TryGetValue(window.Hwnd, out PixelRect previous))
            {
                continue;
            }

            int dx = bounds.Left - previous.Left;
            int dy = bounds.Top - previous.Top;
            bool resized = bounds.Width != previous.Width || bounds.Height != previous.Height;
            if (dx != 0 || dy != 0 || resized)
            {
                deltas[window.Hwnd] = new WindowMotionDelta(window.Hwnd, dx, dy, resized);
            }

            if ((dx != 0 || dy != 0) && RecordShake(window.Hwnd, dx, dy, nowMs))
            {
                shaken.Add(window.Hwnd);
            }
        }

        // 本帧未再出现的窗口：清掉历史，下次出现视为"新窗口"（不产生跳变差量）。
        List<IntPtr> stale = [];
        foreach (IntPtr hwnd in _previousBounds.Keys)
        {
            if (!visible.ContainsKey(hwnd))
            {
                stale.Add(hwnd);
            }
        }

        for (int i = 0; i < stale.Count; i++)
        {
            _previousBounds.Remove(stale[i]);
            _moveHistory.Remove(stale[i]);
        }

        foreach (KeyValuePair<IntPtr, PixelRect> pair in visible)
        {
            _previousBounds[pair.Key] = pair.Value;
        }

        return new WindowMotionSnapshot
        {
            VisibleWindows = visible,
            Deltas = deltas,
            ShakenWindows = shaken,
        };
    }

    private bool RecordShake(IntPtr hwnd, int dx, int dy, double nowMs)
    {
        int magnitude = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (magnitude < ShakeMinMovePx)
        {
            return false;
        }

        int sign = Math.Abs(dx) >= Math.Abs(dy) ? Math.Sign(dx) : Math.Sign(dy);
        if (sign == 0)
        {
            return false;
        }

        if (!_moveHistory.TryGetValue(hwnd, out List<(double TimeMs, int Sign)>? history))
        {
            history = [];
            _moveHistory[hwnd] = history;
        }

        history!.Add((nowMs, sign));
        while (history.Count > 0 && nowMs - history[0].TimeMs > ShakeWindowMs)
        {
            history.RemoveAt(0);
        }

        int reversals = 0;
        for (int i = 1; i < history.Count; i++)
        {
            if (history[i].Sign != history[i - 1].Sign)
            {
                reversals++;
            }
        }

        return reversals >= ShakeMinReversals;
    }
}
