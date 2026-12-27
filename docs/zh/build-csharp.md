# 从干净仓库构建 Oak C# 分支

本文适用于 `main`。Linux 使用 `Oak.Editor` 和带补丁的 Avalonia Wayland 后端。Windows 和 macOS 使用 [Oak.Desktop](#windows-和-macos)，不需要准备 Wayland 源码。

| 目标 | 需要做的步骤 |
| --- | --- |
| 运行 C# 单元测试 | 检出仓库，直接运行第 2 节的测试命令 |
| 在 Linux 编译编辑器，检查 C# 修改 | 第 1、2 节，无需 Rust、Quercus 或桌面会话 |
| 在 Linux 启动完整编辑器 | 再完成第 3、4 节，需要匹配的原生引擎和 Wayland 桌面 |

## 1. 检出仓库并选择 SDK

Linux 示例使用 x86_64 和 Bash。安装 Git 和 **.NET 10 SDK**，并确保能访问 GitHub 和 NuGet。[Directory.Build.targets](../../dotnet/Directory.Build.targets) 将 NativeAOT 编译器和 ILLink 版本与 NuGet 锁文件对齐。SDK 补丁升级时可沿用锁文件。

```bash
git clone --branch main --single-branch --recurse-submodules=third_party/Avalonia \
  https://github.com/OakVideoEditorCommunity/oak-editor.git
cd oak-editor
export OAK_ROOT="$PWD"
cd dotnet
dotnet --list-sdks
dotnet --version
```

已用 10.0.114、10.0.116 和 10.0.405 验证锁定还原。若之前创建过设置了 `rollForward: disable` 的本地 `global.json`，升级 SDK 后需要将它更新为可用版本，或在同一功能带使用 `latestPatch`。

下面的 Linux 命令沿用同一终端，工作目录为 `$OAK_ROOT/dotnet`。C# 前端无需初始化根目录的 Rust 子模块。

## 2. 准备 Wayland 源码并编译

```bash
set -e
git -C .. submodule update --init third_party/Avalonia
dotnet build ../Oak.sln -c Release -p:Platform=Wayland -p:RestoreLockedMode=true
test -f Oak.Editor/bin/Release/net10.0/oak-editor.dll
```

全新克隆时上面的 `git clone` 已获取 Avalonia，已有仓库或切换版本后用 `submodule update` 对齐提交。[Directory.Build.props](../../dotnet/WaylandBackend/Directory.Build.props) 让后端和生成器直接编译 [Avalonia Fork](https://github.com/OakVideoEditorCommunity/Avalonia) 的源码。无需另行下载源码、设置 `Src` 或执行 `prepare.sh`。不要对子模块使用 `--remote`，应以 Oak 记录的提交为准。

解决方案列出全部十个项目。默认平台编译 Oak.Desktop 和公共库、测试，不依赖外部源码。Linux 原生窗口请选择 Wayland 平台和 Oak.Editor 启动项目。Debug 和 Release 均可用。编译时如设置了 `QUERCUS_LIB`，请同时安装下节所述的 GPU 开发依赖。

单元测试可以独立执行，三个平台均适用。在仓库的 `dotnet/` 目录执行：

```bash
dotnet restore Oak.UnitTests --locked-mode
dotnet test Oak.UnitTests -c Release --no-restore
```

## 3. 准备 Linux 原生引擎

已有匹配当前 Oak 提交的 Quercus SDK 时，将 `QUERCUS_LIB` 设为包含 `libquercus_engine.so` 和 `quercus-worker` 的目录的绝对路径。要从解决方案直接运行，请安装 C 编译器、pkg-config、wayland-scanner 和 wayland-protocols、wayland-client、Vulkan、libplacebo 的开发文件。

```bash
export QUERCUS_LIB=/absolute/path/to/quercus/lib
dotnet build ../Oak.sln -c Debug -p:Platform=Wayland -p:RestoreLockedMode=true
./Oak.Editor/bin/Debug/net10.0/oak-editor
```

构建会编译预览桥并将 `liboakgpu.so`、引擎和 worker 放进输出目录。若只需要开发版，到此即可。制作 NativeAOT 包请跳到第 4 节。

从源码构建时，先安装 Rust stable、Cargo 和 Python 3。下面从 Oak 的 CI 文件读取配套的引擎提交，单独检出到 Oak 旁边的 `oak-quercus`。已有同名目录时请另选空目录。请先查阅引擎的 `tooling/install-deps.sh`，它会调用系统包管理器安装依赖，可能需要管理员权限。

```bash
export QUERCUS="$OAK_ROOT/../oak-quercus"
engine_ref=$(awk '/repository: OakVideoEditorCommunity\/quercus-engine/ {getline; print $2; exit}' \
  "$OAK_ROOT/.github/workflows/managed.yml")
test -n "$engine_ref"
git clone --no-checkout https://github.com/OakVideoEditorCommunity/quercus-engine.git "$QUERCUS"
git -C "$QUERCUS" checkout --detach "$engine_ref"
cd "$QUERCUS"
./tooling/install-deps.sh
./tooling/ffmpeg/build-ffmpeg.sh --shared
export FFMPEG_DIR="$PWD/.cache/ffmpeg"
export PKG_CONFIG_PATH="$FFMPEG_DIR/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}"
export LD_LIBRARY_PATH="$FFMPEG_DIR/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
export CARGO_TARGET_DIR="$PWD/target"
cargo build --locked --release -p quercus-engine --lib --bin quercus-worker
export QUERCUS_LIB="$CARGO_TARGET_DIR/release"
cd "$OAK_ROOT/dotnet"
```

这里使用共享 FFmpeg 方便本机开发。换终端启动时也要让加载器能找到该版本的共享库。制作 Arch 安装包需要静态 FFmpeg，见[打包说明](../../dotnet/package/README.md)。

## 4. 发布并运行 Linux NativeAOT 编辑器

需要 Clang、C 编译器、zlib 开发文件、pkg-config、Wayland 开发文件及协议、wayland-scanner、Vulkan 和 libplacebo 开发文件。先检查依赖：

```bash
test -r "$QUERCUS_LIB/libquercus_engine.so"
test -x "$QUERCUS_LIB/quercus-worker"
command -v clang
command -v wayland-scanner
pkg-config --exists wayland-protocols wayland-client vulkan libplacebo
./Oak.Editor/publish.sh
```

[发布脚本](../../dotnet/Oak.Editor/publish.sh) 会校验引擎导出符号、发布 NativeAOT 程序、复制引擎和 worker，并编译 `liboakgpu.so`。可选的旧项目读取器和语音识别库分别由 `OAK_OPP_READER` 和 `QUERCUS_SPEECH_LIB` 指定。

在带 Vulkan 驱动的 Wayland 桌面会话中启动，保留整个输出目录：

```bash
./Oak.Editor/artifacts/aot/oak-editor
```

## Windows 和 macOS

在相应平台的 `dotnet/` 目录使用 .NET 10 SDK。Windows x64 需要 Visual Studio C++ 构建工具和 Windows SDK，macOS Apple Silicon 需要 Xcode 命令行工具。按平台选择一条命令。

```powershell
# Windows x64，开发者 PowerShell
dotnet publish Oak.Desktop -c Release -p:RuntimeIdentifier=win-x64 -o artifacts/desktop -p:RestoreLockedMode=true -p:PublishAotUsingRuntimePack=true
```

```bash
# macOS Apple Silicon
dotnet publish Oak.Desktop -c Release -p:RuntimeIdentifier=osx-arm64 -o artifacts/desktop -p:RestoreLockedMode=true -p:PublishAotUsingRuntimePack=true
```

以上命令只发布前端。运行还需同平台、同架构的 Quercus 引擎、worker 和动态依赖。按 [managed.yml 的 desktop 任务](../../.github/workflows/managed.yml) 准备配套引擎、FFmpeg 和 OpenColorIO。若引擎检出在 Oak 根目录的 `engine/` 且采用 CI 的 Debug 构建，可从 `dotnet/` 执行 `python3 Oak.Desktop/verify.py artifacts/desktop ../engine/target/debug`。该脚本会复制引擎和 worker 并进行窗口测试。

## 常见错误

| 现象 | 处理 |
| --- | --- |
| 找不到 `SourceGeneratorAttributes.cs` 或 `WaylandSubsurfaceControl.cs` | 在仓库根目录执行 `git submodule update --init third_party/Avalonia` 并重载解决方案。 |
| `NU1004` 提到 runtime identifiers | 在还原和编译时都传入 `-r linux-x64`。 |
| `NU1004` 提到 ILCompiler 从 10.0.14 变成其他版本 | 检查 `dotnet/Directory.Build.targets` 是否生效。主动升级工具时应同时更新各平台锁文件。 |
| 找不到 `libquercus_engine.so` 或存在未解析的符号 | 确认引擎提交与 CI 一致，执行 `ldd "$QUERCUS_LIB/libquercus_engine.so"` 检查缺失依赖，再重新发布。 |
