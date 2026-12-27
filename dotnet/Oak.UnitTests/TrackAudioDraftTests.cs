using Xunit;
using Oak.Application;
using Quercus;

namespace Oak.UnitTests;

public sealed class TrackAudioDraftTests
{
    private const string Prefix = "org.olivevideoeditor.Olive.";


    /// <summary>Construct the mixer track inventory.</summary>
    private static TimelineTrack[] Tracks() =>
    [
        new(100, TrackMedia.Video, 0, [], false, false, false),
        new(101, TrackMedia.Audio, 0, [], false, false, false),
        new(102, TrackMedia.Audio, 1, [], false, false, false),
        new(103, TrackMedia.Audio, 2, [], true, false, false)
    ];

    /// <summary>Create a fixture track processor.</summary>
    private static AudioEffect Effect(string type, double value = 0, string id = "volume_in", ulong? sidechain = null) =>
        new(type, true, new Dictionary<string, double> { [id] = value }, []) { SidechainTrack = sidechain };

    /// <summary>Prepare an editable effect chain.</summary>
    private static TrackAudioDraft Draft(ulong track, params AudioEffect[] effects) => new(1, track, false, effects, Tracks());

    /// <summary>Find a staged mutation by position.</summary>
    private static T EditAt<T>(IReadOnlyList<TrackAudioEdit> edits, int index) where T : TrackAudioEdit =>
        edits[index] as T ?? throw new Exception($"Edit {index} is {edits[index].GetType().Name}, expected {typeof(T).Name}");

