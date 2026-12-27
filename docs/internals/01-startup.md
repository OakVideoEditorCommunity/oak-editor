# 01 · From executable to active document

[中文](../zh/internals/01-startup.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Which program runs?

Set your first breakpoint at [`App.Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L69). This is a static method on the Avalonia application class. The filename, class name, assembly name and process name are four different things. Searching for a class called `Program` or a file called `MainWindow.axaml` misses the entry.

```text
dotnet/
  Oak.Desktop/Oak.Desktop.csproj ─┐
      Desktop.cs (WindowBackend)   ├─ Oak.Editor/Program.cs → App.Main
  Oak.Editor/Oak.Editor.csproj ───┘
      Wayland.cs (WindowBackend)
```

Read the [`Compile Include`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Desktop/Oak.Desktop.csproj#L29) item before looking for another entry point. Desktop compiles the sibling editor sources into its own assembly, omits Wayland.cs and supplies Desktop.cs. It also defines `OAK_DESKTOP`. The Wayland target brings its own backend. Choose the startup project first when debugging platform behavior. A breakpoint in the excluded backend cannot fire.

```sh
rg -n 'Compile Include|DefineConstants|AssemblyName|OutputType' dotnet/Oak.{Desktop,Editor}/*.csproj
rg -n 'class (App|WindowBackend)|static int Main' dotnet/Oak.{Desktop,Editor}/*.cs
```

## Who calls whom?

1. [`Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L74) handles special invocations first. A monitor, a probe and a regular window can share one executable. Inspect `args` and the PID. Automatic OFX startup can run a child probe. Its success sentinel belongs to the parent/child protocol.
2. At [`StartWithClassicDesktopLifetime`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L162) the framework takes over. Stepping over the whole call may run until shutdown. Set breakpoints in both overrides before continuing. [`Initialize`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L192) installs shared styling, including compact Fluent controls. No XAML loader has to materialize the window.
3. [`OnFrameworkInitializationCompleted`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L211) handles recovery separately. In the ordinary path preferences, display policy, proxies and language packs precede construction. A label evaluated in a field initializer can already observe the selected language. The surface format is a startup decision.
4. [`Workspace()`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L360) builds the shell. Assignment to `desktop.MainWindow` hands it to the lifetime. The [`Opened`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L244) callback awaits `StartProject`, signals readiness and checks for updates. The smoke path has its own driver. A visible window alone says nothing about a project being open.
5. [`Begin`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L675) receives an editor session. Follow the order of document installation, layout, menu, refresh, dock restoration and timers. A panel constructor can now see a document but the first selection may still be empty.

## Lifetime contract

[`ProjectDocument`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L23) takes ownership of the supplied session even if initialization fails. The process-wide active flag protects shared history. Opening a second document would otherwise clear the first document’s undo stack. Several sequences inside one project share this document. Two viewers in one window also do not imply two sessions.

**Exercise.** Open an empty library, then a project. Record the first hit of each breakpoint above and inspect `document` before and after `Begin`. If the process never reaches Main, examine the runtime launch configuration first. If it reaches the recovery window only, trace the early return before investigating layout.

## Open Oak.sln in Rider

The [original solution](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/Oak.sln) listed five projects. The updated solution contains all ten. Build selection and project visibility are independent. In a solution configuration, ActiveCfg maps a project to a configuration and Build.0 includes it in the build. Compare the two sets in Oak.sln.

| Platform | Startup project | Additional projects |
| --- | --- | --- |
| Any CPU, x64, x86 | Oak.Desktop | — |
| Wayland | Oak.Editor | Gen → Wayland, Oak.WaylandProbe, Oak.DisplayProbe |

Both build Oak.Application, Quercus.NET, Oak.UnitTests and Oak.SdkTests. The probes are separate executables. DisplayProbe references the packaged Avalonia.Wayland while WaylandProbe uses the patched project. Do not expect the packaged assembly to expose the added subsurface API.

From the repository root with .NET SDK 10.0.114, compare project membership and compiler inputs. The first build needs no Avalonia checkout. Run the final two commands for native Linux Wayland.

```bash
dotnet sln Oak.sln list
dotnet msbuild dotnet/Oak.Desktop/Oak.Desktop.csproj -getItem:Compile | rg '"Identity".*(Program|Desktop|Wayland)\.cs"'
dotnet build Oak.sln -p:RestoreLockedMode=true
git submodule update --init third_party/Avalonia
dotnet build Oak.sln -c Release -p:Platform=Wayland -p:RestoreLockedMode=true
```

The [Avalonia fork](https://github.com/OakVideoEditorCommunity/Avalonia/tree/5d73d39e5a81f3b659df614abb1913a51c256d1b) carries two changes on 12.2.2. The subsurface API lets the compositor request a picture from Viewer.Presenter. ShutdownWorker lets the application join the Wayland thread before unloading native libraries. Both Gen and Wayland read third_party/Avalonia/src through Directory.Build.props. No separate preparation script or Src environment variable is needed. Reload the solution after initializing the submodule.

To run on Linux, set `QUERCUS_LIB` to the absolute directory containing a matched libquercus_engine.so and executable quercus-worker before building the Wayland solution. The staging target builds the preview bridge with a C compiler, pkg-config, wayland-scanner, wayland-protocols and development files for wayland-client, Vulkan and libplacebo. Check all three native files beside the executable. With the variable unset you can still compile the managed code.

---

[02 · Reading a code-built interface →](02-ui.md)
