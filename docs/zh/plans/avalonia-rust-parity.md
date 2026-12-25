# Oak 桌面功能迁移核对表

对照基线为 Rust 提交 `6a3fa6bb8`。核对范围包括 [命令注册表](../../../crates/oak-app/src/actions.rs)、[全局派发](../../../crates/oak-app/src/app/actions.rs)、[面板派发](../../../crates/oak-app/src/panels/commands.rs) 和时间轴交互。注册表有 164 个动作，其中 18 项是两组数字键。Rust 有些动作只有菜单或工具状态，没有编辑实现。

表中“已接入”表示存在可调用的编辑路径。它仍需工程对照、平台测试和异常路径验收。覆盖率衡量代码执行情况，不能换算成功能完成率。

项目库条件重命名和删除需要 Quercus 迁移分支 `8e45b29` 或后续版本。
录音需要 Quercus 迁移分支的 `8cf1b47` 或后续版本。`Oak.SdkTests/audio-test.sh` 在独立 PipeWire 服务中检查合成信号、插入区间及撤销重做。

生成器放置需要 Quercus 迁移分支的 `1e607134` 或包含该修复的后续版本。旧库虽有操作码 17，但无法将节点创建加入片段的撤销组。使用 `Oak.SdkTests --graph <含音视频的测试素材>` 验证四类视频生成器及测试音的撤销、重做、修剪、重开、视频像素和测试音混音结果。

## 素材与声道

以下操作需要 Quercus 迁移分支的 `9f92743` 或后续版本。

- 项目面板可创建嵌套文件夹，右键移动素材、序列和文件夹。“从项目中移除”保留磁盘文件。若时间线仍引用所选项目，需再次确认才能同时移除引用片段。锁定轨道上的引用及非空文件夹仍受保护。
- 在含音频的素材上右键选择“音频声道…”。映射作用于该素材及所有引用它的片段。选择“单声道复制到左右声道”会把同一信号送入左右声道。自定义矩阵每行对应一个输出，每列对应原始输入，增益范围为 −4 至 4，0 静音，负值反相。可重置为自动路由或撤销。
- 当前读取首条音频流的原始布局，最多 64 输入、8 输出。显式映射使用原片的音频，避免代理预先合并声道。立体声预览与导出总线会对环绕声下混。多音频流独立选择和离散多声道交付待完成。
- 将普通序列或多机位序列拖到解锁的视频轨即可嵌套。多机位源序列优先选择起点有画面的机位，并附加该机位的链接音频。可多选未链接的多机位视频，右键“恢复多机位音频”，一次撤销整个操作。已有音频不会被覆盖。禁止循环引用。可删除序列最后一个片段并撤销。
- `dotnet/Oak.SdkTests/bin-routing.sh` 检查磁盘文件保留、分组撤销、嵌套放置、单声道、立体声与 5.1 提取、工程重开以及 WAV 导出采样。

- 支持多选导入，或把文件拖入项目面板和未锁定的音视频轨道。单击序列选中，双击或按 Enter 打开。
- 多机位向导支持按起点、音频波形或时间码同步，可逐项调整偏移。数字键 1–9 在播放头切开视频与链接音频并切换机位，Ctrl 加数字键只切换机位。

- 音频同步按需尝试其他音轨和已匹配机位。每条音轨最多读取开头 12 分钟，使用 50 毫秒窗口，每对机位最多搜索约 10 分钟的偏移。若有效重叠只出现在后段，可改用时间码。

- 移动、修剪或波纹删除后，节目画面、机位网格和缩略图按宿主片段的素材时间取帧。新建多机位时，第一机位带音频的情况下，跟随机位的音频与视频等长，晚开机的部分以静音填充。旧工程不会自动延长音频或重建已断开的链接。
- Quercus `b13cb3f` 起，多机位可以经过宿主效果链调色，切换机位时链接音频仍按宿主素材时间对齐。
- Quercus `a6774fc` 起，撤销时为字幕轨、多机位、特效和时间轴节点保留编号，防止重做前新分配的节点占用它们。
- 过渡版本的项目管理器提供旧版项目库入口。若新旧库都存在，重新启动时保留显式选中的库，不合并同名项目。

