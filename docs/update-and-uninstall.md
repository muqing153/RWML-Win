# 安装、更新与卸载

## 安装

1. 下载并双击 `RWML-Win-Setup-x64.exe`，同意 Windows 的管理员授权提示。[RWML-Win 发布页](https://github.com/muqing153/RWML-Win/releases)
2. 在向导中确认安装目录。`C:\Program Files\RWML-Win` 是默认位置。选择是否创建桌面快捷方式，再点击「安装」。
3. 如果电脑缺少 x64 .NET 10 桌面运行时，向导会联网从微软下载运行时，校验后安装。
4. 完成后可从开始菜单打开 **RWML-Win**。

## 更新和迁移

启动器的「设置 → 启动器更新」可检查正式发行版并打开下载页面。更新 EXE 版前，关闭游戏和启动器，再运行新版安装程序。已有安装时，向导通常会沿用上次选择的安装目录。

升级后首次启动会将旧数据复制到程序所在目录，保留原有文件和目标目录中的现有文件。旧数据可能位于安装目录下的 `data` 子目录或 `%LOCALAPPDATA%\RWML-Win`。如果仍缺少配置，还会尝试从早期按用户安装版本迁移 `launcher.properties`。[运行时数据](runtime-data.md)

## 卸载

在 Windows 的「已安装的应用」中选择 **RWML-Win** 并卸载。
