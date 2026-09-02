namespace GustavosClothes.Engine.Tattoos;

/// <summary>Pure native operations for transparent tattoo overlay generation.</summary>
public static class TattooArtworkComposer
{
    /// <summary>
    /// Copies BGRA artwork and multiplies its alpha by a mesh/zone mask. Pixels outside the mask are
    /// fully transparent, including RGB, so the exported overlay cannot carry the ped skin along.
    /// </summary>
    public static byte[] ClipToMask(byte[] bgra, int width, int height, byte[] mask)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        ArgumentNullException.ThrowIfNull(mask);
        int pixels = checked(width * height);
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (bgra.Length != pixels * 4) throw new ArgumentException("BGRA buffer size does not match the image.", nameof(bgra));
        if (mask.Length != pixels) throw new ArgumentException("Mask size does not match the image.", nameof(mask));

        var result = (byte[])bgra.Clone();
        for (int i = 0; i < pixels; i++)
        {
            int o = i * 4;
            int alpha = result[o + 3] * mask[i] / 255;
            if (alpha == 0)
            {
                result[o] = result[o + 1] = result[o + 2] = result[o + 3] = 0;
            }
            else
            {
                result[o + 3] = (byte)alpha;
            }
        }
        return result;
    }
}
