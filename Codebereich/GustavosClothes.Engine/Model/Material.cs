using System.Numerics;

namespace GustavosClothes.Engine.Model;

/// <summary>The role a texture plays in a material, independent of the shader that consumed it.</summary>
public enum TextureSlot
{
    Diffuse = 0,
    Normal,
    Specular,
    Detail,
    Tint,
    Emissive,
    Environment,
    Other,
}

/// <summary>
/// A material in engine terms: the texture slots plus the handful of numeric parameters that
/// actually change how something looks. The original shader name is preserved so an export can map
/// back to the exact game shader, but nothing upstream has to understand RAGE shader semantics.
/// </summary>
public sealed class Material
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Source shader identifier (e.g. "vehicle_paint1", "ped_default"). Kept for round-trip.</summary>
    public string ShaderName { get; set; } = string.Empty;

    /// <summary>Texture name per slot. Names resolve against <see cref="Asset.Textures"/> or an archive.</summary>
    public Dictionary<TextureSlot, string> Textures { get; } = new();

    /// <summary>Shader parameters that survived abstraction, by original parameter name.</summary>
    public Dictionary<string, Vector4> Parameters { get; } = new();

    /// <summary>True when the material needs alpha blending (glass, foliage, decals).</summary>
    public bool IsTransparent { get; set; }

    /// <summary>True when the material is two-sided (cloth, foliage).</summary>
    public bool IsDoubleSided { get; set; }

    public string? Diffuse => Textures.TryGetValue(TextureSlot.Diffuse, out var t) ? t : null;
}

/// <summary>Pixel layout of a decoded or still-compressed texture.</summary>
public enum TextureFormat
{
    Unknown = 0,
    Rgba32,      // uncompressed, 8 bits per channel
    Bc1,         // DXT1
    Bc2,         // DXT3
    Bc3,         // DXT5
    Bc4,         // single channel
    Bc5,         // two channel, normal maps
    Bc7,         // high quality
}

/// <summary>
/// A texture owned by an asset. Pixel data stays in its stored form (usually block-compressed) and
/// is only decoded on demand — an archive scan that just needs sizes must not pay for decoding
/// thousands of images.
/// </summary>
public sealed class TextureResource
{
    public string Name { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public int MipLevels { get; set; } = 1;
    public TextureFormat Format { get; set; } = TextureFormat.Unknown;

    /// <summary>Raw stored pixels, mip 0 first. Null when the texture is referenced but not loaded.</summary>
    public byte[]? Data { get; set; }

    public bool IsLoaded => Data is { Length: > 0 };
    public bool IsCompressed => Format is not (TextureFormat.Unknown or TextureFormat.Rgba32);

    /// <summary>Rough VRAM cost including mips — the number a texture budget cares about.</summary>
    public long EstimatedBytes
    {
        get
        {
            if (Width <= 0 || Height <= 0) return 0;
            double bpp = Format switch
            {
                TextureFormat.Rgba32 => 32,
                TextureFormat.Bc1 or TextureFormat.Bc4 => 4,
                TextureFormat.Bc2 or TextureFormat.Bc3 or TextureFormat.Bc5 or TextureFormat.Bc7 => 8,
                _ => 32,
            };
            long baseBytes = (long)(Width * Height * bpp / 8);
            return MipLevels > 1 ? (long)(baseBytes * 1.334) : baseBytes;   // mip chain ≈ +33 %
        }
    }
}
