# 构建指南

编辑器使用 C# / NativeAOT。环境准备、Quercus 引擎配置、NativeAOT 发布、测试和打包步骤见[从干净检出构建 C# 编辑器](build-csharp.md)。

Quercus 原生引擎仍是独立的 Rust 项目，以 `quercus-engine` 子模块形式引入。请使用该项目提供的命令构建；本仓库中的旧 Rust 编辑器工作区、前端和示例已经移除。

`ai/` 下的独立 Agent 工具保留各自的 Cargo 工作区和构建说明，不参与编辑器的 NativeAOT 构建。

持续集成与发布打包配置见 `.github/workflows/managed.yml` 和 `.github/workflows/cd.yml`。
