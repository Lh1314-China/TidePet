# 潮宠 TidePet · 底座（引擎）

Windows 10 1903+ / Windows 11 x64 桌面宠物软件底座。C# / .NET 10（LTS）+ WPF，Win32 / DWM / WASAPI 通过 P/Invoke 与 COM 互操作直接调用，**运行期零第三方 NuGet 依赖**。

本仓库只含底座（引擎）。角色形象与动作素材（角色包）由美术侧单独交付——把 `characters/<id>/` 目录放进来即可换皮，**不需要改一行引擎代码**。没有角色包时，引擎使用代码绘制的占位团子，全部状态与交互都能跑通。

合规说明：全新原创角色，不使用任何现有游戏 / 动漫 IP 素材；代码为独立干净实现，未复制任何第三方项目的源码、文档、命名或界面文案。

---

## 仓库结构

```
TidePet/
├─ TidePet.sln
├─ Directory.Build.props           统一编译选项（UTF-8、警告即错误等）
├─ src/
│  ├─ TidePet.Core/                纯逻辑层（net10.0，不引用 WPF/Win32，可跨平台单测）
│  │  ├─ Geometry/                 PixelRect / BoundarySegment / BoundaryLoop / 轮廓引擎
│  │  ├─ Simulation/               状态机、渲染快照、窗口运动跟踪
│  │  ├─ Content/                  角色包模型、加载校验、帧条库
│  │  ├─ Settings/                 设置模型、缺省值与钳制、读写
│  │  ├─ AudioDsp/                 起音检测 / BPM 估计 / PLL 相位
│  │  └─ Contracts/                逻辑层与宿主层的接口（音频快照来源等）
│  └─ TidePet.App/                 表现层（net10.0-windows）
│     ├─ Native/                   User32 / DWM / Shell / 显示器 / WASAPI 互操作
│     ├─ UI/                       宠物窗、绘制画布、设置面板、托盘、直播镜像窗
│     └─ Update/                   更新器（手动检查更新）
├─ tests/TidePet.Core.Tests/       纯逻辑单元测试（测试工程是唯一允许第三方包的工程）
├─ characters/                     角色包目录（见下）
├─ tools/                          打包脚本与示例包生成脚本
└─ .github/workflows/release.yml   CI：构建 + 测试 + 两种包 + 校验和
```

---

## 构建方法

前置：.NET 10 SDK（`10.0.x`）。

```bash
# 全量构建（警告即错误，零警告要求）
dotnet build TidePet.sln -warnaserror -c Release

# 纯逻辑层单元测试（可在任意平台运行）
dotnet test tests/TidePet.Core.Tests/TidePet.Core.Tests.csproj -c Release

# 本地运行（Windows）
dotnet run --project src/TidePet.App/TidePet.App.csproj
```

`TidePet.Core` 是 `net10.0` 纯逻辑工程，**不引用 WPF / Win32**，因此在非 Windows 环境也能真编译、真测试；`TidePet.App` 为 `net10.0-windows`，含 WPF 与原生互操作，WPF 全量构建与运行验证建议放在 Windows 或 CI 的 `windows-latest`。

### 打包

```powershell
# 自包含单文件包（含运行时）与依赖运行时单文件包
dotnet publish src/TidePet.App/TidePet.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/selfcontained
dotnet publish src/TidePet.App/TidePet.App.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o dist/framework

pwsh ./tools/pack.ps1 -Version 0.1.0 -SelfContainedDir dist/selfcontained -FrameworkDir dist/framework -OutputDir dist
```

产出（更新器按此命名抓取）：

- `TidePet-<版本>-win-x64.zip`（自包含）
- `TidePet-<版本>-win-x64-framework.zip`（依赖运行时）
- `checksums.txt`（SHA-256 校验表，校验失败拒绝更新）

---

## 角色包格式

引擎与美术侧的唯一接口。目录：

```
characters/<packId>/
├─ character.json
├─ clips.json
└─ clips/<clipId>.png     每个动画一条横向帧条，透明 PNG
```

`character.json`：

```json
{
  "schemaVersion": 1,
  "id": "original_01",
  "displayName": "（角色名）",
  "author": "TidePet 原创角色组",
  "version": "1.0.0",
  "standingHeightPx": 160,
  "anchor": "bottom-center"
}
```

`clips.json`（示例，字段名以引擎解析为准）：

