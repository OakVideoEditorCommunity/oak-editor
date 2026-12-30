"""Generate the audited subset from the release C header. Fail on unknown types."""
import edit_layout
import pathlib
import re
import sys

functions = """
core_log_set_level
core_colorproc_convert_bgra8 core_colorproc_create_display_icc_bgra8 core_colorproc_is_valid core_colorproc_release
core_displayicc_system_display_icc core_displayicc_system_display_icc_for_monitor core_displayicc_x11_monitor_fingerprint_at core_displayicc_windows_monitor_fingerprint core_displayicc_windows_acm_active
footage_source_start_time audio_estimate_envelope_offset audio_estimate_stretch_offset
audio_place_by_source_time audio_place_by_waveform_offset
editor_set_clip_gain editor_set_clip_pan editor_set_clip_fade
editor_clip_audio_effect_sidechain_track editor_set_clip_audio_effect_sidechain_track
editor_clip_audio_effect_keys editor_move_clip_audio_effect
editor_clip_audio_state editor_clip_audio_effect_info editor_clip_audio_effect_param editor_add_clip_audio_effect
editor_remove_clip_audio_effect editor_set_clip_audio_effect_enabled editor_set_clip_audio_effect_param
task_project_load_otio task_project_save_otio task_take_project
project_deep_copy render_manager_is_initialized render_manager_init task_export task_export_captions_v1 task_state task_progress
render_gpu_shutdown render_take_playback_sample render_release_cached_decoders render_manager_shutdown render_textengine_install
render_manager_init_ofx_worker ofx_cancel_render ofx_dialog_bind ofx_dialog_pump ofx_scan ofx_register_plugin_nodes ofx_shutdown
effect_factory_dynamic_count effect_factory_dynamic_type_id_at effect_factory_dynamic_name_at effect_factory_dynamic_sub_category_at effect_factory_dynamic_grouping_at
effect_plugin_instance_handle ofx_interact_create_checked ofx_interact_destroy ofx_interact_draw_scaled
ofx_interact_pen_down ofx_interact_pen_motion ofx_interact_pen_up ofx_interact_gain_focus ofx_interact_lose_focus
ofx_interact_key_down ofx_interact_key_up ofx_interact_idle_at ofx_interact_take_redraw ofx_interact_take_swap
ofx_gl_acquire ofx_gl_release ofx_gl_create_output_texture ofx_gl_create_fbo ofx_gl_bind_fbo ofx_gl_set_viewport
ofx_gl_clear_color ofx_gl_clear ofx_gl_read_pixels_f32 ofx_gl_delete_fbo ofx_gl_delete_texture
ofx_sequence_metadata ofx_set_project_metadata ofx_set_viewer_time ofx_clear_viewer ofx_take_viewer_seek
core_config_set_int64 core_config_set_bool editor_add_ref editor_proxy_status editor_proxy_path editor_set_path_mappings editor_relocate_path_prefix editor_proxy_generate editor_proxy_complete
node_id_invalid editor_graph_snapshot editor_graph_release editor_graph_revision editor_graph_can_connect
editor_graph_node_count editor_graph_node_at editor_graph_node_label_at editor_graph_node_type_at
editor_graph_edge_count editor_graph_edge_at editor_graph_edge_input_at
editor_graph_port_at editor_graph_port_id_at editor_graph_port_label_at
effect_input_id effect_factory_flags_at effect_factory_category_at effect_chain_count effect_chain_at effect_factory_count effect_factory_name_at effect_factory_type_id_at
editor_params_snapshot editor_params_release editor_params_count editor_params_at editor_params_input_at editor_params_label_at
editor_params_value_element_at editor_params_value_at editor_params_value_text_at editor_params_keyframe_count editor_params_keyframe_at
editor_params_property_at editor_params_property_key_at editor_params_property_text_at
editor_new editor_open editor_save editor_release editor_project
editor_save_to_bytes project_load_from_bytes editor_from_project_handle
editor_workarea editor_marker_at editor_marker_count editor_marker_name_at project_filename project_modified
editor_current_sequence editor_set_current_sequence
editor_captions_v1 editor_replace_captions_v1 editor_legacy_text_v1 editor_convert_text_v1
editor_preview_subtitles_v2 editor_serialize_subtitles_v1 editor_text_has_caption_design editor_text_extent
editor_multicam_clip_at editor_multicam_state editor_multicam_grid editor_multicam_source_track editor_multicam_source_name
task_thumbnail_render task_take_thumbnail thumbnail_info thumbnail_copy_pixels thumbnail_release
task_video_render task_video_render_playback task_video_render_track task_take_video video_buffer_info video_buffer_is_pq video_buffer_take_fd video_buffer_copy_bytes video_buffer_copy_sdr_bgra video_buffer_release
storage_is_sqlite_library editor_open_project_from_library_uri storage_library_create storage_library_count
storage_library_open_at storage_library_revision storage_library_lease storage_library_save_leased storage_library_save_at storage_library_list_json storage_library_details_json storage_close_sqlite_copy storage_library_import storage_library_duplicate storage_library_rename_if_named storage_library_rename_leased storage_library_delete_if_named storage_library_delete_at storage_library_export
project_release project_node_count project_node_at project_root folder_child_count folder_child_at node_label node_id_is_valid
sequence_track_list_count sequence_track_list_at tracklist_kind tracklist_track_count tracklist_track_at
project_name block_enabled block_length block_still_extent block_transition_info block_edit_transition block_media_time block_track track_block_containing_time block_media_in block_speed block_reversed
task_waveform_extract task_waveform_prefix task_take_waveform waveform_info waveform_point_at waveform_release
track_block_count track_block_at block_in block_out block_footage node_kind
track_locked track_muted track_solo block_link_count block_link_at
sequence_frame_rate sequence_geometry sequence_interlaced footage_filename editor_edit editor_edit_unsubscribe
footage_video_params footage_video_stream_length sequence_length project_setting project_set_setting project_cache_location project_set_cache_location
project_set_working_color_space project_set_output_color_spec core_color_set_up_default_config_from render_frame_f32
core_config_load core_config_get core_file_get_configuration_location core_color_set_pipeline_settings core_color_get_working_space core_colormath_output_spec_to_xyz_d65
footage_audio_stream_count footage_audio_routing footage_duration task_audio_render task_cancel task_error task_wait task_release task_take_audio
audio_buffer_info audio_buffer_copy_samples audio_buffer_release audio_manager_create_instance audio_manager_destroy_instance
audio_manager_push_to_output audio_manager_seconds audio_manager_clear_buffered_output audio_manager_reset_output_clock
audio_manager_stop_output audio_manager_output_queued_frames audio_manager_take_output_underrun_frames
capture_open capture_read capture_stop capture_release audio_manager_input_device_names audio_manager_output_device_names audio_manager_set_input_device audio_manager_set_output_device audio_manager_device_index_by_name
audio_levelmeter_analyze
undo_group_begin undo_group_end undo_group_abort
undo_can_undo undo_can_redo undo_undo undo_redo undo_clear undo_index undo_count undo_command_name
codec_decoder_open codec_decoder_release codec_decoder_retrieve_video_frame
codec_retrieve_params_new codec_retrieve_params_release codec_retrieve_params_set_stream
codec_retrieve_params_set_time codec_frame_format codec_frame_width codec_frame_height
codec_frame_channel_count codec_frame_linesize_bytes codec_frame_allocated_size
codec_frame_data codec_frame_release
""".split()
types = {
    "bool*": "byte*", "Rational*": "Rational*", "SourceClip*": "SourceClip*",
    "OfxProjectMetadata*": "OfxProjectMetadata*", "double*": "double*",
    "QuercusClipAudioState*": "QuercusClipAudioState*", "QuercusClipAudioEffectInfo*": "QuercusClipAudioEffectInfo*",
    **{name + "*": name + "*" for name in ("ValueRaw", "KeyframeRaw", "PropertyRaw", "ParamRaw", "NodeValue")},
    "GraphEdgeRaw*": "GraphEdgeRaw*", "GraphNodeRaw*": "GraphNodeRaw*", "GraphPortRaw*": "GraphPortRaw*",
    "RawProxyStatus*": "RawProxyStatus*",
    "EncodingParams*": "EncodingParams*", "ThumbnailInfo*": "ThumbnailInfo*",
    "float": "float", "MinMax*": "MinMax*", "WaveformInfo*": "WaveformInfo*",
    "VideoFrameInfo*": "VideoFrameInfo*", "FrameOrigin": "int", "VideoPixelFormat": "int",
    "RawMulticamState*": "RawMulticamState*",
    "AudioBlockInfo*": "AudioBlockInfo*", "double*": "double*",
    "float**": "float**", "ChannelStats*": "ChannelStats*", "QuercusLevelStats*": "QuercusLevelStats*",
    "float*": "float*", "StreamVideoParams*": "StreamVideoParams*",
    "uint8_t": "byte", "int64_t": "long", "int64_t*": "long*", "double": "double",
    "EditorMarkerRaw*": "EditorMarkerRaw*", "TimeRange*": "TimeRange*", "QuercusEditParams*": "QuercusEditParams*", "QuercusEditResult*": "QuercusEditResult*",
    **{name: name for name in edit_layout.structs},
    "void": "void", "void*": "nint", "bool": "byte", "int32_t": "int",
    "uint32_t": "uint", "uint64_t": "ulong", "uint64_t*": "ulong*", "uint8_t*": "byte*",
    "int32_t*": "int*", "size_t": "nuint", "Rational": "Rational",
}
header = pathlib.Path(sys.argv[1]).read_text()
if len(sys.argv) > 2:
    edit_layout.layout(header, sys.argv[2])
    sys.exit()
