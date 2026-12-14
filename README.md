<div align="center">

<img src="src/RWML.Win.Launcher/Assets/rwml.ico" width="80" alt="RWML" />

# RWML for Windows

Rusted Warfare 的 Windows 启动器：装上 RWML、管理扩展、调 JVM 参数，从 Steam 照常启动游戏。

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?logo=windows&logoColor=white)
![WPF-UI](https://img.shields.io/badge/UI-WPF--UI%204.3-5C2D91)
![License](https://img.shields.io/badge/license-Apache--2.0-blue)

</div>

---

## 关于

RWML（Rusted Warfare Mod Loader）本体是一个替换 `game-lib.jar` 的游戏加载器，用 Java 编写。这个仓库是它在 Windows 上的外壳，包含安装器和图形启动器两部分：

- **安装器**把原版 `game-lib.jar` 换成 RWML 版本，将 `Rusted Warfare.exe` 替换为启动垫片，原文件都以 `.original` / `.rwml-original` 后缀备份；
- **启动器**负责管理扩展（多个版本并存时选定其中一个）、准备 Java 运行时，并把 JVM 参数传下去；
- 安装完成后不需要改变原有习惯——在 Steam 里点“开始游戏”或双击桌面图标，都会先经过启动器再进入游戏。

## 功能

- **自动定位游戏**：扫描 Steam 库、卸载注册表和常见安装路径；找不到时也可以手动指定目录。
- **扩展管理**：导入扩展 jar 或扩展包，解析扩展之间的依赖与最低 RWML / Java 版本要求，支持启用、禁用、移除，扩展变更在重启后生效。
- **扩展仓库**：从配置的索引浏览、搜索和下载扩展，支持分卷归档与校验。
- **JVM 参数**：在启动页设置 `-Xmx`、`-Xms`、`-Xss`，留空则使用默认值。
- **Java 运行时**：优先使用游戏目录下的运行时或系统已装 JDK；缺失时从清华镜像或 Adoptium 下载 Java 25。
- **备份与恢复**：安装过程保留原版文件，随时可以还原成未安装 RWML 的状态。
- **Steam 会话模式**：由 Steam 直接拉起时不显示窗口，启动器在后台运行游戏并保持会话，Steam 的计时和游戏内覆盖层都不受影响。
- **中英双语界面**：跟随设置切换，扩展信息与游戏状态实时刷新。

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `src/RWML.Win.Core` | `Rwml.Win.Core.dll` | 核心逻辑：游戏定位、安装与恢复、扩展加载与依赖解析、版本约束、仓库客户端、Java 运行时供给、启动计划 |
| `src/RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF 启动器，基于 WPF-UI（Fluent 风格），含启动、扩展、仓库、设置、关于五个页面；安装后取代游戏可执行文件，成为 Steam 与桌面快捷方式的入口 |
| `src/RWML.Win.Setup` | `RWML-Setup.exe` | 安装程序，提供图形界面与命令行两种模式，发布版内置启动器载荷 |

## 目录结构

```text
RWML-Win/
├─ Directory.Build.props          公共编译属性与版本号
└─ src/
   ├─ RWML.Win.Core/
   │  ├─ Config/                  启动器配置、JVM 参数
   │  ├─ Extensions/              扩展发现、依赖解析、扩展包导入、状态存储
   │  ├─ Game/                    游戏定位、安装/恢复、payload 校验、Java 运行时
   │  ├─ Launch/                  启动计划、游戏会话与进程监控
   │  ├─ Localization/            中英文文案（.properties）
   │  ├─ Repository/              扩展仓库索引、下载与校验
   │  └─ Versions/                版本号与版本约束
   ├─ RWML.Win.Launcher/          Fluent 启动器（Pages/、Dialogs/、Assets/）
   └─ RWML.Win.Setup/             安装器（窗口、命令行、确认对话框）
```

## 安装

从 [Releases](https://github.com/RWPP-Team/RWML/releases) 下载 `RWML-Setup.exe`。双击打开图形界面，安装器会自动探测游戏目录，也可以手动选择或浏览。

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

## 构建

需要 .NET 10 SDK 和 Windows 环境：

```bash
dotnet build src/RWML.Win.Core/RWML.Win.Core.csproj
dotnet build src/RWML.Win.Launcher/RWML.Win.Launcher.csproj
dotnet build src/RWML.Win.Setup/RWML.Win.Setup.csproj
```

Setup 项目在编译前会自动把启动器发布为单文件并打包成 `artifacts/payload/rwmlpayload.launcher.zip` 嵌入自身，因此单独 `dotnet build` 也能得到可用的安装程序（首次构建会多花一点时间，之后命中缓存会跳过）。启动器源码变更后会自动重新打包。

要让安装程序**内置 RWML 引擎、离线安装**，构建时传入 `-GameLibPath` 指向一个 `game-lib.jar`：

```bash
dotnet publish src/RWML.Win.Setup/RWML.Win.Setup.csproj -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:GameLibPath=D:\build\game-lib.jar -o artifacts/RWML-Setup
```

不传 `GameLibPath` 时安装器不含引擎，运行时改为从 GitHub 下载。

产物为单文件 `RWML-Setup.exe`（framework-dependent，目标机需 .NET 10 Desktop Runtime）。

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

- RWML 主仓库：https://github.com/RWPP-Team/RWML
- 发行版下载：https://github.com/RWPP-Team/RWML/releases
- 扩展仓库：https://rwpp-team.top

## 许可

本项目基于 Apache License 2.0 发布，完整协议见 [LICENSE](https://github.com/RWPP-Team/RWML/blob/master/LICENSE)。

Copyright &copy; 2026 RWPP-Team.