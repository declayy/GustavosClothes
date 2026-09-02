namespace GustavosClothes.Engine.Abstractions;

/// <summary>One file inside an archive (or a loose file presented as one).</summary>
public sealed class ArchiveEntry
{
    /// <summary>Full path inside the archive, forward-slashed and lower-case.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>File name including extension.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Extension without the dot, lower-case ("ydd", "ytd").</summary>
    public string Extension { get; init; } = string.Empty;

    /// <summary>Uncompressed size in bytes, 0 when unknown before reading.</summary>
    public long Size { get; init; }

    /// <summary>Absolute path of the archive/container this entry lives in.</summary>
    public string Container { get; init; } = string.Empty;

    public override string ToString() => $"{Container}!{Path}";
}

/// <summary>
/// A read-only source of asset bytes: a game archive, a folder of loose files, or a project's own
/// storage. Enumeration must be cheap and streaming — the archive engine is expected to index
/// hundreds of thousands of entries without holding them, or their data, in memory.
/// </summary>
public interface IArchiveSource : IDisposable
{
    /// <summary>Display name for the UI ("GTA V", "Mein Pack").</summary>
    string Name { get; }

    /// <summary>True once the source is ready to serve entries.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Walk every entry. Implementations stream and must not build a full list internally;
    /// a folder that cannot be read is skipped rather than aborting the whole enumeration.
    /// </summary>
    IEnumerable<ArchiveEntry> Enumerate(CancellationToken ct = default);

    /// <summary>Read one entry's bytes. Null when the entry is gone or unreadable.</summary>
    byte[]? Read(ArchiveEntry entry);

    /// <summary>Find an entry by its in-archive path, or null.</summary>
    ArchiveEntry? Find(string path);
}

/// <summary>
/// Progress of a long-running engine operation. Deliberately not tied to any UI framework so the
/// same operation can report to a window, a log file or the AI agent.
/// </summary>
public readonly record struct EngineProgress(string Stage, int Done, int Total)
{
    public double Fraction => Total > 0 ? (double)Done / Total : 0;
    public override string ToString() => Total > 0 ? $"{Stage} {Done}/{Total}" : Stage;
}
