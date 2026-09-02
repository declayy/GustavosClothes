using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;

namespace GustavosAssetEditor.Studios.TextureEditor;

/// <summary>
/// A freehand paint surface backed by a <see cref="WriteableBitmap"/> (Bgra32, straight alpha). Brush
/// and eraser stamp soft circular dabs interpolated along the pointer path, so strokes are continuous.
/// It renders live on top of the composited base in the editor, and converts to a
/// <see cref="MagickImage"/> for flattening/export. UI-thread only (WriteableBitmap).
/// </summary>
public sealed class PaintLayer
{
    public int Width { get; }
    public int Height { get; }
    public WriteableBitmap Bitmap { get; }
    private readonly byte[] _px;   // BGRA, straight alpha
    private readonly int _stride;

    public PaintLayer(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _stride = Width * 4;
        _px = new byte[_stride * Height];
        Bitmap = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgra32, null);
    }

    public bool IsEmpty { get; private set; } = true;

    /// <summary>Paint (or erase) a straight line of dabs from a→b so fast strokes stay continuous.</summary>
    public void StrokeLine(Point a, Point b, double radius, Color color, double hardness, double flow, bool erase)
    {
        double dist = (b - a).Length;
        double step = Math.Max(1.0, radius * 0.25);   // dab spacing → smooth overlap
        int n = (int)Math.Ceiling(dist / step);
        if (n <= 0) { Stamp(b, radius, color, hardness, flow, erase); }
        else
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n;
                Stamp(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), radius, color, hardness, flow, erase);
            }
        Flush();
    }

    /// <summary>Stamp a single soft dab. Call <see cref="Flush"/> after a batch to push to the bitmap.</summary>
    public void Stamp(Point c, double radius, Color color, double hardness, double flow, bool erase)
    {
        int r = (int)Math.Ceiling(radius);
        if (r < 1) r = 1;
        int minX = Math.Max(0, (int)c.X - r), maxX = Math.Min(Width - 1, (int)c.X + r);
        int minY = Math.Max(0, (int)c.Y - r), maxY = Math.Min(Height - 1, (int)c.Y + r);
        double h = Math.Clamp(hardness, 0.0, 0.98);

        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                double d = Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) / radius;
                if (d > 1.0) continue;
                double cov = d <= h ? 1.0 : 1.0 - (d - h) / (1.0 - h);
                double a = Math.Clamp(cov, 0, 1) * Math.Clamp(flow, 0, 1);
                if (a <= 0) continue;

                int o = y * _stride + x * 4;
                if (erase)
                {
                    // reduce coverage → lower destination alpha
                    _px[o + 3] = (byte)Math.Clamp(_px[o + 3] * (1.0 - a), 0, 255);
                    continue;
                }
                double sa = a, dr = _px[o + 2] / 255.0, dg = _px[o + 1] / 255.0, db = _px[o] / 255.0, da = _px[o + 3] / 255.0;
                double outA = sa + da * (1 - sa);
                if (outA <= 0) continue;
                double sr = color.R / 255.0, sg = color.G / 255.0, sb = color.B / 255.0;
                _px[o + 2] = (byte)Math.Clamp((sr * sa + dr * da * (1 - sa)) / outA * 255, 0, 255);
                _px[o + 1] = (byte)Math.Clamp((sg * sa + dg * da * (1 - sa)) / outA * 255, 0, 255);
                _px[o]     = (byte)Math.Clamp((sb * sa + db * da * (1 - sa)) / outA * 255, 0, 255);
                _px[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
            }
        IsEmpty = false;
    }

    /// <summary>Push the pixel buffer to the on-screen bitmap.</summary>
    public void Flush()
        => Bitmap.WritePixels(new Int32Rect(0, 0, Width, Height), _px, _stride, 0);

    public void Clear()
    {
        Array.Clear(_px);
        IsEmpty = true;
        Flush();
    }

    /// <summary>Seed the paint layer from an existing image (e.g. re-open a saved skin). Straight alpha.</summary>
    public void LoadFrom(MagickImage img)
    {
        using var m = (MagickImage)img.Clone();
        if (m.Width != Width || m.Height != Height)
            m.Resize(new MagickGeometry((uint)Width, (uint)Height) { IgnoreAspectRatio = true });
        byte[] rgba = m.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        for (int i = 0; i < Width * Height; i++)
        {
            _px[i * 4]     = rgba[i * 4 + 2]; // B
            _px[i * 4 + 1] = rgba[i * 4 + 1]; // G
            _px[i * 4 + 2] = rgba[i * 4];     // R
            _px[i * 4 + 3] = rgba[i * 4 + 3]; // A
        }
        IsEmpty = false;
        Flush();
    }

    /// <summary>Convert the paint surface to an RGBA <see cref="MagickImage"/> for compositing/export.</summary>
    public MagickImage ToMagick()
    {
        var rgba = new byte[_px.Length];
        for (int i = 0; i < Width * Height; i++)
        {
            rgba[i * 4]     = _px[i * 4 + 2]; // R
            rgba[i * 4 + 1] = _px[i * 4 + 1]; // G
            rgba[i * 4 + 2] = _px[i * 4];     // B
            rgba[i * 4 + 3] = _px[i * 4 + 3]; // A
        }
        return new MagickImage(rgba, new PixelReadSettings((uint)Width, (uint)Height, StorageType.Char, PixelMapping.RGBA));
    }
}
