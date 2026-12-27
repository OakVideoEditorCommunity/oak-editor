using Quercus;

namespace Oak.Application;

public readonly record struct TrackAudioSidechainOption(ulong? Track, int Index, bool Missing);

public sealed class TrackAudioEffectDraft
{
    internal int? OriginalIndex { get; }
    internal bool InitialEnabled { get; }
    internal ulong? InitialSidechain { get; }
    internal IReadOnlyDictionary<string, double> InitialValues { get; }
    private readonly Dictionary<string, double> values;
    private readonly IReadOnlyDictionary<string, double> readOnlyValues;

    public string Type { get; }
    public bool Enabled { get; internal set; }
    public ulong? SidechainTrack { get; internal set; }
    public IReadOnlyDictionary<string, double> Values => readOnlyValues;
    public bool Known => AudioChain.Controls(Type).Count != 0;

    /// <summary>Track the original index while editing a detached processor.</summary>
    internal TrackAudioEffectDraft(AudioEffect effect, int? originalIndex)
    {
        OriginalIndex = originalIndex;
        Type = effect.Type;
        Enabled = InitialEnabled = effect.Enabled;
        SidechainTrack = InitialSidechain = effect.SidechainTrack;
        values = new(effect.Values);
        foreach (var control in AudioChain.Controls(Type)) values.TryAdd(control.Id, control.Default);
        InitialValues = new Dictionary<string, double>(values);
        readOnlyValues = values.AsReadOnly();
    }

    /// <summary>Start a processor row without an original chain position.</summary>
    internal static TrackAudioEffectDraft Added(string type)
    {
        var effect = new AudioEffect(type, true,
            AudioChain.Controls(type).ToDictionary(control => control.Id, control => control.Default), []);
        return new(effect, null);
    }

    /// <summary>Stage a field for later commit.</summary>
    internal void SetValue(string id, double value) => values[id] = value;
}

public sealed class TrackAudioDraft
{
    private readonly IReadOnlyList<TimelineTrack> tracks;
    private readonly List<TrackAudioEffectDraft> rows;
    private readonly IReadOnlyList<TrackAudioEffectDraft> readOnlyRows;
    private readonly int originalCount;
    private readonly HashSet<ulong> audioTracks;

    public ulong Sequence { get; }
    public ulong Track { get; }
    public bool Locked { get; }
    public IReadOnlyList<TrackAudioEffectDraft> Rows => readOnlyRows;

    /// <summary>Capture the initial lock state and a working copy of track effects.</summary>
    public TrackAudioDraft(ulong sequence, ulong track, bool locked, IEnumerable<AudioEffect> effects,
        IEnumerable<TimelineTrack> sequenceTracks)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(sequenceTracks);
        Sequence = sequence;
        Track = track;
        Locked = locked;
        tracks = sequenceTracks.ToArray();
        audioTracks = tracks.Where(t => t.Media == TrackMedia.Audio).Select(t => t.Id).ToHashSet();
        if (!audioTracks.Contains(track)) throw new ArgumentException("Missing active audio track", nameof(track));
        rows = effects.Select((effect, index) => new TrackAudioEffectDraft(effect, index)).ToList();
        originalCount = rows.Count;
        readOnlyRows = rows.AsReadOnly();
    }

    /// <summary>Build routing options from timeline tracks.</summary>
    public static IReadOnlyList<TrackAudioSidechainOption> SidechainOptions(IEnumerable<TimelineTrack> tracks,
        ulong activeTrack, ulong? selected)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var options = new List<TrackAudioSidechainOption> { new(null, -1, false) };
        options.AddRange(tracks.Where(t => t.Media == TrackMedia.Audio && t.Id != activeTrack)
            .OrderBy(t => t.Index).Select(t => new TrackAudioSidechainOption(t.Id, t.Index, false)));
        if (selected.HasValue && options.All(option => option.Track != selected))
            options.Add(new(selected, -1, true));
        return options.AsReadOnly();
    }

    /// <summary>Resolve choices for a specific draft row.</summary>
    public IReadOnlyList<TrackAudioSidechainOption> SidechainOptions(int rowIndex)
    {
        var row = rows[(uint)rowIndex < (uint)rows.Count ? rowIndex : throw new ArgumentOutOfRangeException(nameof(rowIndex))];
        if (row.Type != AudioEffect.Ducking) throw new InvalidOperationException("Sidechain requires Ducking");
        return SidechainOptions(tracks, Track, row.SidechainTrack);
    }

    /// <summary>Append a processor to an unlocked draft.</summary>
    public void Add(string type)
    {
        if (Locked) return;
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        if (!AudioChain.Types.Contains(type)) throw new ArgumentException("Unknown audio effect", nameof(type));
        rows.Add(TrackAudioEffectDraft.Added(type));
    }

    /// <summary>Drop a row while preserving original indices.</summary>
    public void Remove(int index)
    {
        if (Locked) return;
        if ((uint)index >= (uint)rows.Count) throw new ArgumentOutOfRangeException(nameof(index));
        rows.RemoveAt(index);
    }

    /// <summary>Stage bypass state without removing parameters.</summary>
    public void SetEnabled(int index, bool enabled)
    {
        if (Locked) return;
        rows[index].Enabled = enabled;
    }

    /// <summary>Stage a processor value without touching the live chain.</summary>
    public void SetValue(int index, string id, double value)
    {
        if (Locked) return;
        var row = rows[index];
        var control = AudioChain.Controls(row.Type).SingleOrDefault(c => c.Id == id)
            ?? throw new ArgumentException("Unknown track audio parameter", nameof(id));
        if (row.Values.TryGetValue(id, out double current) && current == value) return;
        if (!row.InitialValues.TryGetValue(id, out double initial) || value != initial) control.Validate(value);
        row.SetValue(id, value);
    }

    /// <summary>Set the draft’s sidechain or clear it with null.</summary>
    public void SetSidechain(int index, ulong? track)
    {
        if (Locked) return;
        var row = rows[index];
        if (row.Type != AudioEffect.Ducking || track == 0 || track == Track)
            throw new ArgumentException("Invalid track ducking route", nameof(track));
        if (track.HasValue && !audioTracks.Contains(track.Value))
            throw new ArgumentException("Missing sidechain audio track", nameof(track));
        row.SidechainTrack = track;
    }

    /// <summary>Compile staged differences into commands, leaving locked tracks untouched.</summary>
    public IReadOnlyList<TrackAudioEdit> BuildEdits()
    {
        if (Locked) return [];
        var edits = new List<TrackAudioEdit>();
        var retained = rows.Where(row => row.OriginalIndex.HasValue)
            .Select(row => row.OriginalIndex!.Value).ToHashSet();
        for (int index = originalCount - 1; index >= 0; index--)
            if (!retained.Contains(index)) edits.Add(new TrackAudioEdit.Remove(index));

        for (int index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (!row.OriginalIndex.HasValue) edits.Add(new TrackAudioEdit.Add(row.Type));
            if (row.Enabled != row.InitialEnabled) edits.Add(new TrackAudioEdit.SetEnabled(index, row.Enabled));
            foreach (var control in AudioChain.Controls(row.Type))
            {
                double value = row.Values[control.Id];
                if (value != row.InitialValues[control.Id])
                    edits.Add(new TrackAudioEdit.SetParameter(index, control.Id, value));
            }
            if (row.Type == AudioEffect.Ducking && row.SidechainTrack != row.InitialSidechain)
                edits.Add(new TrackAudioEdit.SetSidechain(index, row.SidechainTrack));
        }
        return edits.ToArray();
    }
}