```json
{
  "schemaVersion": 1,
  "clips": {
    "crawl": {
      "file": "clips/crawl.png",
      "category": "crawl",
      "frameWidth": 180, "frameHeight": 240,
      "cols": 3, "frameCount": 3,
      "durationsMs": [120, 120, 120],
      "loop": true,
      "heightRatioToStanding": 1.0
    },
    "dance_jump_1": { "category": "music", "loop": true, "beatsPerCycle": 1, "accentFrameIndex": 2 },
    "toast_1": { "category": "toast", "tier": 1, "loop": false, "holdLast": true },
    "result_1_good": { "category": "result", "tier": 1, "mood": "good", "loop": false, "holdLast": true }
  }
}
```

约定与约束：

- 帧条单行排列：`cols = frameCount`，第 i 帧像素区 `[i*frameWidth, 0, frameWidth, frameHeight]`，图宽 = `frameWidth * cols`。
- 角色**底边中心**为锚点；同包内各动画按 `heightRatioToStanding` 统一到同一站立身高（`standingHeightPx`）。
- `category` 与状态映射：`crawl` → 爬行（必填，缺失报错并回退占位团子）、`intro` / `outro`、`drag`、`fall`、`dizzy`、`call`、`toast`（`tier` 1/2/3）、`result`（`tier` 1/2/3，`mood` good/bad）、`music`（随机轮播）。
- 必填最小集合：`crawl` + `music`×2 + `toast`×3 + `result`×6；其余类别可缺省，缺省时回退到爬行首帧（`dizzy` 仍会绘制眩晕星）。
- 单帧尺寸上限 1024×1024，整包 ≤ 64MB，超限拒绝并提示。
- 库行为：首次进入某类别时解码对应 PNG，缓存位图；离开 5 秒后释放非当前动画。

### 仓库自带的示例包

`characters/sample_pack/` 是底座自带的一份**示例角色包**（原创抽象团子，非美术交付物），用来验证「换皮不改一行引擎代码」这条链路：20 段动画帧条（`crawl` / `intro` / `outro` / `drag` / `fall` / `dizzy` / `call` / 4 段 `music` / 3 档 `toast` / 6 段 `result`）全部由程序化绘制，必填集合齐备，落在 `characters/` 下即可被自动加载。美术侧的正式角色包放入后，用设置项 `activeCharacter` 或 `characters/active.txt` 指定即可切换。示例素材可用 `python tools/gen_sample_pack.py`（或 `python tools/gen_sample_pack.py --out characters/sample_pack`）重新生成。

---

## 设置说明

配置固定写入 `%LocalAppData%\TidePet\settings.json`（不写死任何其它本机路径）。字段缺失取默认值，数值越界钳制，解析失败整体回退默认并把坏文件备份为 `settings.json.bak`。

| 键 | 默认值 | 取值范围 | 说明 |
| --- | --- | --- | --- |
| `petHeightPx` | 160 | 28 ~ 260 | 角色可见身高（物理像素） |
| `crawlBottomCropPercent` | 0 | 0 ~ 60 | 爬行时下缘裁切比例 |
| `opacity` | 1.0 | 0.15 ~ 1 | 整体不透明度 |
| `brightness` | 1.0 | 0.3 ~ 1.4 | 整体亮度 |
| `crawlSpeedPxPerSec` | 135 | 20 ~ 600 | 爬行速度 |
| `randomSpeedEnabled` | false | — | 随机变速 |
| `randomTurnEnabled` | true | — | 随机调头 |
| `randomTurnProbability` | 0.35 | 0 ~ 1 | 调头概率 |
| `wriggleEnabled` | false | — | 扭动（爬行时上下摆动） |
| `wriggleAmplitudePct` | 50 | 0 ~ 100 | 扭动幅度 |
| `wriggleFrequencyHz` | 1.5 | 0.2 ~ 4 | 扭动频率 |
| `cornerTuckEnabled` | true | — | 凸角藏入窗角（圆角裁切） |
| `boundaryMode` | `"outer"` | `outer` / `foreground` | 轮廓模式：全部可见窗口的空白区 / 仅当前前台窗口 |
| `multiMonitorCrawlEnabled` | false | — | 跨多屏无缝漫游 |
| `hideOnFullscreen` | true | — | 全屏游戏 / 视频自动隐藏 |
| `clickThrough` | false | — | 完全穿透：仅本次会话有效的临时开关，不写入 settings.json，重启必定恢复 false（防误开锁死） |
| `alwaysOnTop` | true | — | 保持置顶 |
| `musicDanceEnabled` | false | — | 音乐律动（进入 Dance） |
| `audioWhitelistEnabled` | true | — | 音频白名单模式（关则为全部程序） |
| `audioWhitelistApps` | 内置预设 | — | 常见音乐软件进程名列表，可手动增删 |
| `eventsEnabled` | true | — | 定时互动事件 |
| `eventIntervalMinSec` / `eventIntervalMaxSec` | 180 / 360 | 30 ~ 3600 | 事件间隔随机区间 |
| `drinkTier2At` / `drinkTier3At` | 4 / 7 | — | 当日杯数分档阈值 |
| `alwaysGoodOnDrink` | false | — | 喝到即开心（跳过随机 bad） |
| `autoStart` | false | — | 开机自启（HKCU Run，值名 `TidePet`） |
| `liveMirrorEnabled` | false | — | 直播镜像窗（供 OBS / 直播姬窗口采集） |
| `lastSettingsTab` | 0 | 0 ~ 2 | 设置面板上次页签 |
| `activeCharacter` | `""` | — | 角色包 id；留空时读取 `characters/active.txt`，再否则用占位团子 |

