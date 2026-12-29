# 从干净仓库构建 Oak C# 分支

本文适用于 `migration/avalonia-nativeaot`。Linux 使用 `Oak.Editor` 和带补丁的 Avalonia Wayland 后端。Windows 和 macOS 使用 [Oak.Desktop](#windows-和-macos)，不需要准备 Wayland 源码。

| 目标 | 需要做的步骤 |
| --- | --- |
| 运行 C# 单元测试 | 检出仓库，直接运行第 2 节的测试命令 |
| 在 Linux 编译编辑器，检查 C# 修改 | 第 1、2 节，无需 Rust、Quercus 或桌面会话 |
| 在 Linux 启动完整编辑器 | 再完成第 3、4 节，需要匹配的原生引擎和 Wayland 桌面 |

## 1. 检出仓库并选择 SDK

Linux 示例使用 x86_64 和 Bash。安装 Git、curl、tar、gzip、patch 和 **.NET SDK 10.0.114**，并确保能访问 GitHub 和 NuGet。当前 [CI](../../.github/workflows/managed.yml) 的桌面发布任务使用这个 SDK，匹配仓库锁定的 NativeAOT 编译器 10.0.14。

```bash
git clone --branch migration/avalonia-nativeaot --single-branch \
  https://github.com/OakVideoEditorCommunity/oak-editor.git
cd oak-editor
export OAK_ROOT="$PWD"
cd dotnet
dotnet --list-sdks
dotnet --version
```

如果 10.0.114 解压在独立目录，请先把该目录设为 `DOTNET_ROOT` 并放到 `PATH` 最前面。例如在 Bash 中执行 `export DOTNET_ROOT="$HOME/.dotnet-10.0.114"`，再执行 `export PATH="$DOTNET_ROOT:$PATH"`。用 `dotnet --list-sdks` 确认当前命令能找到它。

如果同时安装了多个 SDK，在 `dotnet/` 下可以用本地 `global.json` 指定已安装的版本。仅在没有这个文件时执行，生成的文件无需提交。

```bash
test -f global.json || dotnet new globaljson --sdk-version 10.0.114 --roll-forward disable
dotnet --version    # 预期 10.0.114
```

下面的 Linux 命令沿用同一终端，工作目录为 `$OAK_ROOT/dotnet`。C# 前端无需初始化根目录的 Rust 子模块。

## 2. 准备 Wayland 源码并编译

```bash
set -e
Src="$(./WaylandBackend/prepare.sh)"
export Src
test -f "$Src/Shared/SourceGeneratorAttributes.cs"
test -f "$Src/../build/avalonia.snk"

dotnet restore Oak.Editor -r linux-x64 --locked-mode -p:Src="$Src"
dotnet build Oak.Editor -c Release -r linux-x64 --no-restore -p:Src="$Src"
test -f Oak.Editor/bin/Release/net10.0/linux-x64/oak-editor.dll
```

[prepare.sh](../../dotnet/WaylandBackend/prepare.sh) 下载指定提交的 Avalonia 源码，提取生成器、共享文件、签名密钥和后端，应用两份补丁，然后输出 **`src` 目录的绝对路径**。变量名是 `Src`，大小写要一致。不要把它设成 Oak 的源码目录。新开终端时重新执行准备步骤，或复用同一版本已打补丁的目录。用 IDE 时，可从已导出 `Src` 的终端启动 IDE。

已有本地 Avalonia Git 仓库时，可在运行准备脚本前设置 `export AVALONIA_REPO=/path/to/Avalonia`。脚本会通过 `git archive` 提取固定提交，浅克隆需要先获取该提交。直接使用未打补丁的 Avalonia 工作目录会漏掉 Oak 的修改。

单元测试可以独立执行，三个平台均适用。在仓库的 `dotnet/` 目录执行：

```bash
dotnet restore Oak.UnitTests --locked-mode
dotnet test Oak.UnitTests -c Release --no-restore
```

## 3. 准备 Linux 原生引擎

已有匹配当前 Oak 提交的 Quercus SDK 时，将 `QUERCUS_LIB` 设为包含 `libquercus_engine.so` 和 `quercus-worker` 的目录的绝对路径，跳到第 4 节。

从源码构建时，先安装 Rust stable、Cargo 和 Python 3。下面读取当前 Oak 提交锁定的引擎子模块版本，单独检出到 Oak 旁边的 `oak-quercus`。已有同名目录时请另选空目录。请先查阅引擎的 `tooling/install-deps.sh`，它会调用系统包管理器安装依赖，可能需要管理员权限。

```bash
export QUERCUS="$OAK_ROOT/../oak-quercus"
engine_ref=$(git -C "$OAK_ROOT" rev-parse --verify HEAD:quercus-engine)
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

开发构建（包括 Rider 中的 `Oak.Desktop` Debug 和 `Oak.Editor`）会从 `QUERCUS_LIB` 复制引擎和 worker 到程序目录，未设置时查找 `quercus-engine/target/release`。如果第 2 节之后才构建引擎，请在同一终端重新运行第 2 节的 `dotnet build` 命令。已发布的版本请重新运行下面的发布脚本。Oak 优先加载程序同目录的引擎，启动日志会记录加载路径。

在 IDE 中运行 Wayland 版 `Oak.Editor` 前，请在 `dotnet` 目录执行 `sh Oak.WaylandProbe/build-gpu.sh`，然后重新构建 `Oak.Editor`。构建会将匹配的 `liboakgpu.so` 复制到输出目录。每次更新显示后端后重复此步骤。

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

[发布脚本](../../dotnet/Oak.Editor/publish.sh) 会校验引擎导出符号、发布 NativeAOT 程序、复制引擎和 worker，并编译 `liboakgpu.so`。未设置 `Src` 时脚本会自动调用 `prepare.sh`。可选的旧项目读取器和语音识别库分别由 `OAK_OPP_READER` 和 `QUERCUS_SPEECH_LIB` 指定。

在带 Vulkan 驱动的 Wayland 桌面会话中启动，保留整个输出目录：

```bash
./Oak.Editor/artifacts/aot/oak-editor
```

## Windows 和 macOS

在相应平台的 `dotnet/` 目录使用 .NET SDK 10.0.114。Windows x64 需要 Visual Studio C++ 构建工具和 Windows SDK，macOS Apple Silicon 需要 Xcode 命令行工具。按平台选择一条命令。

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
| `CS2001: /Shared/SourceGeneratorAttributes.cs` | [Gen.csproj](../../dotnet/WaylandBackend/generator/Gen.csproj) 拼接了空的 `$(Src)`。回到第 2 节，检查 `printf '%s\n' "$Src"` 的输出和两个文件检查。无需在系统根目录创建 `/Shared`。 |
| `NU1004` 提到 runtime identifiers | 在还原和编译时都传入 `-r linux-x64`。 |
| `NU1004` 提到 ILCompiler 从 10.0.14 变成其他版本 | 在执行命令的目录检查 `dotnet --version`。按第 1 节选定 SDK，保留仓库的锁文件。 |
| 提示 `Incompatible Quercus engine` 或找不到 `quercus_video_buffer_is_pq` | 旧引擎的异步预览接口与当前客户端不兼容。检查启动日志中的 `Quercus engine` 路径，按第 3 节准备配套版本并重新构建客户端。 |
| 找不到 `libquercus_engine.so` 或存在未解析的符号 | 确认引擎提交与 CI 一致，执行 `ldd "$QUERCUS_LIB/libquercus_engine.so"` 检查缺失依赖，再重新发布。 |

## Linux AppImage（x86-64）

请在干净的 **Debian 12 amd64** 环境中构建 FFmpeg、Quercus 和 NativeAOT 编辑器。完成 Quercus 构建后，在仓库根目录运行以下命令。`+appimage` 包仅用于暂存文件，不能用 Debian 13 安装包代替。Debian testing 和 unstable 的软件源可能缺少 Debian 13 安装包需要的特定版本 ICU 和 libplacebo，推荐使用 AppImage。

```bash
sudo apt-get install squashfs-tools desktop-file-utils glslang-dev liblcms2-dev python3-jinja2 python3-mako
tooling/package/prepare-appimage.sh
export PKG_CONFIG_PATH="$PWD/target/appimage-deps/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}"
export LD_LIBRARY_PATH="$PWD/target/appimage-deps/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
export QUERCUS_LIB="$PWD/quercus-engine/target/release"
bash dotnet/Oak.Editor/publish.sh
mkdir -p target/release
ln -sf ../../dotnet/Oak.Editor/artifacts/aot/oak-editor target/release/
ln -sf ../../quercus-engine/target/release/{quercus-worker,libquercus_engine.so} target/release/
tooling/package/build-deb.sh 0.6.3 appimage
tooling/package/build-appimage.sh target/release/oak-editor_*+appimage_amd64.deb
```

脚本会校验固定版本的 AppImage 运行时和许可证，检查解包后的动态库，并通过查询项目库位置验证引擎能否加载。离线构建时，可将 `APPIMAGE_RUNTIME_DIR` 指向含有 `runtime` 和 `LICENSE-runtime` 的目录，文件摘要须与脚本一致。

生成文件为 `target/release/Oak-<版本号>-x86_64.AppImage`。下载后用 `chmod +x` 添加执行权限。运行环境需要 Wayland、glibc 2.36 或更高版本、系统显卡驱动、Vulkan、ALSA 和 PipeWire。包内包含 libplacebo、VA-API、oneVPL 和 ICU。系统不支持 FUSE 时，可在 Oak 的启动参数前加 `--appimage-extract-and-run`。
