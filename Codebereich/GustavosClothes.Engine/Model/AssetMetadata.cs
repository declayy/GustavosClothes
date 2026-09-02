namespace GustavosClothes.Engine.Model;

/// <summary>
/// Everything about an asset that is worth indexing but is not geometry: where it came from, who
/// made it, what it may be used for, and how it has changed. The archive layer stores these fields
/// in its index so a search never has to open the asset itself.
/// </summary>
public sealed class AssetMetadata
{
    // ── provenance (directive: source-first archive) ─────────────────────────────
    /// <summary>Where the user got it ("GTA V", a pack name, a marketplace, "self-made").</summary>
    public string Origin { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    /// <summary>Licence label. Empty means unknown — which the validator treats as a warning.</summary>
    public string License { get; set; } = string.Empty;

    public DateTimeOffset? AddedAt { get; set; }

    // ── classification ──────────────────────────────────────────────────────────
    public List<string> Tags { get; } = new();

    /// <summary>Free key/value facts a codec extracted and did not want to lose.</summary>
    public Dictionary<string, string> Extra { get; } = new();

    // ── quality / performance, filled in by the analyzer ────────────────────────
    /// <summary>0–100 performance score. Null until the asset has been analyzed.</summary>
    public int? PerformanceScore { get; set; }

    /// <summary>Findings from the last validation run.</summary>
    public List<AssetIssue> Issues { get; } = new();

    // ── version history (directive: every change is a version) ──────────────────
    public List<AssetVersion> Versions { get; } = new();

    public bool HasBlockingIssues => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

public enum IssueSeverity { Info, Warning, Error }

/// <summary>
/// One validation finding. Deliberately carries a cause AND a suggested action — the directive's
/// error rule: never "something went wrong", always what broke and what to do about it.
/// </summary>
public sealed class AssetIssue
{
    public IssueSeverity Severity { get; init; } = IssueSeverity.Warning;

    /// <summary>Stable machine-readable id ("texture.oversized", "mesh.no_uv").</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>What is wrong, in the user's language.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Why it is wrong / what caused it.</summary>
    public string Cause { get; init; } = string.Empty;

    /// <summary>Concrete next steps the UI can offer as buttons.</summary>
    public List<string> Actions { get; } = new();

    public override string ToString() => $"[{Severity}] {Code}: {Message}";
}

/// <summary>
/// A recorded state of the asset. AI- or tool-driven changes store the parameters that produced
/// them so the same result can be reproduced later ("Regenerate") instead of only undone.
/// </summary>
public sealed class AssetVersion
{
    public int Number { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>What produced this version ("import", "optimize", "ai.generate_livery", "manual").</summary>
    public string Operation { get; init; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    /// <summary>Content hash of the asset bytes at this version.</summary>
    public string ContentHash { get; init; } = string.Empty;

    // ── reproducibility (directive 24) ──────────────────────────────────────────
    public string? Prompt { get; init; }
    public string? ModelId { get; init; }
    public long? Seed { get; init; }
    public Dictionary<string, string> Parameters { get; } = new();

    /// <summary>Measured effect of this version, when the operation reported one.</summary>
    public double? SizeDeltaPercent { get; set; }
    public double? PerceptualSimilarity { get; set; }
}
