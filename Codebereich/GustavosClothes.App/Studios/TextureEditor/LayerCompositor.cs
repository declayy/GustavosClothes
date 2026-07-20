using ImageMagick;

namespace GustavosAssetEditor.Studios.TextureEditor;

// ─────────────────────────────────────────────────────────────────────────────
//  Layer compositing engine — the core of the Texture Editor studio.
//
//  A stack of transformable, blended layers flattened onto one canvas. This is
//  what powers "place a logo / patch / tattoo / embroidery on a garment", the
//  in-app editor, and (later) weapon-skin and vehicle-livery compositing. The
//  flattened result becomes the item's diffuse → .ytd via the existing bridge.
//
//  Dependency-free (Magick.NET only) so it's harness-testable, exactly like the
//  embroidery generator.
// ─────────────────────────────────────────────────────────────────────────────

public enum BlendMode { Normal, Multiply, Screen, Overlay, Darken, Lighten, Add, Subtract, SoftLight, HardLight }

/// <summary>Photoshop-style layer effects (the "Layer Style…" panel): outline, drop shadow, outer glow.</summary>
public sealed class LayerStyle
{
    public bool StrokeEnabled { get; set; }
    public double StrokeWidth { get; set; } = 4;
    public MagickColor StrokeColor { get; set; } = MagickColors.White;

    public bool ShadowEnabled { get; set; }
    public double ShadowOffsetX { get; set; } = 6;
    public double ShadowOffsetY { get; set; } = 6;
    public double ShadowBlur { get; set; } = 6;
    public double ShadowOpacity { get; set; } = 0.6;
    public MagickColor ShadowColor { get; set; } = MagickColors.Black;

    public bool GlowEnabled { get; set; }
    public double GlowSize { get; set; } = 8;
    public double GlowOpacity { get; set; } = 0.8;
    public MagickColor GlowColor { get; set; } = MagickColors.White;

    public bool Any => StrokeEnabled || ShadowEnabled || GlowEnabled;
}

/// <summary>One transformable, blended layer. Owns its image (disposed with the layer).</summary>
public sealed class Layer : IDisposable
{
    public string Name { get; set; } = "Layer";
    public required MagickImage Image { get; init; }
    public double X { get; set; }               // top-left placement on the canvas, px
    public double Y { get; set; }
    public double Scale { get; set; } = 1.0;
    public double RotationDeg { get; set; }
    public double Opacity { get; set; } = 1.0;  // 0..1
    public BlendMode Blend { get; set; } = BlendMode.Normal;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public LayerStyle? Style { get; set; }
    /// <summary>Optional grayscale mask (white = visible, black = hidden), in the layer image's own space.</summary>
    public MagickImage? Mask { get; set; }

    public void Dispose() { Image.Dispose(); Mask?.Dispose(); }

    public static Layer FromFile(string path, string? name = null)
        => new() { Image = new MagickImage(path), Name = name ?? Path.GetFileNameWithoutExtension(path) };
}

