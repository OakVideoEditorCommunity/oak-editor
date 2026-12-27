## Oak Video Editor

Oak 视频编辑器是 Olive 的重命名分支，目标是打造更完善、更友好的剪辑体验。

[源码阅读手册](internals/README.md) · [Read the source](../internals/README.md)

## 界面

![Oak 视频编辑器界面](../imgs/screenshot.png)


# 功能

- 类似Premiere的快捷键体验
- OpenFX插件支持，这是Davinci Resolve使用的插件体系
- 端到端色彩管理支持
- 10bit上屏
- OCIO LUT支持
- 代理剪辑工作流程
- 借助OpenTimelineIO和Final Cut Pro XML与Davinci Resolve、Premiere Pro和Final Cut Pro交换时间线

## Oak 目录迁移计划

Avalonia 版按用途保存文件。用户指定的外部数据库、项目和素材保留原路径。

| 用途 | Linux | Windows | macOS |
| --- | --- | --- | --- |
| 偏好设置、快捷键 | `$XDG_CONFIG_HOME/oak` | `%APPDATA%\Oak` | `~/Library/Application Support/Oak/Config` |
| 项目库、语言包、插件 | `$XDG_DATA_HOME/oak` | `%LOCALAPPDATA%\Oak` | `~/Library/Application Support/Oak` |
| 恢复文件、上次打开的库 | `$XDG_STATE_HOME/oak` | `%LOCALAPPDATA%\Oak\State` | `~/Library/Application Support/Oak/State` |
| 媒体缓存、代理 | `$XDG_CACHE_HOME/oak` | `%LOCALAPPDATA%\Oak\Cache` | `~/Library/Caches/Oak` |

Linux 上，未设置、为空或使用相对路径的 XDG 变量分别回退到 `~/.config`、`~/.local/share`、`~/.local/state` 和 `~/.cache`。

默认项目库为数据目录中的 `library.db`。例如，Linux 默认将 `~/.config/oak/library.db` 迁移到 `~/.local/share/oak/library.db`，将 `~/.config/oak/mediacache` 迁移到 `~/.cache/oak/mediacache`。旧目录 `~/.oak` 中的 `config/`、`data/`、`state/` 和 `cache/` 分别对应上表四类目录，其他未分类文件保留相对路径并转入数据目录。

- **v0.6 和 v0.7** 弃用 `~/.oak`。每个次版本首次启动时，按上表迁移旧目录、`oak-nativeaot` 预览版状态、旧配置目录中的默认数据库和媒体缓存。SQLite 备份会包含已提交到 WAL 的记录。升级前请关闭旧版，并为缓存副本预留空间。
- **v0.8** 停止自动迁移和旧目录查找。升级前请在过渡版中核对项目、恢复文件和自定义语言包。跳过两个过渡版本需要手动迁移。

迁移保留原件，跳过符号链接，目标已存在时保留目标文件。遇到同名文件请对照旧目录核查。导入失败会在下次启动时重试。需要回退时，关闭新版，用旧版打开原数据库。新版副本中的后续修改不会同步回旧库。

### 添加语言包

参照 [英文语言包](../../assets/i18n/en-US.yaml) 编写 `<语言代码>.yaml`，用 `language.name` 指定显示名称。放到表中数据目录下的 `i18n` 子目录，在偏好设置里选中语言并重启。翻译按键合并，个人语言包优先于系统和内置语言包，缺词时回退到英文。

Linux 个人目录默认为 `~/.local/share/oak/i18n`。系统目录默认按以下优先级查找，从高到低为 `/etc/oak/i18n`、`/usr/local/share/oak/i18n`、`/usr/share/oak/i18n`。设置 `XDG_DATA_DIRS` 可替换两个共享数据根目录，按列出顺序优先，忽略相对路径。Windows 还支持 `%PROGRAMDATA%\Oak\i18n`，macOS 还支持 `/Library/Application Support/Oak/i18n` 和应用包的 `Resources/i18n`。

## 下载

- [Oak 视频编辑器](https://www.oakvideoeditor.org/download)（Windows、macOS 和 Linux）
- [Oak WebAdmin](https://www.oakvideoeditor.org/download#webadmin)（共享项目库管理） · [部署指南](https://github.com/OakVideoEditorCommunity/oak-webadmin/blob/v0.1.1/docs/DEPLOYMENT.md)

## 构建说明
请查看[构建指南](build.md)

## 二次开发

- Rust SDK 与 C ABI：[SDK 使用指南](sdk-guide.md)
- 独立消费者示例：[Quercus C API 示例](https://github.com/OakVideoEditorCommunity/quercus-engine/tree/main/examples/c-api)

## 路线图

| 版本 | 主题 | 核心交付物 |
|:--|:--|:--|
| **0.5** | **Rust重写** | Rust重写后的Oak |
| **0.6（当前）** | **调色、音频与性能** | AI视频剪辑、示波器（波形/矢量/直方图）、三向色轮面板、多机位剪辑支持、BWF 时间码同步、音频表（LUFS/VU）、批量渲染队列 |
| **0.7** | **动画、跟踪与协作** | 贝塞尔关键帧曲线编辑器、基础点跟踪、画面稳定器 |
| **0.8** | **稳定性里程碑** | 项目文件格式冻结（向后兼容承诺） | 1.0 前的"封版"测试期 |
| **1.0** | **生产就绪** | 文档完整、安装包、已知问题清单、社区支持渠道 | 宣告"可用于严肃项目" |

## NativeAOT 版的 OpenFX 启动方式

默认启动时，Oak 先用临时进程检查插件能否加载，再在编辑器内渲染 OpenFX 效果。请只安装可信插件，插件崩溃可能导致编辑器退出。

- 使用 `--ofx-worker` 可将渲染交给独立进程。编辑器仍会扫描插件并创建实例。
- 如果启动时崩溃，使用 `--safe-mode` 或 `--no-ofx` 进入安全模式，本次启动跳过 OpenFX 扫描和加载。正常重启即可恢复。

Linux 用户也可以右键点击应用启动器图标选择这两种方式。新打开的项目窗口会沿用当前模式。

如果 Oak 在打开工作区前崩溃，恢复窗口会提供进程外模式和安全模式。进程外模式启动失败后，只提供安全模式。恢复时会回到项目管理器，避免反复打开同一个项目。安全模式不会再次触发恢复窗口。

排障模式会在标题栏注明，并为本次运行启用 Debug 日志。恢复窗口中可以复制日志目录。Linux 默认使用 `$XDG_STATE_HOME/oak/logs`，未设置时使用 `~/.local/state/oak/logs`。
