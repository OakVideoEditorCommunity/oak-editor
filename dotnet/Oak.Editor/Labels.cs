using System.Globalization;

internal static class Labels
{
    internal static Oak.Application.LanguagePacks Packs { get; set; } = null!;
    internal static bool Chinese => Packs?.Active.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ??
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    /// <summary>Format a localized message with a fallback for invalid translations.</summary>
    internal static string Format(string key, string fallback, params object?[] args)
    {
        try { return string.Format(Translate(key, fallback), args); }
        catch (FormatException) { return string.Format(fallback, args); }
    }

    /// <summary>Resolve a resource key with caller-supplied fallback text.</summary>
    internal static string Translate(string key, string fallback) => Packs?.Get(key, fallback) ?? fallback;
    /// <summary>Display the translated effect name when available.</summary>
    internal static string EffectName(string typeId, string fallback) =>
        Oak.Application.EffectLabels.Name(Packs, typeId, fallback);
    /// <summary>Resolve a parameter label in its effect context.</summary>
    internal static string ParameterName(string typeId, string parameterId, string fallback) =>
        Oak.Application.EffectLabels.Parameter(Packs, typeId, parameterId, fallback);

    internal static IReadOnlyList<string> RampCurves =>
        [Translate("node.ramp.curve.auto","Auto"), Translate("node.ramp.curve.linear","Linear"), Translate("node.ramp.curve.smooth","Smooth"), Translate("node.ramp.curve.rgb","Perceptual RGB")];

    internal static IReadOnlyList<string> RampOptions =>
        [Translate("node.ramp.linear","Linear"), Translate("node.ramp.radial","Radial"), Translate("node.ramp.fade","Radial fade")];

    internal static string RadialLabel(string key, string fallback) => key switch
    {
        "point0_in" => Translate("node.ramp.center","Center"),
        "point1_in" => Translate("node.ramp.radius","Radius point"),
        "color0_in" => Translate("node.ramp.inner","Center color"),
        "color1_in" => Translate("node.ramp.outer","Edge color"),
        _ => fallback
    };

