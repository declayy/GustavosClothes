using System.Numerics;

namespace GustavosClothes.Engine.Model;

/// <summary>
/// One drawable piece of an asset: a single index/vertex buffer pair with exactly one material.
/// A part is the smallest unit the model editor can show, hide, delete or merge — which is why the
/// engine keeps parts separate instead of welding an asset into one buffer at import time.
/// </summary>
public sealed class MeshPart
{
    /// <summary>Name from the source data when it had one, else a generated "Part 3"-style label.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Index into <see cref="Asset.Materials"/>. -1 when unresolved.</summary>
    public int MaterialIndex { get; set; } = -1;

    public VertexBuffer Vertices { get; set; } = new();

    /// <summary>Triangle list. Every three entries form one triangle.</summary>
    public uint[] Indices { get; set; } = Array.Empty<uint>();

    /// <summary>Author-facing visibility. Hidden parts are excluded from export and preview.</summary>
    public bool Visible { get; set; } = true;

    public BoundingBox Bounds { get; set; }

    public int VertexCount => Vertices.Count;
    public int TriangleCount => Indices.Length / 3;

    /// <summary>Recompute <see cref="Bounds"/> from the current positions.</summary>
    public void RecalculateBounds()
    {
        var pos = Vertices.Positions;
        if (pos.Length == 0) { Bounds = default; return; }
        var min = pos[0]; var max = pos[0];
        for (int i = 1; i < pos.Length; i++)
        {
            min = Vector3.Min(min, pos[i]);
            max = Vector3.Max(max, pos[i]);
        }
        Bounds = new BoundingBox(min, max);
    }
}

/// <summary>
/// Structure-of-arrays vertex storage. Channels are independent arrays so a pass that only needs
/// positions (bounds, collision, decimation) never touches the rest, and unused channels cost
/// nothing. Every populated channel has the same length as <see cref="Positions"/>.
/// </summary>
public sealed class VertexBuffer
{
    public Vector3[] Positions { get; set; } = Array.Empty<Vector3>();
    public Vector3[] Normals { get; set; } = Array.Empty<Vector3>();

    /// <summary>xyz = tangent, w = bitangent sign.</summary>
    public Vector4[] Tangents { get; set; } = Array.Empty<Vector4>();

    /// <summary>UV channels, 0 = the diffuse/primary set. Most GTA assets use one or two.</summary>
    public List<Vector2[]> TexCoords { get; } = new();

    /// <summary>Vertex colours as RGBA bytes; GTA uses these for blending and per-vertex AO.</summary>
    public byte[]? ColorsRgba { get; set; }

    /// <summary>Bone indices for skinning, four per vertex.</summary>
    public byte[]? BlendIndices { get; set; }

    /// <summary>Bone weights for skinning, four per vertex, normalised to 255.</summary>
    public byte[]? BlendWeights { get; set; }

    public int Count => Positions.Length;
    public bool IsSkinned => BlendIndices is { Length: > 0 } && BlendWeights is { Length: > 0 };
    public bool HasNormals => Normals.Length == Positions.Length && Positions.Length > 0;
    public Vector2[]? PrimaryUv => TexCoords.Count > 0 ? TexCoords[0] : null;
}

/// <summary>Axis-aligned bounds in the asset's local space.</summary>
public readonly record struct BoundingBox(Vector3 Min, Vector3 Max)
{
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;

    /// <summary>Radius of the sphere enclosing this box — what a viewport needs to frame the asset.</summary>
    public float Radius => Size.Length() * 0.5f;

    public static BoundingBox Union(BoundingBox a, BoundingBox b)
        => new(Vector3.Min(a.Min, b.Min), Vector3.Max(a.Max, b.Max));
}
