# 安装、更新与卸载

## 安装

1. 下载并双击 `RWML-Win-Setup-x64.exe`，同意 Windows 的管理员授权提示。[RWML-Win 发布页](https://github.com/muqing153/RWML-Win/releases)
2. 在向导中确认安装目录。`C:\Program Files\RWML-Win` 是默认位置。选择是否创建桌面快捷方式，再点击「安装」。
3. 如果电脑缺少 x64 .NET 10 桌面运行时，向导会联网从微软下载运行时，校验后安装。
4. 完成后可从开始菜单打开 **RWML-Win**。

## 更新和迁移

启动器的「设置 → 启动器更新」可检查正式发行版并打开下载页面。更新 EXE 版前，关闭游戏和启动器，再运行新版安装程序。已有安装时，向导通常会沿用上次选择的安装目录。

如果从旧的按用户安装版本迁移，新版首次启动时会在缺少用户配置的情况下尝试从 `%LOCALAPPDATA%\Programs\RWML-Win` 迁移 `launcher.properties`。全局扩展可手动将旧目录下的 `extensions\` 复制到 `%LOCALAPPDATA%\RWML-Win\extensions\`。确认新版设置和扩展后，可以卸载旧版。[运行时数据](runtime-data.md)

## 卸载

在 Windows 的「已安装的应用」中选择 **RWML-Win** 并卸载。
