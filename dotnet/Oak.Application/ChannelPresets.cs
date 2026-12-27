using Quercus;

namespace Oak.Application;

public enum ChannelPreset
{
    Mono,
    Stereo,
    Quad,
    Surround51,
    Surround71,
    LeftSoloDuplicate,
    RightSoloDuplicate,
    MonoDuplicate,
    StereoSwap,
    MonoAverage
}

public static class ChannelPresets
{
    public const int MinimumChannels = 1;
    public const int MaximumChannels = 8;
    public const double MinimumGain = -4;
    public const double MaximumGain = 4;

    // Keep the output order in sync with Quercus surround_to_stereo.
    /// <summary>Assign channel labels in the order expected by the selected speaker layout.</summary>
    public static string[] OutputLabels(int count) => count switch
    {
        1 => ["M"],
        2 => ["L", "R"],
        3 => ["L", "R", "C"],
        4 => ["L", "R", "Ls", "Rs"],
        5 => ["L", "R", "C", "Ls", "Rs"],
        6 => ["L", "R", "C", "LFE", "Ls", "Rs"],
        7 => ["L", "R", "C", "LFE", "Cs", "Ls", "Rs"],
        8 => ["L", "R", "C", "LFE", "Lb", "Rb", "Ls", "Rs"],
        _ => throw new ArgumentOutOfRangeException(nameof(count))
    };

    /// <summary>Construct the input-to-output matrix associated with a named routing preset.</summary>
    public static AudioRouting Create(ChannelPreset preset) => preset switch
    {
        ChannelPreset.Mono => Identity(1, 1),
        ChannelPreset.Stereo => Identity(2, 2),
        ChannelPreset.Quad => Identity(4, 4),
        ChannelPreset.Surround51 => Identity(6, 6),
        ChannelPreset.Surround71 => Identity(8, 8),
        ChannelPreset.LeftSoloDuplicate => new(2, 2, [1, 0, 1, 0], false),
        ChannelPreset.RightSoloDuplicate => new(2, 2, [0, 1, 0, 1], false),
        ChannelPreset.MonoDuplicate => new(1, 2, [1, 1], false),
        ChannelPreset.StereoSwap => new(2, 2, [0, 1, 1, 0], false),
        ChannelPreset.MonoAverage => new(2, 1, [.5, .5], false),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null)
    };

    /// <summary>Start with matching input and output channels connected at unity gain.</summary>
    public static AudioRouting Identity(int inputs, int outputs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(inputs, 64);
        CheckChannels(outputs, nameof(outputs));
        var gains = new double[checked(inputs * outputs)];
        for (int channel = 0; channel < Math.Min(inputs, outputs); channel++)
            gains[channel * inputs + channel] = 1;
        return new(inputs, outputs, gains, false);
    }

    /// <summary>Create a dimensioned routing matrix with no audible connections.</summary>
    public static AudioRouting Mute(int inputs, int outputs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(inputs, 64);
        CheckChannels(outputs, nameof(outputs));
        return new(inputs, outputs, new double[checked(inputs * outputs)], false);
    }

    /// <summary>Preserve the overlapping portion of the old matrix when changing channel counts.</summary>
    public static AudioRouting Resize(AudioRouting current, int inputs, int outputs)
    {
        Validate(current);
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(inputs, 64);
        CheckChannels(outputs, nameof(outputs));
        var next = Identity(inputs, outputs);
        for (int output = 0; output < Math.Min(current.Outputs, outputs); output++)
            for (int input = 0; input < Math.Min(current.Inputs, inputs); input++)
                next.Gains[output * inputs + input] = current.Gains[output * current.Inputs + input];
        return next with { Automatic = current.Automatic };
    }

    /// <summary>Check channel dimensions and gain storage before using the routing matrix.</summary>
    public static void Validate(AudioRouting routing)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(routing.Inputs, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(routing.Inputs, 64);
        CheckChannels(routing.Outputs, nameof(routing.Outputs));
        ArgumentNullException.ThrowIfNull(routing.Gains);
        int expected = checked(routing.Inputs * routing.Outputs);
        if (routing.Gains.Length != expected)
            throw new ArgumentException("The gain matrix does not match the channel counts", nameof(routing));
        if (routing.Gains.Any(gain => !double.IsFinite(gain) || gain is < MinimumGain or > MaximumGain))
            throw new ArgumentException("Gains must be finite values from -4 through 4", nameof(routing));
    }

    /// <summary>Enforce the supported output channel range with the caller’s parameter name.</summary>
    private static void CheckChannels(int count, string name)
    {
        if (count is < MinimumChannels or > MaximumChannels)
            throw new ArgumentOutOfRangeException(name, count, "Channel counts must be from 1 through 8");
    }
}
