using System.Buffers.Binary;
using GustavosClothes.Engine.Model;

namespace GustavosClothes.Engine.Codecs.Textures;

/// <summary>A decoded DDS: dimensions, stored format, and the raw mip chain.</summary>
public sealed class DdsImage
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int MipCount { get; init; }
    public TextureCompression Compression { get; init; }

    /// <summary>Stored bytes of each mip level, level 0 first.</summary>
    public IReadOnlyList<byte[]> Levels { get; init; } = Array.Empty<byte[]>();

    /// <summary>Decode a mip level to tightly packed RGBA. Returns null when the level is missing.</summary>
    public byte[]? DecodeLevel(int level = 0)
    {
        if (level < 0 || level >= Levels.Count) return null;
        int w = Math.Max(1, Width >> level), h = Math.Max(1, Height >> level);
        var rgba = new byte[w * h * 4];
        return BlockCompression.Decode(Compression, Levels[level], w, h, rgba) ? rgba : null;
    }
}

/// <summary>
/// Native DDS container reader — the engine's own entry point into texture data, replacing the
/// third-party decoder the app used to lean on.
///
/// Handles the classic DDS header plus the DX10 extension header, and the FourCC formats GTA V
/// actually ships (DXT1/3/5, ATI1/BC4, ATI2/BC5) as well as plain 32-bit RGBA/BGRA. Unknown
/// formats are reported as a diagnosable failure instead of being guessed at.
/// </summary>
public static class DdsReader
{
    private const uint MagicDds = 0x20534444;   // "DDS "

    public static bool LooksLikeDds(ReadOnlySpan<byte> data)
        => data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == MagicDds;

