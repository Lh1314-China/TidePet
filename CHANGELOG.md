# 更新日志 · 潮宠 TidePet 底座

本文件记录底座（引擎）各里程碑的功能变更。角色包（美术素材）由「美术侧」单独维护，不计入本日志。

---

## v0.1.0（底座首版，开发中）

底座 v0.1 = 全部引擎能力（对应工程方案 P0 + P1），不含角色美术；无角色包时使用代码绘制的占位团子，可跑通全部状态。

### M1 · 窗口 + 扫描 + 轮廓 + 爬行

- 新增透明置顶无焦点分层窗与 VSync 渲染循环（每帧只移动固定尺寸包围盒，尺寸只增不频改）。
- 新增桌面可见窗口扫描（DWM 扩展边界、幽灵窗/浮层/UWP 壳等过滤、全屏识别、显示器与 DPI 采集）。
- 新增空白区轮廓引擎：坐标压缩网格布尔运算、窄缝封堵、小空腔清除、有向边界边、闭环追踪、`FindClosest`。
- 新增状态机骨架与爬行逻辑（沿闭环里程前进、按边旋转与镜像、3 帧 boil）。
- 新增纯逻辑类库工程 `TidePet.Core`（不引用 WPF/Win32）与单元测试工程。

### M2 · 物理互动

- 拖拽判定（位移阈值）、摆锤倾斜、最近速度采样与甩出抛物线（速度上限钳制）。
- 掉落与落地：重力积分、窗口顶边/屏幕底边/侧边反弹、压扁回弹、眩晕 1.65s 后贴回最近轮廓。
- 脚下窗口位移跟随、窗口关闭/最小化/猛晃触发掉落（同窗防误接 450ms）。

### M3 · 角色包 + 全部状态 + 设置托盘

- 角色包加载与校验（`character.json` + `clips.json` + 横向帧条 PNG，含尺寸/包体积上限与必填集合校验）。
- 帧条解码缓存与 5 秒闲置淘汰；`durationsMs` 步进、`holdLast` 尾帧停留。
- 全部状态就位：Intro / Crawl / Drag / Fall / Dizzy / Dance / Call / Toast / Result / Outro。
- 托盘图标与右键菜单（互动一下 / 暂停·隐藏 / 调头 / 随机换位置 / 完全穿透 / 设置 / 退出）。
- 设置面板三页签（外观与爬行 / 互动与音乐 / 系统与更新），配置自动保存与开机自启（HKCU Run）。

### M4 · 音频会话 + BPM 踩点

- WASAPI 会话枚举与设备混音峰值轮询（约 4Hz），白名单/全部程序两种模式，内置常见音乐软件预设。
- WASAPI Loopback 采集（设备混音格式 → 单声道），Hann 窗频谱通量起音检测、自相关 BPM 估计与长窗投票、PLL 相位追踪。
- 低置信度时 Dance 按 `durationsMs` 自播、不对齐相位；采集或设备异常静默降级为"无音频"。

### M5 · 多屏 / 防打扰 / 直播镜像 / 更新器 / CI / 打包

- 多显示器工作区并集轮廓、负坐标与 L 型拼接、屏间接缝不参与吸附；按屏 DPI 平滑缩放身高与速度。
- 全屏游戏/视频自动隐藏（`SHQueryUserNotificationState` + 前台窗覆盖整屏判定）；暂停与手动隐藏保留托盘。
- 直播镜像窗（透明、只渲染快照、OBS / 直播姬窗口采集用），关闭即销毁零开销。
- 更新器：手动检查更新，解析 Releases 重定向（不调 API）、域名白名单、SHA-256 校验失败拒绝更新；仓库 `owner/repo` 由编译期元数据或 CI 注入，建仓后只改一处。
- GitHub Actions 打包（自包含单文件包 + 依赖运行时单文件包 + `checksums.txt`）与本地 `tools/pack.ps1`。

---

## v0.1.1（Windows 真机修复 + 原创角色包，2026-12-22）

详见 `docs/REAL-MACHINE-REPORT-01.md`。

### 底座（引擎）真机修复

- **P0** `Win32Api`：`DwmGetWindowAttributeRect/Int` 补 `EntryPoint="DwmGetWindowAttribute"`，修复运行时入口点异常被吞导致扫描永远为空。
- **P0** `Win32Api.MonitorInfo` 补 `CbSize` 并在 `EnumerateMonitors` 填写，修复显示器/工作区枚举为空。
- **P0** 高 DPI：扫描缩放改为 `active.Dpi / 96.0`；`PetWindow` 窗口尺寸与定位全用物理像素；`PetCanvas` 按 `DipPerPixel` 绘制本体矩形（水平居中、底边贴窗口底）。
- **P0** `PetCanvas` 帧绘制改用带 `Viewbox` 的缓存 `ImageBrush`（换帧才重建、高质量缩放），`PetWindow.UpdateSurface` 仅在素材/clip 变化时重设帧源；修复每帧新建 `CroppedBitmap` 造成的内存持续增长。
- **P0** `PetWindow.UpdateWindow` 去掉 `SWP_NOZORDER`，每帧进入置顶带最上层（仍不抢焦点）。
- **P1** `PetWindow.xaml` 补 `Background="Transparent"`，修复透明区域被默认白底填充。
- **P1** `PetController(startAtBottom: true)`：首次出场从工作区底部 72% 处吸附最近轮廓，不再倒挂屏幕左上角；新增单测 1 项（共 53 项）。
- **P1** `TidePet.App.csproj` 把 `characters/**` 复制到输出/发布目录；`PetCanvas` 构造改为 `public` 修复 XAML 编译。

