using TidePet.Content;
using TidePet.Geometry;
using TidePet.Settings;

namespace TidePet.Simulation;

/// <summary>
/// 状态机（方案 §4.2）。<c>Tick(dt)</c> 输出 <see cref="PetRenderSnapshot"/>；
/// 桌面扫描与音频结果由 UI 线程经 <see cref="PetEnvironment"/> 注入，逻辑层不触碰 Win32/COM。
/// </summary>
public sealed class PetController
{
    private readonly Random _random;
    private readonly List<(double T, double X, double Y)> _velocitySamples = [];

    private CharacterPack _pack;
    private PetEnvironment _env = new();
    private PetState _state;
    private PetRenderSnapshot _snapshot;

    private double _stateElapsedSec;
    private int _loopIndex;
    private double _distance;
    private int _direction = 1;
    private double _x;
    private double _y;
    private bool _hasPosition;
    private readonly bool _startAtBottom;
    private double _fallVx;
    private double _fallVy;
    private double _dizzyPhase;
    private double _turnTimerSec;
    private double _eventTimerSec;
    private double _pressX;
    private double _pressY;
    private bool _dragging;
    private int _toastTier = 1;
    private string _resultMood = "good";
    private int _danceIndex;
    private DateTime _drinksDay = DateTime.MinValue;
    private int _drinksToday;
    private EdgeKind _currentKind = EdgeKind.Floor;
    private double _distanceToSegmentEnd;
    private double _simTimeMs;
    private IntPtr _floorOwnerHwnd;
    private IntPtr _dropGuardHwnd;
    private double _dropGuardUntilMs;

    public PetController(CharacterPack pack, Random? random = null, bool startAtBottom = false)
    {
        ArgumentNullException.ThrowIfNull(pack);

        _pack = pack;
        _random = random ?? new Random();
        _startAtBottom = startAtBottom;
        _state = pack.GetFirst(ClipCategory.Intro) is null ? PetState.Crawl : PetState.Intro;
        ResetEventTimer(new AppSettings());
    }

    public PetState State => _state;

    public CharacterPack Pack => _pack;

    public int DrinksToday => _drinksToday;

    /// <summary>当前互动档位（1..3），供 UI 与测试读取。</summary>
    public int CurrentToastTier => _toastTier;

    public PetRenderSnapshot Snapshot => _snapshot;

    public bool ExitCompleted { get; private set; }

    public double AnchorX => _x;

    public double AnchorY => _y;

    /// <summary>当前脚下轮廓段所属窗口句柄（0 表示屏幕边界），供 UI/调试读取。</summary>
    public IntPtr FloorOwnerHwnd => _floorOwnerHwnd;

    public void ApplyPack(CharacterPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        _pack = pack;
    }

    public void Tick(double deltaSeconds, PetEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (deltaSeconds <= 0)
        {
            return;
        }

        _env = environment;
        double dt = Math.Min(deltaSeconds, InteractionRules.MaxTickSeconds);
        _simTimeMs += dt * 1000d;
        RollDailyDrinks(environment.LocalNow);

        _stateElapsedSec += dt;
        switch (_state)
        {
            case PetState.Intro:
                TickIntro();
                break;
            case PetState.Crawl:
                TickCrawl(dt);
                break;
            case PetState.Drag:
                break;
            case PetState.Fall:
                TickFall(dt);
                break;
            case PetState.Dizzy:
                TickDizzy(dt);
                break;
            case PetState.Dance:
                TickDance();
                break;
            case PetState.Call:
                TickCall();
                break;
            case PetState.Toast:
                TickToast();
                break;
            case PetState.Result:
                TickResult();
                break;
            case PetState.Outro:
                TickOutro();
                break;
        }

        _snapshot = BuildSnapshot(environment);
    }

    public void PointerDown(double x, double y)
    {
        _pressX = x;
        _pressY = y;
        _dragging = false;
        _velocitySamples.Clear();
        _velocitySamples.Add((0, x, y));
    }

    public void PointerMove(double x, double y, double nowMs)
    {
        _velocitySamples.Add((nowMs, x, y));
        while (_velocitySamples.Count > 2 && nowMs - _velocitySamples[0].T > InteractionRules.VelocitySampleWindowMs)
        {
            _velocitySamples.RemoveAt(0);
        }

        if (!_dragging)
        {
            double startThreshold = _state == PetState.Call
                ? InteractionRules.CallDragStartDistancePx
                : InteractionRules.DragStartDistancePx;
            double dx = x - _pressX;
            double dy = y - _pressY;
            if (Math.Sqrt((dx * dx) + (dy * dy)) >= startThreshold)
            {
                _dragging = true;
                _state = PetState.Drag;
                _stateElapsedSec = 0;
            }
        }

        if (_dragging)
        {
            _x = x;
            _y = y;
        }
    }