if not re.search(r"struct Rational\s*\{\s*int64_t num;\s*int64_t den;\s*\};", header):
    raise ValueError("Rational layout changed")
print("""// Generated by generate.py from quercus_engine.h
using System.Runtime.InteropServices;

namespace Quercus;

[StructLayout(LayoutKind.Sequential)]
public readonly struct Rational
{
    public Rational(long numerator, long denominator)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(denominator);
        Numerator = numerator;
        Denominator = denominator;
    }
    public readonly long Numerator;
    public readonly long Denominator;
}

""", end="")
edit_layout.declarations(header, types)
signature = ("uint64_t quercus_editor_edit_subscribe(void* session, void (* callback)(void*, uint32_t, int64_t), "
             "void* user_data, void (* drop_callback)(void*));")
if signature not in header.splitlines():
    raise ValueError("Edit callback signature changed")
for declaration in (
    "int32_t quercus_storage_library_backup(const uint8_t* source, size_t source_len, const uint8_t* target, "
    "size_t target_len, uint8_t (* progress)(void*, int32_t), void* user_data);",
    "typedef void (*LogFn)(int32_t level, const uint8_t* message, size_t len, void* userdata);",
    "typedef void (*LogDropFn)(void* userdata);",
    "void quercus_core_log_set_sink(LogFn sink, void* userdata, LogDropFn drop_cb);",
    "typedef bool (*ProgressFn)(const char* label, const char* message, double fraction, void* userdata);",
    "typedef void (*ProgressEndFn)(void* userdata);",
    "void quercus_ofx_set_progress_handler(ProgressFn cb, ProgressEndFn end_cb, void* userdata);",
):
    if declaration not in header.splitlines():
        raise ValueError("Callback signature changed: " + declaration)
