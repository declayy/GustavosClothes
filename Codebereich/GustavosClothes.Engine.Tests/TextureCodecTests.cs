using GustavosClothes.Engine.Codecs.Textures;
using ImageMagick;

// Correctness test for the NATIVE BC decoder: build known images, let ImageMagick compress them to
// DDS, then decode the same file two ways — with our decoder and with ImageMagick — and compare
// every pixel. Block compression is lossy, so the bar is "matches the reference decode", not
// "matches the original image".

int failures = 0;

Console.WriteLine("--- TATTOO PLACEMENT ENGINE ---");
TattooPlacementTests.Run(ref failures);
TattooUvMaskTests.Run(ref failures);

Test("BC1 / DXT1  (Farbverlauf, opak)", MagickFormat.Dxt1, Gradient(128, 128, alpha: false), tolerance: 10);
Test("BC3 / DXT5  (Farbverlauf + Alpha)", MagickFormat.Dxt5, Gradient(128, 128, alpha: true), tolerance: 10);
Test("BC1 / DXT1  (Flächen, harte Kanten)", MagickFormat.Dxt1, Blocks(64, 64), tolerance: 10);
Test("BC3 / DXT5  (nicht durch 4 teilbar: 61x37)", MagickFormat.Dxt5, Gradient(61, 37, alpha: true), tolerance: 12);
Test("BC3 / DXT5  (1x1 Mini)", MagickFormat.Dxt5, Gradient(1, 1, alpha: true), tolerance: 16);

Console.WriteLine("\n--- ENCODER (nativ) ---");
// Encode round-trip: original -> native encode -> native decode ~= original (lossy → perceptual bar).
EncTest("BC1 encode Farbverlauf", TextureCompression.Bc1, Gradient(128, 128, false), avgMax: 6.0);
EncTest("BC3 encode Farbverlauf+Alpha", TextureCompression.Bc3, Gradient(128, 128, true), avgMax: 6.0);
EncTest("BC1 encode Flächen", TextureCompression.Bc1, Blocks(64, 64), avgMax: 4.0);
EncTest("BC3 encode 61x37", TextureCompression.Bc3, Gradient(61, 37, true), avgMax: 7.0);
// Container round-trip + interop: native EncodeToDds -> ImageMagick must read it back.
DdsInteropTest("DDS-Writer BC1 von Magick lesbar", TextureCompression.Bc1, Gradient(96, 96, false));
DdsInteropTest("DDS-Writer BC3 von Magick lesbar", TextureCompression.Bc3, Gradient(96, 96, true));

Console.WriteLine();
Console.WriteLine(failures == 0
    ? "ERGEBNIS: alle Tests bestanden — nativer Decoder + Encoder + DDS-Container verifiziert."
    : $"ERGEBNIS: {failures} Test(s) FEHLGESCHLAGEN.");

void EncTest(string name, TextureCompression comp, MagickImage source, double avgMax)
{
    try
    {
        int w = (int)source.Width, h = (int)source.Height;
        byte[] orig = source.GetPixels().ToByteArray(PixelMapping.RGBA);
        byte[] enc = BlockCompression.Encode(comp, orig, w, h);
        var dst = new byte[w * h * 4];
        if (!BlockCompression.Decode(comp, enc, w, h, dst)) { Console.WriteLine($"  FAIL  {name}: decode false"); failures++; return; }
        long sum = 0; int max = 0;
        // ignore alpha channel drift for BC1 (it has none); measure RGB (+A for BC3)
        int channels = comp == TextureCompression.Bc3 ? 4 : 3;
        long count = 0;
        for (int i = 0; i < dst.Length; i++)
        {
            if (channels == 3 && (i % 4) == 3) continue;
            int d = Math.Abs(dst[i] - orig[i]); sum += d; max = Math.Max(max, d); count++;
        }
        double avg = (double)sum / count;
        if (avg <= avgMax) Console.WriteLine($"  OK    {name}  [{w}x{h}]  avgAbw={avg:F2} maxAbw={max}");
        else { Console.WriteLine($"  FAIL  {name}  [{w}x{h}]  avgAbw={avg:F2} (>{avgMax}) maxAbw={max}"); failures++; }
    }
    catch (Exception ex) { Console.WriteLine($"  FAIL  {name}: {ex.Message}"); failures++; }
    finally { source.Dispose(); }
}

