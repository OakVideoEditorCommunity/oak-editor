# Build Guide

The editor is a C# / NativeAOT application. Follow [Build the C# editor from a clean checkout](zh/build-csharp.md) for prerequisites, Quercus engine setup, NativeAOT publishing, tests and packages.

The Quercus native engine remains a separate Rust project and is included as the `quercus-engine` submodule. Build it with the commands in that project; the old Rust editor workspace, frontend and examples have been removed from this repository.

Standalone agent tools under `ai/` retain their own Cargo workspaces and build instructions. They are independent of the editor's NativeAOT build.

For package-specific CI behavior, see `.github/workflows/managed.yml` and `.github/workflows/cd.yml`.

## Linux AppImage (x86-64)

Build FFmpeg, Quercus and the NativeAOT editor in a clean **Debian 12
amd64** environment. After building Quercus, run the following from the
repository root. The intermediate `+appimage` package is for staging only.
The Debian 13 installation package cannot substitute for it. Debian testing
and unstable can drop the specific ICU and libplacebo versions required by
that package, so use the AppImage on those systems.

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

The script verifies the pinned AppImage runtime and license, then checks the
extracted libraries and starts the editor's headless library query. For an
offline build, point `APPIMAGE_RUNTIME_DIR` at a directory containing the
two pinned files named `runtime` and `LICENSE-runtime`.

The output is `target/release/Oak-<version>-x86_64.AppImage`. After downloading,
make it executable with `chmod +x`. Use a Wayland desktop with glibc 2.36 or
later, system graphics drivers, Vulkan, ALSA and PipeWire. The bundled
libraries include libplacebo, VA-API, oneVPL and ICU. On hosts without FUSE,
pass `--appimage-extract-and-run` before any Oak options.
