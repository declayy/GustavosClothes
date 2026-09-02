namespace GustavosAssetEditor.Studios.ProEditor;

/// <summary>Professional image adjustments &amp; filters operating in place on a BGRA (straight-alpha)
/// pixel buffer. Colour ops keep alpha; blur/sharpen/noise touch RGB only. Used by the pro editor's
/// Adjustments/Filters panel (each call is wrapped in the document's undo history).</summary>
public static class Adjustments
{
    private static byte B(double v) => (byte)Math.Clamp(v, 0, 255);

    public static void BrightnessContrast(byte[] px, double brightness, double contrast)
    {
        // brightness/contrast in [-1..1]. Contrast pivots around 128.
        double c = Math.Tan((Math.Clamp(contrast, -0.99, 0.99) + 1) * Math.PI / 4.0); // slope
        double add = brightness * 255;
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i]     = B((px[i]     - 128) * c + 128 + add);
            px[i + 1] = B((px[i + 1] - 128) * c + 128 + add);
            px[i + 2] = B((px[i + 2] - 128) * c + 128 + add);
        }
    }

    public static void HueSatLight(byte[] px, double dHueDeg, double dSat, double dLight)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            RgbToHsl(px[i + 2], px[i + 1], px[i], out double h, out double s, out double l);
            h = ((h + dHueDeg) % 360 + 360) % 360;
            s = Math.Clamp(s + dSat, 0, 1);
            l = Math.Clamp(l + dLight, 0, 1);
            HslToRgb(h, s, l, out double r, out double g, out double b);
            px[i + 2] = B(r * 255); px[i + 1] = B(g * 255); px[i] = B(b * 255);
        }
    }

    public static void Levels(byte[] px, double black, double white, double gamma)
    {
        double range = Math.Max(1, white - black); double invG = 1.0 / Math.Max(0.01, gamma);
        var lut = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            double t = Math.Clamp((v - black) / range, 0, 1);
            lut[v] = B(Math.Pow(t, invG) * 255);
        }
        for (int i = 0; i < px.Length; i += 4) { px[i] = lut[px[i]]; px[i + 1] = lut[px[i + 1]]; px[i + 2] = lut[px[i + 2]]; }
    }

    public static void Invert(byte[] px)
    {
        for (int i = 0; i < px.Length; i += 4) { px[i] = (byte)(255 - px[i]); px[i + 1] = (byte)(255 - px[i + 1]); px[i + 2] = (byte)(255 - px[i + 2]); }
    }

    public static void Desaturate(byte[] px)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            byte y = B(0.2126 * px[i + 2] + 0.7152 * px[i + 1] + 0.0722 * px[i]);
            px[i] = y; px[i + 1] = y; px[i + 2] = y;
        }
    }

    public static void AddNoise(byte[] px, double amount)
    {
        var rnd = new Random();
        double a = Math.Clamp(amount, 0, 1) * 255;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            int n = (int)((rnd.NextDouble() - 0.5) * a);
            px[i] = B(px[i] + n); px[i + 1] = B(px[i + 1] + n); px[i + 2] = B(px[i + 2] + n);
        }
    }

    public static void GaussianBlur(byte[] px, int w, int h, double radius)
    {
        int r = Math.Max(1, (int)Math.Round(radius));
        for (int pass = 0; pass < 3; pass++) { BoxBlurH(px, w, h, r); BoxBlurV(px, w, h, r); }
    }

    public static void Sharpen(byte[] px, int w, int h, double amount)
    {
        var blur = (byte[])px.Clone();
        GaussianBlur(blur, w, h, 2);
        double a = Math.Clamp(amount, 0, 3);
        for (int i = 0; i < px.Length; i += 4)
            for (int k = 0; k < 3; k++)
                px[i + k] = B(px[i + k] + (px[i + k] - blur[i + k]) * a);
    }

    /// <summary>Draws a solid outline of thickness `radius` px around every opaque region in colour (cb,cg,cr).</summary>
    public static void Outline(byte[] px, int w, int h, int radius, byte cb, byte cg, byte cr)
    {
        int r = Math.Max(1, radius), r2 = r * r;
        var a = new byte[w * h];
        for (int i = 0, p = 3; i < a.Length; i++, p += 4) a[i] = px[p];
        var ring = new bool[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int idx = y * w + x;
            if (a[idx] > 20) continue;                       // only fill currently-transparent pixels
            bool near = false;
            for (int dy = -r; dy <= r && !near; dy++)
            {
                int ny = y + dy; if ((uint)ny >= (uint)h) continue;
                for (int dx = -r; dx <= r; dx++)
                {
                    if (dx * dx + dy * dy > r2) continue;
                    int nx = x + dx; if ((uint)nx >= (uint)w) continue;
                    if (a[ny * w + nx] > 128) { near = true; break; }
                }
            }
            ring[idx] = near;
        }
        for (int i = 0, p = 0; i < ring.Length; i++, p += 4)
            if (ring[i]) { px[p] = cb; px[p + 1] = cg; px[p + 2] = cr; px[p + 3] = 255; }
    }

    // ── drawing ops (src-over the given colour into the buffer) ─────────────────
    private static void Over(byte[] px, int o, double sa, byte cb, byte cg, byte cr)
    {
        if (sa <= 0) return;
        double da = px[o + 3] / 255.0, outA = sa + da * (1 - sa); if (outA <= 0) return;
        px[o]     = B((cb * sa + px[o]     * da * (1 - sa)) / outA);
        px[o + 1] = B((cg * sa + px[o + 1] * da * (1 - sa)) / outA);
        px[o + 2] = B((cr * sa + px[o + 2] * da * (1 - sa)) / outA);
        px[o + 3] = B(outA * 255);
    }

    /// <summary>Linear gradient from the colour (opaque at a) to transparent (at b).</summary>
    public static void LinearGradient(byte[] px, int w, int h, double ax, double ay, double bx, double by, byte cb, byte cg, byte cr)
    {
        double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy; if (len2 < 1) return;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len2, 0, 1);
                Over(px, (y * w + x) * 4, 1 - t, cb, cg, cr);
            }
    }

    public static void FillRect(byte[] px, int w, int h, int x0, int y0, int x1, int y1, byte cb, byte cg, byte cr, byte ca)
    {
        int xa = Math.Clamp(Math.Min(x0, x1), 0, w - 1), xb = Math.Clamp(Math.Max(x0, x1), 0, w - 1);
        int ya = Math.Clamp(Math.Min(y0, y1), 0, h - 1), yb = Math.Clamp(Math.Max(y0, y1), 0, h - 1);
        double sa = ca / 255.0;
        for (int y = ya; y <= yb; y++) for (int x = xa; x <= xb; x++) Over(px, (y * w + x) * 4, sa, cb, cg, cr);
    }

    public static void FillEllipse(byte[] px, int w, int h, int x0, int y0, int x1, int y1, byte cb, byte cg, byte cr, byte ca)
    {
        double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0, rx = Math.Abs(x1 - x0) / 2.0, ry = Math.Abs(y1 - y0) / 2.0;
        if (rx < 0.5 || ry < 0.5) return; double sa = ca / 255.0;
        int xa = Math.Clamp((int)(cx - rx), 0, w - 1), xb = Math.Clamp((int)(cx + rx), 0, w - 1);
        int ya = Math.Clamp((int)(cy - ry), 0, h - 1), yb = Math.Clamp((int)(cy + ry), 0, h - 1);
        for (int y = ya; y <= yb; y++)
            for (int x = xa; x <= xb; x++)
            {
                double nx = (x - cx) / rx, ny = (y - cy) / ry;
                if (nx * nx + ny * ny <= 1.0) Over(px, (y * w + x) * 4, sa, cb, cg, cr);
            }
    }

    public static void DrawLine(byte[] px, int w, int h, double ax, double ay, double bx, double by, double thickness, byte cb, byte cg, byte cr, byte ca)
    {
        double dx = bx - ax, dy = by - ay, len = Math.Sqrt(dx * dx + dy * dy); if (len < 0.5) { DrawDisc(px, w, h, ax, ay, thickness / 2, cb, cg, cr, ca); return; }
        int steps = (int)Math.Ceiling(len);
        for (int i = 0; i <= steps; i++) { double t = (double)i / steps; DrawDisc(px, w, h, ax + dx * t, ay + dy * t, thickness / 2, cb, cg, cr, ca); }
    }
    private static void DrawDisc(byte[] px, int w, int h, double cx, double cy, double r, byte cb, byte cg, byte cr, byte ca)
    {
        double sa = ca / 255.0; int x0 = Math.Max(0, (int)(cx - r)), x1 = Math.Min(w - 1, (int)(cx + r)), y0 = Math.Max(0, (int)(cy - r)), y1 = Math.Min(h - 1, (int)(cy + r));
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) { double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)); if (d <= r) Over(px, (y * w + x) * 4, sa, cb, cg, cr); }
    }

    // ── helpers ───────────────────────────────────────────────────────────────
    private static void BoxBlurH(byte[] px, int w, int h, int r)
    {
        int win = 2 * r + 1; var tmp = new byte[px.Length];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int k = -r; k <= r; k++) sum += px[(row + Math.Clamp(k, 0, w - 1)) * 4 + c];
                for (int x = 0; x < w; x++)
                {
                    tmp[(row + x) * 4 + c] = (byte)(sum / win);
                    sum += px[(row + Math.Clamp(x + r + 1, 0, w - 1)) * 4 + c] - px[(row + Math.Clamp(x - r, 0, w - 1)) * 4 + c];
                }
            }
            for (int x = 0; x < w; x++) tmp[(row + x) * 4 + 3] = px[(row + x) * 4 + 3];
        }
        Array.Copy(tmp, px, px.Length);
    }
    private static void BoxBlurV(byte[] px, int w, int h, int r)
    {
        int win = 2 * r + 1; var tmp = new byte[px.Length];
        for (int x = 0; x < w; x++)
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int k = -r; k <= r; k++) sum += px[(Math.Clamp(k, 0, h - 1) * w + x) * 4 + c];
                for (int y = 0; y < h; y++)
                {
                    tmp[(y * w + x) * 4 + c] = (byte)(sum / win);
                    sum += px[(Math.Clamp(y + r + 1, 0, h - 1) * w + x) * 4 + c] - px[(Math.Clamp(y - r, 0, h - 1) * w + x) * 4 + c];
                }
            }
        for (int i = 3; i < px.Length; i += 4) tmp[i] = px[i];
        Array.Copy(tmp, px, px.Length);
    }

    private static void RgbToHsl(byte R, byte G, byte Bb, out double h, out double s, out double l)
    {
        double r = R / 255.0, g = G / 255.0, b = Bb / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        l = (max + min) / 2;
        if (d <= 0) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        if (max == r) h = 60 * (((g - b) / d) % 6);
        else if (max == g) h = 60 * ((b - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }
    private static void HslToRgb(double h, double s, double l, out double r, out double g, out double b)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = l - c / 2;
        double rr, gg, bb;
        if (h < 60) { rr = c; gg = x; bb = 0; } else if (h < 120) { rr = x; gg = c; bb = 0; }
        else if (h < 180) { rr = 0; gg = c; bb = x; } else if (h < 240) { rr = 0; gg = x; bb = c; }
        else if (h < 300) { rr = x; gg = 0; bb = c; } else { rr = c; gg = 0; bb = x; }
        r = rr + m; g = gg + m; b = bb + m;
    }
}
