using System.Runtime.InteropServices;

namespace Quercus;

internal static unsafe partial class Native
{
    /// <summary>Query the processor count for a track.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_count")]
    internal static partial int editor_track_audio_effect_count(SessionHandle session, ulong track);

    /// <summary>Read one processor descriptor by its current index.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_info")]
    internal static partial byte editor_track_audio_effect_info(SessionHandle session, ulong track, int index,
        QuercusClipAudioEffectInfo* @out);

    /// <summary>Retrieve a named processor value through the track API.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_param")]
    internal static partial byte editor_track_audio_effect_param(SessionHandle session, ulong track, int index,
        byte* input, nuint input_len, double* @out);

    /// <summary>Query a track processor’s sidechain source.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_track_audio_effect_sidechain_track")]
    internal static partial byte editor_track_audio_effect_sidechain_track(SessionHandle session, ulong track, int index,
        ulong* out_track);

    /// <summary>Append a processor identified by its native type.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_add_track_audio_effect")]
    internal static partial byte editor_add_track_audio_effect(SessionHandle session, ulong track, byte* type_id,
        nuint type_id_len, int index);

    /// <summary>Remove the processor occupying the given track-chain index.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_remove_track_audio_effect")]
    internal static partial byte editor_remove_track_audio_effect(SessionHandle session, ulong track, int index);

    /// <summary>Write the processor bypass state without altering the chain.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_enabled")]
    internal static partial byte editor_set_track_audio_effect_enabled(SessionHandle session, ulong track, int index,
        byte enabled);

    /// <summary>Set a named track parameter using the native numeric representation.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_param")]
    internal static partial byte editor_set_track_audio_effect_param(SessionHandle session, ulong track, int index,
        byte* input_id, nuint input_id_len, double value);

    /// <summary>Bind the track processor to a sidechain source.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_set_track_audio_effect_sidechain_track")]
    internal static partial byte editor_set_track_audio_effect_sidechain_track(SessionHandle session, ulong track,
        int index, ulong sidechain_track);
}
