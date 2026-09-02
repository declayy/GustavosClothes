using System.Numerics;

namespace GustavosClothes.Engine.Tattoos;

/// <summary>
/// One triangle of the selected GTA diffuse's primary UV channel. The zone is assigned by the
/// importer from the mesh/skeleton, while <see cref="SharedUvGroup"/> identifies UVs that are
/// intentionally linked (the two mirrored arm surfaces are the important case).
/// </summary>
public readonly record struct TattooUvTriangle(
    Vector2 A,
    Vector2 B,
    Vector2 C,
    TattooBodyZone Zone,
    string? SharedUvGroup = null);

/// <summary>
/// Converts real mesh UV triangles into a pixel-accurate editor selection. This is deliberately a
/// pure native-engine operation: it knows nothing about WPF, CodeWalker, DDS or a particular UI.
/// </summary>
public static class TattooUvMaskBuilder
{
    /// <summary>
    /// Rasterizes all triangles belonging to <paramref name="zone"/>. When
    /// <paramref name="linkedUvGroup"/> is supplied, every triangle in that group is included as
    /// well, so selecting either arm edits the complete shared/mirrored arm UV in one operation.
    /// UV seams are wrapped to the texture edges instead of drawing a false full-width region.
    /// </summary>
    public static byte[] Build(
        int width,
        int height,
        IReadOnlyList<TattooUvTriangle> triangles,
        TattooBodyZone zone,
        string? linkedUvGroup = null,
        bool flipV = false,
        int samplesPerAxis = 2,
        TattooUvRegion? uvRegion = null)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (samplesPerAxis is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(samplesPerAxis));

        var mask = new byte[checked(width * height)];
        if (triangles.Count == 0) return mask;

        for (int i = 0; i < triangles.Count; i++)
        {
            var triangle = triangles[i];
            // The freemode torso+arms share ONE UPPR atlas and the legs one LOWR atlas as single
            // skinned models, so per-triangle zone tags can't separate them. When a UV band (uvRegion)
            // is supplied it is the authoritative zone selector — rasterize ALL triangles and let the
            // per-sample band test carve out the zone. Only fall back to the tag/group filter when no
            // band is given (e.g. an independent atlas like the head).
            if (uvRegion == null &&
                triangle.Zone != zone &&
                (string.IsNullOrWhiteSpace(linkedUvGroup) ||
                 !string.Equals(triangle.SharedUvGroup, linkedUvGroup, StringComparison.Ordinal)))
                continue;

            if (!TryNormalizeTriangle(triangle, out var a, out var b, out var c)) continue;
            if (flipV)
            {
                a.Y = 1f - a.Y;
                b.Y = 1f - b.Y;
                c.Y = 1f - c.Y;
            }

            var region = uvRegion;
            if (flipV && region is { } flipped)
                region = new TattooUvRegion(flipped.MinX, 1f - flipped.MaxY, flipped.MaxX, 1f - flipped.MinY);
            RasterizeWrapped(mask, width, height, a, b, c, samplesPerAxis, region);
        }

        return mask;
    }

    private static bool TryNormalizeTriangle(TattooUvTriangle triangle, out Vector2 a, out Vector2 b, out Vector2 c)
    {
        a = Wrap(triangle.A);
        b = Wrap(triangle.B);
        c = Wrap(triangle.C);
        if (!Finite(a) || !Finite(b) || !Finite(c)) return false;

        // Unwrap a local seam so a triangle from 0.98 to 0.02 stays a small triangle. A GTA UV
        // island is locally continuous; a span greater than half a turn is therefore the seam case,
        // not a request to fill half the atlas.
        (a.X, b.X, c.X) = UnwrapAxis(a.X, b.X, c.X);
        (a.Y, b.Y, c.Y) = UnwrapAxis(a.Y, b.Y, c.Y);
        return true;
    }

    private static Vector2 Wrap(Vector2 value)
        => new(Wrap(value.X), Wrap(value.Y));

    private static float Wrap(float value)
    {
        if (!float.IsFinite(value)) return float.NaN;
        float result = value - MathF.Floor(value);
        return result >= 1f ? 0f : result;
    }

    private static bool Finite(Vector2 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static (float A, float B, float C) UnwrapAxis(float a, float b, float c)
    {
        float min = MathF.Min(a, MathF.Min(b, c));
        float max = MathF.Max(a, MathF.Max(b, c));
        if (max - min <= 0.5f) return (a, b, c);
        static float Lift(float value) => value < 0.5f ? value + 1f : value;
        return (Lift(a), Lift(b), Lift(c));
    }

    private static void RasterizeWrapped(
        byte[] mask,
        int width,
        int height,
        Vector2 a,
        Vector2 b,
        Vector2 c,
        int samplesPerAxis,
        TattooUvRegion? uvRegion)
    {
        // Copies on either side make the wrapped triangle visible at both texture edges. The
        // normal copy at (0,0) is included, so ordinary UVs pay no special-case cost.
        for (int shiftY = -1; shiftY <= 1; shiftY++)
        for (int shiftX = -1; shiftX <= 1; shiftX++)
        {
            RasterizeTriangle(mask, width, height,
                new Vector2(a.X + shiftX, a.Y + shiftY),
                new Vector2(b.X + shiftX, b.Y + shiftY),
                new Vector2(c.X + shiftX, c.Y + shiftY),
                samplesPerAxis,
                uvRegion);
        }
    }

    private static void RasterizeTriangle(
        byte[] mask,
        int width,
        int height,
        Vector2 a,
        Vector2 b,
        Vector2 c,
        int samplesPerAxis,
        TattooUvRegion? uvRegion)
    {
        double ax = a.X * width, ay = a.Y * height;
        double bx = b.X * width, by = b.Y * height;
        double cx = c.X * width, cy = c.Y * height;
        double area = Edge(ax, ay, bx, by, cx, cy);
        if (Math.Abs(area) < 1e-9) return;

        int minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)) - 0.5));
        int maxX = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx)) - 0.5));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)) - 0.5));
        int maxY = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy)) - 0.5));
        if (minX > maxX || minY > maxY) return;

        int sampleCount = samplesPerAxis * samplesPerAxis;
        double inverseSamples = 1.0 / samplesPerAxis;
        for (int y = minY; y <= maxY; y++)
        for (int x = minX; x <= maxX; x++)
        {
            int covered = 0;
            for (int sy = 0; sy < samplesPerAxis; sy++)
            for (int sx = 0; sx < samplesPerAxis; sx++)
            {
                double px = x + (sx + 0.5) * inverseSamples;
                double py = y + (sy + 0.5) * inverseSamples;
                if (uvRegion is { } region && !region.Contains(Unit(px / width), Unit(py / height)))
                    continue;
                double w0 = Edge(bx, by, cx, cy, px, py) / area;
                double w1 = Edge(cx, cy, ax, ay, px, py) / area;
                double w2 = Edge(ax, ay, bx, by, px, py) / area;
                if (w0 >= -1e-9 && w1 >= -1e-9 && w2 >= -1e-9) covered++;
            }

            if (covered == 0) continue;
            byte coverage = (byte)Math.Clamp(
                (int)Math.Round(covered * 255.0 / sampleCount), 1, 255);
            int index = y * width + x;
            if (coverage > mask[index]) mask[index] = coverage;
        }
    }

    private static double Edge(double ax, double ay, double bx, double by, double px, double py)
        => (px - ax) * (by - ay) - (py - ay) * (bx - ax);

    private static float Unit(double value)
    {
        double wrapped = value - Math.Floor(value);
        return (float)(wrapped >= 1.0 ? 0.0 : wrapped);
    }
}
