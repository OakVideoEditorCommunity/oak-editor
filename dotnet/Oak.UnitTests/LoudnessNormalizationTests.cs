using Xunit;
using Quercus;

namespace Oak.UnitTests;

public sealed class LoudnessNormalizationTests
{

    /// <summary>Distinguish unmeasured and measured normalization state.</summary>
    [Fact]
    public void DefaultsAndMeasurementStates()
    {
        var options = new LoudnessOptions(false);
        Equal(LoudnessScope.Sequence, options.Scope);
        Equal(LoudnessPreset.Streaming, options.Preset);
        Near(-14, options.TargetLufs);
        Near(-1, options.MaxTruePeakDbfs);
        Equal(-1d, options.PeakCeiling);
        Equal(false, options.HasSelectedClip);
        Equal<LoudnessPreset>(new[]
        {
            LoudnessPreset.Streaming,
            LoudnessPreset.Podcast,
            LoudnessPreset.BroadcastEbu,
            LoudnessPreset.BroadcastAtsc,
            LoudnessPreset.Custom
        }, LoudnessOptions.Presets);
        Equal(true, new LoudnessMeasurement(-20, -3.5).IsFinite);
        Equal(false, new LoudnessMeasurement(double.NegativeInfinity, double.NegativeInfinity).IsFinite);
        Equal(false, new LoudnessMeasurement(double.NaN, -1).IsFinite);
        Equal(false, new LoudnessMeasurement(-20, double.PositiveInfinity).IsFinite);
    }

    /// <summary>Check standard loudness targets.</summary>
    [Fact]
    public void StandardPresets()
    {
        var options = new LoudnessOptions(true);
        foreach (var test in new[]
        {
            (Preset: LoudnessPreset.Streaming, Target: -14d, Peak: -1d),
            (Preset: LoudnessPreset.Podcast, Target: -16d, Peak: -1d),
            (Preset: LoudnessPreset.BroadcastEbu, Target: -23d, Peak: -1d),
            (Preset: LoudnessPreset.BroadcastAtsc, Target: -24d, Peak: -2d)
        })
        {
            options.SetTruePeakEnabled(false);
            options.SelectPreset(test.Preset);
            Equal(test.Preset, options.Preset);
            Near(test.Target, options.TargetLufs);
            Near(test.Peak, options.MaxTruePeakDbfs);
            Equal(true, options.TruePeakEnabled);
            Equal(test.Peak, options.PeakCeiling);
        }
        options.SelectPreset(LoudnessPreset.Custom);
        Equal(LoudnessPreset.Custom, options.Preset);
        Near(-24, options.TargetLufs);
        Near(-2, options.MaxTruePeakDbfs);
        Throws<ArgumentOutOfRangeException>(() => options.SelectPreset((LoudnessPreset)99));
    }

    /// <summary>Preserve editable values across preset changes.</summary>
    [Fact]
    public void CustomTransitions()
    {
        var options = new LoudnessOptions(true);
        options.SetTargetLufs(-18.5);
        Equal(LoudnessPreset.Custom, options.Preset);
        Near(-18.5, options.TargetLufs);
        options.SetMaxTruePeakDbfs(-1.4);
        Equal(LoudnessPreset.Custom, options.Preset);
        Near(-1.4, options.PeakCeiling);
        options.SetTruePeakEnabled(false);
        Equal(LoudnessPreset.Custom, options.Preset);
        Equal(null, options.PeakCeiling);
        options.SetTruePeakEnabled(true);
        Near(-1.4, options.PeakCeiling);
        options.SelectPreset(LoudnessPreset.BroadcastEbu);
        Near(-23, options.TargetLufs);
        Near(-1, options.PeakCeiling);
    }

    /// <summary>Check the effective analysis target.</summary>
    [Fact]
    public void ScopeSelection()
    {
        var withoutClip = new LoudnessOptions(false);
        Throws<InvalidOperationException>(() => withoutClip.SelectScope(LoudnessScope.SelectedClip));
        Equal(LoudnessScope.Sequence, withoutClip.Scope);
        Throws<ArgumentOutOfRangeException>(() => withoutClip.SelectScope((LoudnessScope)99));

        var withClip = new LoudnessOptions(true);
        withClip.SelectScope(LoudnessScope.SelectedClip);
        Equal(LoudnessScope.SelectedClip, withClip.Scope);
        withClip.SelectScope(LoudnessScope.Sequence);
        Equal(LoudnessScope.Sequence, withClip.Scope);
    }

    /// <summary>Validate user normalization limits.</summary>
    [Fact]
    public void TargetValidation()
    {
        var options = new LoudnessOptions(true);
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -36.01, -5.99 })
            Throws<ArgumentOutOfRangeException>(() => options.SetTargetLufs(value));
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -6.01, 0.01 })
            Throws<ArgumentOutOfRangeException>(() => options.SetMaxTruePeakDbfs(value));
        Near(-14, options.TargetLufs);
        Near(-1, options.MaxTruePeakDbfs);
        Equal(LoudnessPreset.Streaming, options.Preset);

        options.SetTargetLufs(LoudnessOptions.MinimumTargetLufs);
        options.SetTargetLufs(LoudnessOptions.MaximumTargetLufs);
        options.SetMaxTruePeakDbfs(LoudnessOptions.MinimumTruePeakDbfs);
        options.SetMaxTruePeakDbfs(LoudnessOptions.MaximumTruePeakDbfs);
        LoudnessOptions.ValidateTargets(-14, null);
        LoudnessOptions.ValidateTargets(-23, -1);
        Throws<ArgumentOutOfRangeException>(() => LoudnessOptions.ValidateTargets(-40, -1));
        Throws<ArgumentOutOfRangeException>(() => LoudnessOptions.ValidateTargets(-14, 1));
    }

    /// <summary>Compare scalar normalization state.</summary>
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }

    /// <summary>Compare ordered sets of selected items.</summary>
    private static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException($"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    /// <summary>Allow floating-point tolerance in measured values.</summary>
    private static void Near(double expected, double? actual)
    {
        if (actual is not { } value || Math.Abs(expected - value) > 1e-9)
            throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }

    /// <summary>Require rejection of invalid normalization input.</summary>
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        catch (Exception ex) { throw new InvalidOperationException($"Expected {typeof(T).Name}, got {ex.GetType().Name}", ex); }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
