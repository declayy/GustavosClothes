using ImageMagick;

namespace GustavosAssetEditor.Studios.Common;

// ─────────────────────────────────────────────────────────────────────────────
//  Shared texture-map utilities: derive Normal / Spec / Height from a diffuse.
//
//  Used across every studio and the base clothing build — GTA shaders want an _n
//  (normal) and _s (spec) beside the diffuse, and most source art ships only a
//  diffuse. This treats the diffuse luminance as a height field and derives the
//  maps from it (the standard "fake normal from albedo"). Dependency-free
//  (Magick.NET only) → harness-testable.
// ─────────────────────────────────────────────────────────────────────────────

public static class TextureMaps
{
    /// <summary>Tangent-space normal map from the diffuse luminance (as a height field).</summary>
    /// <remarks>
    /// Output uses the <b>DirectX (Y-down)</b> normal convention — the green channel encodes
    /// N.y in an image-space (y increases downward) frame, i.e. a downward-brighter height
    /// ramp yields G &lt; 128. This is the convention the RAGE engine (GTA V / FiveM) expects;
    /// do NOT invert the green channel here or bumps will read as dents in game.
    /// </remarks>
    public static MagickImage NormalFromDiffuse(MagickImage diffuse, double strength = 1.0, int blurRadius = 1)
    {
        int w = (int)diffuse.Width, h = (int)diffuse.Height;
        byte[] px = diffuse.GetPixels().ToByteArray(PixelMapping.RGBA)!;

        var lum = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            lum[i] = (0.299f * px[o] + 0.587f * px[o + 1] + 0.114f * px[o + 2]) / 255f;
        }
        if (blurRadius > 0) lum = BoxBlur(lum, w, h, blurRadius);   // tame albedo noise → smoother normals

        float st = (float)(4.0 * Math.Max(0.05, strength));
        var outp = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float dx = (Sample(lum, w, h, x - 1, y) - Sample(lum, w, h, x + 1, y)) * st;
                float dy = (Sample(lum, w, h, x, y - 1) - Sample(lum, w, h, x, y + 1)) * st;
                float nz = 1f;
                float inv = 1f / (float)Math.Sqrt(dx * dx + dy * dy + 1f);
                dx *= inv; dy *= inv; nz *= inv;
                int o = i * 4;
                outp[o]     = (byte)Math.Clamp((dx * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 1] = (byte)Math.Clamp((dy * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 2] = (byte)Math.Clamp((nz * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 3] = 255;
            }
        return FromRgba(outp, w, h);
    }

    /// <summary>Grayscale spec/gloss map from the diffuse: brighter, higher-contrast pixels reflect more.</summary>
    public static MagickImage SpecFromDiffuse(MagickImage diffuse, double intensity = 1.0, double contrast = 1.4,
                                              double floor = 0.25)
    {
        int w = (int)diffuse.Width, h = (int)diffuse.Height;
        byte[] px = diffuse.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        var outp = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            double lum = (0.299 * px[o] + 0.587 * px[o + 1] + 0.114 * px[o + 2]) / 255.0;
            double s = Math.Clamp((lum - floor) * contrast, 0, 1) * intensity;
            byte v = (byte)Math.Clamp(s * 255.0, 0, 255);
            outp[o] = outp[o + 1] = outp[o + 2] = v;
            outp[o + 3] = 255;
        }
        return FromRgba(outp, w, h);
    }

    /// <summary>Grayscale height map (diffuse luminance).</summary>
    public static MagickImage HeightFromDiffuse(MagickImage diffuse)
    {
        int w = (int)diffuse.Width, h = (int)diffuse.Height;
        byte[] px = diffuse.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        var outp = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            byte v = (byte)Math.Clamp(0.299 * px[o] + 0.587 * px[o + 1] + 0.114 * px[o + 2], 0, 255);
            outp[o] = outp[o + 1] = outp[o + 2] = v;
            outp[o + 3] = 255;
        }
        return FromRgba(outp, w, h);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────
    private static MagickImage FromRgba(byte[] rgba, int w, int h)
        => new(rgba, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));

    private static float Sample(float[] a, int w, int h, int x, int y)
    {
        if (x < 0) x = 0; else if (x >= w) x = w - 1;
        if (y < 0) y = 0; else if (y >= h) y = h - 1;
        return a[y * w + x];
    }

    private static float[] BoxBlur(float[] a, int W, int H, int r)
    {
        if (r < 1) return (float[])a.Clone();
        int win = 2 * r + 1;
        var tmp = new float[W * H];
        var outp = new float[W * H];
        for (int y = 0; y < H; y++)
        {
            double sum = 0;
            for (int k = -r; k <= r; k++) sum += a[y * W + Math.Clamp(k, 0, W - 1)];
            for (int x = 0; x < W; x++)
            {
                tmp[y * W + x] = (float)(sum / win);
                sum += a[y * W + Math.Clamp(x + r + 1, 0, W - 1)] - a[y * W + Math.Clamp(x - r, 0, W - 1)];
            }
        }
        for (int x = 0; x < W; x++)
        {
            double sum = 0;
            for (int k = -r; k <= r; k++) sum += tmp[Math.Clamp(k, 0, H - 1) * W + x];
            for (int y = 0; y < H; y++)
            {
                outp[y * W + x] = (float)(sum / win);
                sum += tmp[Math.Clamp(y + r + 1, 0, H - 1) * W + x] - tmp[Math.Clamp(y - r, 0, H - 1) * W + x];
            }
        }
        return outp;
    }
}
