using System.Numerics;

namespace Quercus;

/// <summary>The four tools share one frame delta across linked video and audio.</summary>
public enum PrecisionTool { Ripple, Roll, Slip, Slide }

public sealed unsafe partial class EditorSession
{
    private readonly record struct PrecisionTime(BigInteger Numerator, BigInteger Denominator)
    {
        /// <summary>Combine edit times without converting them to floating point.</summary>
        public static PrecisionTime operator +(PrecisionTime a, PrecisionTime b) =>
            new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);
        /// <summary>Reverse the displacement while keeping its exact denominator.</summary>
        public static PrecisionTime operator -(PrecisionTime a) => new(-a.Numerator, a.Denominator);
        /// <summary>Scale a rational edit duration without rounding intermediate frames.</summary>
        public static PrecisionTime operator *(PrecisionTime a, PrecisionTime b) =>
            new(a.Numerator * b.Numerator, a.Denominator * b.Denominator);
        /// <summary>Compare rational boundaries by cross multiplication.</summary>
        public int CompareTo(PrecisionTime other) =>
            (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
    }

    private readonly record struct PrecisionSource(PrecisionTime Offset, PrecisionTime Duration,
        PrecisionTime Speed, bool Reversed, bool Generated, bool Still);

    /// <summary>
    /// Resolve neighbours before opening history. Native edits operate on one
    /// track at a time, so a failed follower must undo the whole gesture.
    /// </summary>
    public void PrecisionEdit(ulong sequence, ulong clip, PrecisionTool tool, bool head, long delta)
    {
        if (delta == 0) return;
        var selection = PlanMove(sequence, [clip]);
        CommitPrecision(sequence, tool, head, [(selection, delta)]);
    }

    /// <summary>Apply the selected precision operation to the requested edge at a common frame.</summary>
    public void PrecisionAt(ulong sequence, ulong[] clips, bool roll, bool head, long frame)
    {
        var done = new HashSet<ulong>();
        var groups = new List<(ClipMove, long)>();
        var tracks = Tracks(sequence);
        var available = tracks.SelectMany(t => t.Blocks).Where(b => b.IsClip).Select(b => b.Id).ToHashSet();
        foreach (var id in clips)
        {
            if (done.Contains(id) || !available.Contains(id)) continue;
            var plan = PlanMove(sequence, [id]);
            var anchor = plan.Moving.Single(b => b.Id == id);
            if (!roll && (frame <= anchor.Start || frame >= anchor.End)) continue;
            long delta = checked(frame - (head ? anchor.Start : anchor.End));
            if (delta == 0) continue;
            if (plan.Moving.Any(b => (head ? b.Start : b.End) != (head ? anchor.Start : anchor.End)))
                throw new InvalidOperationException("Linked edges do not align");
            done.UnionWith(plan.Moving.Select(b => b.Id));
            groups.Add((plan, delta));
        }
        if (groups.Count != 0)
            CommitPrecision(sequence, roll ? PrecisionTool.Roll : PrecisionTool.Ripple, head, groups);
    }

