namespace GustavosClothes.Engine.Tattoos;

/// <summary>Normalized rectangular band used only to discard known non-tattoo UV islands.</summary>
public readonly record struct TattooUvRegion(float MinX, float MinY, float MaxX, float MaxY)
{
    public bool Contains(float x, float y)
        => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

/// <summary>
/// Stable UV-band rules for the standard freemode ped component atlases. The actual mesh triangles
/// remain authoritative; these bands remove the neighboring clothing/body island that shares the
/// same GTA component atlas (UPPR upper arms vs lower chest, LOWR pants vs lower legs).
/// </summary>
public static class TattooUvZoneRules
{
    // Bands measured from a real mp_m_freemode_01 mesh dump (per-triangle position→UV):
    //  UPPR atlas: arms occupy the upper half (V<0.5), the torso the lower half (V>0.5).
    //  LOWR atlas: the bare leg skin (calves) is the LEFT half (U<0.5); the shorts/pants sit in the
    //  RIGHT half (U>0.5), so a left-half band gives skin and drops the pants. Left/right limbs share
    //  their skin texels, so both arm zones (and both leg zones) resolve to the same band.
    public static TattooUvRegion? For(int component, TattooBodyZone zone)
    {
        return component switch
        {
            3 when zone is TattooBodyZone.LeftArm or TattooBodyZone.RightArm
                => new TattooUvRegion(0f, 0f, 1f, 0.5f),
            3 when zone == TattooBodyZone.Torso
                => new TattooUvRegion(0f, 0.5f, 1f, 1f),
            // Legs: the bare skin and the shorts OVERLAP in the LOWR atlas, so no flat band separates
            // them. Return null → the mask is built from the position-classified leg-skin TRIANGLES
            // instead (see TattooUvMeshExtractor), which drop the pants exactly.
            _ => null,
        };
    }
}
