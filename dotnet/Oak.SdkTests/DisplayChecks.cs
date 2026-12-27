using Quercus;

internal static class DisplayChecks
{
    // Adobe RGB has a wider gamut than sRGB. An sRGB red patch should
    // land below full device red, and neutral gray must remain neutral.
    /// <summary>Exercise display color handling with the supplied profile.</summary>
    internal static void Run(string adobe)
    {
        EditorSession.ResetColorConfig();
        using var profile = DisplayProfile.Open(adobe);
        int[] pixels = [unchecked((int)0xffff0000), 0x55808080, 0x11ffffff, 0x22000000];
        profile.Apply([]);
        profile.Apply(pixels);
        Console.WriteLine(string.Join(" ", pixels.Select(x => x.ToString("X8"))));
        int gray = pixels[1] & 255;
        if (((pixels[0] >> 16) & 255) is < 210 or > 225 || (pixels[0] & 65535) > 0x0606 ||
            pixels[1] >>> 24 != 0x55 || gray is < 120 or > 134 ||
            Math.Abs((pixels[1] >> 8 & 255) - gray) > 2 || Math.Abs((pixels[1] >> 16 & 255) - gray) > 2 ||
            pixels[2] != 0x11ffffff || pixels[3] != 0x22000000)
            throw new Exception("Unexpected Adobe RGB transform");
        profile.Dispose();
        try { profile.Apply(pixels); throw new Exception("Used released transform"); }
        catch (ObjectDisposedException) { }
        try { using var missing = DisplayProfile.Open("missing.icc"); throw new Exception("Relative profile"); }
        catch (ArgumentException) { }
        try { using var invalid = DisplayProfile.Open(Environment.ProcessPath!); throw new Exception("Invalid profile"); }
        catch (InvalidDataException) { }
        Console.WriteLine("ICC_DISPLAY_OK");
    }
}
