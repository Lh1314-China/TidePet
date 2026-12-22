namespace TidePet.Simulation;

/// <summary>宠物状态（方案 §4.2）。</summary>
public enum PetState
{
    Intro,
    Crawl,
    Drag,
    Fall,
    Dizzy,
    Dance,
    Call,
    Toast,
    Result,
    Outro,
}

/// <summary>每帧渲染快照（方案 §4.2）。</summary>
public readonly record struct PetRenderSnapshot
{
    /// <summary>显式无参构造：让字段初始化器（ActiveClipId 默认空串）生效。</summary>
    public PetRenderSnapshot()
    {
    }

    public double AnchorX { get; init; }

    public double AnchorY { get; init; }

    public double RenderWidth { get; init; }

    public double RenderHeight { get; init; }

    public double BottomCropRatio { get; init; }

    public double Brightness { get; init; }

    public double Opacity { get; init; }

    public double RotationDeg { get; init; }

    public bool FlipHorizontal { get; init; }

    public double SquashX { get; init; }

    public double SquashY { get; init; }

    public bool CornerMask { get; init; }

    public string ActiveClipId { get; init; } = string.Empty;

    public int FrameIndex { get; init; }

    public PetState State { get; init; }

    public double DizzyPhaseRad { get; init; }

    public double DizzyIntensity { get; init; }

    public bool Visible { get; init; }
}

/// <summary>交互与物理常量（方案 §C1 / §D1 / §D2 / §B1）。</summary>
public static class InteractionRules
{
    public const double DragStartDistancePx = 6;

    public const double CallDragStartDistancePx = 10;

    public const double SlingVelocityThresholdPxPerSec = 300;

    public const double SlingVxMaxPxPerSec = 2400;

    public const double SlingVyUpMaxPxPerSec = 2000;

    public const double SlingVyDownMaxPxPerSec = 1400;

    public const double GravityPxPerSec2 = 2600;

    public const double DizzyDurationSec = 1.65;

    public const double SquashPeakX = 1.25;

    public const double SquashPeakY = 0.78;

    public const double SquashRecoverSec = 0.28;

    public const double CallTimeoutSec = 55;

    public const double GapThresholdMinPx = 16;

    public const double GapThresholdFactor = 0.9;

    public const double VelocitySampleWindowMs = 70;

    public const int ShakeReversalCount = 3;

    public const double ShakeWindowMs = 300;

    public const double DropCooldownMs = 450;

    public const double CornerTuckDistancePx = 6;

    public const double MaxTickSeconds = 0.1;

    public static double SnapRadiusPx(double visibleHeightPx) => Math.Max(52d, visibleHeightPx * 0.85);

    public static double GapThresholdPx(double visibleHeightPx) => Math.Max(GapThresholdMinPx, visibleHeightPx * GapThresholdFactor);
}

/// <summary>一帧的环境输入（由 UI 线程从后台扫描/音频快照组装）。</summary>
public sealed class PetEnvironment
{
    public Geometry.DesktopContourResult Contour { get; init; } = Geometry.DesktopContourResult.Empty;

    public Settings.AppSettings Settings { get; init; } = new();

    /// <summary>当前所在显示器的 DPI 缩放（相对主屏）。</summary>
    public double ActiveScreenScale { get; init; } = 1.0;

    public bool MusicActive { get; init; }

    public Audio.Playback.BeatSnapshot? Beat { get; init; }

    public bool IsPaused { get; init; }

    public bool IsHidden { get; init; }

    /// <summary>窗口位移跟随 / 猛晃检测结果（方案 §D2 / §D3）；null 表示本帧未提供窗口跟踪数据。</summary>
    public WindowMotionSnapshot? Motion { get; init; }

    public DateTime LocalNow { get; init; } = DateTime.Now;
}
