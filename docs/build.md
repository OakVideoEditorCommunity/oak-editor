# Build Guide

The editor is a C# / NativeAOT application. Follow [Build the C# editor from a clean checkout](zh/build-csharp.md) for prerequisites, Quercus engine setup, NativeAOT publishing, tests and packages.

The Quercus native engine remains a separate Rust project and is included as the `quercus-engine` submodule. Build it with the commands in that project; the old Rust editor workspace, frontend and examples have been removed from this repository.

Standalone agent tools under `ai/` retain their own Cargo workspaces and build instructions. They are independent of the editor's NativeAOT build.

For package-specific CI behavior, see `.github/workflows/managed.yml` and `.github/workflows/cd.yml`.

## Linux AppImage (x86-64)

The Debian 13 CD job also builds a type 2 AppImage from its NativeAOT
package. To reproduce it on Debian 13 amd64, start with the Debian package
from CD and run these commands in the repository root.

```bash
sudo apt-get install ./target/release/oak-editor_*+debian_amd64.deb curl squashfs-tools desktop-file-utils
tooling/package/build-appimage.sh target/release/oak-editor_*+debian_amd64.deb
```

The script verifies the pinned AppImage runtime and license, then checks the
extracted libraries and starts the editor's headless library query. For an
offline build, point `APPIMAGE_RUNTIME_DIR` at a directory containing the
two pinned files named `runtime` and `LICENSE-runtime`.

The output is `target/release/Oak-<version>-x86_64.AppImage`. After downloading,
make it executable with `chmod +x`. Use a Wayland desktop with glibc 2.39 or
later, system graphics drivers, Vulkan, ALSA and PipeWire. The bundled
libraries include libplacebo, VA-API, oneVPL and ICU. On hosts without FUSE,
pass `--appimage-extract-and-run` before any Oak options.
