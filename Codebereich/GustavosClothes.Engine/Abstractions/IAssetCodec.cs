using GustavosClothes.Engine.Model;

namespace GustavosClothes.Engine.Abstractions;

/// <summary>
/// Reads one asset format into the <see cref="Asset"/> model, and — when it can — writes it back.
///
/// This is the seam that makes the engine independent of any external tool: today a codec may be
/// backed by a third-party library living in the app layer, tomorrow by a native parser, and
/// nothing above this interface changes. Codecs are registered with an <see cref="AssetCodecRegistry"/>.
/// </summary>
public interface IAssetCodec
{
    /// <summary>Short lower-case format id without a dot ("ydd", "ytd", "yft").</summary>
    string Format { get; }

    /// <summary>Human name for logs and error messages ("GTA Drawable Dictionary").</summary>
    string DisplayName { get; }

    /// <summary>False for read-only codecs; <see cref="Write"/> then throws.</summary>
    bool CanWrite { get; }

    /// <summary>True when this codec recognises the bytes/name as its own format.</summary>
    bool CanRead(ReadOnlySpan<byte> header, string fileName);

    /// <summary>
    /// Parse bytes into the asset model. Implementations must not throw for malformed input —
    /// they return a failed <see cref="CodecResult{T}"/> carrying a diagnosable reason, because a
    /// bulk archive scan must survive a single bad file.
    /// </summary>
    CodecResult<Asset> Read(byte[] data, AssetSource source);

    /// <summary>Serialise the asset back into this format.</summary>
    CodecResult<byte[]> Write(Asset asset);
}

/// <summary>
/// Outcome of a codec operation: either a value, or a failure that says what went wrong, why, and
/// what could be done about it. Codecs never throw for bad data — only for programming errors.
/// </summary>
public readonly struct CodecResult<T>
{
    public T? Value { get; }
    public bool Success { get; }
    public AssetIssue? Issue { get; }

    private CodecResult(T? value, bool success, AssetIssue? issue)
    { Value = value; Success = success; Issue = issue; }

    public static CodecResult<T> Ok(T value) => new(value, true, null);

    public static CodecResult<T> Fail(string code, string message, string cause = "", params string[] actions)
    {
        var issue = new AssetIssue { Severity = IssueSeverity.Error, Code = code, Message = message, Cause = cause };
        issue.Actions.AddRange(actions);
        return new CodecResult<T>(default, false, issue);
    }

    public static CodecResult<T> Fail(AssetIssue issue) => new(default, false, issue);

    /// <summary>The value, or throws with the diagnosable reason. For call sites that cannot continue.</summary>
    public T Require() => Success && Value is not null
        ? Value
        : throw new InvalidOperationException(Issue?.ToString() ?? "Codec operation failed.");
}

/// <summary>
/// Chooses the right codec for a file. Registration order decides priority, so a native codec can
/// be put in front of an adapter-backed one and take over that format with no other code change —
/// which is exactly how each migration stage is meant to land.
/// </summary>
public sealed class AssetCodecRegistry
{
    private readonly List<IAssetCodec> _codecs = new();

    public IReadOnlyList<IAssetCodec> Codecs => _codecs;

    /// <summary>Register a codec at the FRONT, so it wins over anything registered before it.</summary>
    public void RegisterPreferred(IAssetCodec codec) => _codecs.Insert(0, codec);

    /// <summary>Register a codec as a fallback, behind everything already registered.</summary>
    public void RegisterFallback(IAssetCodec codec) => _codecs.Add(codec);

    /// <summary>First codec that recognises these bytes, else null.</summary>
    public IAssetCodec? Resolve(ReadOnlySpan<byte> header, string fileName)
    {
        foreach (var c in _codecs)
            if (c.CanRead(header, fileName)) return c;
        return null;
    }

    /// <summary>First codec registered for a format id, else null.</summary>
    public IAssetCodec? ForFormat(string format)
        => _codecs.FirstOrDefault(c => string.Equals(c.Format, format, StringComparison.OrdinalIgnoreCase));

    /// <summary>Read a file's bytes through whichever codec claims them.</summary>
    public CodecResult<Asset> Read(byte[] data, AssetSource source)
    {
        var header = data.Length >= 16 ? data.AsSpan(0, 16) : data.AsSpan();
        var codec = Resolve(header, source.EntryPath.Length > 0 ? source.EntryPath : source.Container);
        return codec == null
            ? CodecResult<Asset>.Fail("codec.none",
                $"Für '{source}' gibt es keinen passenden Parser.",
                $"Unbekanntes oder nicht unterstütztes Format '{source.Format}'.",
                "Format prüfen", "Als Rohdatei importieren")
            : codec.Read(data, source);
    }
}
