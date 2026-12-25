# Avalonia 编辑器 i18n 审计（Oak.Editor）

## 修复后复核

- 八份语言包各包含 2191 个键，较基线增加 874 个。编辑器生产代码中直接以字面量调用 Translate 的 974 个不同键均可查到。
- 已将检查器、效果、AI 助手、项目管理、导出等界面的中英文分支迁入语言包。用户自定义翻译若出现格式错误，格式化标签可回退到内置文案。
- LanguagePackTests 检查键集合、重复键和位置参数。静态检查无法证明动态拼接的键、第三方错误信息或所有译文在实机上显示正确。

## 修复前审计记录

范围：`dotnet/Oak.Editor` 生产代码 101 个 C# 文件；排除 `*Checks.cs`/`WorkspaceChecks.cs`、日志、`LanguageMenu.cs` 与专有名词。只读审计，未执行构建/测试。

基线数据：
- 语言包：`assets/i18n/*.yaml` 共 8 种语言（en-US、zh-CN、de、es、fr、ja、pt、ru），每份 1317 个 key，key 集合一致。
- 编辑器直接 `Translate("...")` key：388 个唯一字面量，其中 184 个在语言包中找不到同名键。
- 扩大到封装函数和动态前缀后，约 264 个候选项需要人工核对。这个估算包含上面的直接调用，不能相加。
- `Local(zh, en)` 调用：约 676 处，分布在 54 个生产文件。

## 优先核对项

### 1. 大量 UI key 不存在于语言包，所有非中文语言回退英文
`Labels.Translate(key, fallback)` 在 Active 与 en-US 均无 key 时返回 `fallback`；非中文时 fallback 是英文，因此 de/es/fr/ja/pt/ru 这些界面整体显示英文（zh 显示中文），语言包无法生效。

| 缺失 key 前缀 | 数量 | 示例 |
|---|---:|---|
| `avalonia.*` | 148 | `Labels.cs:14` (`avalonia.AiEdits`)、`Labels.cs:18`、`ParameterPanel.cs:328` (`avalonia.DoubleClickToReset`)、`ParameterPanel.cs:435` (`avalonia.KeyOutsideClip`)、`ParameterPanel.cs:759` |
| `preferences.generation.*` | 23 | `GenerationPreferences.cs:37` (`preferences.generation.enable`)、`:49` (`...aliyun`)、`:69` (`...key_hint`) |
| `track_audio.*` | 18 | `TrackAudioEffects.cs:40` (`track_audio.title`)、`:50`、`:102` (`track_audio.effect.eq`)、`:156` |
| `audio.normalize.*` | 18 | `LoudnessDialog.cs:42` (`audio.normalize.preset.streaming`)、`:43`、`:44`、`:45` |
| `preferences.ai.*` | 13 | `AiPreferences.cs:27` (`preferences.ai.key_hint`)、`:31` (`preferences.ai.scan`)、`:34` (`preferences.ai.explanation`) |
| `startup.*` | 13 | `StartupRecoveryWindow.cs:15` (`startup.recovery.title`)、`:25`、`Labels.cs:270` (`startup.safeMode`)、`:271` (`startup.workerMode`) |
| `ai.*` | 9 | `Labels.cs:43` (`ai.error.tool_limit`)、`Labels.cs:30` (`ai.stop`)、`Labels.cs:31` (`ai.retry`)、`Labels.cs:35`-`:37` (`ai.example.1..3`) |
| `parameter.*` | 4 | `ParameterPanel.cs:750` (`parameter.color_picker`)、`ColorPickerControl.cs:102` (`parameter.eyedropper`)、`:107` (`parameter.eyedropper_hint`) |
| `captions.*` | 3 | `CaptionStylePanel.cs:71` (`captions.strokePixels`)、`:72` (`captions.glowPixels`)、`:85` (`captions.effectPixelsInvalid`) |
| `audio.props.*` | 3 | `Labels.cs:89` (`audio.props.duck_sidechain`)、`:90`、`:91` |
| `viewer.*` | 4 | `viewer.context.res_`、`viewer.context.show_presented_fps`、`viewer.transport.delivered_fps_tip`、`viewer.transport.presented_fps_tip`（见 `Viewer.cs` 等） |
| 其他 | 约 6 | `menu.edit.link/unlink` (`Labels.cs:249`-`:250`)、`manager.new.sequence_name` (`NewProjectDialog.cs:120`)、`effect_library.group.ungrouped` (`Effects.cs:464`)、`preferences.language.restart`、`preferences.section.ai`、`timeline.context.track_audio_effects` |

优先级：`avalonia.*` 覆盖所有通用控件/对话框，其次 `preferences.generation`、`track_audio`、`audio.normalize`、`preferences.ai`、`startup` 这几个新功能面；缺失 key 应一次性补进全部 8 份 YAML，并加 key 对齐检查。

