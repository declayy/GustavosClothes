using ImageMagick;

namespace GustavosAssetEditor.Studios.Embroidery;

// ─────────────────────────────────────────────────────────────────────────────
//  Embroidery / Strickoptik generator.
//
//  Turns flat artwork into a stitched-patch material: it detects the dominant
//  "thread" colours, raises each colour region into a domed patch, lays a
//  directional stitch ripple over it, and derives the maps a GTA clothing shader
//  needs — Diffuse (thread-shaded), Normal (tangent space), Spec and a raw Height.
//
//  Dependency-free on purpose (only ImageMagick / Magick.NET): it compiles into
//  the app AND can be exercised by a standalone harness, exactly like the import
//  pipeline. No WPF, no GC types.
// ─────────────────────────────────────────────────────────────────────────────

public enum StitchOrientation { Auto, Horizontal, Vertical, Diagonal, Circular }

public enum StitchStyle { Satin, Fill, Knit, Chain }

/// <summary>One detected/authored thread — mirrors the per-colour controls in the studio UI.</summary>
public sealed class ThreadSpec
{
    public MagickColor Color { get; set; } = MagickColors.Black;
    public double Roughness { get; set; } = 1.0;      // 0 = glossy silk, 1 = matte cotton
    public double Metallic  { get; set; } = 0.0;      // metallic-thread sheen
    public double HeightPos { get; set; } = 0.5;      // how proud this thread sits (0 flat … 1 raised)
    public StitchOrientation Orientation { get; set; } = StitchOrientation.Auto;
}

public sealed class EmbroideryOptions
{
    public int ThreadCount { get; set; } = 2;         // colours to detect when none are supplied
    public double Scale { get; set; } = 3.5;          // stitch density (higher = finer, denser stitches)
    public StitchStyle Style { get; set; } = StitchStyle.Satin;
    public double ReliefStrength { get; set; } = 1.0; // global height multiplier
    public double NormalStrength { get; set; } = 1.0; // slope exaggeration for the normal map
    public int MaxWorkingSize { get; set; } = 2048;   // heavy per-pixel passes are capped here for speed
    public int OutputSize { get; set; } = 0;          // final map size (longest side); 0 = keep working size
    public double AlphaThreshold { get; set; } = 0.35; // below this the pixel is "background", not stitched
    public bool AutoRemoveBackground { get; set; } = true;  // strip a solid (non-alpha) background box
    public double BackgroundTolerance { get; set; } = 32;   // colour distance that still counts as background

    // Satin border — the raised stitched rim that wraps a real patch (the white edge on a classic
    // embroidered patch). Off makes a "printed"-looking fill; on makes it read as a proper patch.
    public bool BorderEnabled { get; set; } = true;
    public double BorderWidth { get; set; } = 0;      // px; 0 = auto from stitch scale
    public MagickColor? BorderColor { get; set; }     // null = auto (brightest detected thread)

    /// <summary>Shallow copy — presets are shared singletons, so a run must not mutate the original.</summary>
    public EmbroideryOptions Clone() => (EmbroideryOptions)MemberwiseClone();
}

public sealed class EmbroideryResult : IDisposable
{
    public required MagickImage Diffuse { get; init; }
    public required MagickImage Normal  { get; init; }
    public required MagickImage Spec    { get; init; }
    public required MagickImage Height  { get; init; }
    public required IReadOnlyList<ThreadSpec> Threads { get; init; }
    public int Width { get; init; }
    /// <summary>Pixel height of the output maps (named to avoid clashing with the <see cref="Height"/> map image).</summary>
    public int OutputHeight { get; init; }
    /// <summary>Stitched (non-background) pixel count — 0 means nothing was detected as a patch.</summary>
    public long StitchedPixels { get; init; }

    public void Dispose()
    {
        Diffuse.Dispose(); Normal.Dispose(); Spec.Dispose(); Height.Dispose();
    }
}

