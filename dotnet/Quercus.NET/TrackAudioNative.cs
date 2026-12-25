using System.Runtime.InteropServices;

namespace Quercus;

internal static unsafe partial class Native
{
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_count")]
    internal static partial int editor_track_audio_effect_count(SessionHandle session, ulong track);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_info")]
    internal static partial byte editor_track_audio_effect_info(SessionHandle session, ulong track, int index,
        QuercusClipAudioEffectInfo* @out);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_param")]
    internal static partial byte editor_track_audio_effect_param(SessionHandle session, ulong track, int index,
        byte* input, nuint input_len, double* @out);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_sidechain_track")]
    internal static partial byte editor_track_audio_effect_sidechain_track(SessionHandle session, ulong track, int index,
        ulong* out_track);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_add_track_audio_effect")]
    internal static partial byte editor_add_track_audio_effect(SessionHandle session, ulong track, byte* type_id,
        nuint type_id_len, int index);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_remove_track_audio_effect")]
    internal static partial byte editor_remove_track_audio_effect(SessionHandle session, ulong track, int index);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_enabled")]
    internal static partial byte editor_set_track_audio_effect_enabled(SessionHandle session, ulong track, int index,
        byte enabled);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_param")]
    internal static partial byte editor_set_track_audio_effect_param(SessionHandle session, ulong track, int index,
        byte* input_id, nuint input_id_len, double value);

    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_sidechain_track")]
    internal static partial byte editor_set_track_audio_effect_sidechain_track(SessionHandle session, ulong track,
        int index, ulong sidechain_track);
}
