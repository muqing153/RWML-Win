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

1. 在 64 位 Windows 10 或 11 上下载并运行 `RWML-Win-Setup-x64.exe`，同意 Windows 的管理员授权提示。默认安装到 `C:\Program Files\RWML-Win`，可以在向导中修改。如果缺少 x64 .NET 10 桌面运行时，向导会联网从微软下载、校验并安装。完成后从开始菜单打开 **RWML-Win**。[RWML-Win 发布页](https://github.com/muqing153/RWML-Win/releases)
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

拓展可按游戏选择本地或全局来源。未安装 RWML 引擎的游戏会显示安装提示，其拓展操作处于禁用状态。移除原版铁锈战争的 RWML 引擎时，启动器会校验并还原 `game-lib.jar.original`，然后停用该游戏的拓展功能。扩展改动在下次启动游戏时生效。

## RWX（Windows x64）

在「启动游戏」中手动添加包含 `RWX.exe` 的目录。展开游戏卡片，选择安装或更新 RWML 引擎，可下载发行版或导入本地 `game-lib.jar`。启动器将引擎单独保存为 `rwml-engine.jar`，保留 `RWX.exe` 和 `app/RWX.cfg`。

- 点击「启动游戏」时，兼容且已安装 RWML 引擎的版本会自动使用 Java 25 或更高版本加载引擎和扩展，其他版本直接运行 `RWX.exe`。启动过程中可点击「取消启动」，游戏就绪后可点击「关闭游戏」。卸载引擎后保留扩展和设置。
- 支持在 `app/natives` 中提供 `lwjgl64.dll` 和 `rocketConnector64.dll` 的 jpackage 版本。若游戏根目录含有旧版 `RWXConnector.dll`，启动器还会从根目录预加载配套的 `freetype.dll` 和 `librocket64.dll`。RWML 模式优先使用引擎中的同名 Java 类，RWX 特有的改动可能只在原生模式下生效。
- 仅通过 JAR 提供 LWJGL 3 且没有上述两项原生库的安装包（如 RWX 1.2.0 的 Compose 版）仅支持原生启动，无法加载 RWML 扩展。

## 从源码生成安装包

在装有 .NET SDK、JDK 17 或更高版本（`javac` 需在 PATH 中）和 Inno Setup 6.7 或更高版本的 Windows 上，从仓库根目录运行：

```powershell
.\packaging\Build-Installer.ps1
```

生成的安装包位于 `public\RWML-Win-Setup-x64.exe`。[开发指南](docs/development.md#打包安装程序)

## 文档

| 文档 | 内容 |
| --- | --- |
| [安装、更新与卸载](docs/update-and-uninstall.md) | 安装步骤、旧版迁移与卸载 |
| [运行时数据](docs/runtime-data.md) | 配置文件、日志与备份文件的位置和用途 |
| [Steam 游戏入口](docs/steam-entry.md) | 接管 Steam 启动选项、通过 Steam 拉起游戏 |
| [开发指南](docs/development.md) | 项目组成、目录结构、构建与打包 |

## 链接

- [RWML-Win 启动器发布页](https://github.com/muqing153/RWML-Win/releases)
- [RWML 引擎项目](https://github.com/RWPP-Team/RWML)
- [RWML 引擎发行版](https://github.com/RWPP-Team/RWML/releases)
- [扩展仓库](https://rwpp-team.top)

## 许可

本项目基于 Apache License 2.0 发布，完整协议见 [LICENSE](https://github.com/RWPP-Team/RWML/blob/master/LICENSE)。

Copyright &copy; 2026 RWPP-Team.
