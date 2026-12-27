namespace Quercus;

public sealed record AudioControl(string Id, double Default, double Minimum, double Maximum)
{
    /// <summary>Reject nonfinite values and values outside the processor’s advertised limits.</summary>
    public void Validate(double value)
    {
        if (!double.IsFinite(value) || value < Minimum || value > Maximum)
            throw new ArgumentOutOfRangeException(nameof(value), $"{Id} [{Minimum}, {Maximum}]");
    }
}

public sealed record AudioEffect(string Type, bool Enabled, IReadOnlyDictionary<string, double> Values,
    IReadOnlyList<EffectKey> Keys)
{
    public const string Ducking = "org.olivevideoeditor.Olive.ducking";
    public ulong? SidechainTrack { get; init; }
}

public sealed class AudioChain
{
    internal EditorSession Owner { get; }
    internal long Revision { get; } = EditHistory.Position;
    public ulong Sequence { get; }
    public ulong Clip { get; }
    public bool Locked { get; }
    public ulong Track { get; }
    public double Gain { get; }
    public double Pan { get; }
    public Rational FadeIn { get; }
    public Rational FadeOut { get; }
    public bool GainAutomationAvailable { get; }
    public IReadOnlyList<EffectKey> GainKeys { get; }
    public static AudioControl ClipGain { get; } = new("audio_gain", 1, 0, 4);
    public static AudioControl ClipPan { get; } = new("audio_pan", 0, -1, 1);
    public IReadOnlyList<AudioEffect> Effects { get; }

    /// <summary>Bind the audio chain snapshot to its owning session and clip.</summary>
    internal AudioChain(EditorSession owner, ulong sequence, ulong clip, TimelineTrack track, AudioEffect[] effects,
        QuercusClipAudioState state, IReadOnlyList<EffectKey>? gainKeys)
    {
        Owner = owner;
        Sequence = sequence;
        Clip = clip;
        Locked = track.Locked;
        Track = track.Id;
        Gain = state.gain;
        Pan = state.pan;
        FadeIn = new(state.fade_in_num, state.fade_in_den);
        FadeOut = new(state.fade_out_num, state.fade_out_den);
        GainAutomationAvailable = gainKeys != null;
        GainKeys = gainKeys ?? [];
        Effects = Array.AsReadOnly(effects);
    }

    // Mirrors quercus-node audio_dsp and the defaults used by eval/audio.rs.
    /// <summary>Describe a threshold in decibels with a processor-specific lower bound.</summary>
    private static AudioControl Threshold(double value, double min = -100) => new("threshold_db", value, min, 0);
    /// <summary>Describe attack time in milliseconds with a positive minimum.</summary>
    private static AudioControl Attack(double value, double max = 1000) => new("attack_ms", value, .1, max);
    /// <summary>Describe release time in milliseconds with a processor-specific ceiling.</summary>
    private static AudioControl Release(double value, double max = 5000) => new("release_ms", value, 1, max);
    private const string Prefix = "org.olivevideoeditor.Olive.";
    private static readonly Dictionary<string, AudioControl[]> Catalog = new()
    {
        [Prefix + "volume"] = [new("volume_in", 1, 0, 16)],
        [Prefix + "pan"] = [new("panning_in", 0, -1, 1)],
        [Prefix + "eq"] = [new("low_gain_db", 0, -24, 24), new("mid_gain_db", 0, -24, 24), new("high_gain_db", 0, -24, 24)],
        [Prefix + "compressor"] = [Threshold(-24, -80), new("ratio", 4, 1, 40), Attack(10), Release(100), new("makeup_db", 0, -24, 24)],
        [Prefix + "limiter"] = [new("ceiling_db", -1, -60, 0), Release(50)],
        [Prefix + "gate"] = [Threshold(-40), Attack(5), Release(100), new("hold_ms", 20, 0, 5000)],
        [Prefix + "ducking"] = [Threshold(-30), new("amount_db", -12, -60, 0), Attack(50, 5000), Release(300, 10000)]
    };

    public static IEnumerable<string> Types => Catalog.Keys;
    /// <summary>Expose read-only control metadata by processor type.</summary>
    public static IReadOnlyList<AudioControl> Controls(string type) => Array.AsReadOnly(Catalog.GetValueOrDefault(type) ?? []);

