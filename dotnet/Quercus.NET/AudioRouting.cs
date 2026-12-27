namespace Quercus;

/// <summary>Per-source linear coefficients indexed by output row, then input.
/// Automatic uses the decoder's usual layout conversion.</summary>
public sealed record AudioRouting(int Inputs, int Outputs, double[] Gains, bool Automatic);

public sealed unsafe partial class EditorSession
{
    /// <summary>Read a source’s input-to-output channel mapping.</summary>
    public AudioRouting AudioRouting(ulong source)
    {
        CheckAccess();
        int inputs;
        float* matrix = stackalloc float[64 * 8];
        int rows = Native.footage_audio_routing(project, source, &inputs, matrix, 64 * 8);
        if (inputs is < 1 or > 64 || rows is < 0 or > 8)
            throw new InvalidOperationException("No usable audio stream");
        int outputs = rows == 0 ? Math.Min(inputs, 8) : rows;
        var gains = new double[inputs * outputs];
        if (rows == 0)
            for (int i = 0; i < outputs; ++i) gains[i * inputs + i] = 1;
        else
            for (int i = 0; i < gains.Length; ++i) gains[i] = matrix[i];
        return new(inputs, outputs, gains, rows == 0);
    }

    /// <summary>Apply a routing matrix to the selected source.</summary>
    public void SetAudioRouting(ulong source, AudioRouting routing)
    {
        if (AudioRouting(source).Inputs != routing.Inputs || routing.Outputs is < 1 or > 8 ||
            routing.Gains.Length != routing.Inputs * routing.Outputs ||
            routing.Gains.Any(g => !double.IsFinite(g) || Math.Abs(g) > 4))
            throw new ArgumentException("Invalid audio routing");
        fixed (double* values = routing.Gains)
            RunEdit(EditOperation.SetAudioRouting, new() { a = source, values = (nint)values,
                values_len = routing.Automatic ? 0 : (nuint)routing.Gains.Length }, "");
    }
}
