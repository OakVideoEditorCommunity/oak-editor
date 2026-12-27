namespace Quercus;

public sealed class TrackAudioChain
{
    internal EditorSession Owner { get; }
    internal long Revision { get; }
    public ulong Sequence { get; }
    public ulong Track { get; }
    public bool Locked { get; }
    public IReadOnlyList<AudioEffect> Effects { get; }

    /// <summary>Bind a track processor snapshot to its editor and revision.</summary>
    internal TrackAudioChain(EditorSession owner, ulong sequence, TimelineTrack track, AudioEffect[] effects)
    {
        Owner = owner;
        Revision = EditHistory.Position;
        Sequence = sequence;
        Track = track.Id;
        Locked = track.Locked;
        Effects = Array.AsReadOnly(effects);
    }

    /// <summary>Require the original session, unlocked track and matching revision.</summary>
    internal void Validate(EditorSession editor)
    {
        if (Owner != editor || Locked || Revision != EditHistory.Position)
            throw new InvalidOperationException("Foreign, locked or stale track audio chain");
        var live = editor.TrackAudioEffects(Sequence, Track);
        if (live.Locked || Effects.Count != live.Effects.Count || Effects.Zip(live.Effects).Any(pair =>
            pair.First.Type != pair.Second.Type || pair.First.Enabled != pair.Second.Enabled ||
            pair.First.SidechainTrack != pair.Second.SidechainTrack ||
            pair.First.Values.Count != pair.Second.Values.Count ||
            pair.First.Values.Any(value => !pair.Second.Values.TryGetValue(value.Key, out double current) ||
                current != value.Value) || !pair.First.Keys.SequenceEqual(pair.Second.Keys)))
            throw new InvalidOperationException("Track audio chain changed");
    }
}

public abstract record TrackAudioEdit
{
    public sealed record Add(string Type) : TrackAudioEdit;
    public sealed record Remove(int Index) : TrackAudioEdit;
    public sealed record SetEnabled(int Index, bool Enabled) : TrackAudioEdit;
    public sealed record SetParameter(int Index, string Id, double Value) : TrackAudioEdit;
    public sealed record SetSidechain(int Index, ulong? Track) : TrackAudioEdit;
}

public sealed record TrackAudioChanges(TrackAudioChain Chain, IReadOnlyList<TrackAudioEdit> Edits);

public sealed unsafe partial class EditorSession
{
    /// <summary>Read track-level effects independently of individual clips.</summary>
    public TrackAudioChain TrackAudioEffects(ulong sequence, ulong track)
    {
        CheckAccess();
        var timelineTrack = Tracks(sequence).SingleOrDefault(t => t.Media == TrackMedia.Audio && t.Id == track)
            ?? throw new ArgumentException("Missing audio track", nameof(track));
        int count = Native.editor_track_audio_effect_count(session, track);
        if (count < 0) throw new InvalidDataException("Missing track audio effects");
        var effects = new AudioEffect[count];
        for (int i = 0; i < count; i++)
        {
            QuercusClipAudioEffectInfo info;
            if (Native.editor_track_audio_effect_info(session, track, i, &info) == 0)
                throw new InvalidDataException("Missing track audio effect");
            var name = new ReadOnlySpan<byte>(info.type_id, 128);
            int length = name.IndexOf((byte)0);
            string type = Utf8.GetString(name[..(length < 0 ? name.Length : length)]);
            var values = new Dictionary<string, double>();
            foreach (var control in AudioChain.Controls(type))
            {
                byte[] input = Utf8.GetBytes(control.Id);
                double value;
                fixed (byte* p = input)
                {
                    bool found = Native.editor_track_audio_effect_param(session, track, i, p,
                        (nuint)input.Length, &value) != 0;
                    values.Add(control.Id, found && double.IsFinite(value) ? value : control.Default);
                }
            }
            ulong source = 0;
            if (type == AudioEffect.Ducking &&
                Native.editor_track_audio_effect_sidechain_track(session, track, i, &source) == 0)
                throw new InvalidDataException("Missing track sidechain routing");
            effects[i] = new(type, info.enabled != 0, values.AsReadOnly(), [])
            {
                SidechainTrack = source == 0 ? null : source
            };
        }
        return new(this, sequence, timelineTrack, effects);
    }

    /// <summary>Validate the staged chain changes before committing the group.</summary>
    public void CommitTrackAudioEffects(IEnumerable<TrackAudioChanges> changes)
    {
        CheckAccess();
        ArgumentNullException.ThrowIfNull(changes);
        var requested = changes.Where(change => change.Edits.Count != 0).ToArray();
        if (requested.Length == 0) return;
        var identities = new HashSet<ulong>();
        ulong? sequence = null;
        var prepared = new List<(TrackAudioChain Chain, TrackAudioEdit[] Edits)>();
        foreach (var change in requested)
        {
            change.Chain.Validate(this);
            if (!identities.Add(change.Chain.Track))
                throw new ArgumentException("Duplicate track audio chain", nameof(changes));
            if (sequence.HasValue && sequence.Value != change.Chain.Sequence)
                throw new ArgumentException("Track audio commit spans sequences", nameof(changes));
            sequence = change.Chain.Sequence;
            var audioTracks = Tracks(change.Chain.Sequence).Where(t => t.Media == TrackMedia.Audio)
                .Select(t => t.Id).ToHashSet();
            var effects = change.Chain.Effects.Select(CopyEffect).ToList();
            var edits = new List<TrackAudioEdit>();
            foreach (var edit in change.Edits)
                if (PreviewTrackAudioEdit(effects, edit, change.Chain.Track, audioTracks)) edits.Add(edit);
            if (edits.Count != 0) prepared.Add((change.Chain, edits.ToArray()));
        }
        if (prepared.Count == 0) return;

        BeginEditGroup("Edit Track Audio Effects");
        try
        {
            foreach (var (chain, edits) in prepared)
            {
                int count = chain.Effects.Count;
                foreach (var edit in edits) ApplyTrackAudioEdit(chain.Track, edit, ref count);
            }
        }
        catch
        {
            FinishEditGroup(false);
            throw;
        }
        FinishEditGroup(true);
    }

