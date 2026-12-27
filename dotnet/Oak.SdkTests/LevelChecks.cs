using Oak.Application;
using Quercus;

internal static class LevelChecks
{
    /// <summary>Exercise level adjustment through the render path.</summary>
    internal static void Run()
    {
        var levels = new PlaybackLevels();
        float[] pcm = new float[2 * (960 * 2 + 1)];
        pcm[0] = -.5f;
        pcm[1919] = .25f;
        pcm[^1] = 1;
        levels.Append(123, pcm);
        if (levels.Consume(1082) != null || levels.Consume(1083) is not { } first ||
            Math.Abs(first.Left + 6.0206) > .001 || Math.Abs(first.Right + 12.0412) > .001 ||
            levels.Consume(2042) != null || levels.Consume(2043) != StereoPeaks.Silence ||
            levels.Consume(2044) != new StereoPeaks(-200, 0) || levels.Consume(9999) != null)
            throw new Exception("Stereo peak timing or channel layout");
        levels.Append(0, pcm);
        if (levels.Consume(pcm.Length / 2) != new StereoPeaks(-200, 0))
            throw new Exception("Stale peaks after delayed tick");
        Console.WriteLine("PASS: exact stereo peak windows, partial tail, resumed clock and skipped ticks");
    }
}
