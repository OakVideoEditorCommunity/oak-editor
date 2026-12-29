# Oak Video Editor [![CI](https://github.com/OakVideoEditorCommunity/oak-editor/actions/workflows/managed.yml/badge.svg?branch=main&event=push)](https://github.com/OakVideoEditorCommunity/oak-editor/actions/workflows/managed.yml)

 [中文](docs/zh/README.md)

Oak Video Editor is based on Olive, aiming to deliver a more complete and user-friendly editing experience.

[Read the source](docs/internals/README.md) · [源码阅读手册](docs/zh/internals/README.md)

## Note: For Chinese docs

Some of the docs are written in Chinese.You can translate them by this tool:

[Translator CLI](https://github.com/TUST-Open-Source-Club/translator)

which maintained by TUST OpenAtom Open Source Club.

## Screenshots

![Oak Video Editor workspace](docs/imgs/screenshot.png)

## Features

- Premiere-like keyboard shortcut experience
- OpenFX plugin support — the plugin system used by DaVinci Resolve
- End-to-end color management support
- 10-bit display output
- OCIO LUT support
- Proxy editing workflow
- Timeline interchange with DaVinci Resolve, Premiere Pro, and Final Cut Pro via OpenTimelineIO and Final Cut Pro XML

## Oak directory migration

The Avalonia editor uses the following application directories. Projects, media and explicitly selected external libraries keep their original locations.

| Purpose | Linux | Windows | macOS |
| --- | --- | --- | --- |
| Preferences and shortcuts | `$XDG_CONFIG_HOME/oak` | `%APPDATA%\Oak` | `~/Library/Application Support/Oak/Config` |
| Library, language packs and plug-ins | `$XDG_DATA_HOME/oak` | `%LOCALAPPDATA%\Oak` | `~/Library/Application Support/Oak` |
| Recovery and last library | `$XDG_STATE_HOME/oak` | `%LOCALAPPDATA%\Oak\State` | `~/Library/Application Support/Oak/State` |
| Application logs | `$XDG_STATE_HOME/oak/logs` | `%LOCALAPPDATA%\Oak\Logs` | `~/Library/Logs/Oak` |
| Regenerable media and proxies | `$XDG_CACHE_HOME/oak` | `%LOCALAPPDATA%\Oak\Cache` | `~/Library/Caches/Oak` |

Desktop logs rotate daily at UTC midnight. Oak removes its own logs older than 14 days at startup and on rotation. The default level is `Info`. Set `OAK_LOG_LEVEL` to `Debug`, `Info`, `Warning`, `Error` or `Fatal` before launch to change it.

Linux uses `~/.config`, `~/.local/share`, `~/.local/state` and `~/.cache` respectively when a variable is unset, empty or relative.

The default project library is `library.db` in the data directory. For example, with the default Linux paths, Oak copies `~/.config/oak/library.db` to `~/.local/share/oak/library.db` and copies `~/.config/oak/mediacache` to `~/.cache/oak/mediacache`. Under `~/.oak`, the `config/`, `data/`, `state/` and `cache/` subdirectories map to the preferences, data, recovery and cache directories respectively. Unclassified files keep their relative paths under the data directory.

- **v0.6 and v0.7** deprecate `~/.oak`. At first launch of each minor version the editor imports legacy files, including preview state from `oak-nativeaot`, into the appropriate roots. It copies the old default Oak database from the configuration directory using SQLite backup so committed WAL pages are included. Close older editors first and allow space for a copy of the media cache.
  If both databases exist, use **Open legacy library** or **Use default library** in the project manager to inspect each one. Oak remembers your selection. The two libraries have independent edit histories. Export a project copy from the older library and import it into the destination to preserve both versions.
- **v0.8** ends automatic migration and legacy path lookup. Before upgrading, verify projects, recovery files and custom packs in a transition release. Users who skip both releases must migrate their data manually.

Migration preserves originals for rollback and skips symbolic links. Existing destination files win. Check the original for conflicts and keep a backup until the migrated library has been verified. A failed import is retried on launch. To return to a previous release, close Oak and reopen its original library. Later changes in the new copy are independent.

### Keyboard shortcuts in the Avalonia preview

Open **Preferences → Keyboard**, search for an action, click its current binding and press the new keys. Escape cancels recording. If another action uses the same keys, Oak moves the binding and displays the previous action. **Apply** updates the current workspace and saves the bindings for subsequent launches.

The file named `shortcuts` in the preferences directory uses the Rust editor’s UTF-8 format. Each line contains an action ID, one tab and a keystroke. For example, to assign Alt+F8 to Split at Playhead, use the following line.

```text
split	alt-f8
```

A trailing tab with no keystroke disables an action. Removing its line restores the default. The [Avalonia registry](dotnet/Oak.Editor/ShortcutRegistry.cs) lists editable IDs. The preview preserves unknown IDs but cannot run their commands. Ctrl+L opens the library on the welcome screen and toggles clip links in the editor. Ctrl+Shift+L opens the library in the editor. Imported configurations must avoid conflicts. When exporting, choose a new file.

### SQLite library writes in the Avalonia preview

Opening a project works on an independent snapshot. The manager can create a project, import an OVE file, or duplicate a row in the selected library. **Save as new library project** adds the current edits under a fresh ID. The original row and the current OVE save target stay unchanged.

These explicit writes can upgrade the SQLite schema. Close other writers first. Before each write Oak backs up the database including committed WAL pages, checks that it opens, and keeps the backup under `library-backups` in the state directory listed above. Open a copy of a backup through the project manager to recover projects. Check free space periodically because each backup contains the whole library.

### Adding translations

Place `<language-code>.yaml` in `i18n` under the data directory, following [the English pack](assets/i18n/en-US.yaml). Set `language.name` to the language’s display name. Select the language in Preferences and restart. The editor merges translations by key and falls back to English for missing translated keys.

Personal packs override system and bundled packs. On Linux the default personal path is `~/.local/share/oak/i18n`. Default system paths in descending priority are `/etc/oak/i18n`, `/usr/local/share/oak/i18n` and `/usr/share/oak/i18n`. Set `XDG_DATA_DIRS` to replace the two shared data roots. Earlier entries take priority and relative entries are ignored. Windows also supports `%PROGRAMDATA%\Oak\i18n`. macOS also supports `/Library/Application Support/Oak/i18n` and the app bundle’s `Resources/i18n`.

## Download

- [Oak Video Editor](https://www.oakvideoeditor.org/download) for Windows, macOS and Linux
- [Oak Flatpak for Linux x86-64](https://flatpak.oakvideoeditor.org/oak.flatpakref) · [Installation and sandbox access](packaging/flatpak/README.md)
- [Oak WebAdmin](https://www.oakvideoeditor.org/download#webadmin) for shared project libraries · [Deployment guide](https://github.com/OakVideoEditorCommunity/oak-webadmin/blob/v0.1.1/docs/DEPLOYMENT.md#deployment-guide-english)

## Build Instructions

**C# / NativeAOT** — see the [Build Guide](docs/build.md) or [从干净检出构建 C# 编辑器](docs/zh/build-csharp.md).

The editor consumes the Quercus native engine through the `quercus-engine` submodule. Clone with `git clone --recurse-submodules` (or run `git submodule update --init --recursive`) before building. The project FFmpeg build is mandatory for engine builds: run `tooling/install-deps.sh` and `tooling/ffmpeg/build-ffmpeg.sh` on Linux or macOS.

See the [Quercus engine repository](https://github.com/OakVideoEditorCommunity/quercus-engine) for the native C ABI and worker.

## Roadmap

| Version | Theme | Core Deliverables |
| :-- | :-- | :-- |
| **0.5** | **Rust Rewrite** | Oak rewritten in Rust |
| **0.6 (current)** | **Color, Audio & Performance** | AI video editing, scopes (waveform/vectorscope/histogram), three-way color wheel panel, multicam editing support, BWF timecode sync, audio meters (LUFS/VU), batch render queue |
| **0.7** | **Animation, Tracking & Collaboration** | Bézier keyframe curve editor, basic point tracking, image stabilizer |
| **0.8** | **Stability Milestone** | Project file format freeze (backward compatibility promise) — the "feature freeze" testing period before 1.0 |
| **1.0** | **Production Ready** | Complete documentation, installers, known issues list, community support channels — declared "ready for serious projects" |

## OpenFX startup in the NativeAOT editor

By default Oak checks plugin discovery in a temporary process and renders trusted OpenFX effects in the editor. A faulty plugin can crash the editor.

- Use `--ofx-worker` to render in a separate process. Discovery and instance creation still run in the editor.
- Use `--safe-mode` (also `--no-ofx`) to skip OpenFX scanning and loading for this launch. Use this if Oak crashes during startup. Restart normally to load plugins again.

The Linux application launcher also offers both actions in its context menu. New project windows inherit the selected mode.

If Oak exits unexpectedly before the workspace opens, a recovery dialog offers worker mode or safe mode. After a worker-mode crash only safe mode is offered. Recovery returns to the project manager. Safe mode does not launch another recovery dialog.

Both troubleshooting modes show their name in the title bar and enable Debug logging for that session. The recovery dialog includes a selectable log directory.
