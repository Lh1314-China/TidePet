# 潮宠 TidePet · 底座交接说明（v0.1）

本文件面向接手后续工作的人（含美术侧「美术侧」与验收方），说明底座 v0.1 的工程结构、构建与打包方式、尚未在真机验证的部分、已知问题，以及「只放角色包即可换皮」的接入方式。

本仓库只含**底座（引擎）**，即全部引擎能力，不含角色美术。无角色包时代码绘制的占位团子可跑通全部状态与交互。

---

## 一、三工程结构与职责

| 工程 | 目标框架 | 职责 | 约束 |
| --- | --- | --- | --- |
| `src/TidePet.Core` | `net10.0` | 几何（轮廓引擎）、仿真状态机、渲染快照、窗口运动跟踪、角色包解析、帧条库、设置模型、音频 DSP（起音 / BPM / PLL） | **不得引用 WPF / WinForms / Win32 或任何平台包**；平台能力经 `Contracts/` 注入；可在非 Windows 平台真编译真测试 |
| `src/TidePet.App` | `net10.0-windows` | 窗口与渲染（宠物窗、绘制画布、直播镜像窗）、原生互操作（User32 / DWM / Shell / 显示器 / WASAPI）、设置面板与托盘、更新器 | 只做宿主层与 UI；业务判定全部来自 Core；运行期**零第三方 NuGet 依赖** |
| `tests/TidePet.Core.Tests` | `net10.0` | 纯逻辑层单元测试（几何 / 状态机 / 时间线 / 设置 / DSP） | 测试工程是**唯一**允许引用第三方包（xUnit 等）的工程 |

目录骨架：

```
src/TidePet.Core/{Geometry,Simulation,Content,Settings,AudioDsp,Contracts}
src/TidePet.App/{Native,UI,UI/Controls,Update}
tests/TidePet.Core.Tests/
characters/       角色包目录（引擎只认这个格式，不硬编码任何角色名）
tools/            打包脚本 pack.ps1 + 示例包生成脚本 gen_sample_pack.py
docs/             文档（含本交接说明与 Windows 冒烟清单）
.github/workflows/release.yml  CI：构建 + 测试 + 两种包 + 校验和
```

设计原则：**纯逻辑层与宿主层分离**。所有涉及 WPF / Win32 / WASAPI 的调用都通过接口注入 Core，测试用假实现驱动，因此状态机、物理、时间线、BPM 都能在无 Windows 环境自动跑。

---

## 二、构建 / 测试 / 打包命令

### 2.1 非 Windows 环境（交叉编译验证）

`TidePet.App.csproj` 已内置 `EnableWindowsTargeting=true`，因此在非 Windows 主机上也能编译 Windows 目标（只能编译，不能运行）。

```bash
# 纯逻辑层：真编译、真测试（无需 Windows）
dotnet build src/TidePet.Core/TidePet.Core.csproj -warnaserror
dotnet test  tests/TidePet.Core.Tests/TidePet.Core.Tests.csproj

# WPF 主程序的交叉编译验证（仅验证编译通过）
dotnet build src/TidePet.App/TidePet.App.csproj -p:EnableWindowsTargeting=true -warnaserror

# 全量（依次串行执行，勿并行）
dotnet build TidePet.sln -warnaserror
```

> 若 `dotnet` 不在 PATH 中，先把 SDK 目录加入 PATH（如 `export PATH="$HOME/.dotnet:$PATH"`），路径按本机实际位置调整。

### 2.2 Windows 正式构建 / 测试 / 运行

```powershell
dotnet build TidePet.sln -c Release -warnaserror
dotnet test  tests/TidePet.Core.Tests/TidePet.Core.Tests.csproj -c Release
dotnet run   --project src/TidePet.App/TidePet.App.csproj
```

### 2.3 Windows 打包（两种发布包）

```powershell
dotnet publish src/TidePet.App/TidePet.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/selfcontained
dotnet publish src/TidePet.App/TidePet.App.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o dist/framework

pwsh ./tools/pack.ps1 -Version 0.1.0 -SelfContainedDir dist/selfcontained -FrameworkDir dist/framework -OutputDir dist
```

产出（更新器按此命名抓取）：

- `TidePet-<版本>-win-x64.zip`（自包含，目标 ≤ 70MB）
- `TidePet-<版本>-win-x64-framework.zip`（依赖运行时，目标 ≤ 3MB）
- `checksums.txt`（SHA-256 校验表，校验失败拒绝更新）

### 2.4 CI

`.github/workflows/release.yml` 在 push 形如 `v*` 的 tag（或手动触发 `workflow_dispatch`）时，于 `windows-latest` 上还原、构建（`-warnaserror`）、跑逻辑层单测、发布两种包、生成校验和并上传；打 tag 时另建 Release。仓库尚未接入远端，CI 未真实触发过。