    public void PointerUp(double x, double y, double nowMs)
    {
        if (!_dragging)
        {
            _velocitySamples.Clear();
            return;
        }

        _velocitySamples.Add((nowMs, x, y));
        (double vx, double vy) = SampleVelocity();
        _dragging = false;

        if (Math.Sqrt((vx * vx) + (vy * vy)) >= InteractionRules.SlingVelocityThresholdPxPerSec)
        {
            EnterFall(vx, vy);
            return;
        }

        double visibleHeight = _env.Settings.PetHeightPx * _env.ActiveScreenScale;
        ContourHit? hit = ContourBuilder.FindClosest(_env.Contour, x, y);
        if (hit is not null && hit.Value.Distance <= InteractionRules.SnapRadiusPx(visibleHeight))
        {
            _x = hit.Value.X;
            _y = hit.Value.Y;
            EnterCrawl();
            return;
        }

        EnterFall(0, 0);
    }

    /// <summary>左键单击：Call 态计一杯并进入 Toast；其余状态无操作。</summary>
    public void Poke()
    {
        if (_state == PetState.Call)
        {
            InteractFromMenu();
        }
    }

    /// <summary>托盘 / 右键菜单「互动一下」：无视鼠标穿透直接进入 Toast（计一杯）。</summary>
    public void InteractFromMenu()
    {
        _drinksToday++;
        _toastTier = CurrentDrinkTier();
        _state = PetState.Toast;
        _stateElapsedSec = 0;
    }

    public void TurnAround() => _direction = -_direction;

    /// <summary>随机换位置：换到任一轮廓环的任意里程处。</summary>
    public void RandomRelocate()
    {
        if (_env.Contour.Loops.Count == 0)
        {
            return;
        }

        _loopIndex = _random.Next(_env.Contour.Loops.Count);
        BoundaryLoop loop = _env.Contour.Loops[_loopIndex];
        _distance = _random.NextDouble() * loop.TotalLength;

        // 直接落到目标里程点，不能再走 EnterCrawl()→SnapToNearestContour()：
        // 那会按旧锚点重新吸附，把刚随机出来的位置覆盖回原地（「随机换位置」变成原地不动）。
        (BoundarySegment _, double __, double px, double py) = loop.LocateAt(_distance);
        _x = px;
        _y = py;
        _hasPosition = true;
        _state = PetState.Crawl;
        _stateElapsedSec = 0;
        ResetEventTimer(_env.Settings);
    }

    /// <summary>退出请求：先播 Outro；已在 Outro 时再点一次立即退出。</summary>
    public void RequestExit()
    {
        if (_state == PetState.Outro)
        {
            ExitCompleted = true;
            return;
        }

        _state = PetState.Outro;
        _stateElapsedSec = 0;
        ExitCompleted = false;
    }

    /// <summary>
    /// 脚下窗口跟随与失足检测（方案 §D2 / §D3）：窗口移动/缩放时锚点跟随；
    /// 窗口关闭/最小化或标题栏被猛晃时触发掉落，同窗 450ms 内不重复触发（防误接）。
    /// </summary>
    private bool FollowFloorWindow(PetEnvironment env)
    {
        IntPtr owner = _floorOwnerHwnd;
        WindowMotionSnapshot? motion = env.Motion;
        if (owner == IntPtr.Zero || motion is null)
        {
            return false;
        }

        if (owner == _dropGuardHwnd && _simTimeMs < _dropGuardUntilMs)
        {
            return false;
        }

        if (!motion.IsVisible(owner) || motion.IsShaken(owner))
        {
            _dropGuardHwnd = owner;
            _dropGuardUntilMs = _simTimeMs + InteractionRules.DropCooldownMs;
            _floorOwnerHwnd = IntPtr.Zero;
            EnterFall(0, 0);
            return true;
        }

        if (motion.TryGetDelta(owner, out WindowMotionDelta delta) && (delta.DeltaX != 0 || delta.DeltaY != 0))
        {
            // 窗口移动/缩放：先把锚点按差量平移，再吸回移动后的新轮廓（方案 §D3）。
            _x += delta.DeltaX;
            _y += delta.DeltaY;
            SnapToNearestContour();
        }

        return false;
    }

