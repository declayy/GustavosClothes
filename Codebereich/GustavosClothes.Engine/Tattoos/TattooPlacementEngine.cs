namespace GustavosClothes.Engine.Tattoos;

/// <summary>Gameplay tattoo zones understood by GTA/FiveM's ped decoration system.</summary>
public enum TattooBodyZone
{
    Torso,
    LeftArm,
    RightArm,
    LeftLeg,
    RightLeg,
    Head,
}

/// <summary>Describes whether a zone uses an independent or linked UV projection.</summary>
public enum TattooMirrorMode
{
    None,
    SharedArms,
}

/// <summary>Normalized GTA decoration placement. U/V are intentionally allowed outside 0..1.</summary>
public readonly record struct TattooPlacement(
    double U,
    double V,
    double ScaleX,
    double ScaleY,
    double RotationDegrees);

/// <summary>
/// One source of truth for body-zone semantics. It deliberately contains no WPF, renderer or
/// CodeWalker types, so the same rules can be used by the editor, live preview and native builder.
/// </summary>
public sealed record TattooPlacementProfile(
    TattooBodyZone BodyZone,
    string GtaZone,
    string Facing,
    string UpdateGroup,
    int PreviewComponent,
    string SharedUvGroup,
    TattooMirrorMode MirrorMode,
    TattooPlacement Placement);

public static class TattooPlacementEngine
{
    private const string UpprBody = "UPPR_BODY_UV";
    private const string UpprArms = "UPPR_SHARED_ARM_UV";

    public static TattooPlacementProfile Resolve(TattooBodyZone zone) => zone switch
    {
        TattooBodyZone.LeftArm => new(zone, "ZONE_LEFT_ARM", "TATTOO_LEFT", "ARM_LEFT_LOWER_SLEEVE", 3,
            UpprArms, TattooMirrorMode.SharedArms, new(0.720, 0.670, 0.280, 0.350, 0)),
        TattooBodyZone.RightArm => new(zone, "ZONE_RIGHT_ARM", "TATTOO_RIGHT", "ARM_RIGHT_LOWER_SLEEVE", 3,
            UpprArms, TattooMirrorMode.SharedArms, new(0.720, 0.670, 0.280, 0.350, 0)),
        TattooBodyZone.LeftLeg => new(zone, "ZONE_LEFT_LEG", "TATTOO_LEFT", "LEG_LEFT", 4,
            "LOWR_LEFT_LEG_UV", TattooMirrorMode.None, new(0.280, 0.680, 0.220, 0.320, 0)),
        TattooBodyZone.RightLeg => new(zone, "ZONE_RIGHT_LEG", "TATTOO_RIGHT", "LEG_RIGHT", 4,
            "LOWR_RIGHT_LEG_UV", TattooMirrorMode.None, new(0.720, 0.680, 0.220, 0.320, 0)),
        TattooBodyZone.Head => new(zone, "ZONE_HEAD", "TATTOO_FRONT", "Face", 0,
            "HEAD_UV", TattooMirrorMode.None, new(0.500, 0.550, 0.220, 0.220, 0)),
        _ => new(TattooBodyZone.Torso, "ZONE_TORSO", "TATTOO_FRONT", "TORSO", 3,
            UpprBody, TattooMirrorMode.None, new(0.500, 0.600, 0.280, 0.280, 0)),
    };

    /// <summary>
    /// Returns the placement(s) used by the local 3D preview. A shared arm UV is rendered once on
    /// each mirrored island; this is why the editor no longer needs guessed torso/arm rectangles.
    /// </summary>
    public static IReadOnlyList<TattooPlacement> GetPreviewPlacements(TattooPlacement placement, TattooMirrorMode mirrorMode)
    {
        var p = Normalize(placement);
        if (mirrorMode != TattooMirrorMode.SharedArms)
            return new[] { p };

        var mirrored = p with
        {
            U = 1.0 - p.U,
            RotationDegrees = -p.RotationDegrees,
        };
        return new[] { p, mirrored };
    }

    /// <summary>
    /// Sanitizes values at the boundary before they reach XML or a renderer. U/V may legitimately
    /// be negative or greater than one in GTA overlay data, so they are not normalized to 0..1.
    /// </summary>
    public static TattooPlacement Normalize(TattooPlacement value)
    {
        double u = FiniteOr(value.U, 0.5);
        double v = FiniteOr(value.V, 0.5);
        double sx = Math.Clamp(Math.Abs(FiniteOr(value.ScaleX, 0.1)), 0.001, 10);
        double sy = Math.Clamp(Math.Abs(FiniteOr(value.ScaleY, 0.1)), 0.001, 10);
        double rotation = FiniteOr(value.RotationDegrees, 0);
        rotation %= 360;
        if (rotation > 180) rotation -= 360;
        if (rotation < -180) rotation += 360;
        return new(u, v, sx, sy, rotation);
    }

    private static double FiniteOr(double value, double fallback) => double.IsFinite(value) ? value : fallback;
}
