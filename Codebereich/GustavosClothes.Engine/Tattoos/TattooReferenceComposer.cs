namespace GustavosClothes.Engine.Tattoos;

/// <summary>Native composition helpers for the non-exported tattoo UV reference.</summary>
public static class TattooReferenceComposer
{
    /// <summary>
    /// Keeps the selected UV footprint visible and makes every other reference pixel transparent.
    /// The result is for the editor canvas only; tattoo artwork must use
    /// <see cref="TattooArtworkComposer.ClipToMask"/> when it is exported.
    /// </summary>
    public static byte[] ApplyMask(byte[] bgra, int width, int height, byte[] mask)
        => TattooArtworkComposer.ClipToMask(bgra, width, height, mask);
}