### 角色包

- 新增首个原创角色包 `characters/tidegirl/`（「涟漪 · 潮宠少女」）：20 段 clip / 67 帧 / 约 4.2MB，200×260 帧条，`characters/active.txt` 指向 `tidegirl`；加载校验 0 错误。
- 新增 `tools/build_character_pack.py`：绿幕抠像 → 裁切 → 统一高度 → 姿态变换合成多帧 → 横条 PNG + `clips.json`。

### 已知口径与后续（v0.1.1 收尾时更新）

- 性能红线已按真机实测基线改口径（见 `docs/SMOKE-TEST.md`「性能口径」）：本机 WPF 分层窗持续渲染基线即 ~385MB / 单核 ~20%，TidePet 稳态 ~470–490MB / ~20–33%，改为「基线 + 增量」口径后达标。

---

## v0.1.2（边缘爬行修复 + 随机换位修复 + 许可/口径落定，2026-12-22 续）

- **屏幕边缘爬行遮挡修复**：
  - `PetController.BaseRotation`：`LeftWall` 由 −90° 改为 +90°、`RightWall` 由 +90° 改为 −90°——按 `ContourBuilder` 的方向约定（沿边行走时空白区在右侧），身体一律朝空白区/屏幕内侧伸出；此前竖墙上角色朝墙外侧伸，在屏幕左/右边界会整只悬出屏幕外。
  - 去掉 `(_direction < 0 ? 180° : 0°)`：掉头只做 `FlipHorizontal` 镜像；此前在地面掉头会变成头朝下，在竖墙上掉头会翻到墙里侧。
  - `PetWindow.UpdateWindow`：改为按「压扁 + 旋转后的角色包围盒」定位窗口，并把锚点在窗口内的实际位置（`PetCanvas.AnchorDipX/Y`）交给绘制层作旋转/缩放中心；竖墙、天花板、角落旋转时身体完整落在窗口内，不再被窗口裁掉。
  - 新增单测 2 项：`TurnAround_OnFloor_KeepsUprightRotation`、`Crawl_OnScreenBorders_RotatesBodyIntoWorkArea`（55 项全过）。
- **随机换位修复**：`PetController.RandomRelocate` 此前设置 `_distance` 后经 `EnterCrawl()` 重新吸附回旧位置，托盘「随机换位置」原地不动；现直接落到目标里程点。
- **首次入位修复**：无 Intro 的角色包直接进入 Crawl 时补一次 `SnapToNearestContour()`（此前按 `_distance=0` 落在屏幕左上角）。
- **许可**：`LICENSE` 定稿为 MIT（Copyright (c) 2026 TidePet Project）。
- **仓库地址**：占位由 `OWNER/TidePet` 改为 `Lh1314-China/TidePet`（`TidePet.App.csproj` 一处）。
- **性能口径**：按真机基线改口径，`docs/SMOKE-TEST.md` 性能表与实测已回填。

- S2 交互冒烟：鼠标输入改为 Win32 子类化 WndProc 处理（含自管 WM_NCHITTEST 命中区域），自动化合成点击仍未触发 WM_LBUTTONDOWN，已在 docs/SMOKE-TEST.md 记录实测表与阻塞说明；临时调试插桩已移除。

- S2 修复：鼠标输入改为每帧轮询 GetAsyncKeyState/GetCursorPos 驱动拖拽、甩出、右键菜单（绕开分层窗收不到 WM_LBUTTONDOWN 的问题），合成鼠标拖拽+甩出+落地回爬自动化通过。

---

## v0.1.3（首个公开里程碑「初潮」：右键菜单重构 + 会话态穿透 + 虚拟桌面夹紧，2026-12-22 夜）

- **右键菜单重构**：桌宠与托盘右键不再使用挂在 NOACTIVATE 置顶窗上的原生 `TrackPopupMenu`，改为独立可激活的 WPF 菜单窗口 `PetMenuWindow`（真实按钮项、点击外部/Esc 自动关闭、打开期间暂停宠物渲染防止层级竞争）。
- **完全穿透改为会话态**：`AppSettings.ClickThrough` 加 `[JsonIgnore]`，只作本次会话临时状态，不写入 `settings.json`，启动必定为 `false`；新增单测覆盖。
- **窗口越界与命中修复**：窗口矩形夹紧到所有显示器 `Bounds` 的并集（虚拟桌面），不裁切跨屏/任务栏；命中测试改用最近一帧角色本体屏幕包围盒并与窗口矩形取交集。
- **托盘菜单回归修复**：托盘回调改用独立消息 `0x8001`，不再与窗口自身的 `WM_RBUTTONUP` 混用；窗口右键仍只认本体。
- **验证与复审**：`dotnet test` 56/56 通过、`dotnet build -c Release -warnaserror` 0 警告 0 错误；Goose 两轮只读复审，P0/P1 闭合，第二轮为有条件 GO；真机鼠标手感仍需现场验收。
