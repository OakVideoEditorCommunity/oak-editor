# Arch Linux x86_64

此脚本只打本地测试包。使用静态 FFmpeg 构建的 Quercus 迁移 SDK，先按迁移计划运行 `Oak.SdkTests/verify.sh` 和 `Oak.Editor/publish.sh`，保留同一次发布的 obj、NuGet 缓存和调试符号。需要 makepkg、desktop-file-utils、binutils、bubblewrap、KWin、Vulkan 驱动和测试所需的 FFmpeg。

在 dotnet 目录运行以下命令。将 AVALONIA_LICENSE 指向 Avalonia 子模块固定版本的源码许可证。

```bash
export AVALONIA_LICENSE=$PWD/../third_party/Avalonia/licence.md
out=$(mktemp -d "${TMPDIR:-$HOME}/oak-preview.XXXXXXXX")
(umask 077 && ./package/arch.sh Oak.Editor "$out")
(cd "$out" && sha256sum -c *.sha256)
./package/test-arch.sh "$out"/*.pkg.tar.zst 'Oak.SdkTests/artifacts/解码 🎬.mkv'
```

C# 版沿用原有包名和命令 `oak-editor`，桌面入口为 `oak.desktop`，图标为 `oak`。升级会替换旧版，安装时需移除并行预览包 `oak-editor-nativeaot`。使用 Wayland，恢复目录为 `$XDG_DATA_HOME/oak-nativeaot/recovery`，未设置 XDG_DATA_HOME 时使用用户本地数据目录。程序不注册文件关联。旧版和预览版之间用 OVE 副本交换工程，并保留各自的数据库备份。安装包不含共享 .NET 运行时和 SDK，调试符号保留在构建目录中。

打包和解包测试都会检查归档内的目录权限、所有者和启动链接。也可以单独运行 `bash package/check-arch.sh "$out"/*.pkg.tar.zst`。即使构建环境使用 `umask 077`，包里的 `usr/bin/` 等共享目录也必须是 `root:root 0755`。

仅对自己刚构建的可信包运行测试。测试将包解压到临时目录，在无网络、隐藏 /home 和系统 .NET 目录的环境中用独立 KWin 运行窗口回归。主机仍提供系统库和图形驱动。此流程不调用安装或卸载命令。发布前仍需验证干净系统安装、升级、回退、依赖许可证清单和发行签名。

### openKylin 3.0 amd64

在装有 `libwhisper-dev`、`libggml-dev` 的 openKylin 环境里编译语音桥。使用与编辑器同一提交配套的 Quercus 源码。

```bash
cmake -S "$QUERCUS/crates/quercus-speech" -B "$out/speech" \
  -DCMAKE_BUILD_TYPE=Release \
  -DQUERCUS_GGML_BACKENDS=/usr/lib/x86_64-linux-gnu/ggml/backends0
cmake --build "$out/speech"
ctest --test-dir "$out/speech" --output-on-failure
install -Dm755 "$out/speech/libquercus_speech.so" "$runtime/libquercus_speech.so"
```

将 openKylin 适配的 `quercus-worker`、`libquercus_engine.so` 和 `liboakgpu.so` 放到同一 `$runtime` 目录。在有 dpkg、GNU tar 和 zstd 的构建机上执行 `bash package/openkylin.sh "$out"/*.pkg.tar.zst "$runtime" "$out"`。脚本复用测试过的 NativeAOT 主程序、图标、桌面文件和许可证。语音识别依赖发行版的 libwhisper1 和 libggml0，建议安装 libggml0-backend-vulkan 和匹配的显卡驱动。发布前检查目标软件源是否提供这些包。

### Local speech recognition

Open AI settings or the caption transcription dialog to select a local whisper.cpp
model or download multilingual Base (148 MB) or Large v3 Turbo Q5 (574 MB).
Downloads only start on request. Oak verifies their length and SHA-256 before
replacing a file. For offline setup, copy the file to the path shown in the
dialog (Linux default `~/.local/share/oak/models/`) and choose **Use model**,
or select a trusted GGML file elsewhere. Linux users can optionally install
a matching ggml Vulkan backend for GPU acceleration. CPU transcription
remains available without it.

### Agent-generated media

New presets include Runway (images and video), Replicate (owner/model
predictions), Black Forest Labs (FLUX images) and Luma Dream Machine (video). Chinese end user instructions
for these presets and editable custom JSON templates are in
[docs/zh/ai-generation-adapters.md](../../docs/zh/ai-generation-adapters.md).

Open **Generation** in the AI assistant, or **Image and video generation**
in AI preferences. Configure images and video independently. For example,
use a local ComfyUI server for images and a cloud account for video.
Provider controls which request format Oak uses. A chat-only endpoint
cannot generate media. Select a model that supports the requested inputs,
dimensions and duration. The OpenAI video option targets compatible third-party
servers. For Gemini Omni video choose the Gemini provider and an Omni model.

For ComfyUI, use a trusted API workflow JSON file on this computer and a
server root such as `http://127.0.0.1:8188`. Replace the entire positive text
input value with `"{{prompt}}"`. An optional LoadImage filename of
`"{{image}}"` requires a reference frame. Numeric inputs can use
`"{{width}}"`, `"{{height}}"` and `"{{seconds}}"`. Provide a SaveImage or
video output node. The workflow controls model selection.

Enable project overview and autonomous editing for the request. Ask the
assistant for an image or video and optionally specify a source and frame.
Review the destination, prompt and any reference image before approving
each generation. Stopping Oak's wait does not guarantee that a remote job
or its billing stops. API keys are stored in the local configuration file
`generation-settings.json`, not in the project. Keep that file private.

Oak imports the resulting PNG, JPEG, WebP, MP4 or WebM into the project.
The agent can inspect it using `preview_frame` and place it on the timeline.
Generated files live in the `generated` subdirectory of Oak's data directory
(default on Linux `~/.local/share/oak/generated`). Undoing an import retains
the file for redo. Include generated media when moving a project.

### 合成加速运行库

Windows、macOS、AppImage 和 Flatpak 必须捆绑 LLVM 23。发布工作流按目标架构缓存
运行库，Flatpak 复用同一次发布的 AppImage 构建所用的 Debian 12 产物。
本地打包前在仓库根目录执行以下命令，或将环境变量指向已有的匹配目录。

```sh
export OAK_LLVM_RUNTIME="$PWD/target/llvm-runtime"
tooling/package/llvm.sh
```

目录须包含 LICENSE.txt 和对应的 LLVM-C.dll、libLLVM-23.dylib 或 libLLVM-23.so。
打包会检查 ORC 接口和初始化。Linux 原生包仍使用可选的系统 LLVM，Arch 对应 llvm-libs。
Windows 可另设 OAK_DXC_RUNTIME 指向包含 dxcompiler.dll、dxil.dll 和 LICENSE.txt 的目录。
