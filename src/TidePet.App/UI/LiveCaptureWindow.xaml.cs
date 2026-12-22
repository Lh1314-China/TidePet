using System.Windows;
using System.Windows.Input;
using TidePet.Content;
using TidePet.Simulation;

namespace TidePet.UI;

/// <summary>
/// 透明直播镜像窗（方案 §I1）：仅渲染宠物快照，不响应宠物交互；
/// 供 OBS / 直播姬以 Windows Graphics Capture 采集。关闭即销毁，零开销。
/// </summary>
public partial class LiveCaptureWindow : Window
{
    private readonly ClipImageCache _clipCache = new();

    private CharacterPack? _pack;

    private PetRenderSnapshot _lastSnapshot;

    public LiveCaptureWindow()
    {
        InitializeComponent();
        MouseLeftButtonDown += OnDragStart;
        Closed += OnClosed;
    }

    /// <summary>与主窗共享同一角色包（切换角色时同步）。</summary>
    internal void ApplyPack(CharacterPack pack)
    {
        _pack = pack;
        PetRenderSnapshot snapshot = _lastSnapshot;
        UpdateSnapshot(snapshot);
    }

    /// <summary>由主窗渲染循环推送，逐帧同步快照。</summary>
    internal void UpdateSnapshot(PetRenderSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        CharacterPack? pack = _pack;
        if (pack is null)
        {
            MirrorSurface.SetFrame(null, 0, 0, 0, procedural: true);
            MirrorSurface.UpdateSnapshot(snapshot);
            return;
        }

        ClipVisual? visual = _clipCache.Resolve(pack, snapshot.ActiveClipId);
        MirrorSurface.SetFrame(
            visual?.Source,
            visual?.FrameWidth ?? 0,
            visual?.FrameHeight ?? 0,
            visual?.FrameCount ?? 0,
            visual is null);
        MirrorSurface.UpdateSnapshot(snapshot);
        _clipCache.EvictIdle(snapshot.ActiveClipId);
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 未按下左键时 DragMove 会抛异常，忽略即可。
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        MouseLeftButtonDown -= OnDragStart;
    }
}
