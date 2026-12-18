# 开发指南

## 项目组成

| 项目 | 输出 | 说明 |
| --- | --- | --- |
| `RWML.Win.Core` | `Rwml.Win.Core.dll` | 游戏定位、引擎安装与还原、扩展依赖与仓库、Java 运行时和进程监控 |
| `RWML.Win.Launcher` | `RWML.Launcher.exe` | WPF-UI 界面、游戏管理、Steam 接管和启动器更新 |
| `RWML.Win.Installer` | `RWML-Setup.exe` | 单文件安装程序，内嵌启动器载荷 |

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
└─ RWML.Win.Installer/            安装器界面与载荷打包
```

## 构建与发布

普通构建使用 Windows 和 `global.json` 指定的 .NET SDK。项目面向 .NET 10，SDK 优先使用可用的 .NET 10 版本，并可回退到更高主版本。

使用 Visual Studio 2026 打开 `RWML-Win.sln`。如需补装 WPF 开发工具，可在 Visual Studio Installer 中导入仓库根目录的 `.vsconfig`。在启动工具栏选择「RWML Win」，按 F5 调试启动器。

```powershell
dotnet build RWML-Win.sln
```

如果要直接发布启动器，在 `RWML.Win.Launcher` 项目的「发布」界面选择 `Launcher-win-x64`。配置会生成依赖 .NET 10 x64 桌面运行时的文件夹发布产物，输出到 `artifacts/publish/win-x64/`。

## 打包安装程序

只需构建安装器项目。Release 构建会自动发布启动器、打包并嵌入载荷 zip，随后把单文件安装程序发布到 `public\RWML-Setup.exe`：

```powershell
dotnet build RWML.Win.Installer/RWML.Win.Installer.csproj -c Release
```