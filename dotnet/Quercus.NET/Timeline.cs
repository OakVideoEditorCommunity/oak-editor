namespace Quercus;

public enum TrackMedia { Video, Audio, Subtitle }
public enum ClipAction { ToggleEnabled, ToggleLinks }
public enum ClipLinkAction { Link, Unlink }
public readonly record struct ClipLinkSelection(ClipLinkAction Action, bool Enabled, ulong[] Clips, string? Error);
public enum TrackSwitch { Locked, Muted, Solo }
public sealed record TimelineBlock(ulong Id, string Name, Rational Start, Rational End, bool IsClip)
{
    public TransitionInfo? Transition { get; init; }
    public bool IsAdjustment { get; init; }
    public ulong? FootageId { get; init; }
    public double Speed { get; init; } = 1;
    public bool Reversed { get; init; }
    public Rational MediaIn { get; init; }
    public bool Enabled { get; init; }
    public VideoSource? Video { get; init; }
    public AudioSource? Audio { get; init; }
    /// <summary>Test strict interior membership so a cut at an existing edge does nothing.</summary>
    internal bool Spans(Rational point) => IsClip &&
        (Int128)Start.Numerator * point.Denominator < (Int128)point.Numerator * Start.Denominator &&
        (Int128)End.Numerator * point.Denominator > (Int128)point.Numerator * End.Denominator;
}
public sealed record TimelineTrack(ulong Id, TrackMedia Media, int Index, IReadOnlyList<TimelineBlock> Blocks,
    bool Locked, bool Muted, bool Solo);

public sealed unsafe partial class EditorSession
{
    /// <summary>Validate project name text before passing it to native storage.</summary>
    public void SetProjectName(string name)
    {
        CheckAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0')) throw new ArgumentException(nameof(name));
        byte[] value = Utf8.GetBytes(name.Trim());
        fixed (byte* key = "projectname"u8, data = value)
            if (Native.project_set_setting(project, key, (nuint)"projectname"u8.Length, data, (nuint)value.Length) == 0)
                throw new InvalidOperationException("Cannot set project name");
    }

    public string ProjectName
    {
        get
        {
            CheckAccess();
            // Read the project name using the native two-pass buffer convention.
            int Read(byte* p, nuint n)
            {
                fixed (byte* key = "projectname"u8)
                    return Native.project_setting(project, key, (nuint)"projectname"u8.Length, p, n);
            }
            if (Read(null, 0) > 0 && GraphText(Read) is { Length: > 0 } name) return name;
            return GraphText((p, n) => Native.project_name(project, p, n));
        }
    }

    /// <summary>Snapshot the live tracks in list order, leaving gaps as empty time.</summary>
    public IReadOnlyList<TimelineTrack> Tracks(ulong sequence)
    {
        CheckAccess();
        var tracks = new List<TimelineTrack>();
        int lists = Native.sequence_track_list_count(project, sequence);
        for (int i = 0; i < lists; i++)
        {
            ulong list = Native.sequence_track_list_at(project, sequence, i);
            int kind = Native.tracklist_kind(project, list);
            if (kind is < 0 or > 2) throw new InvalidDataException("Unknown track list");
            int count = Native.tracklist_track_count(project, list);
            for (int j = 0; j < count; j++)
            {
                ulong track = Native.tracklist_track_at(project, list, j);
                var blocks = new List<TimelineBlock>();
                int size = Native.track_block_count(project, track);
                for (int k = 0; k < size; k++)
                {
                    ulong block = Native.track_block_at(project, track, k);
                    int type = Native.node_kind(project, block);
                    if (type == 6) continue; // Gap
                    string name = NodeLabel(block);
                    ulong footage = Native.block_footage(project, block);
                    var start = Native.block_in(project, block);
                    var end = Native.block_out(project, block);
                    VideoSource? video = null;
                    StreamVideoParams shape = default;
                    bool picture = kind == (int)TrackMedia.Video && type == 5 &&
                        Native.footage_video_params(project, footage, 0, &shape) != 0 &&
                        shape.width > 0 && shape.height > 0 && Native.block_reversed(project, block) == 0 &&
                        Native.block_speed(project, block) > 0;
                    AudioSource? audio = null;
                    bool sound = kind == (int)TrackMedia.Audio && type == 5 &&
                        Native.footage_audio_stream_count(project, footage) > 0;
                    if ((picture || sound || name.Length == 0) && Native.footage_filename(project, footage, null, 0) > 0)
                    {
                        string path = FootagePath(footage);
                        if (name.Length == 0) name = Path.GetFileName(path);
                        if (picture) video = new(footage, path, Native.block_media_in(project, block), shape.width, shape.height);
                        if (sound)
                        {
                            // Convert rational timeline positions to seconds for display.
                            static double Seconds(Rational t) => (double)t.Numerator / t.Denominator;
                            audio = new(path, Seconds(Native.block_media_in(project, block)), Seconds(end) - Seconds(start),
                                Native.block_speed(project, block), Native.block_reversed(project, block) != 0);
                        }
                    }
                    // Only the thumbnail refers to the selected camera's footage.
                    // The timeline block still represents the whole nested sequence.
                    if (type == 5 && kind == (int)TrackMedia.Video && video == null)
                    {
                        RawMulticamState camera;
                        if (Native.editor_multicam_state(session, block, &camera) != 0)
                        {
                            string title = NodeLabel(camera.sequence);
                            if (title.Length != 0) name = title;
                            var local = Native.block_media_time(project, block, start);
                            var trackId = Native.editor_multicam_source_track(session, camera.multicam, camera.current_source);
                            var child = Native.track_block_containing_time(project, trackId, local);
                            if (Native.node_id_is_valid(child) != 0 && Native.block_enabled(project, child) != 0)
                            {
                                var asset = Native.block_footage(project, child);
                                if (Native.footage_video_params(project, asset, 0, &shape) != 0 && shape.width > 0 && shape.height > 0)
                                    video = new(asset, FootagePath(asset), Native.block_media_time(project, child, local),
                                        shape.width, shape.height);
                            }
                        }
                    }
                    // Adjustment layers have no footage but participate in the
                    // same selection, move, trim and graph commands as video clips.
                    blocks.Add(new(block, name, start, end, type is 5 or 8) {
                        IsAdjustment = type == 8,
                        Transition = type == 7 ? ReadTransition(block) : null,
                        Audio = audio, Video = video,
                        Speed = Native.block_speed(project, block),
                        Reversed = Native.block_reversed(project, block) != 0,
                        MediaIn = Native.block_media_in(project, block),
                        Enabled = Native.block_enabled(project, block) != 0,
                        FootageId = Native.node_id_is_valid(footage) != 0 ? footage : null
                    });
                }
                tracks.Add(new(track, (TrackMedia)kind, j, blocks, Native.track_locked(project, track) != 0,
                    Native.track_muted(project, track) != 0, Native.track_solo(project, track) != 0));
            }
        }
        return tracks;
    }