public static class EmbroideryGenerator
{
    /// <summary>Detect the N dominant opaque colours in the artwork (the "threads").</summary>
    public static List<ThreadSpec> DetectThreads(MagickImage source, int count)
    {
        count = Math.Clamp(count, 1, 16);
        using var q = (MagickImage)source.Clone();
        // Quantise to a small palette, then read the histogram to rank by coverage.
        q.Quantize(new QuantizeSettings { Colors = (uint)Math.Min(64, count * 6), DitherMethod = DitherMethod.No });
        var hist = q.Histogram();

        var ranked = hist
            .Where(kv => kv.Key.A > 32)                       // skip (near-)transparent background
            .OrderByDescending(kv => kv.Value)
            .Select(kv => new MagickColor(kv.Key.R, kv.Key.G, kv.Key.B, kv.Key.A))
            .ToList();

        // Merge near-duplicate colours so we don't spend two "threads" on almost the same shade.
        var picked = new List<MagickColor>();
        foreach (var c in ranked)
        {
            if (picked.Count >= count) break;
            if (picked.All(p => ColorDist(p, c) > 40)) picked.Add(c);
        }
        if (picked.Count == 0 && ranked.Count > 0) picked.Add(ranked[0]);

        return picked.Select(c => new ThreadSpec { Color = c }).ToList();
    }

    public static EmbroideryResult Generate(MagickImage sourceIn, EmbroideryOptions opt, List<ThreadSpec>? threads = null)
    {
        ArgumentNullException.ThrowIfNull(sourceIn);
        using var source = (MagickImage)sourceIn.Clone();
        source.Alpha(AlphaOption.Set);

        // Work at the OUTPUT resolution so stitch DENSITY depends only on Scale + OutputSize, not on
        // the source's pixel size (otherwise the same Scale gave different-looking stitches for a 600px
        // vs a 3000px source). Capped by MaxWorkingSize for performance (the per-pixel passes are O(w·h)).
        int w = (int)source.Width, h = (int)source.Height;
        int longest = Math.Max(w, h);
        int target = opt.OutputSize > 0 ? opt.OutputSize : longest;
        if (opt.MaxWorkingSize > 0) target = Math.Min(target, opt.MaxWorkingSize);
        if (target != longest && target > 0)
        {
            double s = (double)target / longest;
            w = Math.Max(1, (int)Math.Round(w * s));
            h = Math.Max(1, (int)Math.Round(h * s));
            source.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
        }

        // Pull the source pixels as a flat RGBA byte buffer (Q8 build → 1 byte/channel).
        byte[] rgba = source.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        int n = w * h;

        // Real-world art often has a SOLID background (a white/grey box) instead of alpha — without
        // this the whole square would be "stitched". Flood-fill the background in from the border by
        // colour, so only edge-connected background is removed (interior same-colour areas survive).
        if (opt.AutoRemoveBackground && !HasMeaningfulAlpha(rgba, n))
        {
            RemoveBackgroundByFlood(rgba, w, h, opt.BackgroundTolerance);
            source.ReadPixels(rgba, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
        }

        threads ??= DetectThreads(source, opt.ThreadCount);
        if (threads.Count == 0) threads = new List<ThreadSpec> { new() { Color = MagickColors.Gray } };

        // ── 1. patch mask + per-pixel thread assignment ─────────────────────────
        var mask   = new bool[n];
        var thread = new byte[n];
        byte aCut  = (byte)Math.Clamp(opt.AlphaThreshold * 255.0, 0, 255);
        for (int i = 0; i < n; i++)
        {
            byte a = rgba[i * 4 + 3];
            if (a < aCut) { mask[i] = false; continue; }
            mask[i] = true;
            thread[i] = (byte)NearestThread(threads, rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
        }

        // ── 2. distance transform → domed patch relief ──────────────────────────
        float[] dist = ChamferDistance(mask, w, h);
        float maxD = 0f; for (int i = 0; i < n; i++) if (dist[i] > maxD) maxD = dist[i];
        if (maxD <= 0f) maxD = 1f;
        // Roll-off distance: patches "peak" a few stitch-widths in, then stay flat, so big fills
        // don't become a giant dome. Tied to stitch size.
        float peak = Math.Min(maxD, Math.Max(6f, (float)(28.0 / Math.Max(0.5, opt.Scale)) * 2.4f));

        // Centroid (for circular stitch orientation).
        double cx = 0, cy = 0; long mc = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (mask[y * w + x]) { cx += x; cy += y; mc++; }
        if (mc > 0) { cx /= mc; cy /= mc; }

        // ── 3. height field: dome + directional stitch ripple ───────────────────
        double periodPx = Math.Clamp(28.0 / Math.Max(0.5, opt.Scale), 3.0, 64.0);
        double freq = 2.0 * Math.PI / periodPx;
        var height = new float[n];
        long stitched = 0;

        // Satin border band: everything within `borderPx` of the patch edge (cheap via the distance
        // transform we already have). Its stitches run ACROSS the rim → phase varies with distance,
        // giving concentric bands that read as a wrapped satin edge.
        double borderPx = opt.BorderEnabled
            ? (opt.BorderWidth > 0 ? opt.BorderWidth : Math.Clamp(periodPx * 2.6, 6.0, 40.0))
            : 0.0;
        double borderFreq = 2.0 * Math.PI / Math.Clamp(periodPx * 0.7, 2.5, 40.0);
        var isBorder = new bool[n];
        MagickColor borderCol = opt.BorderColor ?? threads
            .OrderByDescending(t => 0.299 * t.Color.R + 0.587 * t.Color.G + 0.114 * t.Color.B)
            .First().Color;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!mask[i]) { height[i] = 0f; continue; }
                stitched++;

                if (borderPx > 0 && dist[i] <= borderPx)
                {
                    isBorder[i] = true;
                    double bd = Clamp01(dist[i] / borderPx);          // 0 at edge → 1 at inner seam
                    double ridge = Math.Sin(Math.PI * bd);           // proud in the middle of the rim
                    double rip = 0.5 * (1.0 + Math.Sin(dist[i] * borderFreq));
                    height[i] = (float)Clamp01((0.70 + 0.28 * ridge + 0.12 * rip) * opt.ReliefStrength);
                    continue;
                }

                var t = threads[thread[i]];
                // Domed base: rise to `peak`, then plateau. sqrt shapes a rounded (not conical) bulge.
                float dn = Math.Min(1f, dist[i] / peak);
                double dome = Math.Sqrt(dn);

                // Stitch ripple — phase depends on the thread's chosen orientation. Auto = CONTOUR fill:
                // the phase advances with distance-to-edge, so the stitch lines echo the silhouette
                // inward (how a real satin/echo fill is actually stitched) instead of a rigid diagonal.
                double phase = t.Orientation == StitchOrientation.Auto
                    ? dist[i] * freq
                    : StitchPhase(t.Orientation, opt.Style, x, y, cx, cy, freq);
                double ripple = 0.5 * (1.0 + Math.Sin(phase));
                if (opt.Style == StitchStyle.Knit)   ripple = KnitProfile(phase);
                if (opt.Style == StitchStyle.Chain)  ripple = ChainProfile(phase);

                double baseBulge = dome * (0.55 + 0.45 * Clamp01(t.HeightPos));
                double h01 = baseBulge + ripple * 0.34 * (0.6 + 0.8 * Clamp01(t.HeightPos));
                height[i] = (float)Clamp01(h01 * opt.ReliefStrength);
            }
        }