托盘 / 右键菜单：互动一下、暂停·隐藏、调头、随机换位置、完全穿透、设置、退出（退出先播 Outro，再点一次立即退出）。

---

## 音频监听与律动

- 会话监听：枚举渲染会话（默认设备），读设备混音峰值，约 4Hz 轮询；白名单模式下命中列表内进程才算"在放音乐"，关闭白名单则任何播放中的程序都算。
- 节拍分析：WASAPI Loopback 捕获设备混音格式，降混单声道；Hann 窗频谱通量起音检测 + 70~180 BPM 自相关 + 长窗投票 + PLL 相位追踪，输出 `Bpm / Phase / Confidence / LastBeatMs`。
- 置信度低于门限时，律动动画按各帧 `durationsMs` 自播、不对齐相位，避免乱跳。
- 设备、格式或权限异常一律静默降级为"无音频"，不影响主循环。不记录听歌内容，不落盘任何音频。

---

## 更新器与仓库配置

- 唯一联网入口是用户手动点击「检查更新」（设置面板「系统与更新」页签）。
- 只解析 GitHub Releases 的 `latest` 重定向（不调用 API），仅允许 `github.com` / `objects.githubusercontent.com` 域名；下载后按 `checksums.txt` 校验 SHA-256，校验失败拒绝更新。
- 仓库地址不写死：默认取编译期注入的元数据 `TidePetRepository`——`src/TidePet.App/TidePet.App.csproj` 中为 `<TidePetRepository>Lh1314-China/TidePet</TidePetRepository>`；CI 已用 `-p:TidePetRepository=${{ github.repository }}` 自动注入。

---

## 里程碑状态

| 里程碑 | 内容 | 状态 |
| --- | --- | --- |
| M1 | 窗口 + 扫描 + 轮廓 + 爬行（占位团子能爬） | 已完成 |
| M2 | 拖拽 / 甩出 / 掉落 / 眩晕 / 窗口跟随 | 已完成 |
| M3 | 角色包加载 + 全部状态 + 设置托盘 | 已完成 |
| M4 | 音频会话 + BPM 踩点 | 已完成 |
| M5 | 多屏 / 全屏 / 直播镜像 / 更新器 / CI / 打包 | 已完成 |

### 尚未在 Windows 实机验证的部分

以下环节在开发环境（非 Windows）无法运行验证，需要在 Windows 上按「手动冒烟清单」实测：

- WPF 窗口的实际呈现、命中测试与 VSync 渲染时序。
- Win32 / DWM / Shell / 显示器 API 的真实返回值与过滤效果。
- WASAPI 会话枚举、Loopback 采集与 BPM 精度（逻辑层 DSP 已用合成 click track 覆盖）。
- 两种发布包的实际体积与双击运行。

### 待办

- `audioWhitelistApps` 预设需在 Windows 上核对各音乐客户端的真实可执行文件名后定稿。
- 手动冒烟清单（见工程方案 §6.2）需在 Windows 上逐条过一遍并记录结果。

---

## 许可

见 `LICENSE`。