---

## 三、TidePetRepository 的注入位置（Lh1314-China/TidePet）

仓库地址不写死在代码里，走编译期元数据注入：

- 默认值定义在 `src/TidePet.App/TidePet.App.csproj`：

  ```xml
  <TidePetRepository Condition="'$(TidePetRepository)' == ''">Lh1314-China/TidePet</TidePetRepository>
  <AssemblyMetadata Include="TidePetRepository" Value="$(TidePetRepository)" />
  ```

- 更新器读取方式：`src/TidePet.App/Update/AppUpdater.cs` 通过 `AssemblyMetadataAttribute` 读 `TidePetRepository`，缺失时回退占位 `OWNER/TidePet`。
- CI 覆盖方式：`.github/workflows/release.yml` 的两条 `dotnet publish` 已带 `-p:TidePetRepository=${{ github.repository }}`。

仓库已建在 `Lh1314-China/TidePet`；如需换仓库只需改 `TidePet.App.csproj` 这一处，CI 会用 `-p:TidePetRepository=${{ github.repository }}` 覆盖。

---

## 四、Windows 真机待验证的 5 项

以下环节在非 Windows 开发环境无法运行验证，需按 `docs/SMOKE-TEST.md` 实测：

1. WPF 窗口的实际呈现、命中测试与 VSync 渲染时序。
2. Win32 / DWM / Shell / 显示器 API 的真实返回值与过滤效果。
3. WASAPI 会话枚举、Loopback 采集与 BPM / 相位精度（逻辑层 DSP 目前只用合成 click track 覆盖）。
4. 两种发布包的实际体积与双击运行（含无 .NET 环境运行自包含包）。
5. 手动冒烟清单（方案 §6.2）逐条执行并归档记录。

---

## 五、已知问题

1. **`audioWhitelistApps` 预设待真机核对**：内置预设（网易云、QQ 音乐、Spotify、酷狗、Apple Music 等）基于常见进程名整理，未在 Windows 上核对各客户端真实可执行文件名，需实测后定稿；列表可在设置面板手动增删。
2. **`characters/sample_pack` 为占位素材**：20 条帧条 PNG 由 `tools/gen_sample_pack.py` 程序化绘制的原创抽象团子生成，仅用于验证「放包即换皮」链路，**不是美术交付物**；美术侧的正式角色包放入后即替换。
3. **`obj` 并行构建冲突需串行**：同一工程的 `obj` 目录被两个 `dotnet build` 并行争用，会产生 `CS1061` 一类假报错（曾出现过一次）。**务必串行构建**；若已出现假报错，清掉 `obj` / `bin` 后干净重建即可确认。
4. **WPF 未在 Windows 实机运行过**：本环境只能交叉编译，`TidePet.App` 的运行时行为需真机验证。
5. **仓库已建**：`Lh1314-China/TidePet`；CI 会随首个版本 tag 触发，发布前以实际运行结果为准。

---

## 六、换美术侧的角色包（放进目录即可，无需改引擎）

引擎与美术侧的唯一接口是角色包格式，**不含任何角色名、角色特定尺寸或动作名**，一切以 `clips.json` 为准。

目录结构：

```
characters/<packId>/
├─ character.json        包元信息（id / displayName / author / version / standingHeightPx / anchor）
├─ clips.json            动画清单（每条 clip 的 file / category / 帧规格 / durationsMs / loop 等）
└─ clips/<clipId>.png    每个动画一条横向帧条，透明 PNG，角色底边中心为锚点
```

接入步骤：

1. 把 `characters/<id>/` 整个目录复制进仓库的 `characters/` 下。
2. 指定生效的包：设置项 `activeCharacter` 填该包 `id`，或写入 `characters/active.txt`；两者都没有时用占位团子。
3. 引擎启动自动扫描 `characters/`，加载校验通过即生效——**不需要改一行引擎代码**。

必填最小集合：`crawl` + `music`×2 + `toast`×3 + `result`×6；其余类别（`intro` / `outro` / `drag` / `fall` / `dizzy` / `call`）可缺省，缺省时回退到爬行首帧（`dizzy` 仍绘制眩晕星）。单帧上限 1024×1024，整包 ≤ 64MB。

---

## 七、合规与许可

- 全新原创实现，不使用任何现有游戏 / 动漫 IP 素材；未复制任何第三方项目的源码、文档、素材、命名或界面文案。
- 运行期零第三方 NuGet 依赖；唯一联网入口为用户手动点击「检查更新」。
- 配置固定写入 `%LocalAppData%\TidePet\settings.json`，不写死其它本机路径。
- 许可协议见 `LICENSE`（MIT，Copyright (c) 2026 TidePet Project；如需改协议由项目负责人拍板后替换）。