        // ── 4. derive maps ──────────────────────────────────────────────────────
        var normal = HeightToNormal(height, mask, w, h, opt.NormalStrength);
        var diffuse = ComposeDiffuse(rgba, mask, thread, threads, height, isBorder, borderCol, w, h);
        var spec    = ComposeSpec(mask, thread, threads, height, isBorder, w, h);

        var diffImg = FromRgba(diffuse, w, h);
        var normImg = FromRgba(normal,  w, h);
        var specImg = FromRgba(spec,    w, h);
        var htImg   = FromHeight(height, mask, w, h);

        int outW = w, outH = h;
        if (opt.OutputSize > 0 && opt.OutputSize != Math.Max(w, h))
        {
            double s = (double)opt.OutputSize / Math.Max(w, h);
            outW = Math.Max(1, (int)Math.Round(w * s));
            outH = Math.Max(1, (int)Math.Round(h * s));
            var geo = new MagickGeometry((uint)outW, (uint)outH) { IgnoreAspectRatio = true };
            foreach (var im in new[] { diffImg, normImg, specImg, htImg }) im.Resize(geo);
            RenormalizeNormal(normImg);   // interpolation shortens the vectors → renormalise to keep it a valid normal map
        }

        return new EmbroideryResult
        {
            Diffuse = diffImg, Normal = normImg, Spec = specImg, Height = htImg,
            Threads = threads, Width = outW, OutputHeight = outH, StitchedPixels = stitched,
        };
    }

    // After a resize the normal map's RGB no longer encodes a unit vector — put each pixel back on
    // the unit sphere so shading/relief stays correct at the output resolution.
    private static void RenormalizeNormal(MagickImage img)
    {
        int w = (int)img.Width, h = (int)img.Height;
        byte[] p = img.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            if (p[o + 3] == 0) continue;
            double nx = p[o] / 127.5 - 1.0, ny = p[o + 1] / 127.5 - 1.0, nz = p[o + 2] / 127.5 - 1.0;
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len < 1e-6) { nx = 0; ny = 0; nz = 1; len = 1; }
            nx /= len; ny /= len; nz /= len;
            p[o]     = (byte)Math.Clamp((nx * 0.5 + 0.5) * 255.0, 0, 255);
            p[o + 1] = (byte)Math.Clamp((ny * 0.5 + 0.5) * 255.0, 0, 255);
            p[o + 2] = (byte)Math.Clamp((nz * 0.5 + 0.5) * 255.0, 0, 255);
        }
        img.ReadPixels(p, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
    }

    /// <summary>
    /// Realistic "on garment" preview: lights the embroidery from its normal+relief, lays it on a
    /// procedurally woven fabric of <paramref name="fabric"/>, and drops a soft shadow under the patch
    /// so it reads as physically sitting on the cloth. This is the sell-the-feature view (FCs
    /// "On Garment"). Pure post-process over the generated maps — no renderer needed.
    /// </summary>
    public static MagickImage CompositeOnFabric(EmbroideryResult res, MagickColor fabric,
                                                double lightAngleDeg = 135, double dropShadow = 0.40)
    {
        int w = res.Width, h = res.OutputHeight, n = w * h;
        byte[] dif = res.Diffuse.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        byte[] nrm = res.Normal.GetPixels().ToByteArray(PixelMapping.RGBA)!;

        var stitched = new bool[n];
        for (int i = 0; i < n; i++) stitched[i] = dif[i * 4 + 3] > 8;

        // Distance from each fabric pixel to the nearest stitched pixel → soft contact shadow.
        var inv = new bool[n];
        for (int i = 0; i < n; i++) inv[i] = !stitched[i];
        float[] distBg = ChamferDistance(inv, w, h);
        double shadowR = Math.Max(4.0, Math.Min(w, h) * 0.012);

        double a = lightAngleDeg * Math.PI / 180.0;
        double lx = Math.Cos(a), ly = Math.Sin(a), lz = 0.7;
        double ll = Math.Sqrt(lx * lx + ly * ly + lz * lz); lx /= ll; ly /= ll; lz /= ll;

        var outp = new byte[n * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, o = i * 4;
                if (!stitched[i])
                {
                    // Woven fabric: coarse over/under weave + fine fibre grain.
                    double weave = 0.88 + 0.08 * (Math.Sin(x * 0.9) * Math.Sin(y * 0.9))
                                        + 0.04 * 0.5 * (Math.Sin(x * 3.1) + Math.Sin(y * 3.1));
                    double sh = 1.0;
                    if (distBg[i] < shadowR) sh = 1.0 - dropShadow * (1.0 - distBg[i] / shadowR);
                    outp[o]     = (byte)Math.Clamp(fabric.R * weave * sh, 0, 255);
                    outp[o + 1] = (byte)Math.Clamp(fabric.G * weave * sh, 0, 255);
                    outp[o + 2] = (byte)Math.Clamp(fabric.B * weave * sh, 0, 255);
                    outp[o + 3] = 255;
                    continue;
                }
                // Light the floss from its normal.
                double nx = nrm[o]     / 127.5 - 1.0;
                double ny = nrm[o + 1] / 127.5 - 1.0;
                double nz = nrm[o + 2] / 127.5 - 1.0;
                double lambert = Math.Max(0.0, nx * lx + ny * ly + nz * lz);
                double shade = 0.55 + 0.62 * lambert;
                double spec = Math.Pow(lambert, 9.0) * 0.35;
                outp[o]     = (byte)Math.Clamp(dif[o]     * shade + spec * 255, 0, 255);
                outp[o + 1] = (byte)Math.Clamp(dif[o + 1] * shade + spec * 255, 0, 255);
                outp[o + 2] = (byte)Math.Clamp(dif[o + 2] * shade + spec * 255, 0, 255);
                outp[o + 3] = 255;
            }
        }
        return FromRgba(outp, w, h);
    }

    // ── stitch orientation → scalar phase ──────────────────────────────────────
    private static double StitchPhase(StitchOrientation o, StitchStyle style, int x, int y, double cx, double cy, double freq)
    {
        // Auto currently maps to a diagonal satin lay — a sensible default that reads as hand-stitched.
        switch (o)
        {
            case StitchOrientation.Horizontal: return y * freq;
            case StitchOrientation.Vertical:   return x * freq;
            case StitchOrientation.Circular:   return Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) * freq;
            case StitchOrientation.Diagonal:   return (x + y) * 0.70710678 * freq;
            default:                           return (x - y) * 0.70710678 * freq; // Auto
        }
    }

    private static double KnitProfile(double phase)
    {
        // Interlocking "V" knit: a rectified, offset wave reads as looped yarn.
        double s = Math.Sin(phase), c = Math.Cos(phase * 0.5);
        return Clamp01(0.5 + 0.5 * (0.6 * Math.Abs(s) + 0.4 * c));
    }

    private static double ChainProfile(double phase)
    {
        // Chain stitch: rounded links — sharpen the sine crest.
        double s = 0.5 * (1.0 + Math.Sin(phase));
        return Math.Pow(s, 0.6);
    }

    // ── two-pass chamfer distance transform (distance to nearest background) ─────
    private static float[] ChamferDistance(bool[] mask, int w, int h)
    {
        const float INF = 1e9f;
        var d = new float[w * h];
        for (int i = 0; i < d.Length; i++) d[i] = mask[i] ? INF : 0f;
        const float a = 1.0f, b = 1.41421356f;   // orthogonal / diagonal step costs

        // forward
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (d[i] == 0f) continue;
                float m = d[i];
                if (x > 0)               m = Math.Min(m, d[i - 1] + a);
                if (y > 0)               m = Math.Min(m, d[i - w] + a);
                if (x > 0 && y > 0)      m = Math.Min(m, d[i - w - 1] + b);
                if (x < w - 1 && y > 0)  m = Math.Min(m, d[i - w + 1] + b);
                d[i] = m;
            }
        // backward
        for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = y * w + x;
                if (d[i] == 0f) continue;
                float m = d[i];
                if (x < w - 1)               m = Math.Min(m, d[i + 1] + a);
                if (y < h - 1)               m = Math.Min(m, d[i + w] + a);
                if (x < w - 1 && y < h - 1)  m = Math.Min(m, d[i + w + 1] + b);
                if (x > 0 && y < h - 1)      m = Math.Min(m, d[i + w - 1] + b);
                d[i] = m;
            }
        return d;
    }

    // ── height → tangent-space normal (Sobel) ──────────────────────────────────
    private static byte[] HeightToNormal(float[] hgt, bool[] mask, int w, int h, double strength)
    {
        var outp = new byte[w * h * 4];
        float st = (float)(4.0 * Math.Max(0.05, strength));
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float hl = H(hgt, w, h, x - 1, y), hr = H(hgt, w, h, x + 1, y);
                float hu = H(hgt, w, h, x, y - 1), hd = H(hgt, w, h, x, y + 1);
                float dx = (hl - hr) * st;
                float dy = (hu - hd) * st;
                float nz = 1f;
                float inv = 1f / (float)Math.Sqrt(dx * dx + dy * dy + nz * nz);
                dx *= inv; dy *= inv; nz *= inv;
                int o = i * 4;
                outp[o]     = (byte)Math.Clamp((dx * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 1] = (byte)Math.Clamp((dy * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 2] = (byte)Math.Clamp((nz * 0.5f + 0.5f) * 255f, 0, 255);
                outp[o + 3] = mask[i] ? (byte)255 : (byte)0;
            }
        }
        return outp;
    }

    private static float H(float[] hgt, int w, int h, int x, int y)
    {
        if (x < 0) x = 0; else if (x >= w) x = w - 1;
        if (y < 0) y = 0; else if (y >= h) y = h - 1;
        return hgt[y * w + x];
    }

    // ── diffuse: thread colour, shaded by the stitch relief for depth ───────────
    private static byte[] ComposeDiffuse(byte[] src, bool[] mask, byte[] thread, List<ThreadSpec> threads,
                                         float[] hgt, bool[] isBorder, MagickColor borderCol, int w, int h)
    {
        var outp = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            if (!mask[i]) { outp[o + 3] = 0; continue; }
            float shB = 0.70f + 0.30f * hgt[i];            // shared relief shading
            if (isBorder[i])                                // solid satin-rim floss
            {
                outp[o]     = (byte)Math.Clamp(borderCol.R * shB, 0, 255);
                outp[o + 1] = (byte)Math.Clamp(borderCol.G * shB, 0, 255);
                outp[o + 2] = (byte)Math.Clamp(borderCol.B * shB, 0, 255);
                outp[o + 3] = 255;
                continue;
            }
            // Keep the artwork's own colour (more faithful than flat re-colour), nudged toward the
            // thread colour so quantised regions read as solid floss.
            var t = threads[thread[i]];
            float sh = 0.72f + 0.28f * hgt[i];              // valleys darker → visible stitching
            byte r = Blend(src[o],     t.Color.R, 0.35f);
            byte g = Blend(src[o + 1], t.Color.G, 0.35f);
            byte b = Blend(src[o + 2], t.Color.B, 0.35f);
            outp[o]     = (byte)Math.Clamp(r * sh, 0, 255);
            outp[o + 1] = (byte)Math.Clamp(g * sh, 0, 255);
            outp[o + 2] = (byte)Math.Clamp(b * sh, 0, 255);
            outp[o + 3] = src[o + 3];
        }
        return outp;
    }

    // ── spec/gloss: driven by per-thread roughness + metallic, lifted on ridges ─
    private static byte[] ComposeSpec(bool[] mask, byte[] thread, List<ThreadSpec> threads, float[] hgt,
                                      bool[] isBorder, int w, int h)
    {
        var outp = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            if (!mask[i]) { outp[o + 3] = 0; continue; }
            if (isBorder[i])                                // rim floss: fixed medium sheen
            {
                byte bv = (byte)Math.Clamp(0.35 * (0.30 + 0.70 * hgt[i]) * 255.0, 0, 255);
                outp[o] = outp[o + 1] = outp[o + 2] = bv;
                outp[o + 3] = 255;
                continue;
            }
            var t = threads[thread[i]];
            double gloss = (1.0 - Clamp01(t.Roughness)) * (0.30 + 0.70 * hgt[i]);
            gloss = Math.Max(gloss, Clamp01(t.Metallic) * (0.4 + 0.6 * hgt[i]));
            byte v = (byte)Math.Clamp(gloss * 255.0, 0, 255);
            outp[o] = outp[o + 1] = outp[o + 2] = v;
            outp[o + 3] = 255;
        }
        return outp;
    }

    // ── helpers ─────────────────────────────────────────────────────────────────
    private static MagickImage FromRgba(byte[] rgba, int w, int h)
        => new(rgba, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));

    private static MagickImage FromHeight(float[] hgt, bool[] mask, int w, int h)
    {
        var g = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            byte v = (byte)Math.Clamp(hgt[i] * 255f, 0, 255);
            int o = i * 4;
            g[o] = g[o + 1] = g[o + 2] = v;
            g[o + 3] = mask[i] ? (byte)255 : (byte)0;
        }
        return FromRgba(g, w, h);
    }

    private static int NearestThread(List<ThreadSpec> threads, byte r, byte g, byte b)
    {
        int best = 0; double bd = double.MaxValue;
        for (int t = 0; t < threads.Count; t++)
        {
            var c = threads[t].Color;
            double dr = r - c.R, dg = g - c.G, db = b - c.B;
            double d = dr * dr + dg * dg + db * db;
            if (d < bd) { bd = d; best = t; }
        }
        return best;
    }

    private static double ColorDist(MagickColor a, MagickColor b)
    {
        double dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static byte Blend(byte a, byte b, float t) => (byte)Math.Clamp(a * (1 - t) + b * t, 0, 255);
    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    private static double Sq(double v) => v * v;

    /// <summary>True if the artwork already carries real transparency (&gt;1% of pixels not fully opaque).</summary>
    private static bool HasMeaningfulAlpha(byte[] rgba, int n)
    {
        int transp = 0, limit = Math.Max(1, n / 100);
        for (int i = 0; i < n; i++)
            if (rgba[i * 4 + 3] < 250 && ++transp > limit) return true;
        return false;
    }

    /// <summary>Zero the alpha of the border-connected background (colour within tol of the corners).</summary>
    private static void RemoveBackgroundByFlood(byte[] rgba, int w, int h, double tol)
    {
        int n = w * h;
        (int x, int y)[] corners = { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1) };
        double br = 0, bg = 0, bb = 0;
        foreach (var (x, y) in corners) { int o = (y * w + x) * 4; br += rgba[o]; bg += rgba[o + 1]; bb += rgba[o + 2]; }
        br /= 4; bg /= 4; bb /= 4;
        // If the corners disagree the image probably bleeds to the edge — don't risk eating artwork.
        foreach (var (x, y) in corners)
        {
            int o = (y * w + x) * 4;
            if (Math.Sqrt(Sq(rgba[o] - br) + Sq(rgba[o + 1] - bg) + Sq(rgba[o + 2] - bb)) > tol * 2) return;
        }

        double tol2 = tol * tol;
        var visited = new bool[n];
        var stack = new Stack<int>();
        bool Near(int i) { int o = i * 4; return Sq(rgba[o] - br) + Sq(rgba[o + 1] - bg) + Sq(rgba[o + 2] - bb) <= tol2; }
        void Seed(int x, int y) { int i = y * w + x; if (!visited[i] && Near(i)) { visited[i] = true; stack.Push(i); } }

        for (int x = 0; x < w; x++) { Seed(x, 0); Seed(x, h - 1); }
        for (int y = 0; y < h; y++) { Seed(0, y); Seed(w - 1, y); }

        while (stack.Count > 0)
        {
            int i = stack.Pop();
            rgba[i * 4 + 3] = 0;
            int x = i % w, y = i / w;
            if (x > 0)     { int j = i - 1; if (!visited[j] && Near(j)) { visited[j] = true; stack.Push(j); } }
            if (x < w - 1) { int j = i + 1; if (!visited[j] && Near(j)) { visited[j] = true; stack.Push(j); } }
            if (y > 0)     { int j = i - w; if (!visited[j] && Near(j)) { visited[j] = true; stack.Push(j); } }
            if (y < h - 1) { int j = i + w; if (!visited[j] && Near(j)) { visited[j] = true; stack.Push(j); } }
        }

        // Edge despill: one conservative ring — anti-aliased pixels touching the removed background
        // and still close-ish to the bg colour are the fringe halo; clear them too. Only a single ring
        // and only near-bg colours, so genuine artwork edges are kept.
        double despillTol2 = (tol * 2.2) * (tol * 2.2);
        var fringe = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (rgba[i * 4 + 3] == 0) continue;
            int x = i % w, y = i / w;
            bool touchesBg = (x > 0 && rgba[(i - 1) * 4 + 3] == 0) || (x < w - 1 && rgba[(i + 1) * 4 + 3] == 0)
                          || (y > 0 && rgba[(i - w) * 4 + 3] == 0) || (y < h - 1 && rgba[(i + w) * 4 + 3] == 0);
            if (!touchesBg) continue;
            int o = i * 4;
            if (Sq(rgba[o] - br) + Sq(rgba[o + 1] - bg) + Sq(rgba[o + 2] - bb) <= despillTol2) fringe.Add(i);
        }
        foreach (var i in fringe) rgba[i * 4 + 3] = 0;
    }
}
