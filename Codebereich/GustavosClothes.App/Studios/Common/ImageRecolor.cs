using ImageMagick;

namespace GustavosAssetEditor.Studios.Common;

// ─────────────────────────────────────────────────────────────────────────────
//  Recolor / tint utilities — recolour a logo or decal to a team palette, swap a
//  specific colour, or trim transparent margins. A constant FiveM need ("make our
//  crest in our red"). Composes with every studio (tint → embroider, tint → layer,
//  batch-tint a folder). Dependency-free (Magick.NET) → harness-testable.
// ─────────────────────────────────────────────────────────────────────────────

public enum TintMode
{
    /// <summary>Flat: every opaque pixel becomes the colour (silhouette recolour).</summary>
    Solid,
    /// <summary>Keeps shading: shadows→dark, mids→colour, highlights→light (black→colour→white ramp).</summary>
    Luminance,
}

public static class ImageRecolor
{
    /// <summary>Recolour the whole artwork to <paramref name="color"/> (alpha preserved).</summary>
    public static MagickImage Tint(MagickImage src, MagickColor color, TintMode mode = TintMode.Luminance)
    {
        int w = (int)src.Width, h = (int)src.Height;
        byte[] px = src.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            if (px[o + 3] == 0) continue;
            if (mode == TintMode.Solid)
            {
                px[o] = color.R; px[o + 1] = color.G; px[o + 2] = color.B;
                continue;
            }
            double lum = (0.299 * px[o] + 0.587 * px[o + 1] + 0.114 * px[o + 2]) / 255.0;
            double r, g, b;
            if (lum < 0.5) { double t = lum * 2.0;            r = color.R * t;                 g = color.G * t;                 b = color.B * t; }
            else           { double t = (lum - 0.5) * 2.0;    r = color.R + (255 - color.R) * t; g = color.G + (255 - color.G) * t; b = color.B + (255 - color.B) * t; }
            px[o] = (byte)Math.Clamp(r, 0, 255); px[o + 1] = (byte)Math.Clamp(g, 0, 255); px[o + 2] = (byte)Math.Clamp(b, 0, 255);
        }
        return FromRgba(px, w, h);
    }

    /// <summary>Swap every pixel within <paramref name="tolerance"/> of <paramref name="from"/> to <paramref name="to"/> (palette swap).</summary>
    public static MagickImage Recolor(MagickImage src, MagickColor from, MagickColor to, double tolerance = 32)
    {
        int w = (int)src.Width, h = (int)src.Height;
        byte[] px = src.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        double tol2 = tolerance * tolerance;
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            if (px[o + 3] == 0) continue;
            double dr = px[o] - from.R, dg = px[o + 1] - from.G, db = px[o + 2] - from.B;
            if (dr * dr + dg * dg + db * db <= tol2)
            {
                px[o] = to.R; px[o + 1] = to.G; px[o + 2] = to.B;
            }
        }
        return FromRgba(px, w, h);
    }

    /// <summary>Trim fully-transparent margins (tight bounds for placement / embroidery).</summary>
    public static MagickImage AutoTrim(MagickImage src)
    {
        var c = (MagickImage)src.Clone();
        try
        {
            c.Trim();
            c.ResetPage();   // clear the virtual-canvas offset Trim leaves behind (CLI: +repage)
        }
        catch (MagickException)
        {
            c.Dispose();
            return (MagickImage)src.Clone();
        }

        // A uniform or fully-transparent image collapses to 1x1 (no real content).
        // Handing that back would give callers a degenerate 1px sprite, so treat a
        // collapse of a larger source as "nothing to trim" and return it unchanged.
        if (c.Width <= 1 && c.Height <= 1 && (src.Width > 1 || src.Height > 1))
        {
            c.Dispose();
            return (MagickImage)src.Clone();
        }
        return c;
    }

    private static MagickImage FromRgba(byte[] rgba, int w, int h)
        => new(rgba, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
}
