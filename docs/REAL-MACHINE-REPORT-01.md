# 真机验证与修复报告 01（Windows 实机 · 高 DPI）

执行环境：Windows 11，单显示器 2880×1920 物理 / 1440×960 逻辑，**200% DPI 缩放**（主屏 192 DPI）；
.NET SDK 10.0.405；Debug 与 Release 客户端均构建通过（0 警告 0 错误），Core 单测 53/53 通过。

本报告记录底座 v0.1 交付后首次 Windows 真机跑通时发现的缺陷、根因与修复（每条带 文件:行号），
以及原创角色包 `tidegirl` 的接入情况。

## 一、底座缺陷与修复

### P0-1 `DwmGetWindowAttribute` 入口点缺失 → 扫描每帧抛异常被吞，桌宠永远停在 (0,0)

- 现象：TidePet.exe 启动后唯一窗口 rect=(-45,-112)-(45,0)（锚点 (0,0)，屏幕左上角外），不爬行、不移动。
- 根因：`src/TidePet.App/Native/Win32Api.cs:148-152` 两个 P/Invoke 声明为
  `[DllImport("dwmapi.dll")] … DwmGetWindowAttributeRect / DwmGetWindowAttributeInt`，dwmapi.dll 并不导出这两个名字，
  运行时抛 `EntryPointNotFoundException`；`PetWindow.OnScanTick` 的 `catch (Exception)` 把它吞掉，
  `_scan` 永远保持初始的 `DesktopContourResult.Empty` → `TickCrawl` 在 `contour.Loops.Count == 0` 时直接 return。
- 修复：两条 `DllImport` 补 `EntryPoint = "DwmGetWindowAttribute"`（同名导出函数，按参数区分 Rect / int）。
- 验证：独立诊断程序以反射调用 `DesktopWindowScanner.Scan`，由抛异常变为返回 `Loops≥1`。

### P0-2 `MONITORINFO` 结构缺 `cbSize` → 枚举到的显示器为空，轮廓回退为空

- 现象：修复 P0-1 后扫描不再抛错，但 `WorkArea=[0,0,0,0]`、`Monitors=0`、`Loops=0`。
- 根因：`src/TidePet.App/Native/Win32Api.cs` 的 `MonitorInfo` 结构体没有 `cbSize` 字段，`GetMonitorInfo` 因 `cbSize=0`
  直接失败，显示器列表为空 → 工作区为空 → `BuildMultiMonitor` 产出空轮廓。
- 修复：`MonitorInfo` 首位补 `public int CbSize;`，`DesktopWindowScanner.EnumerateMonitors` 调用前填
  `info.CbSize = Marshal.SizeOf<Win32Api.MonitorInfo>()`。
- 验证：扫描结果 `WorkArea=[0,0,2880,1824] Loops=2 Windows=2 dpi=192`。

### P0-3 高 DPI 下把 WPF DIP 当物理像素喂给 `SetWindowPos` → 窗口缩成一半、绘制区域错位

- 现象：200% 缩放下窗口只有 180×224 DIP（本应 336×416 物理像素）；角色与锚点错位。
- 根因：`src/TidePet.App/UI/PetWindow.xaml.cs` `UpdateWindow` 用 WPF 的 `Width/Height`（DIP）直接调用
  `SetWindowPos`（物理像素）并计算 `x = AnchorX - Width/2`（`AnchorX` 是物理像素）；`OnShrinkTick` 同理。
  另外 `src/TidePet.App/Native/DesktopWindowScanner.cs` 的 `scale = active.Dpi / monitors[0].Dpi` 在单屏 200% 时恒为 1，
  角色物理高度只有 160px（=80 DIP），偏小。
- 修复：
  1. `DesktopWindowScanner.Scan`：`scale = active.Dpi / 96.0`（192 DPI → 2.0，160 逻辑像素 = 320 物理像素）；`OnScanTick` 的
     `visibleHeight` 同样乘 `ActiveScreenScale`，与物理像素网格一致。
  2. `PetWindow.UpdateWindow` / `OnShrinkTick`：全程改用物理像素字段 `_windowWidthPx/_windowHeightPx`，
     余量 `BoundsMarginPx` 乘 `VisualTreeHelper.GetDpi(this).DpiScaleX`。
  3. `src/TidePet.App/UI/PetCanvas.cs`：新增 `DipPerPixel`（=1/DPI 缩放），`OnRender` 按快照物理尺寸 × `DipPerPixel`
     计算角色本体矩形（水平居中、底边对齐窗口底），不再把整个窗口矩形都当身体画。
