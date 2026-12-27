using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

/// <summary>Only a plan. Resolution uses the active sequence at send time.</summary>
public sealed record EditProposal(Sequence Sequence, TrackMedia Media, int Index, ulong? Track, ulong? Clip, long Frame)
{
    public const string Add = "timeline.add_track";
    public const string Mark = "timeline.add_marker";
    public string? MarkerName { get; private init; }
    public const string Split = "timeline.split_clip";

    /// <summary>Bind a proposed edit to concrete objects in the sequence before mutation.</summary>
    public static EditProposal Resolve(Sequence sequence, IReadOnlyList<TimelineTrack> tracks, string tool, JsonObject args,
        IReadOnlyList<EditProposal>? pending = null)
    {
        // Keep proposal IDs independent of UI culture and JSON number precision.
        static string Key(ulong value) => value.ToString(CultureInfo.InvariantCulture);
        // Report an invalid proposal without exposing the submitted payload.
        static InvalidDataException Invalid() => new("Invalid edit proposal");
        if (tool == Add)
        {
            if (args.Any(p => p.Key is not ("sequence" or "type" or "index")) ||
                args.ContainsKey("sequence") && args["sequence"]?.GetValue<string>() != Key(sequence.Id))
                throw Invalid();
            var media = args["type"]?.GetValue<string>() switch
            {
                "audio" => TrackMedia.Audio,
                "video" => TrackMedia.Video,
                _ => throw Invalid()
            };
            int index = tracks.Count(t => t.Media == media) +
                (pending?.Count(p => p.Sequence.Id == sequence.Id && p.Track == null && p.MarkerName == null &&
                    p.Media == media) ?? 0);
            if (args.ContainsKey("index") && args["index"]?.GetValue<int>() != index) throw Invalid();
            return new(sequence, media, index, null, null, 0);
        }
        if (tool is not (Mark or Split)) throw Invalid();
        var rate = sequence.FrameRate;
        long frame;
        if (args["time"] is JsonObject time && time.Count == 2 &&
            time["num"]?.GetValue<long>() is long num && time["den"]?.GetValue<long>() is long den && num >= 0 && den > 0)
        {
            var scale = (Int128)den * rate.Denominator;
            frame = checked((long)(((Int128)num * rate.Numerator + scale / 2) / scale));
        }
        else if (args["time"] is JsonValue value && value.TryGetValue<long>(out long index) && index >= 0)
            frame = index;
        else throw Invalid();
        var point = new Rational(checked(frame * rate.Denominator), rate.Numerator);
        if (tool == Mark)
        {
            if (args.Any(p => p.Key is not ("time" or "name"))) throw Invalid();
            string? label = args.ContainsKey("name") ? args["name"]?.GetValue<string>() : "Marker";
            // Keep the confirmation single-line and reject invisible direction overrides.
            if (string.IsNullOrWhiteSpace(label) || label.Length > 128 ||
                label.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
                    UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                throw Invalid();
            if (frame != 0 && !tracks.SelectMany(t => t.Blocks).Any(b =>
                (Int128)b.End.Numerator * point.Denominator >= (Int128)point.Numerator * b.End.Denominator))
                throw Invalid();
            if (pending?.Any(p => p.Sequence.Id == sequence.Id && p.MarkerName != null && p.Frame == frame) == true)
                throw Invalid();
            return new(sequence, default, -1, null, null, frame) { MarkerName = label };
        }
        if (args.Count != 2 || args["clip"]?.GetValue<string>() is not string id) throw Invalid();
        foreach (var track in tracks)
        {
            if (track.Locked || track.Media == TrackMedia.Subtitle) continue;
            var candidates = EditorSession.TargetClips([track], new HashSet<ulong> { track.Id }, point);
            if (candidates.Length == 1 && Key(candidates[0]) == id)
            {
                if (pending?.Any(p => p.Sequence.Id == sequence.Id && p.Track == track.Id &&
                    p.Clip == candidates[0] && p.Frame == frame) == true)
                    throw Invalid();
                return new(sequence, track.Media, track.Index, track.Id, candidates[0], frame);
            }
        }
        throw Invalid();
    }
}

public sealed partial class ProjectDocument
{
    public long Revision { get; private set; }

