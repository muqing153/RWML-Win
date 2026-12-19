# 开发指南

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `RWML.Win.Core` | `Rwml.Win.Core.dll` | 游戏定位、引擎安装与还原、扩展依赖与仓库、Java 运行时和进程监控 |
| `RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF-UI 界面、游戏管理、Steam 接管和启动器更新 |
| `packaging` | `RWML-Win-Setup-x64.exe` | Inno Setup 独立安装向导 |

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
│  └─ Localization/               中英文资源与语言偏好
└─ packaging/                    安装脚本、界面图和打包命令
```

## 构建与发布

普通构建使用 Windows 和 `global.json` 指定的 .NET SDK。项目面向 .NET 10，SDK 优先使用可用的 .NET 10 版本，并可回退到更高主版本。

使用 Visual Studio 2026 打开 `RWML-Win.sln`。如需补装 WPF 开发工具，可在 Visual Studio Installer 中导入仓库根目录的 `.vsconfig`。在启动工具栏选择「RWML Win」，按 F5 调试启动器。

```powershell
dotnet build RWML-Win.sln
```

如果要直接发布启动器，在 `RWML.Win.Launcher` 项目的「发布」界面选择 `Launcher-win-x64`。配置会生成依赖 .NET 10 x64 桌面运行时的文件夹发布产物，输出到 `artifacts/publish/win-x64/`。

## 打包安装程序

准备 `global.json` 支持的 .NET SDK，以及 Inno Setup 6.7 或更高版本。从仓库根目录运行：

```powershell
.\packaging\Build-Installer.ps1
```

脚本会从 `Directory.Build.props` 读取版本号，发布依赖 .NET 的 x64 启动器，并生成 `public\RWML-Win-Setup-x64.exe`。中间文件放在 `packaging\obj`，打包完成后会清理本次构建的临时目录。

脚本会在 `PATH`、`packaging\obj\Inno` 和 Inno Setup 的常用安装位置查找 `ISCC.exe`。找不到时，直接指定编译器的实际路径：

```powershell
.\packaging\Build-Installer.ps1 -InnoCompiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

安装包只包含启动器及其应用依赖。安装目标电脑缺少 x64 .NET 10 桌面运行时时，向导会按 `packaging/RWML-Win.iss` 中指定的版本下载运行时。更新该版本时，从微软发行清单确认下载地址并校验下载文件，再更新脚本中的 SHA-256。[微软 .NET 10 发行清单](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)
