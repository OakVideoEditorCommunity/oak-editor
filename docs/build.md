# Build Guide

The editor is a C# / NativeAOT application. Follow [Build the C# editor from a clean checkout](zh/build-csharp.md) for prerequisites, Quercus engine setup, NativeAOT publishing, tests and packages.

The Quercus native engine remains a separate Rust project and is included as the `quercus-engine` submodule. Build it with the commands in that project; the old Rust editor workspace, frontend and examples have been removed from this repository.

Standalone agent tools under `ai/` retain their own Cargo workspaces and build instructions. They are independent of the editor's NativeAOT build.

For package-specific CI behavior, see `.github/workflows/managed.yml` and `.github/workflows/cd.yml`.