    /// <summary>Keep draft parameter storage independent of the original effect.</summary>
    private static AudioEffect CopyEffect(AudioEffect effect) =>
        new(effect.Type, effect.Enabled, new Dictionary<string, double>(effect.Values), effect.Keys)
        {
            SidechainTrack = effect.SidechainTrack
        };

    /// <summary>Simulate one edit against a working list before invoking native mutations.</summary>
    private static bool PreviewTrackAudioEdit(List<AudioEffect> effects, TrackAudioEdit edit, ulong track,
        IReadOnlySet<ulong> audioTracks)
    {
        // Require a valid index in the simulated chain.
        AudioEffect Effect(int index) => (uint)index < (uint)effects.Count ? effects[index]
            : throw new ArgumentOutOfRangeException(nameof(edit), "Track audio effect index out of range");
        switch (edit)
        {
            case TrackAudioEdit.Add add:
                ArgumentException.ThrowIfNullOrWhiteSpace(add.Type);
                if (!AudioChain.Types.Contains(add.Type)) throw new ArgumentException("Unknown audio effect", nameof(edit));
                var defaults = AudioChain.Controls(add.Type).ToDictionary(control => control.Id, control => control.Default);
                effects.Add(new(add.Type, true, defaults, []));
                return true;
            case TrackAudioEdit.Remove remove:
                _ = Effect(remove.Index);
                effects.RemoveAt(remove.Index);
                return true;
            case TrackAudioEdit.SetEnabled enabled:
                var enabledEffect = Effect(enabled.Index);
                if (enabledEffect.Enabled == enabled.Enabled) return false;
                effects[enabled.Index] = enabledEffect with { Enabled = enabled.Enabled };
                return true;
            case TrackAudioEdit.SetParameter parameter:
                var parameterEffect = Effect(parameter.Index);
                var control = AudioChain.Controls(parameterEffect.Type).SingleOrDefault(c => c.Id == parameter.Id)
                    ?? throw new ArgumentException("Unknown track audio parameter", nameof(edit));
                control.Validate(parameter.Value);
                if (parameterEffect.Values[parameter.Id] == parameter.Value) return false;
                var values = new Dictionary<string, double>(parameterEffect.Values) { [parameter.Id] = parameter.Value };
                effects[parameter.Index] = parameterEffect with { Values = values };
                return true;
            case TrackAudioEdit.SetSidechain sidechain:
                var sidechainEffect = Effect(sidechain.Index);
                if (sidechainEffect.Type != AudioEffect.Ducking || sidechain.Track == 0 || sidechain.Track == track)
                    throw new ArgumentException("Invalid track ducking route", nameof(edit));
                if (sidechainEffect.SidechainTrack == sidechain.Track) return false;
                if (sidechain.Track.HasValue && !audioTracks.Contains(sidechain.Track.Value))
                    throw new ArgumentException("Missing sidechain audio track", nameof(edit));
                effects[sidechain.Index] = sidechainEffect with { SidechainTrack = sidechain.Track };
                return true;
            default:
                throw new ArgumentException("Unknown track audio edit", nameof(edit));
        }
    }

    /// <summary>Dispatch the checked operation to the native track processor.</summary>
    private void ApplyTrackAudioEdit(ulong track, TrackAudioEdit edit, ref int count)
    {
        switch (edit)
        {
            case TrackAudioEdit.Add add:
            {
                byte[] type = Utf8.GetBytes(add.Type);
                lock (sessionGate)
                fixed (byte* p = type)
                    if (Native.editor_add_track_audio_effect(session, track, p, (nuint)type.Length, count) == 0)
                        throw new InvalidOperationException("Cannot add track audio effect");
                count++;
                break;
            }
            case TrackAudioEdit.Remove remove:
                lock (sessionGate)
                    if (Native.editor_remove_track_audio_effect(session, track, remove.Index) == 0)
                        throw new InvalidOperationException("Cannot remove track audio effect");
                count--;
                break;
            case TrackAudioEdit.SetEnabled enabled:
                lock (sessionGate)
                    if (Native.editor_set_track_audio_effect_enabled(session, track, enabled.Index,
                        enabled.Enabled ? (byte)1 : (byte)0) == 0)
                        throw new InvalidOperationException("Cannot enable track audio effect");
                break;
            case TrackAudioEdit.SetParameter parameter:
            {
                byte[] input = Utf8.GetBytes(parameter.Id);
                lock (sessionGate)
                fixed (byte* p = input)
                    if (Native.editor_set_track_audio_effect_param(session, track, parameter.Index, p,
                        (nuint)input.Length, parameter.Value) == 0)
                        throw new InvalidOperationException("Cannot set track audio parameter");
                break;
            }
            case TrackAudioEdit.SetSidechain sidechain:
                lock (sessionGate)
                    if (Native.editor_set_track_audio_effect_sidechain_track(session, track, sidechain.Index,
                        sidechain.Track ?? 0) == 0)
                        throw new InvalidOperationException("Cannot set track ducking source");
                break;
        }
    }
}