    /// <summary>Reject a foreign, locked or stale chain before addressing effects by position.</summary>
    internal void Validate(EditorSession editor)
    {
        if (Owner != editor || Locked || Revision != EditHistory.Position)
            throw new InvalidOperationException("Foreign, locked or stale chain");
        var live = editor.AudioEffects(Sequence, Clip);
        if (live.Locked || live.Track != Track || GainAutomationAvailable != live.GainAutomationAvailable || Gain != live.Gain || Pan != live.Pan ||
            !FadeIn.Equals(live.FadeIn) || !FadeOut.Equals(live.FadeOut) || !GainKeys.SequenceEqual(live.GainKeys) ||
            Effects.Count != live.Effects.Count || Effects.Zip(live.Effects).Any(pair =>
            pair.First.SidechainTrack != pair.Second.SidechainTrack ||
            pair.First.Type != pair.Second.Type || pair.First.Enabled != pair.Second.Enabled ||
            !pair.First.Values.SequenceEqual(pair.Second.Values) || !pair.First.Keys.SequenceEqual(pair.Second.Keys)))
            throw new InvalidOperationException("Audio chain changed");
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Read clip processing state within the specified sequence.</summary>
    public AudioChain AudioEffects(ulong sequence, ulong clip)
    {
        CheckAccess();
        var track = Tracks(sequence).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Any(b => b.IsClip && b.Id == clip));
        QuercusClipAudioState state;
        if (Native.editor_clip_audio_state(session, clip, &state) == 0) throw new InvalidDataException("Missing clip audio");
        var effects = new AudioEffect[state.effect_count];
        for (int i = 0; i < effects.Length; i++)
        {
            QuercusClipAudioEffectInfo info;
            if (Native.editor_clip_audio_effect_info(session, clip, i, &info) == 0)
                throw new InvalidDataException("Missing audio effect");
            var name = new ReadOnlySpan<byte>(info.type_id, 128);
            string type = Utf8.GetString(name[..name.IndexOf((byte)0)]);
            var values = new Dictionary<string, double>();
            foreach (var control in AudioChain.Controls(type))
            {
                var input = Utf8.GetBytes(control.Id);
                double value;
                fixed (byte* p = input)
                    values.Add(control.Id, Native.editor_clip_audio_effect_param(session, clip, i, p,
                        (nuint)input.Length, &value) != 0 ? value : control.Default);
            }
            var keys = values.Count == 1 ? AudioKeys(clip, i, values.Keys.Single()) ?? throw new InvalidDataException("Missing automation lane") : [];
            ulong? source = type == AudioEffect.Ducking ? ReadSidechain(clip, i) : null;
            effects[i] = new(type, info.enabled != 0, values.AsReadOnly(), keys)
            {
                SidechainTrack = source
            };
        }
        return new(this, sequence, clip, track, effects, state, AudioKeys(clip, -1, AudioChain.ClipGain.Id));
    }

    /// <summary>Collect automation points for the selected processor.</summary>
    private IReadOnlyList<EffectKey>? AudioKeys(ulong clip, int index, string id)
    {
        byte[] input = Utf8.GetBytes(id);
        fixed (byte* p = input)
        {
            int count = Native.editor_clip_audio_effect_keys(session, clip, index, p, (nuint)input.Length, null, 0);
            if (count < 0) return null; // Older engines cannot read the base gain lane.
            if (count == 0) return [];
            var raw = new KeyframeRaw[count];
            fixed (KeyframeRaw* output = raw)
                if (Native.editor_clip_audio_effect_keys(session, clip, index, p, (nuint)input.Length, output,
                    (nuint)count) != count) throw new InvalidDataException("Automation changed");
            var keys = new List<EffectKey>(count);
            foreach (var key in raw)
            {
                if (key.value.has_pod == 0 || key.value.pod.kind != (int)ParameterKind.Float)
                    throw new InvalidDataException("Invalid audio key");
                keys.Add(new(key.time, ParameterValue.Format(key.value.pod), (CurveMode)key.interpolation,
                    key.bezier_in_x, key.bezier_in_y, key.bezier_out_x, key.bezier_out_y));
            }
            return keys.AsReadOnly();
        }
    }

    /// <summary>Reorder processors by index in a validated chain.</summary>
    public void MoveAudio(AudioChain view, int index, int destination)
    {
        CheckAccess();
        view.Validate(this);
        lock (sessionGate)
            if (Native.editor_move_clip_audio_effect(session, view.Clip, index, destination) == 0)
                throw new InvalidOperationException("Cannot move audio effect");
    }

    /// <summary>Set static clip gain independently of processor automation.</summary>
    public void SetClipGain(AudioChain view, double gain)
    {
        CheckAccess();
        view.Validate(this);
        if (!view.GainAutomationAvailable) throw new NotSupportedException("Update Quercus for clip gain");
        AudioChain.ClipGain.Validate(gain);
        if (view.GainKeys.Count != 0) throw new InvalidOperationException("Clip gain is automated");
        lock (sessionGate)
            if (Native.editor_set_clip_gain(session, view.Clip, gain) == 0)
                throw new InvalidOperationException("Cannot set clip gain");
    }

    /// <summary>Write the clip pan control on its owning chain.</summary>
    public void SetClipPan(AudioChain view, double pan)
    {
        CheckAccess();
        view.Validate(this);
        AudioChain.ClipPan.Validate(pan);
        lock (sessionGate)
            if (Native.editor_set_clip_pan(session, view.Clip, pan) == 0)
                throw new InvalidOperationException("Cannot set clip pan");
    }