    private void TickIntro()
    {
        ClipDefinition? clip = _pack.GetFirst(ClipCategory.Intro);
        if (clip is null || ClipTimeline.Evaluate(clip, _stateElapsedSec * 1000d).Finished)
        {
            EnterCrawl();
        }
    }

    private void TickCrawl(double dt)
    {
        if (FollowFloorWindow(_env))
        {
            return;
        }

        // 无 Intro 的角色包一上手就是 Crawl，不会经过 EnterCrawl()→SnapToNearestContour()；
        // 这里补一次首次入位，否则会按 _distance=0 落在环的起点（屏幕左上角）。
        if (!_hasPosition)
        {
            SnapToNearestContour();
        }

        DesktopContourResult contour = _env.Contour;
        if (contour.Loops.Count == 0)
        {
            return;
        }

        BoundaryLoop loop = CurrentLoop(contour);
        if (loop.TotalLength <= 0)
        {
            return;
        }

        _distance += EffectiveSpeed() * dt * _direction;
        (BoundarySegment seg, double segLocal, double px, double py) = loop.LocateAt(_distance);
        _currentKind = seg.Kind;
        _distanceToSegmentEnd = seg.Length - segLocal;
        _floorOwnerHwnd = seg.OwnerHwnd;
        _x = px;
        _y = py;

        _turnTimerSec += dt;
        if (_turnTimerSec >= 1.2)
        {
            _turnTimerSec = 0;
            if (_env.Settings.RandomTurnEnabled && _random.NextDouble() < _env.Settings.RandomTurnProbability)
            {
                _direction = -_direction;
            }
        }

        if (_env.Settings.EventsEnabled)
        {
            _eventTimerSec -= dt;
            if (_eventTimerSec <= 0)
            {
                EnterCall();
            }
        }

        if (_env.Settings.MusicDanceEnabled && _env.MusicActive)
        {
            _danceIndex = _pack.GetByCategory(ClipCategory.Music).Count > 1
                ? _random.Next(_pack.GetByCategory(ClipCategory.Music).Count)
                : 0;
            _state = PetState.Dance;
            _stateElapsedSec = 0;
        }
    }

    private void TickFall(double dt)
    {
        double previousY = _y;
        _fallVy += InteractionRules.GravityPxPerSec2 * dt;
        _x += _fallVx * dt;
        _y += _fallVy * dt;

        PixelRect work = _env.Contour.WorkArea;
        if (work.Width > 0)
        {
            if (_x < work.Left)
            {
                _x = work.Left;
                _fallVx = Math.Abs(_fallVx) * 0.6;
            }
            else if (_x > work.Right)
            {
                _x = work.Right;
                _fallVx = -Math.Abs(_fallVx) * 0.6;
            }
        }

        // 用上一帧的 y 查询下方可站立面，避免本帧越过地面后向下射线找不到落点。
        ContourRayHit? floor = ContourBuilder.RayDown(_env.Contour, _x, previousY);
        if (floor is not null && _fallVy >= 0 && _y >= floor.Value.Y)
        {
            _x = floor.Value.X;
            _y = floor.Value.Y;
            _fallVx = 0;
            _fallVy = 0;
            EnterDizzy();
        }
    }

    private void TickDizzy(double dt)
    {
        _dizzyPhase += dt * Math.PI * 2 * 1.1;
        if (_stateElapsedSec >= InteractionRules.DizzyDurationSec)
        {
            _dizzyPhase = 0;
            EnterCrawl();
        }
    }

    private void TickDance()
    {
        if (!_env.Settings.MusicDanceEnabled || !_env.MusicActive)
        {
            EnterCrawl();
        }
    }

    private void TickCall()
    {
        if (_stateElapsedSec >= InteractionRules.CallTimeoutSec)
        {
            EnterCrawl();
        }
    }

    private void TickToast()
    {
        ClipDefinition? clip = _pack.GetToast(_toastTier);
        if (clip is null || ClipTimeline.Evaluate(clip, _stateElapsedSec * 1000d).Finished)
        {
            _resultMood = _env.Settings.AlwaysGoodOnDrink || _random.NextDouble() < 0.5 ? "good" : "bad";
            _state = PetState.Result;
            _stateElapsedSec = 0;
        }
    }

    private void TickResult()
    {
        ClipDefinition? clip = _pack.GetResult(_toastTier, _resultMood);
        if (clip is null || ClipTimeline.Evaluate(clip, _stateElapsedSec * 1000d).Finished)
        {
            EnterCrawl();
        }
    }

    private void TickOutro()
    {
        ClipDefinition? clip = _pack.GetFirst(ClipCategory.Outro);
        if (clip is null || ClipTimeline.Evaluate(clip, _stateElapsedSec * 1000d).Finished)
        {
            ExitCompleted = true;
        }
    }

