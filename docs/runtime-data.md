# 运行时数据

## 安装目录和用户数据

安装程序默认将启动器文件放在 `C:\Program Files\RWML-Win`。通过 EXE 安装的启动器以当前用户的 `%LOCALAPPDATA%\RWML-Win` 作为数据目录。直接运行文件夹发布版时，启动器使用程序所在目录作为数据目录。

| 位置 | 内容 |
| --- | --- |
| 启动器数据目录下的 `launcher.properties` | 游戏列表、默认游戏和启动器偏好 |
| 游戏目录下的 `data/` | 游戏启动日志 `rwml-win.log`、JVM 参数和扩展状态 |
| 游戏目录下的 `extensions/` | 该游戏的本地扩展 |
| 启动器数据目录下的 `extensions/` | 全局扩展 |
| 游戏目录下的 `game-lib.jar.original` | 安装 RWML 引擎时保留的原版引擎备份 |
| 游戏目录下的 `*.exe.rwml-original` | 旧版入口接管留下的原版 EXE 备份 |

## 配置文件

`launcher.properties` 使用 Java properties 格式。

- `games`：游戏列表（JSON 数组，含名称、目录、独立 Java 和扩展来源）
- `gameDirectory`：默认游戏
- `globalJavaHome`：全局 Java 路径
- `keepLauncherOpen`：游戏就绪后是否保持启动器可见
- `theme`、`backdrop`：界面主题与背景材质

写入时先落盘临时文件再原子替换，文件损坏时启动器回退为空配置，不会阻断启动。