    /// <summary>Compare staged and expected effect state.</summary>
    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message}: expected {expected}, got {actual}");
    }

    /// <summary>Require a draft operation to fail.</summary>
    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception(message);
    }

    /// <summary>Prevent feedback while representing missing sources.</summary>
    [Fact]
    public void SidechainOptionsExcludeSelfAndPreserveMissing()
    {
        var options = TrackAudioDraft.SidechainOptions(Tracks(), 102, null);
        Equal(3, options.Count, "Automatic and two source tracks");
        Equal<ulong?>(null, options[0].Track, "Automatic route");
        Equal<ulong?>(101, options[1].Track, "First source");
        Equal<ulong?>(103, options[2].Track, "Locked tracks remain valid sources");
        if (options.Any(option => option.Track == 102)) throw new Exception("Self-sidechain option was offered");

        var missing = TrackAudioDraft.SidechainOptions(Tracks(), 102, 999);
        Equal(4, missing.Count, "Missing route remains visible");
        Equal<ulong?>(999, missing[^1].Track, "Missing route id");
        Equal(true, missing[^1].Missing, "Missing route marker");

        var staleSelf = TrackAudioDraft.SidechainOptions(Tracks(), 102, 102);
        Equal(true, staleSelf[^1].Missing, "An existing invalid self-route is preserved read-only until changed");
    }

    /// <summary>Keep stable effect positions across multiple track edits.</summary>
    [Fact]
    public void DraftsBuildMultiTrackEditsWithStableIndices()
    {
        var unknown = Effect("org.example.unknown", 42, "mystery");
        var first = Draft(101, Effect(Prefix + "volume", 1), unknown);
        var second = Draft(102, Effect(AudioEffect.Ducking, -25, "threshold_db", 999));
        var locked = new TrackAudioDraft(1, 103, true, [Effect(Prefix + "limiter", -2, "ceiling_db")], Tracks());

        Equal(0, first.BuildEdits().Count, "Initial first draft");
        Equal(0, second.BuildEdits().Count, "Initial stale route is not rewritten");
        Equal(0, locked.BuildEdits().Count, "Initial locked draft");

        second.SetSidechain(0, 101);
        second.Add(Prefix + "eq");
        second.SetValue(1, "low_gain_db", 6);
        first.Remove(0);
        first.SetEnabled(0, false);
        first.Add(AudioEffect.Ducking);
        first.SetSidechain(1, 102);
        locked.Add(Prefix + "pan");
        locked.Remove(0);
        locked.SetEnabled(0, false);

        var a = first.BuildEdits();
        Equal(4, a.Count, "First track edit count");
        Equal(0, EditAt<TrackAudioEdit.Remove>(a, 0).Index, "Removed original index");
        Equal(false, EditAt<TrackAudioEdit.SetEnabled>(a, 1).Enabled, "Unknown effect can be bypassed");
        Equal(AudioEffect.Ducking, EditAt<TrackAudioEdit.Add>(a, 2).Type, "Added Ducking");
        Equal<ulong?>(102, EditAt<TrackAudioEdit.SetSidechain>(a, 3).Track, "Ducking routes to second track");
        Equal(42d, first.Rows[0].Values["mystery"], "Unknown parameters stay in the draft");

        var b = second.BuildEdits();
        Equal(3, b.Count, "Second track edit count");
        Equal<ulong?>(101, EditAt<TrackAudioEdit.SetSidechain>(b, 0).Track, "Stale route replaced");
        Equal(Prefix + "eq", EditAt<TrackAudioEdit.Add>(b, 1).Type, "Added EQ");
        Equal(6d, EditAt<TrackAudioEdit.SetParameter>(b, 2).Value, "EQ low band");
        Equal(1, EditAt<TrackAudioEdit.SetParameter>(b, 2).Index, "Added EQ index");
        Equal(0, locked.BuildEdits().Count, "Locked track emits no edits");

        second.SetSidechain(0, null);
        Equal<ulong?>(null, EditAt<TrackAudioEdit.SetSidechain>(second.BuildEdits(), 0).Track,
            "Automatic route clears the explicit source");
    }

    /// <summary>Preserve opaque legacy settings on unrelated changes.</summary>
    [Fact]
    public void LegacyValuesAndUnknownEffectsRemainUntouched()
    {
        var draft = Draft(101, Effect(Prefix + "volume", 20), Effect("org.example.unknown", 42, "mystery"));
        draft.SetValue(0, "volume_in", 20);
        Equal(0, draft.BuildEdits().Count, "Unchanged out-of-range value");
        draft.SetValue(0, "volume_in", .5);
        draft.SetValue(0, "volume_in", 20);
        Equal(0, draft.BuildEdits().Count, "Reverted legacy value");
        draft.SetEnabled(1, false);
        var edits = draft.BuildEdits();
        Equal(1, edits.Count, "Unknown effect only emits its explicit toggle");
        Equal(1, EditAt<TrackAudioEdit.SetEnabled>(edits, 0).Index, "Unknown effect index");
    }

    /// <summary>Protect locked chains before submission.</summary>
    [Fact]
    public void LockedTracksRejectStagedMutations()
    {
        var draft = new TrackAudioDraft(1, 103, true, [Effect(Prefix + "volume", 1)], Tracks());
        draft.Add(Prefix + "eq");
        draft.Remove(0);
        draft.SetEnabled(0, false);
        draft.SetValue(0, "volume_in", .5);
        draft.SetSidechain(0, 101);
        Equal(1, draft.Rows.Count, "Locked row count");
        Equal(true, draft.Rows[0].Enabled, "Locked enabled state");
        Equal(1d, draft.Rows[0].Values["volume_in"], "Locked parameter");
        Equal(0, draft.BuildEdits().Count, "Locked commit");
    }

    /// <summary>Validate effect inputs and routing together.</summary>
    [Fact]
    public void InvalidParametersAndRoutesAreRejected()
    {
        var draft = Draft(102, Effect(AudioEffect.Ducking, -30, "threshold_db"), Effect(Prefix + "volume", 1));
        Throws<ArgumentException>(() => draft.SetSidechain(0, 102), "Self-route was accepted");
        Throws<ArgumentException>(() => draft.SetSidechain(0, 0), "Zero route was accepted");
        Throws<ArgumentException>(() => draft.SetSidechain(0, 999), "Missing route was accepted");
        Throws<ArgumentException>(() => draft.SetSidechain(0, 100), "Video route was accepted");
        Throws<ArgumentException>(() => draft.SetSidechain(1, 101), "Route on Volume was accepted");
        Throws<ArgumentOutOfRangeException>(() => draft.SetValue(1, "volume_in", double.NaN), "NaN was accepted");
        Throws<ArgumentException>(() => draft.SetValue(1, "missing", 1), "Unknown parameter was accepted");
        Equal(0, draft.BuildEdits().Count, "Rejected edits do not alter the draft");
    }

    /// <summary>Remove from the end to preserve remaining indexes.</summary>
    [Fact]
    public void RemovalsAreEmittedFromHighestToLowestIndex()
    {
        var draft = Draft(101, Effect(Prefix + "volume", 1), Effect(Prefix + "pan", 0, "panning_in"),
            Effect(Prefix + "eq", 0, "low_gain_db"));
        draft.Remove(1);
        draft.Remove(1);
        draft.Add(AudioEffect.Ducking);
        var edits = draft.BuildEdits();
        Equal(2, EditAt<TrackAudioEdit.Remove>(edits, 0).Index, "Highest removal first");
        Equal(1, EditAt<TrackAudioEdit.Remove>(edits, 1).Index, "Next removal");
        Equal(1, EditAt<TrackAudioEdit.Add>(edits, 2).Type == AudioEffect.Ducking ? 1 : 0, "Addition follows removals");
    }
}
