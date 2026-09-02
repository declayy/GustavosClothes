using System.Numerics;

namespace GustavosClothes.Engine.Model;

/// <summary>
/// A skinning skeleton. Bones are stored flat with parent indices rather than as a linked tree —
/// that is what both the GPU skinning path and the compatibility checks want, and it makes a
/// skeleton trivially comparable between two assets (the "does this garment fit this ped?" test).
/// </summary>
public sealed class Skeleton
{
    public List<Bone> Bones { get; } = new();

    /// <summary>Bone lookup by name; built on demand and invalidated by <see cref="Invalidate"/>.</summary>
    private Dictionary<string, int>? _byName;

    public int IndexOf(string boneName)
    {
        _byName ??= BuildIndex();
        return _byName.TryGetValue(boneName, out var i) ? i : -1;
    }

    public Bone? Find(string boneName)
    {
        int i = IndexOf(boneName);
        return i >= 0 ? Bones[i] : null;
    }

    public void Invalidate() => _byName = null;

    private Dictionary<string, int> BuildIndex()
    {
        var d = new Dictionary<string, int>(Bones.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Bones.Count; i++) d[Bones[i].Name] = i;
        return d;
    }

    /// <summary>
    /// Share of this skeleton's bones that also exist in <paramref name="other"/>. The clothing
    /// pipeline uses it to warn before a garment is bound to an incompatible ped instead of letting
    /// it deform wrongly in game.
    /// </summary>
    public double CompatibilityWith(Skeleton other)
    {
        if (Bones.Count == 0) return 0;
        int hit = Bones.Count(b => other.IndexOf(b.Name) >= 0);
        return (double)hit / Bones.Count;
    }
}

/// <summary>One joint. <see cref="ParentIndex"/> is -1 for a root bone.</summary>
public sealed class Bone
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Game-side bone id (RAGE uses hashed tags); kept so an export can restore it.</summary>
    public ushort Tag { get; set; }

    public int ParentIndex { get; set; } = -1;

    public Vector3 Translation { get; set; }
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public Vector3 Scale { get; set; } = Vector3.One;

    public bool IsRoot => ParentIndex < 0;

    /// <summary>Local transform of this bone relative to its parent.</summary>
    public Matrix4x4 LocalTransform =>
        Matrix4x4.CreateScale(Scale) *
        Matrix4x4.CreateFromQuaternion(Rotation) *
        Matrix4x4.CreateTranslation(Translation);
}

/// <summary>
/// Collision shapes, kept apart from render geometry because they are authored, optimised and
/// validated on completely different criteria.
/// </summary>
public sealed class CollisionSet
{
    public List<CollisionShape> Shapes { get; } = new();
    public BoundingBox Bounds { get; set; }
}

public enum CollisionShapeKind { Mesh, Box, Sphere, Capsule, Cylinder }

/// <summary>One collision primitive or collision mesh.</summary>
public sealed class CollisionShape
{
    public CollisionShapeKind Kind { get; set; } = CollisionShapeKind.Mesh;

    /// <summary>Surface/material id driving footstep sounds, bullet impacts and friction in game.</summary>
    public string SurfaceType { get; set; } = string.Empty;

    /// <summary>Vertices for <see cref="CollisionShapeKind.Mesh"/>; ignored for primitives.</summary>
    public Vector3[] Vertices { get; set; } = Array.Empty<Vector3>();

    /// <summary>Triangle indices for <see cref="CollisionShapeKind.Mesh"/>.</summary>
    public uint[] Indices { get; set; } = Array.Empty<uint>();

    /// <summary>Primitive placement/dimensions; unused for meshes.</summary>
    public Vector3 Center { get; set; }
    public Vector3 Extents { get; set; }
    public float Radius { get; set; }

    public int TriangleCount => Indices.Length / 3;
}
