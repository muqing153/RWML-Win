<div align="center">

<img src="RWML.Win.Launcher/Assets/rwml.ico" width="80" alt="RWML" />

# RWML for Windows

RWML 的 WinUI 风格启动器

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?logo=windows&logoColor=white)
![WPF-UI](https://img.shields.io/badge/UI-WPF--UI%204.3-5C2D91)
![License](https://img.shields.io/badge/license-Apache--2.0-blue)

</div>

---

## 关于

RWML-Win 是 [RWPP-Team/RWML](https://github.com/RWPP-Team/RWML) 在 Windows 上的外壳，不会修改也**不包含** RWML 引擎本体。

上游 RWML 是用 Java 编写的游戏加载器，通过替换 `game-lib.jar` 提供扩展、混入（mixin）与界面框架。本仓库只负责 Windows 侧的三件事：

- 把原版 `game-lib.jar` 换成 RWML 版本，并将 `Rusted Warfare.exe` 替换为启动垫片，原文件备份为 `.original` / `.rwml-original`；
- 提供图形启动器，用于管理扩展、选择 JVM 参数、准备 Java 运行时；
- 安装完成后不改变原有习惯——在 Steam 点“开始游戏”或双击桌面图标，都会先经过启动器再进入游戏。

引擎的版本、扩展 API、扩展仓库等能力以 [RWML 主仓库](https://github.com/RWPP-Team/RWML) 为准。

## C# 加载界面

Windows 启动器只为游戏子进程设置 `RWML_EXTERNAL_LAUNCHER=1`。配套 RWML 引擎通过标准输出发送以 `[rwml:1] ` 开头的单行 JSON，使用 `progress`、`ready` 和 `error` 事件。启动页将扩展和引擎进度分别映射到 0–60% 和 60–99%，收到 `ready` 后显示 100% 并隐藏。点击“取消启动”可结束本次启动的游戏进程树。

从 IDE 或安装后的启动器启动 RWML 时，C# 会先准备 Java 25，再直接启动游戏 JVM，跳过原生程序自带的低版本 Java。旧版 RWML 1.0.5 也能跳过运行时准备窗口，但仍按旧版日志判断加载进度。精确的引擎就绪事件和其他 Swing 窗口的关闭需要配套的 `game-lib.jar`。原版游戏继续使用原生程序。

## 功能

- **保持启动器可见**：在“设置”开启“游戏运行时保持启动器可见”。默认关闭。游戏运行时关闭窗口只会隐藏启动器，重新打开可唤回窗口。如果游戏退出时窗口仍可见，就能直接再次启动。
- **防止重复启动**：同一 Windows 会话内只允许一个新版启动器和一个游戏实例。启动前会检查原生游戏进程和 Java 游戏入口。

- **自动定位游戏**：扫描 Steam 库、卸载注册表和常见安装路径；找不到时也可以手动指定目录。
- **扩展管理**：导入扩展 jar 或扩展包，解析扩展之间的依赖与最低 RWML / Java 版本要求，支持启用、禁用、移除，扩展变更在重启后生效。
- **扩展仓库**：从配置的索引浏览、搜索和下载扩展，支持分卷归档与校验。
- **JVM 参数**：在启动页设置 `-Xmx`、`-Xms`、`-Xss`，留空则使用默认值。
- **Java 运行时**：优先使用游戏目录下的运行时或系统已装 JDK；缺失时从清华镜像或 Adoptium 下载 Java 25。
- **备份与恢复**：安装过程保留原版文件，随时可以还原成未安装 RWML 的状态。
- **Steam 会话模式**：由 Steam 拉起时同样先打开启动器窗口，游戏就绪后窗口默认隐藏，进程在后台保持会话，Steam 的计时和游戏内覆盖层都不受影响。
- **可跳过启动界面**：启动参数加 `--rwml-no-launcher` 时不显示启动器窗口，直接进入游戏，进程仍常驻到游戏退出。
- **中英双语界面**：跟随设置切换，扩展信息与游戏状态实时刷新。
- **运行中可更新**：启动器窗口开着时也能重新安装或修复，安装后重启启动器即可使用新版本。

## 使用方法

### 1. 安装

从 [Releases](https://github.com/muqing153/RWML-Win/releases) 下载 `RWML-Setup.exe` 并双击运行。安装器会自动探测游戏目录，也可以手动选择或浏览。

安装过程会完成三件事：

1. 备份原版 `game-lib.jar` 与游戏可执行文件；
2. 写入 RWML 启动器（Steam 与桌面快捷方式今后都从这里进入）；
3. 放置 RWML 引擎 `game-lib.jar`，来源见下文“RWML 引擎”。

首次安装可以选择把 Java 25 预装到游戏目录，也可以让启动器在首次启动时自动准备。

### 2. 启动游戏

- **从 Steam 启动**：Steam 拉起的是启动器垫片，会先打开 RWML 启动器；游戏就绪后窗口默认隐藏，进程保持到游戏退出，Steam 的计时与覆盖层正常。
- **直接双击图标**：会先打开启动器窗口，点“启动游戏”后窗口关闭，游戏继续运行。
- **跳过启动器界面**：在 Steam 的“启动选项”里加上 `--rwml-no-launcher`，启动器不再显示窗口，直接启动游戏；该模式下错误只写入 `data/rwml-win.log`，不弹窗。进程仍会保持到游戏退出，Steam 计时与覆盖层不受影响。

首次启动若缺少 Java 25，启动器会提示并自动下载；窗口保持打开即可。

### 3. 启动器界面

- **启动**：查看游戏与扩展状态、选择扩展版本、启动游戏，调整 `-Xmx` / `-Xms` / `-Xss`（留空使用默认值，保存后下次启动生效）。
- **扩展**：从 Windows 文件资源管理器将一个或多个 `.jar` 扩展或 `.zip` 扩展包拖到启动器任意页面即可导入，其他文件会被忽略。也可以通过“导入”选择扩展或扩展包。支持启用、禁用、移除扩展，依赖缺失或版本不满足时会给出提示，改动在重启游戏后生效。
- **仓库**：浏览和下载扩展仓库中的扩展，下载后可直接安装。
- **设置**：切换语言、安装或检测 Java 运行时、更换游戏目录、打开日志与数据目录。
- **关于**：版本信息与上游链接。

### 4. 更新与恢复

- **更新 RWML**：运行新版 `RWML-Setup.exe` 重新安装即可。启动器正在运行也没关系，安装器会替换入口并在下次启动时生效。
- **仅更新启动器**：在安装程序中选择「仅安装或更新启动器」，即可安装或更新 Windows 启动器入口，并保留现有引擎和 Java。命令行仍支持 `RWML-Setup.exe --repair --dir <游戏目录>`。
- **恢复原版**：`RWML-Setup.exe --restore --dir <游戏目录>` 还原 `game-lib.jar` 与可执行文件，回到未安装 RWML 的状态。

### 命令行

安装器同样支持命令行，便于脚本部署：

```text
RWML-Setup.exe [--install|--repair|--restore] [--dir <游戏目录>]
  --detect            定位游戏并输出目录
  --install, --silent 安装启动器、Steam 垫片与 RWML 引擎
  --repair            仅重装启动器与 Steam 垫片
  --restore           恢复原版 game-lib.jar 与可执行文件
  --jar <路径>        使用本地的 game-lib.jar
  --download          从 GitHub 下载最新 game-lib.jar
  --embedded          使用安装包内置的 game-lib.jar（离线）
  --tag <标签>        下载指定 GitHub 发行版
  --java              预先安装 Java 25 到游戏目录
```

不带参数时打开安装界面。安装包内置引擎时会优先离线使用；未内置或显式 `--download` 时从 GitHub 下载，并对照 `SHA256SUMS.txt` 校验，校验不通过的归档不会被写入。

启动器（游戏入口 `RWML.Launcher.exe`）另外识别一个参数：

```text
--rwml-no-launcher   跳过启动器界面，直接启动游戏（也可写在 Steam 的启动选项里）
```

传入后启动器不显示窗口，错误只记录到 `data/rwml-win.log`；进程会保持到游戏退出，Steam 计时与覆盖层照常。

## RWML 引擎（game-lib.jar）

**本仓库不提供引擎二进制，也不应从本仓库自行编译产物安装。** `game-lib.jar` 需要从 RWML 官方获取：

- 安装器默认从 [RWPP-Team/RWML Releases](https://github.com/RWPP-Team/RWML/releases) 下载对应版本的 `game-lib.jar`，并使用发行版附带的 `SHA256SUMS.txt` 校验；
- 手动安装时可从同一 Releases 下载 `game-lib.jar`，用 `RWML-Setup.exe --install --jar <路径>` 指定；
- 发布者打包安装器时可以把官方引擎内置进 exe（`--embedded` 或构建时传入 `-p:GameLibPath=...`），实现离线安装。

请勿使用来源不明的 `game-lib.jar`，也不要替换成自行修改的构建版本，否则扩展接口与校验都可能失效。

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `RWML.Win.Core` | `Rwml.Win.Core.dll` | 核心逻辑：游戏定位、安装与恢复、扩展加载与依赖解析、版本约束、仓库客户端、Java 运行时供给、启动计划 |
| `RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF 启动器，基于 WPF-UI（Fluent 风格），含启动、扩展、仓库、设置、关于五个页面；安装后取代游戏可执行文件，成为 Steam 与桌面快捷方式的入口 |
| `RWML.Win.Setup` | `RWML-Setup.exe` | 安装程序，提供图形界面与命令行两种模式，发布版内置启动器载荷 |

## 目录结构

```text
RWML-Win/
├─ Directory.Build.props          公共编译属性与版本号
├─ RWML.Win.Core/
│  ├─ Config/                     启动器配置、JVM 参数
│  ├─ Extensions/                 扩展发现、依赖解析、扩展包导入、状态存储
│  ├─ Game/                       游戏定位、安装/恢复、payload 校验、Java 运行时
│  ├─ Launch/                     启动计划、游戏会话与进程监控
│  ├─ Repository/                 扩展仓库索引、下载与校验
│  └─ Versions/                   版本号与版本约束
├─ RWML.Win.Launcher/             Fluent 启动器
│  └─ Localization/               中英文资源（.resx）与语言偏好
└─ RWML.Win.Setup/                安装器（窗口、命令行、确认对话框）
```

## 构建

需要 .NET 10 SDK 和 Windows 环境：

```bash
dotnet build RWML.Win.Core/RWML.Win.Core.csproj
dotnet build RWML.Win.Launcher/RWML.Win.Launcher.csproj
dotnet build RWML.Win.Setup/RWML.Win.Setup.csproj
```

Setup 项目在编译前会自动把启动器发布为单文件并打包成 `RWML.Win.Setup/obj/payload/rwmlpayload.launcher.zip` 嵌入自身，因此单独 `dotnet build` 也能得到可用的安装程序（首次构建会多花一点时间，之后命中缓存会跳过）。启动器源码变更后会自动重新打包。该缓存位于中间目录，`dotnet clean` 后会自动重建，仓库根目录不会残留构建产物。

在 Rider 中重新加载项目后，从运行配置下拉菜单选择 `Setup` 或 `Setup-net` 并运行。两个配置都发布 Release、win-x64 单文件到仓库根目录的 `public/`。

| Rider 发布配置 | 产物 | .NET 10 Desktop Runtime |
| --- | --- | --- |
| `Setup` | `public/RWML-Setup.exe` | 使用目标机器已安装的 x64 运行时 |
| `Setup-net` | `public/RWML-Setup-net.exe` | Setup 自带 .NET，可以在未安装运行时的机器上启动。如果启动器需要的系统运行时缺失，Setup 会从微软下载安装、显示进度，再打开 RWML 安装界面。首次安装运行时需要联网和管理员授权 |

这两个 Rider 发布配置也可以从命令行运行。

```powershell
dotnet publish RWML.Win.Setup/RWML.Win.Setup.csproj -p:PublishProfile=Setup
dotnet publish RWML.Win.Setup/RWML.Win.Setup.csproj -p:PublishProfile=Setup-net
```

两个版本都包含启动器。要同时内置 RWML 引擎，可在对应的 `RWML.Win.Setup/Properties/PublishProfiles/*.pubxml` 文件内设置 `<GameLibPath>D:\build\game-lib.jar</GameLibPath>`，或在对应的发布命令后追加 `-p:GameLibPath=D:\build\game-lib.jar`。未内置时，Setup 会从 GitHub 下载引擎。

## 运行时数据

安装与启动过程中产生的文件都在游戏目录内：

| 路径 | 内容 |
| --- | --- |
| `data/` | 启动日志 `rwml-win.log`、扩展状态、仓库地址 `repository.properties` 等 |
| `extensions/` | 已安装的扩展 |
| `rwml-runtime/` | 安装器或启动器下载的 Java 运行时 |
| `game-lib.jar.original` | 原版引擎备份，`--restore` 时使用 |
| `Rusted Warfare.exe.rwml-original` | 原版可执行文件备份 |

## 链接

- RWML 主仓库（引擎本体）：https://github.com/RWPP-Team/RWML
- RWML 发行版（`game-lib.jar`）：https://github.com/RWPP-Team/RWML/releases
- 扩展仓库：https://rwpp-team.top

## 许可

本项目基于 Apache License 2.0 发布，完整协议见 [LICENSE](https://github.com/RWPP-Team/RWML/blob/master/LICENSE)。

Copyright &copy; 2026 RWPP-Team.