### 2. `Local(zh, en)` 完全绕过语言包
`MenuCommands.cs:67` 定义：

```csharp
private static string Local(string zh, string en) => Labels.Chinese ? zh : en;
```

- 只支持中/英二选一；de/es/fr/ja/pt/ru 全部落到英文，也无法被语言包覆盖。
- 54 个生产文件、约 676 处调用；很多直接使用，未包在 `Labels.Translate` 中。示例：`Program.cs:554`-`:557`、`MenuCommands.cs:98`、`:143`、`:299`、`:333`、`ProjectHub.cs:53`-`:54`、`:76`-`:77`、`ProjectBin.cs:14`、`:243`、`:251`、`PostgresLibraryMenu.cs:30`-`:34`、`SequencePropertiesDialog.cs`、`ExportDialogs.cs`、`AssistantPanel.cs`（72 处）。
- 即使包在 `Labels.Translate(key, Local(...))` 中（如 `MenuCommands.cs:294`），只要上面第 1 项的 key 缺失，仍会回退到 `Local` 的中/英文本。

修复方向：将 `Local` 改为仅用 key 查表，或为每处补 key；动态前缀（`manager.`+key、`preferences.keyboard.`+key、`update.`+key、`transition.`+style）需逐个确认 key 存在于所有语言包。

### 3. 无 key 的双语 helper / 数组同样不支持语言包
- `PropertyDetails.cs:23` `Text(zh, en) => Labels.Chinese ? zh : en`，用于 `ProjectSettings.cs:34`、`:40`、`:43`、`:46` 等多处，只有中/英。
- `Labels.cs` 有 12 个公开属性/数组直接 `Chinese ? ... : ...`，没有 key：`Curves` (`:77`)、`StyleFields` (`:166`)、`Units` (`:177`)、`Alignment` (`:181`)、`LayoutFields` (`:183`)、`InvalidCaption` (`:187`)、`Anchors` (`:189`)、`PreviewSignal` (`:205`)、`CannotTrim` (`:208`)、`NothingToSplit` (`:212`)、`CameraHint` (`:220`)、`Views` (`:318`)。
- `AudioNodeCanvas.cs:123` 的 `Text(key, english, chinese)`、`StartupRecoveryWindow.cs:8`、`TrackAudioEffects.cs:26` 已接 key，但 key 缺失时同样回退中/英。

## P1 未翻译硬编码（用户可见）

- `ColorPickerControl.cs:18`：`"Expected #RRGGBB or #RRGGBBAA"` 错误提示。
- `ColorPickerControl.cs:36`：`ToolTip.SetTip(SwatchButton, "Color picker")`。
- `AssistantYolo.cs:74`：`Text = "You Only Live Once!"`（若视为品牌/彩蛋可保留，否则需 i18n）。
- `AssistantPanel.cs:197`：`Text = "Oak AI"`（品牌名，建议确认是否豁免）。
- `Viewer.cs:132`：`output.Text = "SDR"`（缩写，通常豁免）。
- `PostgresLibraryMenu.cs:36`/`Effects.cs:332` 的窗口标题 `"PostgreSQL"`/`"OpenFX"` 为专有名词；`PostgresLibraryMenu.cs:15` 与 `Preferences.cs:102` 的 `postgresql://user@host/database` 为格式示例；`TextDialog.cs:110`/`SubtitleImport.cs:20` 的 `"und"` 为 ISO 语言码。以上可保留。

## P2 建议顺序

1. **补 key（最高收益）**：优先 `avalonia.*` 148 个，再补 `preferences.generation`、`track_audio`、`audio.normalize`、`preferences.ai`、`startup`；同步更新 8 份 YAML。
2. **替换 `Local()` 调用**：至少先替换 54 个文件中直接 `Local(...)` 的用户可见文案，统一走 `Labels.Translate(key, ...)`；动态 key 前缀加白名单/存在性校验。
3. **补齐双语 helper 与数组**：`PropertyDetails.Text`、`Labels.*` 数组/属性、`Labels.Curves/Units/...` 增加 key 或资源条目。
4. **加回归检查**：构建期/CI 扫描 `Translate("...")`、`Text/T/Add` 的静态 key 与 8 份 YAML 的差集；对 `Local(` 直接调用的新增代码做 lint 拦截。


## AI 助手与后端补查

- 生成图片、视频、语音识别和授权提示中仍有中英文二选一的文案。新加的 YOLO 警告和生成目录提示已写入八个语言包。
- 部分导入、生成和配置异常会通过异常消息直接进入界面。需要按错误类型映射到翻译键，保留诊断详情供日志使用。
- 撤销记录中的动作名会进入历史面板。需同时核对应用层传入的动作名，不能只检索 Avalonia 控件。
- 本次运行了八个语言包的加载和重复键测试，另行比较了键集合。键集合相同只能证明文件结构一致，不能证明译文完整。