    private void EnterCrawl()
    {
        _state = PetState.Crawl;
        _stateElapsedSec = 0;
        SnapToNearestContour();
        ResetEventTimer(_env.Settings);
    }

    private void EnterFall(double vx, double vy)
    {
        _state = PetState.Fall;
        _stateElapsedSec = 0;
        _fallVx = Math.Clamp(vx, -InteractionRules.SlingVxMaxPxPerSec, InteractionRules.SlingVxMaxPxPerSec);
        _fallVy = Math.Clamp(vy, -InteractionRules.SlingVyUpMaxPxPerSec, InteractionRules.SlingVyDownMaxPxPerSec);
    }

    private void EnterDizzy()
    {
        _state = PetState.Dizzy;
        _stateElapsedSec = 0;
        _dizzyPhase = 0;
    }

    private void EnterCall()
    {
        _state = PetState.Call;
        _stateElapsedSec = 0;
    }

    private void SnapToNearestContour()
    {
        DesktopContourResult contour = _env.Contour;
        if (contour.Loops.Count == 0)
        {
            return;
        }

        if (_startAtBottom && !_hasPosition)
        {
            // 首次入位：不落在 (0,0)（那是屏幕左上角天花板，会倒挂着出场）。
            // 先给一个底部偏右的参考点，再让 FindClosest 吸到最近轮廓（通常是任务栏上沿/底边）。
            _hasPosition = true;
            PixelRect work = contour.WorkArea;
            if (work.Width > 0 && work.Height > 0)
            {
                _x = work.Left + (work.Width * 0.72);
                _y = work.Bottom - 1;
            }
        }

        ContourHit? hit = ContourBuilder.FindClosest(contour, _x, _y);
        _hasPosition = true;
        if (hit is null)
        {
            _loopIndex = 0;
            _distance = 0;
            (double px, double py) = contour.Loops[0].PointAtDistance(0);
            _x = px;
            _y = py;
            return;
        }

        _loopIndex = IndexOfLoop(contour.Loops, hit.Value.Loop);
        _distance = hit.Value.LoopDistance;
        _x = hit.Value.X;
        _y = hit.Value.Y;
        _currentKind = hit.Value.Segment.Kind;
        _distanceToSegmentEnd = hit.Value.Segment.Length;
        _floorOwnerHwnd = hit.Value.Segment.OwnerHwnd;
    }

    private BoundaryLoop CurrentLoop(DesktopContourResult contour)
    {
        int index = _loopIndex;
        if (index < 0 || index >= contour.Loops.Count)
        {
            index = 0;
            _loopIndex = 0;
        }

        return contour.Loops[index];
    }

    private double EffectiveSpeed() => _env.Settings.CrawlSpeedPxPerSec * _env.ActiveScreenScale;

    private void ResetEventTimer(AppSettings settings)
    {
        double min = Math.Min(settings.EventIntervalMinSec, settings.EventIntervalMaxSec);
        double max = Math.Max(settings.EventIntervalMinSec, settings.EventIntervalMaxSec);
        _eventTimerSec = min + (_random.NextDouble() * (max - min));
    }

    private int CurrentDrinkTier()
    {
        AppSettings settings = _env.Settings;
        if (_drinksToday >= settings.DrinkTier3At)
        {
            return 3;
        }

        return _drinksToday >= settings.DrinkTier2At ? 2 : 1;
    }

    private void RollDailyDrinks(DateTime now)
    {
        if (now.Date != _drinksDay.Date)
        {
            _drinksDay = now.Date;
            _drinksToday = 0;
        }
    }

    private (double Vx, double Vy) SampleVelocity()
    {
        if (_velocitySamples.Count < 2)
        {
            return (0, 0);
        }

        (double T, double X, double Y) first = _velocitySamples[0];
        (double T, double X, double Y) last = _velocitySamples[^1];
        double dtSec = (last.T - first.T) / 1000d;
        if (dtSec <= 0)
        {
            return (0, 0);
        }

        return ((last.X - first.X) / dtSec, (last.Y - first.Y) / dtSec);
    }