    /// <summary>Validate the participating intervals and commit the precision change.</summary>
    private void CommitPrecision(ulong sequence, PrecisionTool tool, bool head,
        IReadOnlyList<(ClipMove Plan, long Delta)> groups)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var tracks = Tracks(sequence);
        var moving = groups.SelectMany(g => g.Plan.Moving.Select(b => b.Id)).ToHashSet();
        var spans = ClipMove.MoveSpans(tracks, rate, moving);
        var commands = new List<(int Index, Action[] Edits)>();
        // Reject an unsatisfied precision-edit constraint before mutation.
        void Require(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Edit exceeds the source or an adjacent clip");
        }
        // Lift a native rational into the wider arithmetic used during planning.
        static PrecisionTime Time(Rational value)
        {
            if (value.Denominator <= 0) throw new InvalidOperationException("Invalid source time");
            return new(value.Numerator, value.Denominator);
        }
        // Represent a positive finite playback rate for exact source calculations.
        static PrecisionTime Speed(double value)
        {
            if (!double.IsFinite(value) || value <= 0)
                throw new InvalidOperationException("Invalid clip speed");
            ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value);
            int exponent = (int)((bits >> 52) & 0x7ff);
            BigInteger mantissa = bits & 0xfffffffffffffUL;
            int shift;
            if (exponent == 0) shift = -1074;
            else
            {
                mantissa |= BigInteger.One << 52;
                shift = exponent - 1075;
            }
            return shift >= 0 ? new(mantissa << shift, BigInteger.One) : new(mantissa, BigInteger.One << -shift);
        }
        // Convert a sequence frame interval to rational elapsed time.
        PrecisionTime Length(long start, long end) =>
            new(((BigInteger)end - start) * rate.Denominator, rate.Numerator);
        // Measure a block using its timeline endpoints.
        PrecisionTime LengthOf(ClipMove.Span b) => b.Exact is { } exact
            ? Time(exact.End) + -Time(exact.Start) : Length(b.Start, b.End);
        // Read the media offset and playback properties for the selected block.
        PrecisionSource Source(ClipMove.Span b)
        {
            var offset = Time(Native.block_media_in(project, b.Id));
            var speed = Speed(Native.block_speed(project, b.Id));
            bool reversed = Native.block_reversed(project, b.Id) != 0;
            ulong footage = Native.block_footage(project, b.Id);
            if (Native.node_id_is_valid(footage) == 0)
                return new(offset, default, speed, reversed, Generated: true, Still: false);
            bool still = StillSource(footage);
            var duration = still ? default : tracks.Single(t => t.Id == b.Track).Media == TrackMedia.Video
                ? Native.footage_video_stream_length(project, footage, 0) : Native.footage_duration(project, footage);
            return new(offset, still ? default : Time(duration), speed, reversed, false, still);
        }
        // Translate timeline movement into a source displacement for the chosen tool.
        PrecisionTime MovedOffset(PrecisionSource source, long delta, bool slip)
        {
            var amount = Length(0, delta) * source.Speed;
            if (source.Reversed) amount = slip ? -amount : Length(0, delta) + -amount;
            return source.Offset + amount;
        }
        // Reversed clips anchor their start frame at media_in + length, so a
        // tail resize shifts media_in opposite to the length change.
        PrecisionTime TailOffset(PrecisionSource source, long delta) =>
            source.Reversed ? source.Offset + -Length(0, delta) : source.Offset;
        // Project precise media time onto the sequence grid.
        long MediaFrame(PrecisionTime time)
        {
            var frames = time * new PrecisionTime(rate.Numerator, rate.Denominator);
            Require(frames.Numerator % frames.Denominator == 0);
            return checked((long)(frames.Numerator / frames.Denominator));
        }
        // Check the resulting source window against available media.
        void CheckSource(PrecisionSource source, PrecisionTime media, PrecisionTime length)
        {
            Require(length.Numerator > 0 && media.Denominator > 0 && source.Duration.Denominator > 0 &&
                source.Duration.Numerator > 0);
            var first = source.Reversed ? media + length : media;
            var second = first + length * (source.Reversed ? -source.Speed : source.Speed);
            var zero = new PrecisionTime(BigInteger.Zero, BigInteger.One);
            Require((first.CompareTo(second) <= 0 ? first : second).CompareTo(zero) >= 0);
            Require((first.CompareTo(second) >= 0 ? first : second).CompareTo(source.Duration) <= 0);
        }
        // Validate timeline and source bounds together for one proposed block.
        void Check(ClipMove.Span b, long start, long end, PrecisionTime media)
        {
            Require(b.Exact == null && start >= 0 && end > start && end <= long.MaxValue / rate.Denominator);
            var source = Source(b);
            if (source.Generated)
            {
                CheckTitleRange(rate, start, end);
                return;
            }
            if (!source.Still) CheckSource(source, media, Length(start, end));
        }
        var affected = new HashSet<ulong>();
        var mutated = new HashSet<ulong>();
        foreach (var (selection, delta) in groups)
        foreach (var b in selection.Moving)
        {
            var row = spans.Where(s => s.Track == b.Track).OrderBy(s => s.Start).ToArray();
            int index = Array.FindIndex(row, s => s.Id == b.Id);
            Require(index >= 0);
            affected.Add(b.Id);
            Action[] edits;
            if (tool == PrecisionTool.Slip)
            {
                var source = Source(b);
                Require(!source.Generated && !source.Still);
                var media = MovedOffset(source, delta, slip: true);
                CheckSource(source, media, LengthOf(b));
                edits = [() => RunEdit(EditOperation.SlipClip, new() { a = b.Id, new_frame = MediaFrame(media) }, "")];
                Require(mutated.Add(b.Id));
            }
            else if (tool == PrecisionTool.Ripple)
            {
                long end = head ? checked(b.End - delta) : checked(b.End + delta);
                var source = Source(b);
                var media = source.Generated || source.Still ? source.Offset :
                    head ? MovedOffset(source, delta, slip: false) : TailOffset(source, delta);
                Check(b, b.Start, end, media);
                foreach (var after in row.Skip(index + 1))
                {
                    long shift = end - b.End;
                    Require(after.IsClip && after.End + shift <= long.MaxValue / rate.Denominator);
                    affected.Add(after.Id);
                    var following = Source(after);
                    if (following.Generated && !moving.Contains(after.Id))
                        CheckTitleRange(rate, after.Start + shift, after.End + shift);
                }
                var list = new List<Action>
                {
                    () => RunEdit(EditOperation.RippleTrimClip, new() { a = b.Id, new_frame = end }, "")
                };
                // Apply the final head offset after the tail shrink so reversed
                // tail-trim compensation does not shift media_in a second time.
                if (head && !source.Generated && !source.Still)
                    list.Add(() => RunEdit(EditOperation.SlipClip, new() { a = b.Id, new_frame = MediaFrame(media) }, ""));
                edits = [.. list];
                Require(mutated.Add(b.Id));
            }
            else if (tool == PrecisionTool.Roll)
            {
                Require(head ? index > 0 : index + 1 < row.Length);
                var left = head ? row[index - 1] : b;
                var right = head ? b : row[index + 1];
                Require(left.End == right.Start && mutated.Add(left.Id) && mutated.Add(right.Id));
                long cut = checked(left.End + delta);
                Check(left, left.Start, cut, TailOffset(Source(left), delta));
                Check(right, cut, right.End, MovedOffset(Source(right), delta, slip: false));
                affected.Add(left.Id);
                affected.Add(right.Id);
                edits = [() => RunEdit(EditOperation.RollEdit,
                    new() { a = b.Track, b = left.Id, c = right.Id, new_frame = cut }, "")];
            }
            else
            {
                Require(tool == PrecisionTool.Slide);
                long start = checked(b.Start + delta);
                long end = checked(b.End + delta);
                Check(b, start, end, Source(b).Offset);
                if (index > 0)
                {
                    var left = row[index - 1];
                    Require(left.End == b.Start);
                    Check(left, left.Start, start, TailOffset(Source(left), delta));
                    affected.Add(left.Id);
                }
                if (index + 1 < row.Length)
                {
                    var right = row[index + 1];
                    Require(right.Start == b.End);
                    Check(right, end, right.End, MovedOffset(Source(right), delta, slip: false));
                    affected.Add(right.Id);
                }
                edits = [() => RunEdit(EditOperation.SlideClip, new() { a = b.Id, new_frame = start }, "")];
                Require(mutated.Add(b.Id));
            }
            commands.Add((index, edits));
        }
        Require(affected.All(id => LinkedBlocks(id).All(affected.Contains)));
        ActivateSequence(sequence);
        BeginEditGroup(tool.ToString());
        try
        {
            var ordered = tool == PrecisionTool.Ripple
                ? commands.OrderByDescending(c => c.Index).SelectMany(c => c.Edits)
                : commands.SelectMany(c => c.Edits);
            foreach (var edit in ordered) edit();
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
