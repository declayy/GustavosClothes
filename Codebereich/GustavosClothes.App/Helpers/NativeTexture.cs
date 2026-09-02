using CodeWalker.GameFiles;
using GustavosClothes.Engine.Codecs.Textures;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Adapter (app layer): reads a CodeWalker <see cref="Texture"/> and decodes it with the NATIVE
/// engine decoder (<see cref="BlockCompression"/>) instead of CodeWalker's DDSIO.
///
/// This is deliberately a bridge, not engine code: it still names the CodeWalker Texture type
/// (that comes from the RPF/YTD parser, replaced in a later stage), but the pixel decoding — the
/// part that used a third-party, "stolen and translated" implementation — is now our own, verified
/// bit-identical against an independent reference. When the native archive/resource parsers land,
/// this adapter is the only place that has to change.
/// </summary>
public static class NativeTexture
{
    /// <summary>Map CodeWalker's stored format onto the native decoder's compression + channel order.</summary>
    private static (TextureCompression comp, bool swapRb)? Map(TextureFormat f) => f switch
    {
        TextureFormat.D3DFMT_DXT1 => (TextureCompression.Bc1, false),
        TextureFormat.D3DFMT_DXT3 => (TextureCompression.Bc2, false),
        TextureFormat.D3DFMT_DXT5 => (TextureCompression.Bc3, false),
        TextureFormat.D3DFMT_ATI1 => (TextureCompression.Bc4, false),
        TextureFormat.D3DFMT_ATI2 => (TextureCompression.Bc5, false),
        TextureFormat.D3DFMT_A8B8G8R8 => (TextureCompression.None, false), // already RGBA byte order
        TextureFormat.D3DFMT_A8R8G8B8 => (TextureCompression.None, true),  // BGRA → swap R/B
        TextureFormat.D3DFMT_X8R8G8B8 => (TextureCompression.None, true),
        _ => null,   // BC7 + exotic formats: not yet native (caller shows a placeholder)
    };

    /// <summary>True when the native path can decode this texture's format.</summary>
    public static bool CanDecode(Texture? tex) => tex != null && Map(tex.Format) != null;

    /// <summary>DDS FourCC label for a stored format, or "" when it isn't a FourCC/BC format.</summary>
    public static string FourCcOf(TextureFormat f) => f switch
    {
        TextureFormat.D3DFMT_DXT1 => "DXT1",
        TextureFormat.D3DFMT_DXT3 => "DXT3",
        TextureFormat.D3DFMT_DXT5 => "DXT5",
        TextureFormat.D3DFMT_ATI1 => "ATI1",
        TextureFormat.D3DFMT_ATI2 => "ATI2",
        TextureFormat.D3DFMT_BC7 => "DX10",
        _ => "",
    };

    /// <summary>
    /// Decode the highest-resolution mip of a CodeWalker texture to tightly packed RGBA bytes.
    /// Returns null for an unsupported format or truncated data (never throws).
    /// </summary>
    public static byte[]? DecodeToRgba(Texture tex, out int width, out int height)
    {
        width = tex.Width; height = tex.Height;
        var map = Map(tex.Format);
        if (map == null || width <= 0 || height <= 0) return null;

        var full = tex.Data?.FullData;
        if (full == null || full.Length == 0) return null;

        var (comp, swapRb) = map.Value;
        int need = BlockCompression.LevelSize(comp, width, height);
        if (full.Length < need) return null;

        var rgba = new byte[width * height * 4];
        if (!BlockCompression.Decode(comp, full.AsSpan(0, need), width, height, rgba))
            return null;

        if (swapRb)
            for (int i = 0; i < rgba.Length; i += 4)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

        return rgba;
    }

    /// <summary>
    /// Decode a CodeWalker texture straight into a Magick image (RGBA). Null when the format is not
    /// yet supported natively. The caller owns the returned image and must dispose it.
    /// </summary>
    public static MagickImage? ToMagickImage(Texture? tex)
    {
        if (tex == null) return null;
        var rgba = DecodeToRgba(tex, out int w, out int h);
        if (rgba == null) return null;
        return new MagickImage(rgba, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGBA));
    }
}