## 调光

- “基础调光”在 ACEScg 线性空间处理亮度、对比度、曝光、阴影、高光、白色和黑色。曝光以 EV 为单位，范围为 ±16，其余六项范围为 ±100，默认值均为零。
- 效果库单击选中，双击或按 Enter 应用，也可拖入目标面板。
- OCIO 线性与对数调色按总控、红、绿、蓝纵向排列四行滑块和数值框。检查器仅在范围适合交互时提供滑块。

## 命令核对

| Rust 动作 | Avalonia 入口与限制 |
| --- | --- |
| NewProject、OpenProject、OpenFromLibrary、ProjectManager、NewSequence、NewFolder | 文件菜单和启动页。项目使用独立进程，项目库支持 SQLite 和 PostgreSQL。单击 SQLite 或 PostgreSQL 项目默认取得写锁并自动保存，右键可打开独立副本。新建项目默认放入当前或默认项目库，支持复制、显式导入 OVE 和将当前编辑另存为新项目。启动页可切回默认库，缺失时显式初始化，遇到残留恢复文件会停止。项目库右键可按需显示修改时间、时长、轨道、剪辑和素材数量，也可导出当前快照到新 OVE 文件、重命名库内名称或确认删除。本地库在重命名和删除前备份数据库，删除时同时检查 UUID、原名称、行 ID 和修订号。按项目取得 90 秒数据库写锁并备份，每 20 秒续租，编辑后排队写入项目库，Ctrl+S 和关闭时等待保存完成。持锁重命名校验租约、原名称及修订号，不改变历史游标。数据库校验 UUID、行 ID 和日志修订号，冲突时停止写回并保留本地修改。保留显式导出与另存 OVE；另存为 OVE 后解除关联。锁冲突时可重试或打开独立副本。PostgreSQL 需 Quercus `06f7150` 或更新版本。远程库支持带锁编辑、导入、复制、详情、导出、重命名和删除，跨机验收待完成。详见[协作锁设计](collaboration-locks-v0.6.md)。 |
| SaveProject、SaveProjectAs、ClearOpenRecent、CloseProject、Exit、Revert | 可保存新副本、继续保存该副本、清空最近项目、关闭窗口。F12 还原已打开的 OVE 或最近保存的副本。关闭项目后在同一进程重建工作区，返回管理器；退出则关闭进程。 |
| Import、ImportSubtitles、ExportSubtitles、Export、ProjectProperties | 可导入素材和字幕。“文件 → 导出”分为序列、时间线和字幕。Ctrl+M 打开序列导出对话框，可选 H.264、ProRes 或 WAV。可独立拖动 SDR 预览，选择完整序列或入出点、烧录字幕、关闭音频。H.264 支持 CRF、CQP、目标码率、目标大小及 AAC 码率。“添加到队列”冻结当前快照，“导出”启动整个队列。“文件 → 导出队列”可查看进度、设置和失败原因，支持取消和移除记录。最多同时保留八项未完成任务，按顺序编码。记录仅在当前窗口会话内保留。OTIO 和 FCPXML 仅交换基础剪辑。 |
| CaptionTracks、ConvertText、SubtitleProperties | 有字幕面板和轨道样式。可将选中的无特效静态文字批量转到新建或已有字幕轨，原片段停用，可撤销。字幕导入支持选择已有轨或新建轨、按播放头偏移、预览目标轨和重叠分轨。 |
| Undo、Redo、Cut、Copy、Paste、PasteInsert、Duplicate、Rename、Delete、RippleDelete | 编辑菜单和键盘操作。联动音视频剪辑作为一次历史操作。 |
| SplitAtPlayhead、SpeedDuration、DefaultTransition、LinkUnlink、EnableDisable、Nest | Ctrl+K 默认切割播放头处所有未锁定的音视频轨，可在轨头取消目标。同步切割的链接片段按切点两侧分别保留链接。右键菜单按选区显示链接或取消链接，单选、混合链接状态及锁定片段禁用。Ctrl+R 与 Rust 一样接受倍数或百分比，两版均无按时长反推速度的独立输入。 |
| SelectAll、DeselectAll、SelectAfterPlayhead、Insert、Overwrite | 时间轴和素材区按焦点选择，逗号与句号使用素材入出点。会拆散联动片段的覆盖会被拒绝。 |
| RippleToIn、RippleToOut、EditToIn、EditToOut、MoveInToPlayhead、MoveOutToPlayhead、NudgeLeft、NudgeRight | 支持波纹、滚动、普通修剪和逐帧微移。同一轨道有多个相互影响的切点时拒绝批量滚动。 |
| SetInPoint、SetOutPoint、ResetIn、ResetOut、ClearInOut、DeleteInOut、RippleDeleteInOut、Marker、RemoveMarker、SetWorkArea、ClearWorkArea | 已接入。素材范围与序列工作区独立。 |
| ZoomIn、ZoomOut、IncreaseTrackHeight、DecreaseTrackHeight、ToggleShowAll、FullScreen、FullScreenViewer、ThemeDark、ThemeLight | 支持时间轴和轨高缩放、全屏、主题切换。浅色主题覆盖轨头、时间轴、素材列表、节点及播放控件。查看器保留中性灰衬底和黑色视频区域。 |
| GoToStart、PrevFrame、PlayPause、PlayInToOut、NextFrame、GoToEnd、GoToPrevCut、GoToNextCut、GoToIn、GoToOut、ShuttleLeft、ShuttleStop、ShuttleRight、Loop | 时间轴聚焦时，空格默认播放或暂停，可重绑定。需要按设备核验长时间播放、反向播放和音画同步。 |
| AddVideoTrack、AddAudioTrack、RemoveTrack、SequenceSettings | 序列菜单和轨头右键提供轨道操作。时间轴可新建字幕轨。项目面板中可右键项目名或序列条目进行重命名、查看属性。项目属性中可选择并编辑其他序列的名称、宽高、帧率和隔行扫描状态，无需切换时间线。 |
| AudioGain50、AudioGain100、AudioGain200、AudioPanLeft、AudioPanCenter、AudioPanRight、AudioFadeIn、AudioFadeOut、AudioAddVolume、AudioAddPan、AudioProperties | 序列音频命令和检查器。音频效果链的节点表示仍有别于视频图。 |
| SeqCache、SeqCacheInOut、SeqCacheClear | 支持全序列或入出点范围的浮点画面缓存、Esc 取消和手动清除。超过 4 GiB 会先确认。最多缓存八个区间，按序列、修订号和预览尺寸匹配。 |
| FocusProject、FocusSourceViewer、FocusProgramViewer、FocusNodeEditor、FocusInspector、FocusHistory、FocusCaptions、FocusTimeline、FocusEffectLibrary、FocusMulticam、FocusAiAssistant、MulticamWizard、MaximizePanel、ResetDefaultLayout | 窗口菜单、面板拖动、拆窗、反引号最大化。可拖动面板分隔条调整比例。面板可关闭，从窗口菜单重新打开。关闭工程后在状态目录保存标签顺序、停靠分组、关闭状态、活动页和浮窗尺寸。再次打开工程时恢复，浮窗居中以适应显示器变更。无效布局回退默认值。 |
| PointerTool、TrackSelectTool、RippleTool、RollingTool、RazorTool、SlipTool、SlideTool、ZoomTool、HandTool、TransitionTool、Snapping | 工具选择和吸附保留在时间轴及快捷键中。“工具”菜单不再重复列出这些操作和窗口面板。拖动、切割、框选、锁轨和撤销有回归测试。 |
| EditTool、AddTool、RecordTool、AddEmpty、AddBars、AddShape、AddSolid、AddTone、AddTitle、AddSubtitle | 已有标题和字幕入口。空片段（透明纯色）、彩条、形状、纯色可从“工具 → 添加”或视频效果库添加，也可拖到未锁定的视频轨，默认五秒。测试音约五秒，按序列帧率取整，至少一帧，要求帧率不低于 0.1 fps。将 1 kHz、−20 dBFS 立体声 WAV 保存到用户选择的新文件，并在播放头位置新建音轨放置。撤销保留源文件。X 选择关联片段并打开检查器，标题可直接编辑。A 在点击位置打开视频轨标题对话框。R 在音轨上请求录音，默认禁用输入。须在偏好设置选择输入设备并明确选择新文件后才启动输入。以设备采样率保存单声道 PCM16 WAV，最多 1 GiB，只插入完整帧，目标区间冲突时保留文件。 |
| UseProxyMedia、ProxySettings | 全局预览开关与逐素材代理状态独立。回放菜单和序列查看器右键菜单共用显示分辨率，按时间线尺寸选择完整、1/2 或 1/4。素材查看器独立设置。已用不同颜色的原片和代理验证两个查看器，支持批量开关和设置生成参数。代理和序列缓存优先使用项目路径，其次为全局缓存目录。 |
| SyncBySourceTime、SyncByWaveform、SyncByWaveformSpeed | 片段右键菜单。波形步长 50 毫秒，普通搜索最多分析开头 12 分钟，变速搜索最多分析开头 60 秒。低置信度、超出片源和会导致重叠的匹配不应用。 |
| MulticamSwitch1 至 MulticamSwitch9、MulticamSwitchNoSplit1 至 MulticamSwitchNoSplit9 | 多机位面板或时间轴选中多机位片段后使用数字键。Ctrl 加数字键只切换机位。 |
| Preferences、ActionSearch、Feedback、BugReport、About | “视图 → Language”和项目管理器的 Language 菜单列出跟随系统及各语言的自称，勾选当前设置，重启生效。另有设置、命令搜索、反馈、报告问题和关于。关于对话框沿用 Rust 的版本、简介、致谢及 Olive 来源文案，八个内置语言包共用同组键。可重绑定 99 个有默认键的动作和 65 个 Rust 无默认键动作，使用 Rust 的 shortcuts 格式，支持导入导出。可枚举、刷新、选择和保存输入输出设备，输出设备缺失时回退到系统默认。启动更新检查使用 Rust 版的版本比较规则，可在常规设置关闭。Wayland 预览可选择 10 位自动输出或 8 位 SDR，重启生效。桌面后端仅有 8 位 SDR。X11 和未开启 ACM 的 Windows 支持按屏幕读取 ICC 或手动选取配置文件。Wayland、XWayland、macOS 和开启 ACM 的 Windows 交给系统管理显示色彩，macOS 暂不支持手动接管。可选择启动时恢复 SQLite 库或打开 PostgreSQL 连接框，仅允许保存无密码地址。 |