    public static string AiEdits => Translate("avalonia.AiEdits", Chinese ? "允许建议一次剪辑（需共享工程概览）" : "Suggest one edit (requires project overview)");
    public static string AiApply => Translate("avalonia.AiApply", Chinese ? "确认并执行" : "Apply this edit");
    public static string AiReject => Translate("avalonia.AiReject", Chinese ? "忽略建议" : "Dismiss");
    public static string AiStale => Translate("avalonia.AiStale", Chinese ? "工程或序列已变化，请重新提问。" : "The project or sequence changed. Ask again.");
    public static string AiCut => Translate("avalonia.AiCut", Chinese ? "切割片段，帧号" : "Split clip at frame");
    public static string AiAppend => Translate("avalonia.AiAppend", Chinese ? "追加轨道" : "Append track");
    public static string AiPending => Translate("avalonia.AiPending", Chinese ? "待确认，尚未修改工程" : "Pending confirmation. No changes applied.");
    public static string Ai => Translate("panel.ai_assistant", Chinese ? "AI 助手" : "AI assistant");
    public static string Ask => Translate("ai.send", Chinese ? "发送" : "Send");
    public static string AiCancel => Translate("avalonia.AiCancel", Chinese ? "取消" : "Cancel");
    public static string AiPrompt => Translate("avalonia.AiPrompt", Chinese ? "询问剪辑建议…" : "Ask for editing advice…");
    public static string AiBusy => Translate("avalonia.AiBusy", Chinese ? "等待回复…" : "Waiting for response…");
    public static string AiProject => Translate("avalonia.AiProject", Chinese ? "允许发送工程名、轨道、剪辑、标记和撤销历史统计" : "Allow sharing the project name, tracks, clips, markers and undo statistics");
    public static string AiMedia => Translate("avalonia.AiMedia", Chinese ? "允许发送素材清单和完整路径" : "Allow sharing the media list and full paths");
    public static string AiConfig => Translate("avalonia.AiConfig", Chinese ? "请配置 OAK_AI_API_KEY，并检查 OAK_AI_BASE_URL。" : "Configure OAK_AI_API_KEY and check OAK_AI_BASE_URL.");
    public static string AiFailed => Translate("avalonia.AiFailed", Chinese ? "请求失败，请检查网络、模型和服务配置。" : "Request failed. Check the network, model and service settings.");
    public static string AiStop => Translate("ai.stop", Chinese ? "停止" : "Stop");
    public static string AiRetry => Translate("ai.retry", Chinese ? "重试" : "Retry");
    public static string AiQueued => Translate("ai.queued", Chinese ? "已排队 — 本轮结束后自动发送" : "Queued — sends when this run finishes");
    public static string AiStopped => Translate("ai.notice.stopped", Chinese ? "任务已停止" : "The task was stopped");
    public static string AiExample1 => Translate("ai.example.1", Chinese ? "将第一个片段裁剪到 5 秒" : "Trim the first clip to 5 seconds");
    public static string AiExample2 => Translate("ai.example.2", Chinese ? "为开场添加淡入" : "Add a fade-in to the opening");
    public static string AiExample3 => Translate("ai.example.3", Chinese ? "我的时间线上有什么？" : "What is on my timeline?");
    public static string AiErrorHttp => Translate("ai.error.http", Chinese ? "网络请求失败 — 请检查连接后重试" : "Network request failed — check your connection, then retry");
    public static string AiErrorApi => Translate("ai.error.api", Chinese ? "服务返回了错误 — 请查看状态和服务商详情" : "The service returned an error — check the status/provider details");
    public static string AiErrorTimeout => Translate("ai.error.timeout", Chinese ? "请求超时 — 请重试；任务过大时可拆成更小的请求" : "The request timed out — retry; very large jobs may need a smaller ask");
    public static string AiErrorBadResponse => Translate("ai.error.bad_response", Chinese ? "无法解析响应 — 请重试或更换模型" : "Could not parse the response — retry, or pick another model");
    public static string AiErrorTooLarge => Translate("ai.error.response_too_large", Chinese ? "上下文或响应过大 — 请缩短问题或减少共享内容" : "The context or response was too large — ask for a shorter answer or share less");
    public static string AiErrorToolLimit => Translate("ai.error.tool_limit", Chinese ? "工具调用次数达到上限 — 本轮已停止" : "Tool call limit reached — the run was stopped");
    public static string AiErrorUnknown => Translate("ai.error.unknown", Chinese ? "发生未知错误 — 详情见应用日志" : "Something went wrong — details are in the application log");
    public static string StopExtension => Translate("avalonia.StopExtension", Chinese ? "回滚并停止扩展" : "Roll back and stop extension");
    public static string ExtensionEdit => Translate("avalonia.ExtensionEdit", Chinese ? "扩展请求编辑时间轴" : "Extension timeline edit");
    public static string SessionAllow => Translate("avalonia.SessionAllow", Chinese ? "本次会话允许" : "Allow for this session");
    public static string Deny => Translate("ai.confirm.deny", Chinese ? "拒绝" : "Deny");
    public static string ExtensionStopped => Translate("avalonia.ExtensionStopped", Chinese ? "扩展宿主已停止" : "Extension host stopped");
    public static string TimelineExport => Translate("avalonia.TimelineExport", Chinese ? "导出剪辑时间线（不含效果和字幕）" : "Export cuts (no effects or captions)");
    public static string ExchangeNotice => Translate("avalonia.ExchangeNotice", Chinese ? "仅交换基础剪辑。请另存 OVE 保留完整工程。" : "Basic cuts only. Save an OVE copy to keep the full project.");
    public static string ExchangeBusy => Translate("avalonia.ExchangeBusy", Chinese ? "正在交换时间线，按 Esc 取消" : "Transferring timelines · Esc to cancel");
    public static string VideoExport => Translate("avalonia.VideoExport", Chinese ? "导出 MP4（H.264、AAC，烧录可见字幕）" : "Export MP4 (H.264, AAC, burn visible captions)");
    public static string CleanExport => Translate("avalonia.CleanExport", Chinese ? "导出 MP4（H.264、AAC，不烧录字幕轨）" : "Export MP4 (H.264, AAC, omit caption tracks)");
    public static string ProResExport => Translate("avalonia.ProResExport", Chinese ? "导出 MOV（ProRes 4:2:2、PCM，烧录可见字幕）" : "Export MOV (ProRes 4:2:2, PCM, burn visible captions)");
    public static string WaveExport => Translate("avalonia.WaveExport", Chinese ? "导出 WAV（48 kHz 立体声）" : "Export WAV (48 kHz stereo)");
    public static string CancelExport => Translate("avalonia.CancelExport", Chinese ? "取消导出" : "Cancel export");
    public static string Exported => Translate("avalonia.Exported", Chinese ? "已导出" : "Exported");
    public static string ExportWaiting => Translate("avalonia.ExportWaiting", Chinese ? "排队中" : "Queued");
    public static string ExportStopping => Translate("avalonia.ExportStopping", Chinese ? "正在取消" : "Cancelling");
    public static string ExportBusy => Translate("avalonia.ExportBusy", Chinese ? "正在导出，请等待完成或取消导出" : "Wait for the current export or cancel it");
    public static string Overlay => Translate("avalonia.Overlay", Chinese ? "画面交互" : "Viewer controls");
    public static string NoOverlay => Translate("avalonia.NoOverlay", Chinese ? "插件没有画面交互控件" : "No viewer controls for this effect");
    public static string OverlayHelp => Translate("avalonia.OverlayHelp", Chinese ? "在序列查看器中操作，按 Esc 退出" : "Edit in the sequence viewer. Press Esc to exit");
    public static string CancelPlugin => Translate("avalonia.CancelPlugin", Chinese ? "取消插件渲染" : "Cancel plugin render");
    public static string GenerateProxy => Translate("timeline.context.generate_proxy", Chinese ? "生成代理" : "Generate proxy");
    public static string CancelProxy => Translate("avalonia.CancelProxy", Chinese ? "取消代理转码" : "Cancel proxy encoding");
    public static string EnableProxy => Translate("avalonia.EnableProxy", Chinese ? "启用代理" : "Enable proxy");
    public static string DisableProxy => Translate("avalonia.DisableProxy", Chinese ? "停用代理" : "Disable proxy");
    public static string ProxyReady => Translate("avalonia.ProxyReady", Chinese ? "代理已就绪" : "Proxy ready");
    public static string ProxyCancelled => Translate("avalonia.ProxyCancelled", Chinese ? "已取消代理转码" : "Proxy encoding cancelled");
    public static string EditParameters => Translate("avalonia.EditParameters", Chinese ? "在检查器中编辑参数" : "Edit parameters in inspector");
    public static string SequenceTime => Translate("avalonia.SequenceTime", Chinese ? "序列时间（秒，分数）" : "Sequence time (fractional seconds)");
    public static string MediaTime => Translate("avalonia.MediaTime", Chinese ? "素材时间（秒，分数）" : "Media time (fractional seconds)");
    public static string SetKey => Translate("avalonia.SetKey", Chinese ? "写入关键帧" : "Set keyframe");
    public static string DeleteKey => Translate("avalonia.DeleteKey", Chinese ? "删除关键帧" : "Remove keyframe");
    public static string[] Curves =>
    [
        Translate("avalonia.Curves.hold", Chinese ? "保持" : "Hold"),
        Translate("avalonia.Curves.linear", Chinese ? "线性" : "Linear"),
        Translate("avalonia.Curves.bezier", Chinese ? "贝塞尔" : "Bezier")
    ];
    public static string OffStack => Translate("avalonia.OffStack", Chinese ? "主效果栈外的节点" : "Nodes outside the main stack");
    public static string FloatPanel => Translate("avalonia.FloatPanel", Chinese ? "移到独立窗口" : "Float panel");
    public static string DockHome => Translate("avalonia.DockHome", Chinese ? "停靠到原面板组" : "Dock in original group");
    public static string DockHint => Translate("avalonia.DockHint", Chinese ? "拖至其他标签栏停靠，拖出或双击独立显示" : "Drag to a tab bar to dock, drag away or double-click to float");
    public static string AllEffects => Translate("avalonia.AllEffects", Chinese ? "全部效果" : "All effects");
    public static string CaptionEffects => Translate("avalonia.CaptionEffects", Chinese ? "字幕效果" : "Caption effects");
    public static string TrustPlugins => Translate("avalonia.TrustPlugins", Chinese ? "扫描并加载受信任的 OpenFX 插件" : "Scan and load trusted OpenFX plugins");
    public static string PluginNote => Translate("avalonia.PluginNote", Chinese ? "扫描会在本进程中运行插件代码。仅加载来自可信来源的插件。" : "Discovery runs plugin code in this process. Only load plugins you trust.");
    public static string EmptyPlugins => Translate("avalonia.EmptyPlugins", Chinese ? "没有找到可用的 OpenFX 视频效果" : "No supported OpenFX video effects found");
    public static string VideoEffects => Translate("avalonia.VideoEffects", Chinese ? "视频效果" : "Video effects");
    public static string UpdateGain => Translate("avalonia.UpdateGain", Chinese ? "请更新 Quercus 以编辑片段增益。" : "Update Quercus to edit clip gain.");
    public static string Sidechain => Translate("audio.props.duck_sidechain", Chinese ? "侧链源音轨" : "Sidechain source track");
    public static string Accumulator => Translate("audio.props.duck_sidechain_auto", Chinese ? "自动（传统混音）" : "Auto (Legacy Mix)");
    public static string MissingSidechain => Translate("audio.props.duck_sidechain_unavailable", Chinese ? "不可用音轨" : "Unavailable track");
    public static string ClipMix => Translate("audio.props.clip_audio", Chinese ? "片段音频" : "Clip audio");
    public static string ClipGain => Translate("avalonia.ClipGain", Chinese ? "片段增益（倍数）" : "Clip gain (×)");
    public static string ClipPan => Translate("avalonia.ClipPan", Chinese ? "片段声像" : "Clip pan");
    public static string FadeIn => Translate("avalonia.FadeIn", Chinese ? "淡入（秒）" : "Fade in (seconds)");
    public static string FadeOut => Translate("avalonia.FadeOut", Chinese ? "淡出（秒）" : "Fade out (seconds)");
    public static string ApplyFades => Translate("avalonia.ApplyFades", Chinese ? "应用淡入淡出" : "Apply fades");
    public static string AudioEffects => Translate("avalonia.AudioEffects", Chinese ? "音频效果" : "Audio effects");
    /// <summary>Translate a built-in audio effect name.</summary>
    public static string AudioName(string id)
    {
        string name = id.Split('.').Last();
        return name switch
        {
            "volume" or "volume_in" => Translate("effect_library.volume", Chinese ? "音量" : "Volume"),
            "pan" or "panning_in" => Translate("effect_library.pan", Chinese ? "声像" : "Pan"),
            "eq" => Translate("effect_library.eq", Chinese ? "均衡器" : "EQ"),
            "compressor" => Translate("effect_library.compressor", Chinese ? "压缩器" : "Compressor"),
            "limiter" => Translate("effect_library.limiter", Chinese ? "限幅器" : "Limiter"),
            "gate" => Translate("effect_library.gate", Chinese ? "噪声门" : "Gate"),
            "ducking" => Translate("effect_library.ducking", Chinese ? "自动闪避" : "Ducking"),
            "low_gain_db" => Translate("audio.props.eq_low", Chinese ? "低频增益 (dB)" : "Low (dB)"),
            "mid_gain_db" => Translate("audio.props.eq_mid", Chinese ? "中频增益 (dB)" : "Mid (dB)"),
            "high_gain_db" => Translate("audio.props.eq_high", Chinese ? "高频增益 (dB)" : "High (dB)"),
            "attack_ms" => Translate("audio.props.comp_attack", Chinese ? "启动 (ms)" : "Attack (ms)"),
            "release_ms" => Translate("audio.props.comp_release", Chinese ? "释放 (ms)" : "Release (ms)"),
            "hold_ms" => Translate("audio.props.gate_hold", Chinese ? "保持 (ms)" : "Hold (ms)"),
            "threshold_db" => Translate("audio.props.comp_threshold", Chinese ? "阈值 (dB)" : "Threshold (dB)"),
            "ratio" => Translate("audio.props.comp_ratio", Chinese ? "压缩比" : "Ratio"),
            "amount_db" => Translate("audio.props.duck_amount", Chinese ? "衰减 (dB)" : "Amount (dB)"),
            "makeup_db" => Translate("audio.props.comp_makeup", Chinese ? "补偿增益 (dB)" : "Makeup (dB)"),
            "ceiling_db" => Translate("audio.props.limiter_ceiling", Chinese ? "上限 (dB)" : "Ceiling (dB)"),
            _ => id
        };
    }
    /// <summary>Resolve an audio parameter label within its effect.</summary>
    public static string AudioParameter(string type, string id) => ParameterName(type, id, AudioName(id));
    public static string Effects => Translate("panel.effect_library", Chinese ? "效果库" : "Effects");
    public static string Nodes => Translate("panel.node_editor", Chinese ? "节点编辑器" : "Node editor");
    public static string ChooseClip => Translate("avalonia.ChooseClip", Chinese ? "请在时间轴选择视频或音频片段" : "Select a video or audio clip in the timeline");
    public static string AddEffect => Translate("inspector.add_effect", Chinese ? "添加效果" : "Add effect");
    public static string Earlier => Translate("avalonia.Earlier", Chinese ? "上移效果" : "Move effect up");
    public static string Later => Translate("avalonia.Later", Chinese ? "下移效果" : "Move effect down");
    public static string Bypass => Translate("avalonia.Bypass", Chinese ? "旁路效果" : "Bypass effect");
    public static string Activate => Translate("avalonia.Activate", Chinese ? "启用效果" : "Enable effect");
    public static string DeleteEffect => Translate("avalonia.DeleteEffect", Chinese ? "删除效果" : "Remove effect");
    public static string Disconnect => Translate("avalonia.Disconnect", Chinese ? "断开连线，保留节点" : "Disconnect and keep nodes");
    public static string OutputPort => Translate("avalonia.OutputPort", Chinese ? "选择输出端口" : "Select output port");
    public static string InputPort => Translate("avalonia.InputPort", Chinese ? "连接到此输入" : "Connect to input");
    public static string Dissolve => Translate("node.dissolve.name", Chinese ? "溶解" : "Dissolve");
    public static string KeyMix => Translate("node.keymix.name", Chinese ? "遮罩混合" : "Key Mix");
    public static string DisconnectFirst => Translate("avalonia.DisconnectFirst", Chinese ? "请先断开所有连线" : "Disconnect all ports first");
    public static string ConnectHint => Translate("avalonia.ConnectHint", Chinese ? "从输出拖到输入，点 × 断开。" : "Drag output to input. Click × to disconnect.");
    public static string Captions => Translate("captions.panel", Chinese ? "字幕" : "Captions");
    public static string SpeedTitle => Translate("timeline.speed.title", Chinese ? "速度倍数或百分比" : "Speed multiplier or percentage");
    public static string ConvertTitles => Translate("captions.convert", Chinese ? "文字转字幕" : "Convert text to captions");
    public static string CaptionLanguage => Translate("captions.language", Chinese ? "语言标签" : "Language tag");
    public static string NewCaptionLane => Translate("captions.new", AddCaptionTrack);
    public static string CaptionOffset => Translate("captions.playhead", Chinese ? "叠加播放头偏移" : "Add playhead offset");
    public static string CueLabel => Translate("captions.cue", Chinese ? "字幕" : "Cue");
    public static string SpillLabel => Translate("captions.spill", Chinese ? "重叠需额外增加的轨道" : "Additional tracks for overlaps");
    public static string ImportCaptions => Translate("menu.file.import_subtitles", Chinese ? "导入字幕" : "Import subtitles");
    public static string ExportCaptions => Translate("avalonia.ExportCaptions", Chinese ? "导出此轨字幕" : "Export subtitle track");
    public static string SubtitleExport => Translate("avalonia.SubtitleExport", Chinese ? "另存为新的 SRT、VTT 或 ASS 文件" : "Save to a new SRT, VTT or ASS file");
    public static string AddCaptionTrack => Translate("avalonia.AddCaptionTrack", Chinese ? "新建字幕轨" : "Add caption track");
    public static string StartFrame => Translate("avalonia.StartFrame", Chinese ? "起始帧" : "Start frame");
    public static string FrameCount => Translate("avalonia.FrameCount", Chinese ? "持续帧数" : "Frames");
    public static string UsePlayhead => Translate("avalonia.UsePlayhead", Chinese ? "从播放头开始" : "Start at playhead");
    public static string Show => Translate("avalonia.Show", Chinese ? "显示" : "Show");
    public static string Hide => Translate("avalonia.Hide", Chinese ? "隐藏" : "Hide");
    public static string Lock => Translate("avalonia.Lock", Chinese ? "锁定" : "Lock");
    public static string Unlock => Translate("avalonia.Unlock", Chinese ? "解锁" : "Unlock");
    public static string PendingLayout => Translate("avalonia.PendingLayout", Chinese ? "请先应用字幕位置或放弃修改" : "Apply or discard caption positioning first");
    public static string PendingCue => Translate("avalonia.PendingCue", Chinese ? "请先更新字幕或放弃修改" : "Update or discard the caption draft first");
    public static string DetachStyle => Translate("avalonia.DetachStyle", Chinese ? "解除样式关联" : "Detach style");
    public static string CaptionStyle => Translate("avalonia.CaptionStyle", Chinese ? "字幕样式" : "Caption style");
    public static string Inherit => Translate("avalonia.Inherit", Chinese ? "使用轨道样式" : "Use track style");
    public static string[] StyleFields =>
    [
        Translate("avalonia.StyleFields.font", Chinese ? "字体" : "Font"),
        Translate("avalonia.StyleFields.size", Chinese ? "字号（pt）" : "Size (pt)"),
        Translate("avalonia.StyleFields.weight", Chinese ? "字重" : "Weight"),
        Translate("avalonia.StyleFields.italic", Chinese ? "斜体" : "Italic"),
        Translate("avalonia.StyleFields.underline", Chinese ? "下划线" : "Underline"),
        Translate("avalonia.StyleFields.text_color", Chinese ? "文字 RRGGBBAA" : "Text RRGGBBAA"),
        Translate("avalonia.StyleFields.fill_color", Chinese ? "背景 RRGGBBAA" : "Fill RRGGBBAA"),
        Translate("avalonia.StyleFields.stroke", Chinese ? "描边" : "Stroke"),
        Translate("avalonia.StyleFields.stroke_color", Chinese ? "描边 RRGGBBAA" : "Stroke RRGGBBAA"),
        Translate("avalonia.StyleFields.glow", Chinese ? "发光" : "Glow"),
        Translate("avalonia.StyleFields.motion", Chinese ? "动画" : "Motion"),
        Translate("avalonia.StyleFields.unit", Chinese ? "单位" : "Unit"),
        Translate("avalonia.StyleFields.duration", Chinese ? "持续帧数" : "Duration (frames)"),
        Translate("avalonia.StyleFields.reverse", Chinese ? "反向" : "Reverse")
    ];
    public static string[] Motions =>
    [
        Translate("captions.still", Chinese ? "静止" : "Still"),
        Translate("captions.fade", Chinese ? "淡入" : "Fade"),
        Translate("captions.slide", Chinese ? "滑入" : "Slide"),
        Translate("captions.reveal", Chinese ? "逐步显示" : "Reveal"),
        Translate("captions.highlight", Chinese ? "高亮" : "Highlight")
    ];
    public static string[] Units =>
    [
        Translate("avalonia.Units.character", Chinese ? "逐字" : "Character"),
        Translate("avalonia.Units.word", Chinese ? "逐词" : "Word"),
        Translate("avalonia.Units.line", Chinese ? "逐行" : "Line")
    ];
    public static string UpdateCaption => Translate("avalonia.UpdateCaption", Chinese ? "更新字幕" : "Update caption");
    public static string DeleteCaption => Translate("avalonia.DeleteCaption", Chinese ? "删除字幕" : "Delete caption");
    public static string InsertCaption => Translate("avalonia.InsertCaption", Chinese ? "插入字幕" : "Insert caption");
    public static string[] Alignment =>
    [
        Translate("avalonia.Alignment.left", Chinese ? "左对齐" : "Left"),
        Translate("avalonia.Alignment.center", Chinese ? "居中" : "Center"),
        Translate("avalonia.Alignment.right", Chinese ? "右对齐" : "Right")
    ];
    public static string LayoutDetails => Translate("avalonia.LayoutDetails", Chinese ? "精确位置（画面比例）" : "Position (frame fractions)");
    public static string[] LayoutFields =>
    [
        Translate("avalonia.LayoutFields.x", Chinese ? "水平偏移" : "X offset"),
        Translate("avalonia.LayoutFields.y", Chinese ? "垂直偏移" : "Y offset"),
        Translate("avalonia.LayoutFields.width", Chinese ? "宽度" : "Width"),
        Translate("avalonia.LayoutFields.x_margin", Chinese ? "水平边距" : "X margin"),
        Translate("avalonia.LayoutFields.y_margin", Chinese ? "垂直边距" : "Y margin")
    ];
    public static string Anchor => Translate("avalonia.Anchor", Chinese ? "字幕位置" : "Caption position");
    public static string ApplyPosition => Translate("avalonia.ApplyPosition", Chinese ? "应用位置" : "Apply position");
    public static string InvalidCaption => Translate("avalonia.InvalidCaption", Chinese ? "请填写字幕和有效时间，持续时间至少为一帧" :
        "Enter caption text, a valid start time and a duration of at least one frame");
    public static string[] Anchors =>
    [
        Translate("avalonia.Anchors.top_left", Chinese ? "左上" : "Top left"),
        Translate("avalonia.Anchors.top_center", Chinese ? "上中" : "Top center"),
        Translate("avalonia.Anchors.top_right", Chinese ? "右上" : "Top right"),
        Translate("avalonia.Anchors.middle_left", Chinese ? "左中" : "Middle left"),
        Translate("avalonia.Anchors.center", Chinese ? "中心" : "Center"),
        Translate("avalonia.Anchors.middle_right", Chinese ? "右中" : "Middle right"),
        Translate("avalonia.Anchors.bottom_left", Chinese ? "左下" : "Bottom left"),
        Translate("avalonia.Anchors.bottom_center", Chinese ? "下中" : "Bottom center"),
        Translate("avalonia.Anchors.bottom_right", Chinese ? "右下" : "Bottom right")
    ];
    public static string AdjustmentLayer => Translate("avalonia.AdjustmentLayer", Chinese ? "调整图层" : "Adjustment Layer");
    public static string AddTextClip => Translate("avalonia.AddTextClip", Chinese ? "添加文字片段" : "Add text clip");
    public static string EditTextClip => Translate("avalonia.EditTextClip", Chinese ? "编辑文字片段" : "Edit text clip");
    public static string InvalidTitle => Translate("avalonia.InvalidTitle", Chinese ? "请填写文字和有效的帧范围" : "Enter text and a valid frame range");
    public static string NewVideo => Translate("menu.sequence.add_video_track", Chinese ? "新建视频轨" : "Add video track");
    public static string NewAudio => Translate("menu.sequence.add_audio_track", Chinese ? "新建音频轨" : "Add audio track");
    public static string Target => Translate("avalonia.Target", Chinese ? "设为编辑目标轨（全选、范围选择、切割）" : "Target for selection and splitting");
    public static string CaptionOutput => Translate("avalonia.CaptionOutput", Chinese ? "显示字幕轨" : "Subtitle output");
    public static string VideoOutput => Translate("avalonia.VideoOutput", Chinese ? "显示视频轨" : "Video output");
    public static string Mute => Translate("track.mute", Chinese ? "静音" : "Mute");
    public static string Solo => Translate("avalonia.Solo", Chinese ? "独听" : "Solo");
    public static string Snap => Translate("menu.tools.snapping", Chinese ? "吸附" : "Snap");
    public static string SnapHint => Translate("avalonia.SnapHint", Chinese ? "移动时吸附到播放头和剪辑边界" : "Snap to playhead and clip edges");
    public static string Occupied => Translate("avalonia.Occupied", Chinese ? "目标位置已有片段" : "Destination occupied");
    public static string PreviewSignal => Translate("avalonia.PreviewSignal", Chinese ? "提交给合成器的预览信号，显示器输出取决于系统设置" :
        "Preview signal sent to the compositor. Monitor output depends on system settings.");
    public static string TrimHint => Translate("avalonia.TrimHint", Chinese ? "拖动两端修剪联动片段，按 Delete 删除选中片段及其关联片段并保留空隙" : "Drag an edge to trim linked clips. Delete lifts selected and linked clips, leaving a gap.");
    public static string CannotTrim => Translate("avalonia.CannotTrim", Chinese ? "无法修剪，请重新选择片段后重试" :
        "Cannot trim. Reselect the clip and retry");
    public static string CannotMove => Translate("avalonia.MoveFailed", Chinese ? "无法移动片段，请检查目标轨道" : "Cannot move clips. Check the destination track");
    public static string Split => Translate("menu.edit.split", Chinese ? "切割目标轨" : "Split targeted tracks");
    public static string NothingToSplit => Translate("avalonia.NothingToSplit", Chinese ? "请选择播放头下有片段的未锁定目标轨" :
        "Target an unlocked clip or subtitle spanning the playhead");
    public static string ZoomOut => Translate("menu.view.zoom_out", Chinese ? "缩小时间线" : "Zoom out timeline");
    public static string ZoomIn => Translate("menu.view.zoom_in", Chinese ? "放大时间线" : "Zoom in timeline");
    public static string Cameras => Translate("panel.multicam", Chinese ? "多机位" : "Multicam");
    public static string Angle => Translate("avalonia.Angle", Chinese ? "选作机位" : "Use as angle");
    public static string CreateCameras => Translate("avalonia.CreateCameras", Chinese ? "新建多机位" : "Create multicam");
    public static string CutAngle => Translate("avalonia.CutAngle", Chinese ? "切换时切割" : "Cut on switch");
    public static string CameraHint => Translate("avalonia.CameraHint", Chinese ? "在项目中多选至少两段视频，右键新建多机位。" :
        "Select at least two videos in Project and create a multicam clip.");
    public static string Project => Translate("panel.project", Chinese ? "项目" : "Project");
    public static string Tracks => Translate("panel.timeline", Chinese ? "时间线" : "Timeline");
    public static string ViewMenu => Translate("menu.view", Chinese ? "视图" : "View");
    public static string HelpMenu => Translate("menu.help", Chinese ? "帮助" : "Help");
    public static string ToolsMenu => Translate("menu.tools", Chinese ? "工具" : "Tools");
    public static string ActionSearch => Translate("menu.help.action_search", Chinese ? "搜索命令" : "Search commands");
    public static string About => Translate("menu.help.about", Chinese ? "关于 Oak" : "About Oak");
    public static string FitGraph => Translate("avalonia.FitGraph", Chinese ? "适配节点图" : "Fit graph");
    public static string GraphIn => Translate("avalonia.GraphIn", Chinese ? "放大节点图" : "Zoom in graph");
    public static string GraphOut => Translate("avalonia.GraphOut", Chinese ? "缩小节点图" : "Zoom out graph");
    public static string FullScreen => Translate("menu.view.full_screen", Chinese ? "切换全屏" : "Toggle full screen");
    public static string SelectAll => Translate("menu.edit.select_all", Chinese ? "全选片段" : "Select all clips");
    public static string SelectNone => Translate("menu.edit.deselect_all", Chinese ? "取消选择" : "Deselect all");
    /// <summary>Localize the library category heading.</summary>
    public static string EffectGroup(Quercus.EffectCategory category) => category switch
    {
        Quercus.EffectCategory.Color => Translate("effect_library.group.color", Chinese ? "色彩" : "Color"),
        Quercus.EffectCategory.Filter => Translate("effect_library.group.filter", Chinese ? "滤镜" : "Filters"),
        Quercus.EffectCategory.Distort => Translate("effect_library.group.distort", Chinese ? "扭曲" : "Distort"),
        Quercus.EffectCategory.Keying => Translate("effect_library.group.keying", Chinese ? "抠像" : "Keying"),
        Quercus.EffectCategory.Generator => Translate("effect_library.group.generator", Chinese ? "生成器" : "Generators"),
        Quercus.EffectCategory.Math => Translate("effect_library.group.math", Chinese ? "数学" : "Math"),
        Quercus.EffectCategory.OpenFx => "OpenFX",
        _ => Translate("effect_library.group.general", Chinese ? "通用" : "General")
    };