    /// <summary>Change clip entry and exit fades together.</summary>
    public void SetClipFades(AudioChain view, Rational fadeIn, Rational fadeOut)
    {
        CheckAccess();
        view.Validate(this);
        var a = KeyTime(fadeIn);
        var b = KeyTime(fadeOut);
        lock (sessionGate)
            if (Native.editor_set_clip_fade(session, view.Clip, a.Numerator, a.Denominator, b.Numerator, b.Denominator) == 0)
                throw new InvalidOperationException("Cannot set clip fades");
    }

    /// <summary>Edit the clip gain envelope independently of processor keys.</summary>
    public void ClipGainKey(AudioChain view, Rational time, double? value, CurveMode mode = CurveMode.Linear) =>
        WriteAudioKey(view, -1, time, value, mode);

    /// <summary>Target a processor’s automation curve by its current chain index.</summary>
    public void AudioKey(AudioChain view, int index, Rational time, double? value, CurveMode mode = CurveMode.Linear)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        WriteAudioKey(view, index, time, value, mode);
    }

    /// <summary>Use a null value to distinguish key removal from setting a numeric value.</summary>
    private void WriteAudioKey(AudioChain view, int index, Rational time, double? value, CurveMode mode)
    {
        CheckAccess();
        view.Validate(this);
        if (index == -1 && !view.GainAutomationAvailable) throw new NotSupportedException("Update Quercus for clip gain");
        var effect = index == -1 ? null : view.Effects[index];
        var control = effect == null ? AudioChain.ClipGain : AudioChain.Controls(effect.Type).Single();
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (value.HasValue) control.Validate(value.Value);
        time = KeyTime(time);
        var old = (effect?.Keys ?? view.GainKeys).FirstOrDefault(k => k.Time.Equals(time));
        if (!value.HasValue && old == null) throw new ArgumentException("Missing key");
        var input = Utf8.GetBytes(control.Id);
        fixed (byte* p = input)
        {
            var args = new QuercusEditParams
            {
                a = view.Clip, element = index, input_id = (nint)p, input_id_len = (nuint)input.Length,
                rate = time, kind = (int)mode, x = value ?? 0,
                bezier_in_x = old?.InX ?? 0, bezier_in_y = old?.InY ?? 0,
                bezier_out_x = old?.OutX ?? 0, bezier_out_y = old?.OutY ?? 0
            };
            lock (sessionGate)
                RunEdit(value.HasValue ? EditOperation.UpsertClipAudioKeyframe : EditOperation.RemoveClipAudioKeyframe, args, "");
        }
    }

    /// <summary>Create a processor at the end of the clip chain.</summary>
    public void AppendAudio(AudioChain view, string type)
    {
        CheckAccess();
        view.Validate(this);
        if (!AudioChain.Types.Contains(type)) throw new ArgumentException(nameof(type));
        var bytes = Utf8.GetBytes(type);
        lock (sessionGate)
        fixed (byte* p = bytes)
            if (Native.editor_add_clip_audio_effect(session, view.Clip, p, (nuint)bytes.Length, view.Effects.Count) == 0)
                throw new InvalidOperationException("Cannot append audio effect");
    }

    /// <summary>Change bypass state without deleting the processor.</summary>
    public void EnableAudio(AudioChain view, int index, bool enabled)
    {
        CheckAccess();
        view.Validate(this);
        if (view.Effects[index].Enabled == enabled) return;
        lock (sessionGate)
            if (Native.editor_set_clip_audio_effect_enabled(session, view.Clip, index, enabled ? (byte)1 : (byte)0) == 0)
                throw new InvalidOperationException("Cannot enable audio effect");
    }

    /// <summary>Remove the processor at a validated chain position.</summary>
    public void RemoveAudio(AudioChain view, int index)
    {
        CheckAccess();
        view.Validate(this);
        lock (sessionGate)
            if (Native.editor_remove_clip_audio_effect(session, view.Clip, index) == 0)
                throw new InvalidOperationException("Cannot remove audio effect");
    }

    /// <summary>Validate the named control against its catalog before committing a numeric value.</summary>
    public void SetAudioValue(AudioChain view, int index, string id, double value)
    {
        CheckAccess();
        view.Validate(this);
        if (view.Effects[index].Keys.Count > 0) throw new InvalidOperationException("Automated parameter");
        var control = AudioChain.Controls(view.Effects[index].Type).Single(c => c.Id == id);
        control.Validate(value);
        var bytes = Utf8.GetBytes(id);
        lock (sessionGate)
        fixed (byte* p = bytes)
            if (Native.editor_set_clip_audio_effect_param(session, view.Clip, index, p, (nuint)bytes.Length, value) == 0)
                throw new InvalidOperationException("Cannot set audio parameter");
    }
}
