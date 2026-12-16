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

RWML-Win 是 [RWPP-Team/RWML](https://github.com/RWPP-Team/RWML) 的 Windows 图形启动器，负责启动游戏、管理扩展、配置 JVM 和准备 Java 运行时。RWML 引擎的版本、扩展 API 和仓库以 [RWML 主仓库](https://github.com/RWPP-Team/RWML) 为准。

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
- **Steam 会话模式**：由 Steam 拉起时同样先打开启动器窗口，游戏就绪后窗口默认隐藏，进程在后台保持会话，Steam 的计时和游戏内覆盖层都不受影响。
- **可跳过启动界面**：启动参数加 `--rwml-no-launcher` 时不显示启动器窗口，直接进入游戏，进程仍常驻到游戏退出。
- **中英双语界面**：跟随设置切换，扩展信息与游戏状态实时刷新。

## 使用方法

### 1. 安装

从 [Releases](https://github.com/muqing153/RWML-Win/releases) 下载并运行 `RWML-Setup.exe`。这是一个可单独分发的 Windows x64 安装程序。

安装器会检查 x64 .NET 10 Desktop Runtime。缺少兼容版本时，它会从微软下载、校验并安装运行时，界面显示下载和安装进度。安装需要管理员权限，下载运行时需要联网。安装后可从开始菜单打开 **RWML-Win**。安装界面会根据 Windows 的显示语言选择简体中文、繁体中文或英文。可勾选“创建桌面快捷方式”，默认不勾选。

安装包只部署 Launcher。首次打开时，启动器会定位游戏，也可以在“设置”里手动选择游戏目录。

### 2. 启动游戏

在开始菜单打开 **RWML-Win**，进入启动页并点击“启动游戏”。缺少 Java 25 时，启动器会在首次启动游戏时提示并下载。

### 3. 启动器界面

- **启动**：查看游戏与扩展状态、选择扩展版本、启动游戏，调整 `-Xmx` / `-Xms` / `-Xss`（留空使用默认值，保存后下次启动生效）。
- **扩展**：从 Windows 文件资源管理器将一个或多个 `.jar` 扩展或 `.zip` 扩展包拖到启动器任意页面即可导入，其他文件会被忽略。也可以通过“导入”选择扩展或扩展包。支持启用、禁用、移除扩展，依赖缺失或版本不满足时会给出提示，改动在重启游戏后生效。
- **仓库**：浏览和下载扩展仓库中的扩展，下载后可直接安装。
- **设置**：切换语言、安装或检测 Java 运行时、更换游戏目录、打开日志与数据目录。
- **关于**：版本信息与上游链接。

### 4. 更新与卸载

运行新版 `RWML-Setup.exe` 更新 Launcher。在 Windows 的“已安装的应用”中可以卸载 **RWML-Win**。

## RWML 引擎（game-lib.jar）

需要 RWML 引擎时，从 [RWPP-Team/RWML Releases](https://github.com/RWPP-Team/RWML/releases) 获取官方发布的 `game-lib.jar`。

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `RWML.Win.Core` | `Rwml.Win.Core.dll` | 核心逻辑：游戏定位、安装与恢复、扩展加载与依赖解析、版本约束、仓库客户端、Java 运行时供给、启动计划 |
| `RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF 启动器，基于 WPF-UI（Fluent 风格），含启动、扩展、仓库、设置、关于五个页面 |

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
└─ RWML.Win.Launcher/             Fluent 启动器
│  └─ Localization/               中英文资源（.resx）与语言偏好
```

## 构建与发布

普通构建使用 Windows 和 `global.json` 指定的 .NET SDK。

```powershell
dotnet build RWML-Win.sln
```

在 Rider 中运行共享配置 **Publish Launcher Installer**。也可以在仓库根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Publish-Launcher.ps1
```

脚本使用 .NET SDK 构建启动器，通过 NuGet 还原 WiX 构建工具，并缓存用于编译原生窗口组件的 TinyCC。可在 [HTML 界面参考](installer/design/installer-reference.html) 中预览布局。最终产物为 `public/RWML.Win.Launcher/RWML-Setup.exe`。该文件内置 Launcher 的 Windows Installer 程序包。中间产物位于 `artifacts/installer/`。默认产物未签名。

## 运行时数据

安装与启动过程中产生的文件都在游戏目录内：

| 路径 | 内容 |
| --- | --- |
| `data/` | 启动日志 `rwml-win.log`、扩展状态、仓库地址 `repository.properties` 等 |
| `extensions/` | 已安装的扩展 |
| `rwml-runtime/` | 启动器下载的 Java 运行时 |
| `game-lib.jar.original` | 原版引擎备份（旧版安装保留） |
| `Rusted Warfare.exe.rwml-original` | 原版可执行文件备份 |

## 链接

- RWML 主仓库（引擎本体）：https://github.com/RWPP-Team/RWML
- RWML 发行版（`game-lib.jar`）：https://github.com/RWPP-Team/RWML/releases
- 扩展仓库：https://rwpp-team.top

## 许可

本项目基于 Apache License 2.0 发布，完整协议见 [LICENSE](https://github.com/RWPP-Team/RWML/blob/master/LICENSE)。

Copyright &copy; 2026 RWPP-Team.