    public static string ToggleEnabled => Translate("menu.edit.enable_disable", Chinese ? "启用或禁用片段" : "Enable / disable clips");
    public static string ToggleLinks => Translate("menu.edit.link_unlink", Chinese ? "链接或取消链接" : "Link / unlink clips");
    public static string Link => Translate("menu.edit.link", Chinese ? "链接" : "Link");
    public static string Unlink => Translate("menu.edit.unlink", Chinese ? "取消链接" : "Unlink");
    public static string DeleteClips => Translate("menu.edit.delete", Chinese ? "删除选中片段" : "Delete selected clips");
    public static string WindowMenu => Translate("menu.window", Chinese ? "窗口" : "Window");
    public static string SequenceMenu => Translate("menu.sequence", Chinese ? "序列" : "Sequence");
    public static string PlaybackMenu => Translate("menu.playback", Chinese ? "播放" : "Playback");
    public static string Inspector => Translate("panel.inspector", Chinese ? "检查器" : "Inspector");
    public static string SearchMedia => Translate("avalonia.SearchMedia", Chinese ? "搜索素材和序列" : "Search media and sequences");
    public static string ListView => Translate("avalonia.ListView", Chinese ? "列表" : "List");
    public static string GridView => Translate("avalonia.GridView", Chinese ? "缩略图" : "Thumbnails");
    public static string AllMedia => Translate("avalonia.AllMedia", Chinese ? "项目根目录" : "Project root");
    public static string ParentFolder => Translate("avalonia.ParentFolder", Chinese ? "上级文件夹" : "Parent folder");
    public static string MediaBins => Translate("avalonia.MediaBins", Chinese ? "素材箱" : "Bins");
    public static string OpenMedia => Translate("avalonia.OpenMedia", Chinese ? "打开素材" : "Open source");
    public static string FileMenu => Translate("menu.file", Chinese ? "文件" : "File");
    public static string EditMenu => Translate("menu.edit", Chinese ? "编辑" : "Edit");
    public static string Close => Translate("avalonia.Close", Chinese ? "关闭窗口" : "Close window");
    public static string NoData => Translate("avalonia.NoData", Chinese ? "无法确定应用数据目录" : "Application data folder unavailable");
    public static string SequenceName => Translate("seqprops.default_name", Chinese ? "序列 1" : "Sequence 1");
    public static string Interlaced => Translate("seqprops.interlaced", Chinese ? "隔行扫描" : "Interlaced");
    public static string WindowTitle => App.NoOpenFx
        ? "Oak — " + Translate("startup.safeMode", Chinese ? "安全模式" : "Safe Mode")
        : App.UseOpenFxWorker ? "Oak — " + Translate("startup.workerMode", Chinese ? "OpenFX 进程外模式" : "OpenFX Worker Mode")
        : "Oak";
    public static string Undo => Translate("menu.edit.undo", Chinese ? "撤销" : "Undo");
    public static string Redo => Translate("menu.edit.redo", Chinese ? "重做" : "Redo");
    public static string Apply => Translate("dialog.ok", Chinese ? "确定" : "OK");
    public static string NewProject => Translate("menu.file.new_project", Chinese ? "新建工程" : "New project");
    public static string Open => Translate("avalonia.Open", Chinese ? "打开 OVE / OTIO / FCPXML 副本" : "Open OVE / OTIO / FCPXML copy");
    public static string Recover => Translate("avalonia.Recover", Chinese ? "恢复工程" : "Recover project");
    public static string AutoSave => Translate("avalonia.AutoSave", Chinese ? "已自动备份" : "Backed up");
    public static string ImportSequences => Translate("avalonia.ImportSequences", "Import as sequences…");
    public static string Import => Translate("menu.file.import_footage", Chinese ? "导入素材" : "Import media");
    public static string ExportProject => Translate("menu.file.export_project", "Export Project File…");
    public static string Properties => Translate("seqprops.title", Chinese ? "序列属性" : "Sequence properties");
    public static string Name => Translate("manager.col.name", Chinese ? "名称" : "Name");
    public static string Width => Translate("seqprops.width", Chinese ? "宽度" : "Width");
    public static string Height => Translate("seqprops.height", Chinese ? "高度" : "Height");
    public static string Numerator => Translate("avalonia.Numerator", Chinese ? "帧率分子" : "FPS numerator");
    public static string Denominator => Translate("avalonia.Denominator", Chinese ? "帧率分母" : "FPS denominator");
    public static string Create => Translate("menu.file.new_sequence", Chinese ? "新建序列" : "New sequence");
    public static string Discard => Translate("dialog.cancel", Chinese ? "取消" : "Cancel");
    public static string WorkingCopy => Translate("avalonia.WorkingCopy", Chinese ? "工作副本   ·   原工程保持不变" : "Working copy   ·   Original unchanged");
    public static string Editing => Translate("avalonia.Editing", Chinese ? "编辑序列" : "Editing");
    public static string History => Translate("panel.history", Chinese ? "历史" : "History");
    public static string Pending => Translate("avalonia.Pending", Chinese ? "请先确定、新建序列或取消" : "OK, create a sequence or cancel first");
    public static string Changed => Translate("avalonia.Changed", Chinese ? "更改已应用" : "Changes applied");
    public static string LocalOnly => Translate("avalonia.LocalOnly", Chinese ? "需要本地路径" : "Choose a local path");
    public static string Imported => Translate("avalonia.Imported", Chinese ? "已导入" : "Imported");
    public static string Saved => Translate("avalonia.Saved", Chinese ? "已另存" : "Saved copy");
    public static string Library => Translate("menu.file.open_library", Chinese ? "打开数据库副本" : "Open library copy");
    public static string Opening => Translate("avalonia.Opening", Chinese ? "正在打开项目，按 Esc 取消" : "Opening project, Esc to cancel");
    public static string Reading => Translate("avalonia.Reading", Chinese ? "正在复制项目库，按 Esc 取消" : "Copying library, Esc to cancel");
    public static string Empty => Translate("avalonia.Empty", Chinese ? "项目库为空" : "Empty library");
    public static string Cancelled => Translate("avalonia.Cancelled", Chinese ? "已取消" : "Cancelled");
    public static string Source => Translate("panel.source_viewer", Chinese ? "素材查看器" : "Source");
    public static string Timeline => Translate("panel.program_viewer", Chinese ? "序列查看器" : "Sequence");
    public static string OutputPeaks => Translate("avalonia.OutputPeaks", Chinese ? "输出峰值 · 左 / 右 (dBFS)" : "Output peaks · L / R (dBFS)");
    public static string First => Translate("menu.playback.to_start", Chinese ? "首帧" : "First frame");
    public static string Last => Translate("avalonia.Last", Chinese ? "末帧" : "Last frame");
    public static string CurrentTime => Translate("avalonia.CurrentTime", Chinese ? "当前时间码" : "Current timecode");
    public static string Duration => Translate("avalonia.Duration", Chinese ? "总时长" : "Duration");
    public static string Previous => Translate("avalonia.Previous", Chinese ? "上一帧" : "Previous frame");
    public static string Next => Translate("avalonia.Next", Chinese ? "下一帧" : "Next frame");
    public static string Append => Translate("avalonia.Append", Chinese ? "追加视频到 V1" : "Append video to V1");
    public static string Select => Translate("avalonia.Select", Chinese ? "请先选择序列" : "Select a sequence first");
    public static string AppendLinked => Translate("avalonia.AppendLinked", Chinese ? "追加到 V1 / A1" : "Append to V1 / A1");
    public static string AppendAudio => Translate("avalonia.AppendAudio", Chinese ? "追加音频到 A1" : "Append audio to A1");
    public static string Scopes => Translate("viewer.scopes", Chinese ? "示波器" : "Scopes");
    public static string[] Views =>
    [
        Translate("avalonia.Views.picture", Chinese ? "画面" : "Picture"),
        Translate("avalonia.Views.histogram", Chinese ? "直方图" : "Histogram"),
        Translate("avalonia.Views.waveform", Chinese ? "波形图" : "Waveform"),
        Translate("avalonia.Views.vectorscope", Chinese ? "矢量图" : "Vectorscope")
    ];
    public static string Play => Translate("viewer.play", Chinese ? "播放" : "Play");
    public static string Pause => Translate("viewer.pause", Chinese ? "暂停" : "Pause");
}