public sealed class LayerCanvas : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>Base fill; null = transparent canvas.</summary>
    public MagickColor? Background { get; set; }
    public List<Layer> Layers { get; } = new();   // index 0 = bottom

    public LayerCanvas(int width, int height, MagickColor? background = null)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Background = background;
    }

    public Layer Add(Layer layer)
    {
        // Guarantee a unique, readable name so the layers list never shows two identical entries
        // (adding the same file twice used to produce two indistinguishable rows).
        layer.Name = UniqueName(string.IsNullOrEmpty(layer.Name) ? "Ebene" : layer.Name);
        Layers.Add(layer);
        return layer;
    }

    private string UniqueName(string baseName)
    {
        var taken = new HashSet<string>(Layers.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(baseName)) return baseName;
        for (int i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    public Layer AddImage(string path, double x = 0, double y = 0, double scale = 1.0,
                          BlendMode blend = BlendMode.Normal, double opacity = 1.0)
    {
        var l = Layer.FromFile(path);
        l.X = x; l.Y = y; l.Scale = scale; l.Blend = blend; l.Opacity = opacity;
        return Add(l);
    }

    /// <summary>Flatten every visible layer, bottom-up, into one RGBA image.</summary>
    public MagickImage Flatten()
    {
        var canvas = Background is { } bg
            ? new MagickImage(bg, (uint)Width, (uint)Height)
            : new MagickImage(MagickColors.Transparent, (uint)Width, (uint)Height);
        canvas.Alpha(AlphaOption.Set);

        foreach (var l in Layers)
        {
            if (!l.Visible || l.Opacity <= 0.0) continue;
            var img = (MagickImage)l.Image.Clone();
            img.Alpha(AlphaOption.Set);

            if (l.Mask != null) ApplyMask(img, l.Mask);   // mask lives in the image's own space → apply pre-transform

            if (Math.Abs(l.Scale - 1.0) > 1e-3)
            {
                uint nw = Math.Max(1u, (uint)Math.Round(img.Width * l.Scale));
                uint nh = Math.Max(1u, (uint)Math.Round(img.Height * l.Scale));
                img.Resize(new MagickGeometry(nw, nh) { IgnoreAspectRatio = true });
            }
            double rotDX = 0, rotDY = 0;
            if (Math.Abs(l.RotationDeg) > 1e-3)
            {
                // Signed: a 90° turn of a wide layer makes the frame NARROWER in width, so the
                // delta is negative — computing it in uint would underflow to a huge value and
                // fling the layer off-canvas (it vanishes). Cast to int before subtracting.
                int preW = (int)img.Width, preH = (int)img.Height;
                img.BackgroundColor = MagickColors.Transparent;
                img.Rotate(l.RotationDeg);   // Magick grows the frame — keep the layer's CENTRE fixed
                rotDX = ((int)img.Width - preW) / 2.0;
                rotDY = ((int)img.Height - preH) / 2.0;
            }

            // Bake layer effects (shadow/glow/stroke) into a padded bitmap; the pad shifts placement.
            // The rotation delta re-centres the grown bitmap so rotating spins the layer in place.
            MagickImage target = img;
            int ox = (int)Math.Round(l.X - rotDX), oy = (int)Math.Round(l.Y - rotDY);
            if (l.Style is { Any: true } st)
            {
                target = RenderStyled(img, st, out int pad);
                ox -= pad; oy -= pad;
                img.Dispose();
            }
            if (l.Opacity < 1.0)
                target.Evaluate(Channels.Alpha, EvaluateOperator.Multiply, l.Opacity);

            canvas.Composite(target, ox, oy, ToOperator(l.Blend));
            target.Dispose();
        }
        return canvas;
    }

    // Multiply the layer's alpha by a grayscale mask (resized to the layer). White keeps, black hides.
    private static void ApplyMask(MagickImage img, MagickImage mask)
    {
        int w = (int)img.Width, h = (int)img.Height;
        using var m = (MagickImage)mask.Clone();
        if (m.Width != img.Width || m.Height != img.Height)
            m.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
        byte[] ib = img.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        byte[] mb = m.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        for (int i = 0; i < w * h; i++)
            ib[i * 4 + 3] = (byte)(ib[i * 4 + 3] * (mb[i * 4] / 255.0));
        img.ReadPixels(ib, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
    }

    // ── layer-effect rendering (managed per-pixel + box blur — no fragile Magick calls) ──────────
    private static MagickImage RenderStyled(MagickImage img, LayerStyle st, out int pad)
    {
        int w = (int)img.Width, h = (int)img.Height;
        double reach = Math.Max(
            Math.Max(st.ShadowEnabled ? Math.Abs(st.ShadowOffsetX) + Math.Abs(st.ShadowOffsetY) + st.ShadowBlur * 2 : 0,
                     st.GlowEnabled ? st.GlowSize * 2 : 0),
            st.StrokeEnabled ? st.StrokeWidth + 2 : 0);
        pad = (int)Math.Ceiling(reach) + 2;
        int W = w + 2 * pad, H = h + 2 * pad, N = W * H;

        byte[] src = img.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        var alpha = new float[N];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                alpha[(y + pad) * W + (x + pad)] = src[(y * w + x) * 4 + 3] / 255f;

        var outp = new byte[N * 4];

        if (st.ShadowEnabled)
        {
            var sh = new float[N];
            int sx = (int)Math.Round(st.ShadowOffsetX), sy = (int)Math.Round(st.ShadowOffsetY);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int px = x - sx, py = y - sy;
                    if (px >= 0 && py >= 0 && px < W && py < H) sh[y * W + x] = alpha[py * W + px];
                }
            sh = BoxBlur(sh, W, H, (int)Math.Max(1, st.ShadowBlur));
            OverColor(outp, sh, N, st.ShadowColor, st.ShadowOpacity);
        }
        if (st.GlowEnabled)
        {
            var g = BoxBlur(alpha, W, H, (int)Math.Max(1, st.GlowSize));
            for (int i = 0; i < N; i++) g[i] = (float)Math.Min(1.0, g[i] * 2.2);
            OverColor(outp, g, N, st.GlowColor, st.GlowOpacity);
        }
        if (st.StrokeEnabled)
        {
            var spread = BoxBlur(alpha, W, H, (int)Math.Max(1, st.StrokeWidth));
            var ring = new float[N];
            for (int i = 0; i < N; i++)
            {
                double outside = spread[i] > 0.10 ? 1.0 : 0.0;
                double inside = alpha[i] > 0.5 ? 1.0 : 0.0;
                ring[i] = (float)Math.Max(0.0, outside - inside);
            }
            OverColor(outp, ring, N, st.StrokeColor, 1.0);
        }

        OverImage(outp, src, W, w, h, pad, pad);   // the layer content on top
        return new MagickImage(outp, new PixelReadSettings((uint)W, (uint)H, StorageType.Char, PixelMapping.RGBA));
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

    // src-over a solid colour masked by `mask` (0..1) at `opacity` into an RGBA byte buffer.
    private static void OverColor(byte[] outp, float[] mask, int n, MagickColor c, double opacity)
    {
        for (int i = 0; i < n; i++)
        {
            double sa = Math.Clamp(mask[i], 0, 1) * opacity;
            if (sa <= 0) continue;
            int o = i * 4;
            double da = outp[o + 3] / 255.0;
            double outA = sa + da * (1 - sa);
            if (outA <= 0) continue;
            outp[o]     = (byte)Math.Clamp((c.R * sa + outp[o]     * da * (1 - sa)) / outA, 0, 255);
            outp[o + 1] = (byte)Math.Clamp((c.G * sa + outp[o + 1] * da * (1 - sa)) / outA, 0, 255);
            outp[o + 2] = (byte)Math.Clamp((c.B * sa + outp[o + 2] * da * (1 - sa)) / outA, 0, 255);
            outp[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
        }
    }

    // src-over an RGBA source image into the padded RGBA buffer at (offx, offy).
    private static void OverImage(byte[] outp, byte[] src, int W, int sw, int sh, int offx, int offy)
    {
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
            {
                int so = (y * sw + x) * 4;
                double sa = src[so + 3] / 255.0;
                if (sa <= 0) continue;
                int o = ((y + offy) * W + (x + offx)) * 4;
                double da = outp[o + 3] / 255.0;
                double outA = sa + da * (1 - sa);
                if (outA <= 0) continue;
                outp[o]     = (byte)Math.Clamp((src[so]     * sa + outp[o]     * da * (1 - sa)) / outA, 0, 255);
                outp[o + 1] = (byte)Math.Clamp((src[so + 1] * sa + outp[o + 1] * da * (1 - sa)) / outA, 0, 255);
                outp[o + 2] = (byte)Math.Clamp((src[so + 2] * sa + outp[o + 2] * da * (1 - sa)) / outA, 0, 255);
                outp[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
            }
    }

    private static CompositeOperator ToOperator(BlendMode b) => b switch
    {
        BlendMode.Normal    => CompositeOperator.Over,
        BlendMode.Multiply  => CompositeOperator.Multiply,
        BlendMode.Screen    => CompositeOperator.Screen,
        BlendMode.Overlay   => CompositeOperator.Overlay,
        BlendMode.Darken    => CompositeOperator.Darken,
        BlendMode.Lighten   => CompositeOperator.Lighten,
        BlendMode.Add       => CompositeOperator.Plus,
        BlendMode.Subtract  => CompositeOperator.MinusSrc,   // clamped base−layer (Photoshop Subtract); ModulusSubtract wraps on underflow
        BlendMode.SoftLight => CompositeOperator.SoftLight,
        BlendMode.HardLight => CompositeOperator.HardLight,
        _                   => CompositeOperator.Over,
    };

    public void Dispose() { foreach (var l in Layers) l.Dispose(); }
}
