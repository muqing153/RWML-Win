<div align="center">

<img src="RWML.Win.Launcher/Assets/rwml.ico" width="80" alt="RWML" />

# RWML for Windows

铁锈战争的 Windows 图形启动器

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?logo=windows&logoColor=white)
![WPF-UI](https://img.shields.io/badge/UI-WPF--UI%204.3-5C2D91)
![License](https://img.shields.io/badge/license-Apache--2.0-blue)

</div>

---

## 关于

RWML-Win 用于集中管理电脑上的多个《铁锈战争》安装。你可以添加 Steam 版或本地游戏，启动原版游戏，也可以为指定游戏安装 RWML 引擎、管理扩展和配置 Java。启动页会显示加载进度并保留本次启动日志。[RWML 引擎项目](https://github.com/RWPP-Team/RWML)

## 快速开始

1. 在 Windows x64 上运行发布页提供的安装包，安装后从开始菜单打开 **RWML-Win**。启动器需要 x64 .NET 10 Desktop Runtime。请按对应版本的发行说明选择安装包。[RWML-Win 发布页](https://github.com/muqing153/RWML-Win/releases)
2. 在「启动游戏」页点击「自动检测添加游戏」，从检测结果选择要添加的安装。也可以点击「添加游戏」手动选择游戏目录。若检测到入口 EXE 曾被旧版 RWML 替换，需要先从备份还原原版入口。
3. 在游戏卡片的右键菜单中选择「设为默认游戏」。拖入扩展包时，启动器会将默认游戏作为导入目标。
4. 如果要使用扩展，展开对应游戏卡片，点击「安装/更新RWML引擎」，选择安装最新引擎或导入本地 `game-lib.jar`。引擎安装按游戏目录生效。[RWML 引擎发行版](https://github.com/RWPP-Team/RWML/releases)
5. 点击卡片上的「启动游戏」。RWML 游戏需要 Java 25 或更高版本，启动器会按配置选择 Java，并在需要时准备运行时。

## 启动器界面

| 页面 | 可执行的操作 |
| --- | --- |
| 启动游戏 | 添加、命名和管理游戏，安装或移除 RWML 引擎，选择拓展来源和 Java，配置 `-Xmx`、`-Xms`、`-Xss`，查看启动进度与日志 |
| 扩展管理 | 管理全局扩展与各游戏的本地扩展。可以导入 `.jar` 或 `.zip`、启用、禁用和移除扩展，处理依赖和版本冲突 |
| 浏览插件 | 搜索仓库中的扩展，选择安装目标，检查并安装扩展更新 |
| 设置 | 检查启动器更新，设置主题、语言、全局 Java 和拓展仓库地址，查看启动器日志 |
| 关于 | 查看启动器版本、当前 RWML-Win 安装路径，以及 RWML-Win 和 RWML 两个项目链接 |

展开游戏卡片可打开游戏目录、数据目录和日志。启动过程中可以选择「取消启动」。游戏就绪后可从启动器选择「关闭游戏」，确认弹窗会提醒先保存进度。启动日志保留到下一次启动。「设置」中的「游戏运行时保持启动器可见」控制游戏就绪后的窗口显示。

拓展可按游戏选择本地或全局来源。未安装 RWML 引擎的游戏会显示安装提示，其拓展操作处于禁用状态。移除某个游戏的 RWML 引擎时，启动器会校验并还原 `game-lib.jar.original`，然后停用该游戏的拓展功能。扩展改动在下次启动游戏时生效。

## Steam 游戏入口

在检测为 Steam 安装的游戏卡片中，展开并切换「接管 Steam 游戏入口」。点击「确定」后，启动器会为当前 Steam 账号写入或移除 RWML 启动选项。Steam 正在运行时，启动器会先正常退出 Steam，更新配置后再打开 Steam。写入遇到权限限制时，Windows 会请求管理员授权。

从 RWML-Win 点击「启动游戏」时，已接管的游戏会通过 Steam 拉起。启动器继续显示进度和日志，并提供取消启动与关闭游戏操作。接管通过 Steam 启动选项生效。旧版接管留下的替换入口需要先从备份还原。

## 更新与卸载

打开「设置 → 启动器更新」，点击「检查更新」。启动器会读取 RWML-Win 的最新正式发行版，发现新版时可查看发行说明。正式发行版提供可校验的 `RWML-Win-x64.msi` 时，可以点击「下载并安装」。[RWML-Win 发布页](https://github.com/muqing153/RWML-Win/releases)

下载进度显示在设置页，下载期间可以取消。安装包通过 SHA-256 和数字签名校验后，启动器会退出，由 Windows Installer 在后台静默升级，安装成功后自动打开启动器。游戏运行期间可以先下载，退出游戏后点击「安装并重启」。缺少应用内升级包的版本可以按发布页说明手动安装。要卸载启动器，请在 Windows 的「已安装的应用」中找到 **RWML-Win**。

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `RWML.Win.Core` | `Rwml.Win.Core.dll` | 游戏定位、引擎安装与还原、扩展依赖与仓库、Java 运行时和进程监控 |
| `RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF-UI 界面、游戏管理、Steam 接管和启动器更新 |

启动 RWML 游戏时，启动器为子进程设置 `RWML_EXTERNAL_LAUNCHER=1`，并读取标准输出中的 `[rwml:1]` JSON 事件。扩展和引擎加载分别占进度条的 0–60% 和 60–99%，收到 `ready` 后显示 100%。旧版引擎的加载进度通过日志解析。启动参数 `--rwml-no-launcher` 可直接进入游戏，启动进程会保留到游戏退出。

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
├─ RWML.Win.Launcher/
│  ├─ Pages/                      启动、扩展、设置等页面
│  ├─ Services/                   Steam 接管、日志与启动器更新
│  └─ Localization/              中英文资源与语言偏好
└─ scripts/                       安装包构建脚本
```

## 构建与发布

普通构建使用 Windows 和 `global.json` 指定的 .NET SDK。项目面向 .NET 10，SDK 优先使用可用的 .NET 10 版本，并可回退到更高主版本。

使用 Visual Studio 2026 打开 `RWML-Win.sln`。如需补装 WPF 开发工具，可在 Visual Studio Installer 中导入仓库根目录的 `.vsconfig`。在启动工具栏选择「RWML Win」，按 F5 调试启动器。

如果要直接发布启动器，在 `RWML.Win.Launcher` 项目的「发布」界面选择 `Launcher-win-x64`。配置会生成依赖 .NET 10 x64 桌面运行时的文件夹发布产物，输出到 `artifacts/publish/win-x64/`。

```powershell
dotnet build RWML-Win.sln
```

打包脚本需要 `installer/Launcher/Launcher.wixproj` 和 `installer/Bundle/Bundle.wixproj`。此工作区缺少这两个 WiX 工程，生成安装包前需要补齐。工程齐备后，可以在 Rider 中运行共享配置 **Publish Launcher Installer**，也可以在仓库根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Publish-Launcher.ps1
```

首次安装包输出到 `public/RWML.Win.Launcher/RWML-Setup.exe`。要生成应用内升级包，请准备 `signtool.exe` 和代码签名证书，并向打包脚本传入 `-UpdateSigningCertificateThumbprint`。脚本会在 `artifacts/installer/` 下输出已签名的 `RWML-Win-x64.msi`。将该文件上传到版本对应的 RWML-Win GitHub Release，供启动器检测和下载。

## 运行时数据

| 位置 | 内容 |
| --- | --- |
| `%LOCALAPPDATA%\RWML-Win\launcher.properties` | 游戏列表、默认游戏和启动器偏好 |
| 游戏目录下的 `data/` | 游戏启动日志 `rwml-win.log`、JVM 参数和扩展状态 |
| 游戏目录下的 `extensions/` | 该游戏的本地扩展 |
| 启动器安装目录下的 `extensions/` | 全局扩展 |
| 游戏目录下的 `game-lib.jar.original` | 安装 RWML 引擎时保留的原版引擎备份 |
| 游戏目录下的 `*.exe.rwml-original` | 旧版入口接管留下的原版 EXE 备份 |

## 链接

- [RWML-Win 启动器发布页](https://github.com/muqing153/RWML-Win/releases)
- [RWML 引擎项目](https://github.com/RWPP-Team/RWML)
- [RWML 引擎发行版](https://github.com/RWPP-Team/RWML/releases)
- [扩展仓库](https://rwpp-team.top)

## 许可

本项目基于 Apache License 2.0 发布，完整协议见 [LICENSE](https://github.com/RWPP-Team/RWML/blob/master/LICENSE)。

Copyright &copy; 2026 RWPP-Team.
