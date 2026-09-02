using System.Buffers.Binary;

namespace GustavosClothes.Engine.Codecs.Textures;

/// <summary>
/// Native DDS container writer — the counterpart to <see cref="DdsReader"/>. Wraps already-encoded
/// block data (from <see cref="BlockCompression.Encode"/>) in a standard 128-byte DDS header so the
/// engine can produce .dds files without any third-party writer.
/// </summary>
public static class DdsWriter
{
    private const uint MagicDds = 0x20534444;

    // DDS_HEADER.dwFlags
    private const uint CAPS = 0x1, HEIGHT = 0x2, WIDTH = 0x4, PIXELFORMAT = 0x1000,
                       MIPMAPCOUNT = 0x20000, LINEARSIZE = 0x80000;
    private const uint DDPF_FOURCC = 0x4, DDPF_RGB = 0x40, DDPF_ALPHAPIXELS = 0x1;
    private const uint DDSCAPS_COMPLEX = 0x8, DDSCAPS_TEXTURE = 0x1000, DDSCAPS_MIPMAP = 0x400000;

    /// <summary>Assemble a .dds byte array from a mip chain (level 0 first) of the given compression.</summary>
    public static byte[] Write(TextureCompression comp, int width, int height, IReadOnlyList<byte[]> levels)
    {
        if (levels.Count == 0) throw new ArgumentException("No mip levels supplied.", nameof(levels));

        int total = 128;
        foreach (var l in levels) total += l.Length;
        var buf = new byte[total];
        var s = buf.AsSpan();

        BinaryPrimitives.WriteUInt32LittleEndian(s, MagicDds);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(4, 4), 124);                 // dwSize
        uint flags = CAPS | HEIGHT | WIDTH | PIXELFORMAT | LINEARSIZE
                   | (levels.Count > 1 ? MIPMAPCOUNT : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(12, 4), (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(20, 4), (uint)BlockCompression.LevelSize(comp, width, height));
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(28, 4), (uint)levels.Count); // dwMipMapCount

        // DDS_PIXELFORMAT at offset 76.
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(76, 4), 32);                 // pf dwSize
        bool fourcc = comp != TextureCompression.None;
        if (fourcc)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(80, 4), DDPF_FOURCC);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(84, 4), FourCc(comp));
        }
        else
        {
            // 32-bit RGBA (rare path). Masks describe R8G8B8A8 byte order.
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(80, 4), DDPF_RGB | DDPF_ALPHAPIXELS);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(88, 4), 32);             // rgb bit count
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(92, 4), 0x000000FF);     // R mask
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(96, 4), 0x0000FF00);     // G mask
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(100, 4), 0x00FF0000);    // B mask
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(104, 4), 0xFF000000);    // A mask
        }

        uint caps = DDSCAPS_TEXTURE | (levels.Count > 1 ? DDSCAPS_COMPLEX | DDSCAPS_MIPMAP : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(108, 4), caps);

        int off = 128;
        foreach (var l in levels) { l.CopyTo(buf, off); off += l.Length; }
        return buf;
    }

    /// <summary>Encode a full mip chain from a single RGBA image and write it as .dds.</summary>
    public static byte[] EncodeToDds(TextureCompression comp, ReadOnlySpan<byte> rgba, int width, int height, bool mips = true)
    {
        var levels = new List<byte[]>();
        levels.Add(BlockCompression.Encode(comp, rgba, width, height));
        if (mips)
        {
            var cur = rgba.ToArray(); int w = width, h = height;
            while (w > 1 || h > 1)
            {
                cur = BlockCompression.Downscale2(cur, w, h, out int nw, out int nh);
                w = nw; h = nh;
                levels.Add(BlockCompression.Encode(comp, cur, w, h));
            }
        }
        return Write(comp, width, height, levels);
    }

    private static uint FourCc(TextureCompression c) => c switch
    {
        TextureCompression.Bc1 => 0x31545844, // DXT1
        TextureCompression.Bc2 => 0x33545844, // DXT3
        TextureCompression.Bc3 => 0x35545844, // DXT5
        TextureCompression.Bc4 => 0x31495441, // ATI1
        TextureCompression.Bc5 => 0x32495441, // ATI2
        _ => throw new NotSupportedException($"No FourCC for {c}."),
    };
}