void DdsInteropTest(string name, TextureCompression comp, MagickImage source)
{
    try
    {
        int w = (int)source.Width, h = (int)source.Height;
        byte[] orig = source.GetPixels().ToByteArray(PixelMapping.RGBA);
        byte[] dds = DdsWriter.EncodeToDds(comp, orig, w, h, mips: true);

        // 1) our own reader accepts our own writer
        var parsed = DdsReader.Read(dds);
        if (!parsed.Success || parsed.Image is null) { Console.WriteLine($"  FAIL  {name}: eigener Reader: {parsed.Issue}"); failures++; return; }
        if (parsed.Image.Width != w || parsed.Image.MipCount < 2) { Console.WriteLine($"  FAIL  {name}: Kopf/Mips falsch ({parsed.Image.Width}x{parsed.Image.Height}, {parsed.Image.MipCount} mips)"); failures++; return; }

        // 2) ImageMagick (independent) accepts our writer and decodes to a sane image
        using var mimg = new MagickImage(dds);
        byte[] refRgba = mimg.GetPixels().ToByteArray(PixelMapping.RGBA);
        byte[] mine = parsed.Image.DecodeLevel(0);
        long sum = 0; long n = 0;
        for (int i = 0; i < mine.Length; i++) { if ((i % 4) == 3 && comp == TextureCompression.Bc1) continue; sum += Math.Abs(mine[i] - refRgba[i]); n++; }
        double avg = (double)sum / n;
        if ((int)mimg.Width == w && (int)mimg.Height == h && avg < 3.0)
            Console.WriteLine($"  OK    {name}  [{w}x{h}, {parsed.Image.MipCount} mips]  Magick↔uns avgAbw={avg:F2}");
        else { Console.WriteLine($"  FAIL  {name}: Magick {mimg.Width}x{mimg.Height}, avgAbw={avg:F2}"); failures++; }
    }
    catch (Exception ex) { Console.WriteLine($"  FAIL  {name}: {ex.Message}"); failures++; }
    finally { source.Dispose(); }
}
return failures == 0 ? 0 : 1;

void Test(string name, MagickFormat fmt, MagickImage source, int tolerance)
{
    try
    {
        int w = (int)source.Width, h = (int)source.Height;

        // Compress to DDS with the reference implementation.
        using var enc = source.Clone();
        enc.Format = MagickFormat.Dds;
        enc.Settings.SetDefine(MagickFormat.Dds, "compression",
            fmt == MagickFormat.Dxt1 ? "dxt1" : "dxt5");
        enc.Settings.SetDefine(MagickFormat.Dds, "mipmaps", "0");
        byte[] dds = enc.ToByteArray();

        // 1) our native decoder
        var parsed = DdsReader.Read(dds);
        if (!parsed.Success || parsed.Image is null)
        {
            Console.WriteLine($"  FAIL  {name}\n        Parser: {parsed.Issue}");
            failures++; return;
        }
        byte[]? mine = parsed.Image.DecodeLevel(0);
        if (mine is null) { Console.WriteLine($"  FAIL  {name}\n        Decode lieferte null"); failures++; return; }

        // 2) the reference decoder on the very same bytes
        using var refImg = new MagickImage(dds);
        byte[] theirs = refImg.GetPixels().ToByteArray(PixelMapping.RGBA)
                        ?? throw new InvalidOperationException("Referenz-Pixel nicht lesbar");

        if (parsed.Image.Width != w || parsed.Image.Height != h)
        {
            Console.WriteLine($"  FAIL  {name}\n        Groesse {parsed.Image.Width}x{parsed.Image.Height}, erwartet {w}x{h}");
            failures++; return;
        }
        if (mine.Length != theirs.Length)
        {
            Console.WriteLine($"  FAIL  {name}\n        Puffergroesse {mine.Length} vs Referenz {theirs.Length}");
            failures++; return;
        }

        long sum = 0; int max = 0, worstAt = -1;
        for (int i = 0; i < mine.Length; i++)
        {
            int d = Math.Abs(mine[i] - theirs[i]);
            sum += d;
            if (d > max) { max = d; worstAt = i; }
        }
        double avg = (double)sum / mine.Length;

        if (max <= tolerance)
            Console.WriteLine($"  OK    {name}  [{w}x{h}, {parsed.Image.Compression}]  maxAbw={max} avgAbw={avg:F2}");
        else
        {
            Console.WriteLine($"  FAIL  {name}  [{w}x{h}]  maxAbw={max} (>{tolerance}) avgAbw={avg:F2} " +
                              $"@px{worstAt / 4} kanal{worstAt % 4}");
            failures++;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  FAIL  {name}\n        Ausnahme: {ex.Message}");
        failures++;
    }
    finally { source.Dispose(); }
}

static MagickImage Gradient(int w, int h, bool alpha)
{
    var px = new byte[w * h * 4];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = (y * w + x) * 4;
            px[o]     = (byte)(255 * x / Math.Max(1, w - 1));
            px[o + 1] = (byte)(255 * y / Math.Max(1, h - 1));
            px[o + 2] = (byte)((x + y) % 256);
            px[o + 3] = alpha ? (byte)(255 * (w - x) / Math.Max(1, w - 1)) : (byte)255;
        }
    return new MagickImage(px, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
}

static MagickImage Blocks(int w, int h)
{
    var px = new byte[w * h * 4];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = (y * w + x) * 4;
            bool on = ((x / 8) + (y / 8)) % 2 == 0;
            px[o] = on ? (byte)220 : (byte)20;
            px[o + 1] = on ? (byte)40 : (byte)180;
            px[o + 2] = on ? (byte)90 : (byte)240;
            px[o + 3] = 255;
        }
    return new MagickImage(px, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
}