    /// <summary>Add a media track to the active sequence and return its ID.</summary>
    public ulong AddTrack(TrackMedia media)
    {
        if (media is not (TrackMedia.Video or TrackMedia.Audio))
            throw new ArgumentException("Use caption transactions for subtitle tracks");
        return RunEdit(EditOperation.AddTrack, new() { kind = (int)media }, "").primary;
    }

    /// <summary>Map the requested track switch to the corresponding native command.</summary>
    public void SetTrack(ulong track, TrackSwitch control, bool value)
    {
        var op = control switch
        {
            TrackSwitch.Locked => EditOperation.SetTrackLocked,
            TrackSwitch.Muted => EditOperation.SetTrackMuted,
            TrackSwitch.Solo => EditOperation.SetTrackSolo,
            _ => throw new ArgumentOutOfRangeException(nameof(control))
        };
        RunEdit(op, new() { a = track, enabled = value ? (byte)1 : (byte)0 }, "");
    }

    /// <summary>Resolve and validate selected clips before applying the shared action.</summary>
    public void EditClips(ulong sequence, ulong[] selected, ClipAction action)
    {
        var available = AvailableClips(sequence);
        var requested = selected.Distinct().ToArray();
        if (!requested.All(available.ContainsKey)) throw new InvalidOperationException("Missing clip");
        if (action == ClipAction.ToggleLinks)
        {
            var state = ResolveClipLinks(available, requested);
            if (!state.Enabled) throw new InvalidOperationException(state.Error ?? "Cannot change links");
            fixed (ulong* ids = state.Clips)
                RunEdit(EditOperation.SetClipsLinked, new()
                {
                    ids = (nint)ids, ids_len = (nuint)state.Clips.Length,
                    enabled = !available[state.Clips[0]].Block.Enabled ? (byte)1 : (byte)0,
                    linked = state.Action == ClipLinkAction.Link ? (byte)1 : (byte)0
                }, "");
            return;
        }
        if (action != ClipAction.ToggleEnabled) throw new ArgumentOutOfRangeException(nameof(action));
        var clips = requested.Where(id => !available[id].Locked).ToArray();
        if (clips.Length == 0) throw new InvalidOperationException("No unlocked clips");
        fixed (ulong* ids = clips)
            RunEdit(EditOperation.SetBlocksEnabled, new()
            {
                ids = (nint)ids, ids_len = (nuint)clips.Length,
                enabled = !available[clips[0]].Block.Enabled ? (byte)1 : (byte)0,
                linked = (byte)0
            }, "");
    }