- 验证：窗口 rect 物理 360×448，角色以 160 逻辑像素高度站在任务栏上沿。

### P0-4 每帧新建 `CroppedBitmap` → 内存 24 秒涨到 ~710MB，CPU 常驻 20%+

- 现象：启动 6s WS 492MB → 24s 706MB；CPU 20%+。
- 根因：`PetCanvas.DrawClipFrame` 每帧 `new CroppedBitmap(...)`（含 `Freeze()`）+ 每帧 `new ImageBrush`；每帧一张位图
  造成持续的高速分配与解码缓冲堆积。另 `PetWindow.UpdateSurface` 每帧调用 `SetFrame` 触发无谓失效。
- 修复：`PetCanvas.DrawClipFrame` 改用带 `Viewbox`（绝对像素源矩形）的 `ImageBrush` 画当前帧，且按帧号缓存
  `_frameBrush`，仅换帧时重建；`SetFrame` 变更时清缓存。`PetWindow.OnRendering` 中 `UpdateSurface` 仅在
  帧号/素材变化时调用 `SetFrame`（`PetCanvas` 内部已按帧号缓存）。
- 验证：内存不再随时间增长，稳定在 ~475–490MB（见下「已知未达标」）。

### P0-5 宠物窗口被其它置顶窗口压住看不见（如全屏置顶应用）

- 现象：进程、窗口均存在且 rect 正确，但截屏看不到任何像素；手动 `SetWindowPos(HWND_TOPMOST)` 后立刻可见。
- 根因：`UpdateWindow` 每帧 `SetWindowPos(HWND_TOPMOST, …, SWP_NOZORDER | …)`：`SWP_NOZORDER` 让置顶带内的
  z 序永不变化；后启动的置顶窗口排在它之上。
- 修复：去掉 `SwpNoZOrder`（保留 `SwpNoActivate | SwpNoOwnerZOrder`），每帧把窗口提到置顶带最上层且不抢焦点。
- 验证：截屏可见桌宠浮在 B 站/工作台窗口上方。

### P1-1 `PetWindow.xaml` 未设透明背景 → 窗口整块白底遮挡桌面

- 现象：宠物窗口矩形区域呈不透明白色（与 `LiveCaptureWindow.xaml` 的 `Background="#00000000"` 对比明显）。
- 根因：`src/TidePet.App/UI/PetWindow.xaml` `<Window>` 未写 `Background`，WPF `Window` 默认背景不是透明；
  注释里「不设 Background 窗口默认背景为空」的假设不成立。
- 修复：`Background="Transparent"`。
- 验证：窗口内透明区域直接透出下方 B 站深色页面，无白底。

### P1-2 首次出场贴在 (0,0) 屏幕左上角天花板倒挂

- 根因：`PetController` 初始 `_x=_y=0`，`SnapToNearestContour` 的 `FindClosest(0,0)` 命中最上沿段 → 圣诞天花板倒挂。
- 修复：`PetController` 构造新增可选参 `startAtBottom = false`；为 true 时 `SnapToNearestContour` 首次先取
  工作区底部 72% 处参考点再吸附。`PetWindow` 以 `startAtBottom: true` 构造；新增单测
  `SimulationTests.Crawl_StartAtBottom_BeginsOnFloorInsteadOfOrigin`。
- 验证：单测 53/53 通过；实机出场在任务栏上沿（底部）出现。

### P1-3 角色包未随构建输出，直接运行 bin 下 exe 永远用占位包

- 根因：`TidePet.App.csproj` 无 `characters/**` 的 Content 复制项；`App.CharactersRoot = BaseDirectory/characters`。
- 修复：`TidePet.App.csproj` 增加 `<Content Include="..\..\characters\**\*" Link="characters\…">` 复制到输出与发布目录。
- 验证：`bin/.../characters/{tidegirl,sample_pack,active.txt}` 存在并被加载。

## 二、原创角色包 `tidegirl`