    private ClipDefinition? ResolveActiveClip() => _state switch
    {
        PetState.Intro => _pack.GetFirst(ClipCategory.Intro) ?? _pack.CrawlClip,
        PetState.Crawl => _pack.CrawlClip,
        PetState.Drag => _pack.GetFirst(ClipCategory.Drag) ?? _pack.CrawlClip,
        PetState.Fall => _pack.GetFirst(ClipCategory.Fall) ?? _pack.CrawlClip,
        PetState.Dizzy => _pack.GetFirst(ClipCategory.Dizzy) ?? _pack.CrawlClip,
        PetState.Dance => DanceClip(),
        PetState.Call => _pack.GetFirst(ClipCategory.Call) ?? _pack.CrawlClip,
        PetState.Toast => _pack.GetToast(_toastTier) ?? _pack.GetFirst(ClipCategory.Toast),
        PetState.Result => _pack.GetResult(_toastTier, _resultMood),
        PetState.Outro => _pack.GetFirst(ClipCategory.Outro),
        _ => _pack.CrawlClip,
    };

    private ClipDefinition? DanceClip()
    {
        IReadOnlyList<ClipDefinition> music = _pack.GetByCategory(ClipCategory.Music);
        if (music.Count == 0)
        {
            return _pack.CrawlClip;
        }

        return music[_danceIndex % music.Count];
    }

    private PetRenderSnapshot BuildSnapshot(PetEnvironment env)
    {
        ClipDefinition? clip = ResolveActiveClip();
        double visibleHeight = env.Settings.PetHeightPx * env.ActiveScreenScale;
        double ratio = clip?.HeightRatioToStanding ?? 1.0;
        double frameWidth = clip?.FrameWidth ?? PlaceholderPack.FrameWidth;
        double frameHeight = clip?.FrameHeight ?? PlaceholderPack.FrameHeight;
        double renderHeight = visibleHeight * ratio;
        double renderWidth = frameHeight > 0 ? renderHeight * (frameWidth / frameHeight) : renderHeight;

        double squashX = 1.0;
        double squashY = 1.0;
        if (_state == PetState.Dizzy && _stateElapsedSec < InteractionRules.SquashRecoverSec)
        {
            double t = _stateElapsedSec / InteractionRules.SquashRecoverSec;
            squashX = 1d + ((InteractionRules.SquashPeakX - 1d) * (1d - t));
            squashY = 1d + ((InteractionRules.SquashPeakY - 1d) * (1d - t));
        }

        int frameIndex = clip is null ? 0 : ClipTimeline.Evaluate(clip, _stateElapsedSec * 1000d).FrameIndex;

        // 旋转只由所在边的类型决定（把身体朝向空白区一侧伸出）；掉头只做左右镜像（FlipHorizontal），
        // 不能再叠加 180°——否则在地面/天花板掉头会变成头朝下，在竖墙上掉头会翻进墙里侧（悬出屏幕/钻进窗口）。
        double rotation = BaseRotation(_currentKind);

        return new PetRenderSnapshot
        {
            AnchorX = _x,
            AnchorY = _y,
            RenderWidth = renderWidth,
            RenderHeight = renderHeight,
            BottomCropRatio = env.Settings.CrawlBottomCropPercent / 100d,
            Brightness = env.Settings.Brightness,
            Opacity = env.Settings.Opacity,
            RotationDeg = rotation,
            FlipHorizontal = _direction < 0,
            SquashX = squashX,
            SquashY = squashY,
            CornerMask = env.Settings.CornerTuckEnabled
                && _state == PetState.Crawl
                && _distanceToSegmentEnd < InteractionRules.CornerTuckDistancePx,
            ActiveClipId = clip?.Id ?? string.Empty,
            FrameIndex = frameIndex,
            State = _state,
            DizzyPhaseRad = _dizzyPhase,
            DizzyIntensity = _state == PetState.Dizzy ? 1d : 0d,
            Visible = !env.IsHidden && !env.IsPaused,
        };
    }

    // 方向约定（见 ContourBuilder.EmitEdges）：沿边行走时空白区在行进方向右侧。
    // 屏幕坐标 y 向下，RotateTransform 正角为顺时针：
    //   Floor（底边，向右为自由空间上方）→ 0°；Ceiling（顶边，自由空间在下方）→ 180°；
    //   LeftWall（墙在左、自由空间在右）→ +90°（身体朝右）；RightWall（墙在右、自由空间在左）→ −90°（身体朝左）。
    private static double BaseRotation(EdgeKind kind) => kind switch
    {
        EdgeKind.Ceiling => 180d,
        EdgeKind.LeftWall => 90d,
        EdgeKind.RightWall => -90d,
        _ => 0d,
    };

    private static int IndexOfLoop(IReadOnlyList<BoundaryLoop> loops, BoundaryLoop loop)
    {
        for (int i = 0; i < loops.Count; i++)
        {
            if (ReferenceEquals(loops[i], loop))
            {
                return i;
            }
        }

        return 0;
    }
}
