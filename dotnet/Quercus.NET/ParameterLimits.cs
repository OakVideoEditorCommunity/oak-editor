namespace Quercus;

/// <summary>Editing bounds for built-in controls. Display bounds only guide the
/// slider. Neither bounds nor formatting change values while opening a project.</summary>
public readonly record struct ParameterLimits(double Minimum, double Maximum, double Low, double High)
{
    /// <summary>Apply built-in bounds by effect and input ID without overriding plug-in metadata.</summary>
    public static ParameterLimits? For(string type, string id)
    {
        // OFX identifiers belong to the plug-in even when they happen to match
        // a built-in input. Never impose Oak's units on them.
        if (!type.StartsWith("org.olivevideoeditor.Olive.", StringComparison.Ordinal)) return null;
        // Basic Light declares signed ranges in Quercus. Its contrast is
        // a percentage around zero, unlike Grade's multiplicative controls.
        if (type.EndsWith(".basiclight", StringComparison.Ordinal)) return null;
        if (id == "OCIO_NAMESPACE_grading_primary_pivot") return new(-16, 16, -1, 1);
        var key = id.Replace("OCIO_NAMESPACE_grading_primary_", "ocio_grading_primary_", StringComparison.Ordinal);
        return key switch
        {
            "blackpoint_in" or "black_in" => new(-16, 64, -.25, 1),
            "whitepoint_in" or "white_in" or "min_in" or "max_in" or
                "ocio_grading_primary_clampBlack" or "ocio_grading_primary_clampWhite" => new(-16, 256, -1, 4),
            "gamma_in" or "ocio_grading_primary_gamma" => new(.001, 16, .1, 4),
            "saturation_in" or "ocio_grading_primary_saturation" => new(0, 16, 0, 4),
            "contrast_in" or "ocio_grading_primary_contrast" => new(0, 16, 0, 4),
            "ocio_grading_primary_brightness" or "ocio_grading_primary_offset" => new(-16, 16, -1, 1),
            "ocio_grading_primary_exposure" => new(-32, 32, -8, 8),
            "ocio_grading_primary_pivot" => new(.0001, 16, .001, 1),
            "gain_in" or "wb_gain_in" => new(0, 64, 0, 4),
            "offset_in" when type.EndsWith(".colorcorrect", StringComparison.Ordinal) => new(-16, 16, -1, 1),
            "shadows_amount_in" or "midtones_amount_in" or "highlights_amount_in" => new(0, 16, 0, 4),
            "opacity_in" or "progress_in" or "mix_in" => new(0, 1, 0, 1),
            "volume_in" => new(0, 16, 0, 4),
            "temperature_in" => new(1000, 40000, 2000, 12000),
            "radius_in" or "glow_radius_in" or "outline_width_in" => new(0, 4096, 0, 128),
            "font_size_in" => new(.1, 8192, 1, 240),
            "feather_in" => new(0, 4096, 0, 100),
            "angle_in" or "rot_in" or "directional_degrees_in" => new(-36000, 36000, -360, 360),
            "distance_in" => new(-32768, 32768, -500, 500),
            "amount_in" when type.EndsWith(".sharpen", StringComparison.Ordinal) => new(-4, 16, 0, 4),
            "amount_in" => new(0, 4096, 0, 128),
            "threshold_in" => new(0, 16, 0, 1),
            "horiz_in" or "vert_in" when type.EndsWith(".mosaic", StringComparison.Ordinal) => new(1, 16384, 1, 256),
            "frequency_in" when type.EndsWith(".wave", StringComparison.Ordinal) ||
                type.EndsWith(".ripple", StringComparison.Ordinal) => new(-4096, 4096, 0, 100),
            "intensity_in" => new(-32768, 32768, -500, 500),
            "evolution_in" => new(-36000, 36000, -360, 360),
            "lower_tolerance_in" or "upper_tolerance_in" => new(0, 360, 0, 100),
            "shadows_in" or "highlights_in" when type.EndsWith(".chromakey", StringComparison.Ordinal) => new(0, 400, 0, 100),
            "shadows_in" or "highlights_in" when type.EndsWith(".colordifferencekey", StringComparison.Ordinal) => new(0, 4, 0, 1),
            "caption_duration_in" => new(.01, 3600, .01, 10),
            "scale_in" => new(-1024, 1024, 0, 4),
            "size_in" or "resolution_in" => new(0, 131072, 0, 8192),
            "pos_in" or "position_in" or "anchor_in" or "point0_in" or "point1_in" or "radial_center_in" or
                "top_left_in" or "top_right_in" or "bottom_left_in" or "bottom_right_in" => new(-1048576, 1048576, -4096, 4096),
            "strength_in" => new(0, 16, 0, 1),
            _ => null
        };
    }
}