## 查看器和效果库

- 检查器的动画参数支持 Alt+K、参数右键菜单和“添加关键帧”按钮。片段右键菜单可以选择参数。视频参数按素材时间写入，音频参数按序列时间写入。同一时刻更新已有关键帧，保留原有插值。

- 时间轴左侧固定“添加文字片段”，其余工具可横向滚动。新建和双击编辑复用同一对话框，文字片段放在视频轨，不依赖字幕轨。
- 暂停并选中变换或裁剪效果后，序列查看器显示八个边角控制点。变换另有中心移动点。拖动时显示轮廓，松开后一次提交，Esc 取消。带关键帧或参数连线时使用检查器。
- 变换默认等比缩放，取消勾选后可分别设置 X、Y。裁剪默认保留透明区域，可勾选“裁剪后填满画面”，围绕剩余区域的中心等比放大到覆盖整个画面。控制点仍以填满前的源画面为基准。

- 序列查看器右键菜单可切换帧率显示。优先统计呈现反馈，缺少反馈时统计已交付帧，悬停可查看来源。
- 颜色选择器可从素材和序列查看器取色。取色读取当前预览帧，按帧的 sRGB 或 BT.2020 PQ 编码转换回线性 ACEScg。PQ 参考白为 203 尼特。按 Esc 取消，点击有效像素提交一次修改。
- OpenFX 按插件声明的分组路径逐层展开。搜索时展开匹配项，清空搜索后恢复折叠状态。插件分组与渲染上下文分别读取。
- Linux 原生 Wayland 播放最多预取十帧，通过 Vulkan 共享显示图像，导入失败时回退到 CPU。暂停取色仍需可读像素。详见 [GPU 帧交付方案](gpu-preview-interop.md)。四轨 4K30 或两轨 4K60 持续播放仍待验收，需同时记录实际呈现帧数、帧间隔和丢帧。

