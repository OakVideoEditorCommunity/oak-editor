# Oak Video Editor 0.6.0 Release Notes

[简体中文](zh/release-notes-0.6.md)

Oak 0.6 brings footage selection, rough cuts, and team handoffs together. Ask the AI assistant to find standout answers in hours of interviews, switch angles in the multicam view, then hand the cut to a colleague for finishing. This release also adds local transcription, multitrack caption editing, and an export queue.

The desktop interface now uses C# and Avalonia, compiled with NativeAOT. Quercus continues to handle video processing.

## Oak AI editing assistant

Start with a brief in your own words. For example, after importing several interviews, try asking:

> Pick one line from each of the four guests about their first time using Linux. Cut a 30-second opener, starting with the most surprising answer. Trim long pauses between answers, but keep each person’s reaction just before they speak.

### Find the right moments

The assistant can use Whisper transcripts and silence intervals to locate candidate clips. With permission, it can inspect any frame of imported footage or the sequence, up to 10 frames at a time. Ask it to compare expressions and framing before and after a line to find a good cut point.

### Go from a shortlist to a rough cut

Ask for a shortlist of quotes and timecodes first if you want to review the choices. With **autonomous editing** enabled, the assistant can place, split, and trim clips in the current sequence. It can also add captions, titles, and transitions, set keyframes, and adjust available OpenFX effects.

You can change direction mid-edit with a follow-up like “Hold a little longer on the third guest’s pause.” Tool calls appear in the conversation. Stop the task at any time, undo individual edits, or take over on the timeline. Saved conversations let you pick up the work later.

### Generate and import media

Use an OpenAI-compatible service for chat and configure image and video generation separately through local ComfyUI, cloud services, or custom JSON adapters. For example, ask the assistant to create interview backgrounds from several angles and import the results directly into the project. Each project can have its own output folder.

**Before using cloud services**

Local Whisper transcription requires no chat service. A cloud assistant may receive frames, transcripts, and other material you allow it to access. **YOLO (skip confirmations)** skips permission prompts and confirmation of third-party calls that may incur charges.

## Multicam editing is available

Oak v0.5 hid the multicam controls because of stability issues. This release makes them available again. Select at least two videos in the Project panel, right-click **Create multicam**, then sync by clip start, audio waveform, or source timecode.

- Open the multicam panel to compare angles in a grid. During playback, press **1–9** to cut at the playhead and switch angles. Use **Ctrl + number** to change the angle for the current segment without adding a cut.
- Drag a multicam sequence onto the timeline, then move and trim it like a regular clip. This release improves audio sync after repeated switches and moves. Color grading follows the active angle.

## Local transcription and multitrack captions

- Transcribe a source clip with audio or a sequence mix locally with Whisper, then generate a caption track from the transcript. Download a model in Settings or select an existing model file.
- Add or update captions at the playhead or enter minutes, seconds, and milliseconds. Pick the destination track from a single menu.
- Marquee-select, move, and trim cues directly on the timeline, or copy and paste them across tracks. Hide or lock individual tracks, choose fonts and point sizes, and export SRT, WebVTT, or ASS files.

## Team editing with shared project libraries

For the first time, teams can work together in a shared Oak library. Consider a multicamera interview. One editor can cut the full interview while a second editor works on a trailer in a separate project in the same library. When the rough cut is ready, the first editor saves and closes the project. The finishing editor can then open the latest cut straight from the library without exchanging project files.

### Sign in with your team account

1. In the Project Manager, choose **Connect remote project library**. Enter your team’s **Oak WebAdmin service address, username, and sign-in password**.
2. Oak retrieves the libraries you can access. If you have access to one library, Oak connects automatically. If you have several, choose one from the list. WebAdmin supplies the database address and a separate database password behind the scenes.
3. Open an existing project or create one. You can choose to save your login in the operating system’s credential store.

### Hand off a project

**Editors can work on different projects in parallel. Only one editor at a time can save changes to a given shared project.** The editing lock covers every sequence in that project. For parallel work, consider splitting episodes, scenes, or deliverables into separate projects.

- If a colleague has the project open for editing, Oak shows who holds the lock and how much time remains on the current lease. The lease renews automatically while they work. Once they close the project, select **Retry** to take over.
- To experiment with an alternative cut, choose **Open Independent Copy**. Changes to the copy do not overwrite the shared project or merge back automatically.
- If a network interruption causes the lock to expire, Oak prompts you to save a copy so you can keep unsaved edits.

### Set up the team and its workstations

[Oak WebAdmin](https://github.com/OakVideoEditorCommunity/oak-webadmin) is a separate, browser-based control panel with a setup wizard. Administrators can create multiple project libraries, grant access to users or groups, reset passwords, disable accounts, and manage database schema upgrades centrally. Teams with an existing PostgreSQL setup can still connect manually.

The library stores editing data. **Each workstation also needs access to the source media.** For example, the same NAS folder might appear as `/media/team/Interview` on one workstation and `/mnt/nas/Interview` on another. Local path mappings let both editors find the footage without relinking each clip. Workstations need network access to both WebAdmin and PostgreSQL. See the [WebAdmin deployment guide](https://github.com/OakVideoEditorCommunity/oak-webadmin/blob/main/docs/DEPLOYMENT.md).

## Everyday editing

- **Timeline and media** — Drop footage onto an empty timeline to create a sequence that matches the source. Organize media in folders, navigate with breadcrumbs, import in batches, and nest sequences. Still images retain their original dimensions. Drag an edge to extend a still.
- **Viewer and keyframes** — Adjust crops, transforms, text boxes, and mask vertices in the sequence viewer. Unlink horizontal and vertical scaling when needed. Add keyframes at the playhead from the inspector, a context menu, or a shortcut.
- **Transitions** — Choose a cross dissolve, fade, wipe, slide, or push from the Effects library. Apply transitions between adjacent video, still, and text clips, or fade a clip into a gap.
- **Audio** — Remap source channels, including sending mono audio to both left and right. Track effects include three-band EQ, a noise gate, a limiter, and sidechain ducking to lower background audio during speech.
- **Keyboard** — Start with the Premiere Pro preset or import a DaVinci Resolve shortcut text file. Oak reports how many bindings could not be mapped. You can also import and export Oak shortcut configurations.
- **Export queue** — Export sequences, timelines, and captions separately. Preview a sequence, choose an In/Out range, and select formats including H.264, HEVC, ProRes 422, WAV, FLAC, and AAC. Each job keeps a snapshot of the project as it was when queued and has its own progress and details view.

## Performance and plugins

- Oak reuses unchanged timeline, bin, and viewer content during edits. Playback prepares up to 10 frames ahead and reduces redundant copies and GPU readbacks. Performance still depends on footage, track count, plugins, and hardware.
- OpenFX effects render in process by default. After a startup failure, you can isolate plugins in a separate worker or start in safe mode to skip plugin scanning. The window title and on-disk logs identify the diagnostic mode.

## Before upgrading

1. Back up your v0.5 library and media, then test with a project copy. Use OVE copies to exchange projects between versions. The Linux build uses Wayland and retains the `oak-editor` package and command name. Check the replacement prompt when installing over a previous version.
2. The PostgreSQL client no longer creates or migrates tables. If a library is uninitialized or its schema is incompatible, Oak stops the connection attempt and asks you to contact the administrator.