- 目录：`characters/tidegirl/`：`character.json`（id=tidegirl，displayName=「涟漪 · 潮宠少女」，standingHeightPx=160，
  anchor=bottom-center）、`clips.json`（20 段动画，67 帧，200×260 帧条）、`clips/*.png`（总计约 4.2MB）；
  `characters/active.txt` = `tidegirl`。
- 生成链路：`tools/build_character_pack.py`（需 `TIDEPET_RAW` 指向绿幕原图目录）：绿幕抠像 + 去绿溢 → 裁 bbox →
  统一高度底边居中 → 以底边中心做位移/旋转/缩放合成多帧 → 横向帧条；`clips.json` 字段与 `sample_pack` 对齐
  （camelCase，含 tier/mood/beatsPerCycle/accentFrameIndex）。
- 动画清单（category）：crawl(4f) / intro(6f) / outro(5f) / drag(2f) / fall(1f) / dizzy(2f) / call(4f) /
  toast_1(2f) toast_2(3f) toast_3(4f) / result_1..3_good(3f×3) / result_1..3_bad(3f×3) /
  dance_jump_1(4f) dance_jump_2(4f) dance_shake_1(4f) dance_shake_2(4f)。
- 校验：`CharacterPackLoader.LoadFromDirectory` 返回 `clips=20 errors=0`；`ResolveActivePack` → `tidegirl`。
- 实机截图：角色以透明底显示在任务栏上沿、贴着窗口外轮廓爬行。

## 三、已知未达标 / 未覆盖

1. **稳态内存 ~480MB / 常驻 CPU ~20–30%** 未达方案红线（≤120MB / 空闲 ≤1%）。实测最小 WPF 透明窗探针
   （200×200，仅一个椭圆 + `CompositionTarget.Rendering` 空循环）在本机同样 WS 385MB、CPU ~20%；
   基线即 67MB→385MB（仅开连续渲染）。判定为 WPF 分层窗连续渲染在本机 WDDM/Intel Arc 驱动下的固有开销，
   非本程序泄漏；软件渲染模式（SoftwareOnly）结果相同。后续可评估「降低帧率/仅在移动时 invalidate」或改用
   更低层的合成方案，但不属本轮范围。
2. 交互类冒烟（S2 拖拽/甩出/眩晕、S3 最小化/猛晃掉落、S4 设置项、S5 全屏隐藏、S6 音乐律动、S7 退出仪式、
   S8/T4 打包）尚未逐条实测；S1 启动/轮廓爬行与 T1 透明窗/置顶/不抢焦点、T2 部分（显示器/DPI）已验。
3. 角色包美术为 Q 版立绘 + 程序化帧变换（位移/旋转/缩放/压扁），并非逐帧手绘动画；后续如需更细腻的
   逐帧动作可在此基础上替换 `art/raw/*.png` 重跑脚本或补充新姿态。
4. 待定事项同 v0.1：LICENSE 已定稿为 MIT，仓库地址已定为 `Lh1314-China/TidePet`；audioWhitelistApps 预设进程名仍待逐个核对。
5. **新发现（真机观察，待下一轮修）**：轮廓闭环包含屏幕外边界，角色会沿屏幕左/右边缘竖向爬行；此时窗口按
   「锚点 = 窗口底边中心」定位，x = 锚点x − 宽/2 → 在屏幕左边缘（x=0）时窗口落成 −181..181，旋转 90° 的角色
   大半悬出屏幕，只剩一小截可见（截图 `edge_crop.png`）。修法方向：窗口定位时按显示器边界夹紧，或对屏幕
   边缘段改用非旋转/内向旋转，并给竖向爬行留足旋转余量（需改 Core 轮廓锚点或 App 定位，改动面较大，本轮未动）。
6. 公开卫生：全仓（排除构建产物）私有词与本机路径扫描 0 命中；角色包 author 为「TidePet 原创角色组」，
   文档与测试夹具中的人名已中性化；Debug/Release 均 0 警告 0 错误、单测 53/53（当时；发布版本已增至 56/56）。
   启动 exe 需带 `DOTNET_ROOT`（框架依赖版，本机 SDK 在 `%USERPROFILE%\.dotnet`），否则 apphost 弹
   「You must install .NET Desktop Runtime」——发布包（自包含）不受影响。