## Rust 基线之后的增量

下列 Oak PR 单独核对，保留原功能和异常路径测试后再验收。

| 来源 | C# 接入范围及待核验项 |
| --- | --- |
| [#62](https://github.com/OakVideoEditorCommunity/oak-editor/pull/62) | AI 助手有排队、替换提示、停止及重试入口。逐轮工具进度和工具结果详情仍需核对。 |
| [#63](https://github.com/OakVideoEditorCommunity/oak-editor/pull/63) | 片段 Ducking 可选择侧链源轨。需核验锁轨、删除源轨及重开后的路由。 |
| [#64](https://github.com/OakVideoEditorCommunity/oak-editor/pull/64) | 响度归一化对话框支持序列或所选片段、目标 LUFS 和可选真峰值上限。SDK 测试已核对实际输出响度与真峰值。 |
| [#65](https://github.com/OakVideoEditorCommunity/oak-editor/pull/65) | 轨道级效果链支持成组编辑，SDK 测试覆盖实际混音、侧链压低、撤销及重做。 |

未打开序列时，拖入项目素材或本地文件可按首个视频的格式新建序列。多机位面板当前机位按所在序列的视频轨渲染，其他机位只显示各自的效果。

AI 助手支持流式回复及按服务地址保存共享选项。可随问题发送播放头画面及最多八张带时间码的序列采样。采样不等于模型能任意调用 Rust 的取帧接口。素材探测、片段放置、移动、修剪、波纹删除、转场和效果参数、导出及长期记忆仍未对齐。

AI 工具按调用路径核对。已接入九个 example-mcp 名称，包括项目概况、素材清单、节点类型、时间线、标记、历史记录，以及添加轨道、添加标记和切割片段三种编辑建议。其余 [Rust 工具](../../../ai/oak-ai-tools/src/dispatch.rs) 和 [example-mcp](https://github.com/OakVideoEditorCommunity/example-mcp) 需核对参数、当前工程绑定、授权、撤销及失败恢复。工具注册数量不代表助手可执行的操作数。

## 命令之外的验收

- 以同一份工程核对素材、联动关系、字幕位置、效果参数、关键帧及保存再打开后的状态。单独记录 Quercus C ABI 无法表达的操作。
- Linux 原生 Wayland 和桌面 SDR 后端分别验证。Windows、macOS 的 10 bit、HDR 和 ICC 实机验收独立记录。
- 在没有 dotnet 的隔离环境解包并运行安装包，核对库、语言包、代理、输入和播放。不得用工作区的动态库代替包中库。
- 只有所有行为差异已关闭、交互与视觉回归通过、三平台验证完成后，才能将迁移标为完成。
