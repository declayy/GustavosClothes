namespace GustavosClothes.Engine.Model;

/// <summary>What kind of thing an <see cref="Asset"/> represents, independent of the file it came from.</summary>
public enum AssetKind
{
    Unknown = 0,
    Clothing,      // a ped component drawable (jbib, lowr, feet …)
    Prop,          // a placeable object / prop
    Vehicle,
    Weapon,
    Interior,      // MLO
    TextureSet,    // a texture dictionary with no geometry of its own
    Collision,
    Animation,
}

/// <summary>
/// The Universal Asset Model — the engine's single, format-independent representation of an asset.
///
/// Everything above the codec layer (editors, optimizer, validator, renderer, build pipeline, AI)
/// works with THIS type and never with a file format. A codec turns bytes into an <see cref="Asset"/>
/// and back; swapping a codec therefore changes nothing upstream.
///
/// The model is deliberately NON-DESTRUCTIVE: <see cref="Source"/> keeps the provenance of the
/// original bytes so an asset can always be re-read, compared against, or exported without the
/// import having thrown information away.
/// </summary>
public sealed class Asset
{
    /// <summary>Stable identity within a project/archive. Not the file name.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Human-facing name ("jbib_008_u", "adder", "w_ar_carbinerifle").</summary>
    public string Name { get; set; } = string.Empty;

    public AssetKind Kind { get; set; } = AssetKind.Unknown;

    /// <summary>Where the bytes came from — file, archive entry, generated. Never null after import.</summary>
    public AssetSource? Source { get; set; }

    /// <summary>Renderable geometry, ordered by level of detail. Index 0 is the highest detail.</summary>
    public List<LodLevel> Lods { get; } = new();

    /// <summary>Materials referenced by the geometry via <see cref="MeshPart.MaterialIndex"/>.</summary>
    public List<Material> Materials { get; } = new();

    /// <summary>Textures owned by this asset (an embedded dictionary), keyed by their in-game name.</summary>
    public List<TextureResource> Textures { get; } = new();

    /// <summary>Skinning skeleton, when the asset deforms (clothing, peds, some props).</summary>
    public Skeleton? Skeleton { get; set; }

    /// <summary>Physics/collision shapes, independent of the render geometry.</summary>
    public CollisionSet? Collision { get; set; }

    /// <summary>Free-form, indexable facts about the asset (author, licence, tags, game hints).</summary>
    public AssetMetadata Metadata { get; } = new();

    /// <summary>Other assets this one needs in order to work (textures, models, metadata files).</summary>
    public List<AssetDependency> Dependencies { get; } = new();

    /// <summary>Highest-detail geometry, or null when the asset carries no mesh.</summary>
    public LodLevel? HighLod => Lods.Count > 0 ? Lods[0] : null;

    /// <summary>Total triangle count across the highest LOD — the number that matters for budgets.</summary>
    public int TriangleCount => HighLod?.Parts.Sum(p => p.TriangleCount) ?? 0;

    /// <summary>Total vertex count across the highest LOD.</summary>
    public int VertexCount => HighLod?.Parts.Sum(p => p.VertexCount) ?? 0;
}

/// <summary>Where an asset's bytes came from, so nothing is ever silently untraceable.</summary>
public sealed class AssetSource
{
    /// <summary>Absolute path of the containing file, or of the archive holding the entry.</summary>
    public string Container { get; init; } = string.Empty;

    /// <summary>Path inside the archive, when the asset lives in one. Empty for loose files.</summary>
    public string EntryPath { get; init; } = string.Empty;

    /// <summary>Format the bytes were read as ("ydd", "yft", "ytd" …). Lower-case, no dot.</summary>
    public string Format { get; init; } = string.Empty;

    /// <summary>Content hash of the original bytes — identity, dedup and change detection.</summary>
    public string ContentHash { get; init; } = string.Empty;

    public long SizeBytes { get; init; }
    public DateTimeOffset ImportedAt { get; init; } = DateTimeOffset.Now;

    public override string ToString()
        => string.IsNullOrEmpty(EntryPath) ? Container : $"{Container}!{EntryPath}";
}

/// <summary>One level of detail: a set of mesh parts rendered together at a given distance.</summary>
public sealed class LodLevel
{
    /// <summary>0 = highest detail. Matches the engine's LOD ordering, not any file format's.</summary>
    public int Level { get; init; }

    /// <summary>Distance in metres beyond which this level is used. 0 = unspecified.</summary>
    public float Distance { get; set; }

    public List<MeshPart> Parts { get; } = new();
}

/// <summary>A dependency on another asset, discovered at import and kept for the knowledge graph.</summary>
public sealed class AssetDependency
{
    /// <summary>What is needed ("texture", "model", "collision", "metadata").</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Name of the required asset as referenced by the source data.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>True when the referenced asset could not be located during import.</summary>
    public bool Unresolved { get; set; }
}