print("""internal static unsafe partial class Native
{
    [LibraryImport("quercus_engine", EntryPoint = "quercus_storage_library_backup")]
    internal static partial int storage_library_backup(byte* source, nuint sourceLen, byte* target, nuint targetLen,
        delegate* unmanaged<nint, int, byte> progress, nint userData);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_core_log_set_sink")]
    internal static partial void core_log_set_sink(
        delegate* unmanaged<int, byte*, nuint, nint, void> sink, nint userData,
        delegate* unmanaged<nint, void> drop);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_set_progress_handler")]
    internal static partial void ofx_set_progress_handler(
        delegate* unmanaged<byte*, byte*, double, nint, byte> update,
        delegate* unmanaged<nint, void> end, nint userData);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_edit_subscribe")]
    internal static partial ulong editor_edit_subscribe(SessionHandle session,
        delegate* unmanaged<nint, uint, long, void> callback, nint userData,
        delegate* unmanaged<nint, void> drop);""")
for name in functions:
    (result, params), = re.findall(
        rf"^(?:const )?(\w+\*?) quercus_{name}\(([^)]*)\);$", header, re.MULTILINE)
    args = []
    for param in [] if params == "void" else params.split(", "):
        kind, arg = param.removeprefix("const ").rsplit(" ", 1)
        cs = types[kind]
        # editor_from_project_handle consumes its argument, not a borrowed SafeHandle.
        if cs == "nint" and not name.endswith("_release") and name not in ("capture_read", "capture_stop", "thumbnail_info", "thumbnail_copy_pixels", "waveform_info", "waveform_point_at", "editor_from_project_handle", "audio_buffer_info", "audio_buffer_copy_samples", "video_buffer_info", "video_buffer_is_pq", "video_buffer_take_fd", "video_buffer_copy_bytes", "video_buffer_copy_sdr_bgra"):
            cs = {"params": "ParamHandle" if name.startswith("editor_params_") else "OptionsHandle", "graph": "GraphHandle", "session": "DecoderHandle" if name.startswith("codec_") else "SessionHandle",
                  "project": "ProjectHandle", "this_": "DisplayHandle" if name.startswith("core_colorproc_") else "FrameHandle",
                  "p": "OptionsHandle"}[arg]
        if arg in ("params", "out", "in", "error"):
            arg = "@" + arg
        args.append(f"{cs} {arg}")
    print(f'    [LibraryImport("quercus_engine", EntryPoint = "quercus_{name}")]')
    print(f"    internal static partial {types[result]} {name}({', '.join(args)});")
print("}")