    /// <summary>Reject an edit derived from a different document revision.</summary>
    public void ApplyProposal(EditProposal plan, long expectedRevision)
    {
        if (Revision != expectedRevision || !Sequences.Contains(plan.Sequence))
            throw new InvalidOperationException("Stale proposal");
        if (plan.MarkerName is string label)
        {
            var rate = plan.Sequence.FrameRate;
            var point = new Rational(checked(plan.Frame * rate.Denominator), rate.Numerator);
            // Never convert a suggestion into a silent replacement.
            if (Markers(plan.Sequence.Id).Any(m => (Int128)m.Time.Numerator * point.Denominator ==
                (Int128)point.Numerator * m.Time.Denominator))
                throw new InvalidOperationException("Marker already exists");
            Marker(plan.Sequence.Id, point, label);
            return;
        }
        var tracks = Tracks(plan.Sequence.Id);
        if (plan.Track is ulong track)
        {
            var rate = plan.Sequence.FrameRate;
            var point = new Rational(checked(plan.Frame * rate.Denominator), rate.Numerator);
            var target = new HashSet<ulong> { track };
            if (EditorSession.TargetClips(tracks, target, point) is not [var id] || id != plan.Clip)
                throw new InvalidOperationException("Clip changed");
            Split(plan.Sequence.Id, target, plan.Frame);
        }
        else
        {
            if (tracks.Count(t => t.Media == plan.Media) != plan.Index)
                throw new InvalidOperationException("Track count changed");
            AddTrack(plan.Sequence.Id, plan.Media);
        }
    }

    /// <summary>Applies a confirmed batch as one revision and undo step.
    /// Appended tracks and repeated splits of the same clip are chained.</summary>
    public void ApplyProposals(IReadOnlyList<EditProposal> plans, long expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(plans);
        if (plans.Count == 0) return;
        if (plans.Count == 1) { ApplyProposal(plans[0], expectedRevision); return; }
        if (Revision != expectedRevision || plans.Any(p => !Sequences.Contains(p.Sequence)))
            throw new InvalidOperationException("Stale proposal");
        EnsureChangeAllowed();
        var families = new Dictionary<ulong, HashSet<ulong>>();
        var markerFrames = new HashSet<(ulong, long)>();
        var added = new Dictionary<(ulong, TrackMedia), int>();
        session.BeginEditGroup("Apply suggestions");
        try
        {
            foreach (var plan in plans)
            {
                ulong id = plan.Sequence.Id;
                session.SelectSequence(id);
                if (plan.MarkerName is string label)
                {
                    var rate = plan.Sequence.FrameRate;
                    var point = new Rational(checked(plan.Frame * rate.Denominator), rate.Numerator);
                    if (!markerFrames.Add((id, plan.Frame)) || Markers(id).Any(m =>
                        (Int128)m.Time.Numerator * point.Denominator == (Int128)point.Numerator * m.Time.Denominator))
                        throw new InvalidOperationException("Marker already exists");
                    session.Marker(id, point, label);
                    continue;
                }
                var tracks = Tracks(id);
                if (plan.Track is ulong trackId)
                {
                    if (plan.Clip is not ulong original) throw new InvalidOperationException("Clip changed");
                    var rate = plan.Sequence.FrameRate;
                    var point = new Rational(checked(plan.Frame * rate.Denominator), rate.Numerator);
                    if (!families.TryGetValue(original, out var family))
                        families[original] = family = [original];
                    var track = tracks.FirstOrDefault(t => t.Id == trackId) ??
                        throw new InvalidOperationException("Clip changed");
                    var target = new HashSet<ulong> { trackId };
                    if (EditorSession.TargetClips([track], target, point) is not [var clip] || !family.Contains(clip))
                        throw new InvalidOperationException("Clip changed");
                    var before = track.Blocks.Select(b => b.Id).ToHashSet();
                    if (session.SplitTargets(id, target, plan.Frame) != 1)
                        throw new InvalidOperationException("Clip changed");
                    foreach (var block in Tracks(id).Single(t => t.Id == trackId).Blocks)
                        if (!before.Contains(block.Id)) family.Add(block.Id);
                }
                else
                {
                    int count = tracks.Count(t => t.Media == plan.Media);
                    added.TryGetValue((id, plan.Media), out int prior);
                    if (count != plan.Index && count != plan.Index + prior)
                        throw new InvalidOperationException("Track count changed");
                    session.AddTrack(plan.Media);
                    added[(id, plan.Media)] = prior + 1;
                }
            }
        }
        catch
        {
            try { session.FinishEditGroup(false); }
            catch { BeginChange(); throw; } // Native rollback was inconclusive.
            throw;
        }
        Change(() => session.FinishEditGroup(true));
    }
}
