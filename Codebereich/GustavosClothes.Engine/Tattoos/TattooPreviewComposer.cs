namespace GustavosClothes.Engine.Tattoos;

/// <summary>
/// CPU reference compositor for the tattoo placement preview. It operates on straight-alpha RGBA
/// buffers and deliberately lives in the native engine, allowing WPF, tests and future GPU paths to
/// share the exact same placement semantics.
/// </summary>
public static class TattooPreviewComposer
{
    public static byte[] CompositeRgba(
        byte[] baseRgba,
        int baseWidth,
        int baseHeight,
        byte[] artworkRgba,
        int artworkWidth,
        int artworkHeight,
        TattooPlacement placement,
        TattooMirrorMode mirrorMode)
    {
        ArgumentNullException.ThrowIfNull(baseRgba);
        ArgumentNullException.ThrowIfNull(artworkRgba);
        if (baseWidth <= 0 || baseHeight <= 0 || artworkWidth <= 0 || artworkHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(baseWidth), "Alle Bildabmessungen müssen größer als null sein.");
        if (baseRgba.Length != checked(baseWidth * baseHeight * 4))
            throw new ArgumentException("Die Größe der Basis entspricht nicht den angegebenen Abmessungen.", nameof(baseRgba));
        if (artworkRgba.Length != checked(artworkWidth * artworkHeight * 4))
            throw new ArgumentException("Die Größe des Artworks entspricht nicht den angegebenen Abmessungen.", nameof(artworkRgba));

        var result = (byte[])baseRgba.Clone();
        var p = TattooPlacementEngine.Normalize(placement);
        var placements = TattooPlacementEngine.GetPreviewPlacements(p, mirrorMode);
        for (int i = 0; i < placements.Count; i++)
            CompositeOne(result, baseWidth, baseHeight, artworkRgba, artworkWidth, artworkHeight,
                placements[i], mirrorSource: mirrorMode == TattooMirrorMode.SharedArms && i > 0);
        return result;
    }

    private static void CompositeOne(
        byte[] destination,
        int destinationWidth,
        int destinationHeight,
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        TattooPlacement placement,
        bool mirrorSource)
    {
        int targetWidth = Math.Max(1, (int)Math.Round(Math.Abs(placement.ScaleX) * destinationWidth));
        int targetHeight = Math.Max(1, (int)Math.Round(Math.Abs(placement.ScaleY) * destinationHeight));
        double centerX = placement.U * destinationWidth;
        double centerY = placement.V * destinationHeight;
        double angle = placement.RotationDegrees * Math.PI / 180.0;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double halfW = targetWidth / 2.0, halfH = targetHeight / 2.0;
        double radiusX = Math.Abs(cos) * halfW + Math.Abs(sin) * halfH;
        double radiusY = Math.Abs(sin) * halfW + Math.Abs(cos) * halfH;
        int left = Math.Max(0, (int)Math.Floor(centerX - radiusX - 1));
        int right = Math.Min(destinationWidth - 1, (int)Math.Ceiling(centerX + radiusX + 1));
        int top = Math.Max(0, (int)Math.Floor(centerY - radiusY - 1));
        int bottom = Math.Min(destinationHeight - 1, (int)Math.Ceiling(centerY + radiusY + 1));

        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            double dx = x + 0.5 - centerX;
            double dy = y + 0.5 - centerY;
            // Inverse rotate the destination point into the unrotated tattoo rectangle.
            double localX = cos * dx + sin * dy;
            double localY = -sin * dx + cos * dy;
            if (Math.Abs(localX) > halfW || Math.Abs(localY) > halfH) continue;

            double sx = ((localX / targetWidth) + 0.5) * sourceWidth - 0.5;
            double sy = ((localY / targetHeight) + 0.5) * sourceHeight - 0.5;
            SampleBilinear(source, sourceWidth, sourceHeight, sx, sy, mirrorSource,
                out double sr, out double sg, out double sb, out double sa);
            if (sa <= 0) continue;

            int di = (y * destinationWidth + x) * 4;
            double dr = destination[di], dg = destination[di + 1], db = destination[di + 2], da = destination[di + 3];
            double sourceAlpha = sa / 255.0;
            double destinationAlpha = da / 255.0;
            double outputAlpha = sourceAlpha + destinationAlpha * (1 - sourceAlpha);
            if (outputAlpha <= 0) continue;
            destination[di] = ToByte((sr * sourceAlpha + dr * destinationAlpha * (1 - sourceAlpha)) / outputAlpha);
            destination[di + 1] = ToByte((sg * sourceAlpha + dg * destinationAlpha * (1 - sourceAlpha)) / outputAlpha);
            destination[di + 2] = ToByte((sb * sourceAlpha + db * destinationAlpha * (1 - sourceAlpha)) / outputAlpha);
            destination[di + 3] = ToByte(outputAlpha * 255);
        }
    }

    private static void SampleBilinear(
        byte[] source,
        int width,
        int height,
        double x,
        double y,
        bool mirrorX,
        out double r,
        out double g,
        out double b,
        out double a)
    {
        x = Math.Clamp(mirrorX ? width - 1 - x : x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        int x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
        double fx = x - x0, fy = y - y0;

        (double r, double g, double b, double a) p00 = Pixel(source, width, x0, y0);
        (double r, double g, double b, double a) p10 = Pixel(source, width, x1, y0);
        (double r, double g, double b, double a) p01 = Pixel(source, width, x0, y1);
        (double r, double g, double b, double a) p11 = Pixel(source, width, x1, y1);
        r = Lerp(Lerp(p00.r, p10.r, fx), Lerp(p01.r, p11.r, fx), fy);
        g = Lerp(Lerp(p00.g, p10.g, fx), Lerp(p01.g, p11.g, fx), fy);
        b = Lerp(Lerp(p00.b, p10.b, fx), Lerp(p01.b, p11.b, fx), fy);
        a = Lerp(Lerp(p00.a, p10.a, fx), Lerp(p01.a, p11.a, fx), fy);
    }

    private static (double r, double g, double b, double a) Pixel(byte[] pixels, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}