    /// <summary>Classify the selected clip set exactly as EditClips will execute it.</summary>
    public ClipLinkSelection ResolveClipLinks(ulong sequence, IEnumerable<ulong> selected)
    {
        CheckAccess();
        return ResolveClipLinks(AvailableClips(sequence), selected.Distinct().ToArray());
    }

    /// <summary>Index clip identity together with its enclosing track lock.</summary>
    private Dictionary<ulong, (TimelineBlock Block, bool Locked)> AvailableClips(ulong sequence) =>
        Tracks(sequence).Where(t => t.Media != TrackMedia.Subtitle)
            .SelectMany(t => t.Blocks.Where(b => b.IsClip).Select(b => (Block: b, Locked: t.Locked)))
            .ToDictionary(x => x.Block.Id);

    /// <summary>Determine whether the selected blocks support linking or unlinking.</summary>
    private ClipLinkSelection ResolveClipLinks(
        IReadOnlyDictionary<ulong, (TimelineBlock Block, bool Locked)> available, ulong[] requested)
    {
        if (!requested.All(available.ContainsKey))
            return new(ClipLinkAction.Link, false, [], "Missing clip");
        bool anyLocked = requested.Any(id => available[id].Locked);
        ClipLinkAction action = ClipLinkAction.Link;
        bool allMutuallyLinked = false, allUnlinked = false;
        if (requested.Length is >= 2 and <= 512)
        {
            var members = requested.ToHashSet();
            var links = requested.ToDictionary(id => id, id => LinkedBlocks(id));
            allMutuallyLinked = requested.All(id => links[id].Count(members.Contains) == requested.Length - 1);
            // Links to clips outside the selection are preserved by SetClipsLinked.
            allUnlinked = links.Values.All(list => !list.Any(members.Contains));
            action = allMutuallyLinked ? ClipLinkAction.Unlink : ClipLinkAction.Link;
        }
        if (anyLocked)
            return new(action, false, requested, "Cannot change links on locked tracks");
        if (requested.Length < 2)
            return new(ClipLinkAction.Link, false, requested, "Select at least two unlocked clips");
        if (requested.Length > 512)
            return new(ClipLinkAction.Link, false, requested, "Select at most 512 clips for linking");
        if (allMutuallyLinked)
            return new(ClipLinkAction.Unlink, true, requested, null);
        if (allUnlinked)
            return new(ClipLinkAction.Link, true, requested, null);
        return new(ClipLinkAction.Link, false, requested, "Selection mixes linked and unlinked clips");
    }

    /// <summary>Enumerate linked block IDs while the session owns project access.</summary>
    public IReadOnlyList<ulong> LinkedBlocks(ulong block)
    {
        CheckAccess();
        int count = Native.block_link_count(project, block);
        var links = new List<ulong>();
        for (int i = 0; i < count; i++) links.Add(Native.block_link_at(project, block, i));
        return links;
    }

    /// <summary>Cut only targeted, unlocked tracks in one history entry.
    /// Re-read live tracks to reject stale identities or intervening locks.</summary>
    public int SplitTargets(ulong sequence, IReadOnlySet<ulong> targets, long frame)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var point = new Rational(checked(frame * rate.Denominator), rate.Numerator);
        var tracks = Tracks(sequence);
        var clips = TargetClips(tracks, targets, point);
        var subtitles = tracks.Where(t => t.Media == TrackMedia.Subtitle && !t.Locked && targets.Contains(t.Id))
            .Select(t => t.Index).ToArray();
        if (subtitles.Length == 0) return SplitSelected(clips, frame);
        var before = ReadCaptions(sequence);
        var after = before.SplitAt(subtitles, frame);
        if (ReferenceEquals(before, after)) return SplitSelected(clips, frame);
        BeginEditGroup("Split timeline selection");
        try
        {
            ReplaceCaptions(sequence, before, after);
            SplitSelected(clips, frame);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
        return clips.Length + after.Tracks.Sum(t => t.Cues.Count) - before.Tracks.Sum(t => t.Cues.Count);
    }

    /// <summary>Split a pinned set of clip IDs at one common frame.</summary>
    private int SplitSelected(ulong[] clips, long frame)
    {
        if (clips.Length == 0) return 0;
        fixed (ulong* ids = clips)
            RunEdit(EditOperation.SplitClipsPreservingLinks, new()
            {
                ids = (nint)ids, ids_len = (nuint)clips.Length, in_ts = frame
            }, "");
        return clips.Length;
    }

    /// <summary>Collect clips from eligible target tracks for a playhead operation.</summary>
    public static ulong[] TargetClips(IEnumerable<TimelineTrack> tracks, IReadOnlySet<ulong> targets, Rational point) =>
        tracks.Where(t => t.Media != TrackMedia.Subtitle && !t.Locked && targets.Contains(t.Id))
            .SelectMany(t => t.Blocks).Where(b => b.Spans(point)).Select(b => b.Id).ToArray();
}