    /// <summary>Parse a .dds byte stream. Never throws for malformed input.</summary>
    public static DdsResult Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 128 || !LooksLikeDds(data))
            return DdsResult.Fail("dds.magic", "Datei ist kein DDS-Bild.",
                "Die Signatur 'DDS ' fehlt am Dateianfang.");

        // DDS_HEADER is 124 bytes after the 4-byte magic; fields are little-endian.
        int height = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4));
        int width  = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
        int mips   = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28, 4));
        if (mips <= 0) mips = 1;

        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
            return DdsResult.Fail("dds.dimensions", $"Unplausible Bildgröße {width}×{height}.",
                "Der DDS-Header enthält ungültige Abmessungen.", "Datei erneut exportieren");

        // DDS_PIXELFORMAT starts at offset 76 (4 magic + 72 into the header).
        uint pfFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(80, 4));
        uint fourCc  = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(84, 4));
        uint rgbBits = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(88, 4));

        int dataOffset = 128;
        TextureCompression comp;

        const uint DDPF_FOURCC = 0x4;
        const uint DDPF_RGB    = 0x40;

        if ((pfFlags & DDPF_FOURCC) != 0)
        {
            switch (fourCc)
            {
                case 0x31545844: comp = TextureCompression.Bc1; break;   // DXT1
                case 0x33545844: comp = TextureCompression.Bc2; break;   // DXT3
                case 0x35545844: comp = TextureCompression.Bc3; break;   // DXT5
                case 0x31495441: comp = TextureCompression.Bc4; break;   // ATI1
                case 0x32495441: comp = TextureCompression.Bc5; break;   // ATI2
                case 0x30315844:                                          // DX10 — read the extra header
                {
                    if (data.Length < 148)
                        return DdsResult.Fail("dds.dx10", "DX10-Header ist unvollständig.", "Datei zu kurz.");
                    uint dxgi = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(128, 4));
                    dataOffset = 148;
                    comp = dxgi switch
                    {
                        // DXGI_FORMAT values, typeless/unorm/srgb variants collapse to the same layout.
                        70 or 71 or 72 => TextureCompression.Bc1,
                        73 or 74 or 75 => TextureCompression.Bc2,
                        76 or 77 or 78 => TextureCompression.Bc3,
                        79 or 80 or 81 => TextureCompression.Bc4,
                        82 or 83 or 84 => TextureCompression.Bc5,
                        97 or 98 or 99 => TextureCompression.Bc7,
                        28 or 29 or 87 or 88 => TextureCompression.None,
                        _ => (TextureCompression)(-1),
                    };
                    if ((int)comp < 0)
                        return DdsResult.Fail("dds.dxgi", $"DXGI-Format {dxgi} wird noch nicht unterstützt.",
                            "Der native Textur-Decoder kennt dieses Format nicht.",
                            "Als BC3/DXT5 exportieren");
                    break;
                }
                default:
                    return DdsResult.Fail("dds.fourcc",
                        $"Kompression '{FourCcText(fourCc)}' wird noch nicht unterstützt.",
                        "Unbekannter FourCC im DDS-Header.", "Als BC3/DXT5 exportieren");
            }
        }
        else if ((pfFlags & DDPF_RGB) != 0 && rgbBits == 32)
        {
            comp = TextureCompression.None;
        }
        else
        {
            return DdsResult.Fail("dds.pixelformat", "Unbekanntes DDS-Pixelformat.",
                $"Flags 0x{pfFlags:X}, {rgbBits} Bit pro Pixel.", "Als BC3/DXT5 exportieren");
        }

        if (comp == TextureCompression.Bc7)
            return DdsResult.Fail("dds.bc7", "BC7 wird noch nicht dekodiert.",
                "Der native BC7-Decoder ist noch nicht implementiert.", "Als BC3/DXT5 exportieren");

        // Slice the mip chain. A file that claims more mips than it carries is truncated to what
        // is really there rather than failing — a partial texture still previews usefully.
        var levels = new List<byte[]>(mips);
        int off = dataOffset;
        for (int i = 0; i < mips; i++)
        {
            int w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            int size = BlockCompression.LevelSize(comp, w, h);
            if (off + size > data.Length) break;
            levels.Add(data.Slice(off, size).ToArray());
            off += size;
        }

        if (levels.Count == 0)
            return DdsResult.Fail("dds.nodata", "Die DDS-Datei enthält keine Bilddaten.",
                "Nach dem Header folgen keine vollständigen Mip-Daten.");

        return DdsResult.Ok(new DdsImage
        {
            Width = width, Height = height, MipCount = levels.Count,
            Compression = comp, Levels = levels,
        });
    }

    /// <summary>Map the container's compression onto the asset model's texture format.</summary>
    public static TextureFormat ToModelFormat(TextureCompression c) => c switch
    {
        TextureCompression.Bc1 => TextureFormat.Bc1,
        TextureCompression.Bc2 => TextureFormat.Bc2,
        TextureCompression.Bc3 => TextureFormat.Bc3,
        TextureCompression.Bc4 => TextureFormat.Bc4,
        TextureCompression.Bc5 => TextureFormat.Bc5,
        TextureCompression.Bc7 => TextureFormat.Bc7,
        TextureCompression.None => TextureFormat.Rgba32,
        _ => TextureFormat.Unknown,
    };

    private static string FourCcText(uint cc)
    {
        Span<char> s = stackalloc char[4];
        for (int i = 0; i < 4; i++)
        {
            char ch = (char)((cc >> (8 * i)) & 0xFF);
            s[i] = char.IsControl(ch) ? '?' : ch;
        }
        return new string(s);
    }
}

/// <summary>Result of a DDS parse: an image, or a diagnosable reason it failed.</summary>
public readonly struct DdsResult
{
    public DdsImage? Image { get; }
    public bool Success { get; }
    public AssetIssue? Issue { get; }

    private DdsResult(DdsImage? img, bool ok, AssetIssue? issue) { Image = img; Success = ok; Issue = issue; }

    public static DdsResult Ok(DdsImage img) => new(img, true, null);

    public static DdsResult Fail(string code, string message, string cause, params string[] actions)
    {
        var issue = new AssetIssue { Severity = IssueSeverity.Error, Code = code, Message = message, Cause = cause };
        issue.Actions.AddRange(actions);
        return new DdsResult(null, false, issue);
    }
}
