# 01 · 从可执行文件到活动文档

[English](../../internals/01-startup.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 运行的是哪个程序？

第一个断点下在 [`App.Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L69)。这个静态方法直接写在 Avalonia 应用类上。文件名、类名、程序集名和进程名是四件事。搜 `class Program` 或 `MainWindow.axaml` 都会走偏。

```text
dotnet/
  Oak.Desktop/Oak.Desktop.csproj ─┐
      Desktop.cs (WindowBackend)   ├─ Oak.Editor/Program.cs → App.Main
  Oak.Editor/Oak.Editor.csproj ───┘
      Wayland.cs (WindowBackend)
```

找第二个入口之前，先看 [`Compile Include`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Desktop/Oak.Desktop.csproj#L29)。Desktop 把隔壁编辑器目录的源文件编进自己的程序集，排除 Wayland.cs，再提供 Desktop.cs，同时定义 `OAK_DESKTOP`。Wayland 目标自带另一套后端。查平台问题先确认 IDE 启动项目，排除在编译之外的后端断点永远不会命中。

```sh
rg -n 'Compile Include|DefineConstants|AssemblyName|OutputType' dotnet/Oak.{Desktop,Editor}/*.csproj
rg -n 'class (App|WindowBackend)|static int Main' dotnet/Oak.{Desktop,Editor}/*.cs
```

## 控制权如何移交？

1. [`Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L74) 先分流特殊启动方式。监控进程、探测进程和主窗口可以共用一个可执行文件。先看 `args` 和 PID。自动启动 OFX 时可能另起探测进程，它的成功退出值属于父子进程协议。
2. 到 [`StartWithClassicDesktopLifetime`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L162) 时控制权转交框架。直接单步跳过可能一直等到程序退出。先给两个重写方法下断点。[`Initialize`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L192) 安装共享样式，包括紧凑的 Fluent 控件样式。窗口无需由 XAML 加载器实例化。
3. [`OnFrameworkInitializationCompleted`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L211) 单独处理启动恢复。正常路径先准备偏好、显示策略、代理与语言包，再构造窗口。字段初始化器求值时就能读到所选语言。显示表面格式也在启动阶段决定。
4. [`Workspace()`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L360) 构造窗口外壳。赋给 `desktop.MainWindow` 后交由应用生命周期管理。[`Opened`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L244) 回调等待 `StartProject`，随后报告就绪、检查更新。冒烟测试由另一条路径驱动。能看见窗口时，项目可能尚未打开。
5. [`Begin`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L675) 接收编辑会话。依次观察安装文档、构建布局、更新菜单、刷新、恢复停靠状态和启动定时器。此时面板构造函数已经能找到文档，第一次选择仍可能为空。

## 生命周期约定

[`ProjectDocument`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L23) 接管传入的会话，即使初始化失败也负责释放。进程级活动标记保护共享历史，否则打开第二份文档会清掉第一份文档的撤销栈。同一工程里的多条序列共享这份文档。一个窗口有两个查看器也不代表有两个会话。

**实验。** 打开空项目库，再打开一个项目。记录上述断点首次命中的顺序，在 `Begin` 前后观察 `document`。若进程从未进入 Main，先检查运行时启动配置。若只进入恢复窗口，先查提前返回的分支，再看布局。

## 用 Rider 打开 Oak.sln

[原有解决方案](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/Oak.sln) 只列出五个项目。更新后的解决方案包含全部十个。项目是否可见和是否参与本次构建分别控制。解决方案中 ActiveCfg 映射项目配置，Build.0 决定是否编译。可在 Oak.sln 中对照这两组记录。

| 平台 | 启动项目 | 附加项目 |
| --- | --- | --- |
| Any CPU, x64, x86 | Oak.Desktop | — |
| Wayland | Oak.Editor | Gen → Wayland, Oak.WaylandProbe, Oak.DisplayProbe |

两者都编译 Oak.Application、Quercus.NET、Oak.UnitTests、Oak.SdkTests。两个探针是独立程序。DisplayProbe 引用发布的 Avalonia.Wayland 包，WaylandProbe 使用打过补丁的项目。前者不提供新增的子表面接口。

在仓库根目录使用 .NET SDK 10.0.114，对照项目列表和编译输入。第一次构建无需 Avalonia 源码。原生 Linux Wayland 再执行最后两行。

```bash
dotnet sln Oak.sln list
dotnet msbuild dotnet/Oak.Desktop/Oak.Desktop.csproj -getItem:Compile | rg '"Identity".*(Program|Desktop|Wayland)\.cs"'
dotnet build Oak.sln -p:RestoreLockedMode=true
git submodule update --init third_party/Avalonia
dotnet build Oak.sln -c Release -p:Platform=Wayland -p:RestoreLockedMode=true
```

[Avalonia 分支](https://github.com/OakVideoEditorCommunity/Avalonia/tree/5d73d39e5a81f3b659df614abb1913a51c256d1b) 在 12.2.2 上包含两处改动。子表面接口让合成器可以向 Viewer.Presenter 请求画面。ShutdownWorker 让应用在原生库卸载前等待 Wayland 线程退出。Gen 和 Wayland 通过 Directory.Build.props 读取 third_party/Avalonia/src。无需独立的准备脚本或 Src 环境变量。初始化子模块后重载解决方案。

在 Linux 运行时，先将 `QUERCUS_LIB` 设为含有配套 libquercus_engine.so 和可执行 quercus-worker 的绝对目录，再构建 Wayland 解决方案。构建目标用 C 编译器、pkg-config、wayland-scanner、wayland-protocols 及 wayland-client、Vulkan、libplacebo 开发文件编译预览桥。核对可执行程序旁的三个原生文件。未设置变量时仍能编译托管代码。详见[完整构建步骤](../build-csharp.md)。

---

[02 · 读懂用 C# 搭建的界面 →](02-ui.md)
