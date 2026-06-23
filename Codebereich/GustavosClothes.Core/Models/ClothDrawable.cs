using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace GustavosClothes.Core.Models;

public class ClothDrawable : INotifyPropertyChanged
{
    private string _filePath = string.Empty;
    private string _name = string.Empty;
    private DrawableType _type;
    private ClothSex _sex;
    private int _index;
    private bool _isHighHeel;
    private string? _firstPersonModelPath;

    public string FilePath
    {
        get => _filePath;
        set { _filePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(FileName)); }
    }

    [JsonIgnore]
    public string FileName => Path.GetFileName(FilePath);

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); }
    }

    /// <summary>The ORIGINAL in-game / pack name (e.g. "jbib_017_u") before the archive normalized it
    /// to the GC scheme. Needed by the REPLACE build to map a part back to its real vanilla slot —
    /// the normalized Name carries a re-sequenced slot that no longer matches the game.</summary>
    public string? SourceName { get; set; }

    public DrawableType Type
    {
        get => _type;
        set { _type = value; OnPropertyChanged(); }
    }

    public ClothSex Sex
    {
        get => _sex;
        set { _sex = value; OnPropertyChanged(); }
    }

    public int Index
    {
        get => _index;
        set { _index = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); }
    }

    public bool IsHighHeel
    {
        get => _isHighHeel;
        set { _isHighHeel = value; OnPropertyChanged(); }
    }

    private bool _hidesHair;
    /// <summary>Mask/helmet (component "berd") that HIDES the hair → the build emits
    /// pedalternatevariations so base-game + custom hairs correctly switch to bald when worn.
    /// Only meaningful for <see cref="DrawableType.Mask"/> items.</summary>
    public bool HidesHair
    {
        get => _hidesHair;
        set { _hidesHair = value; OnPropertyChanged(); }
    }

    public string? FirstPersonModelPath
    {
        get => _firstPersonModelPath;
        set { _firstPersonModelPath = value; OnPropertyChanged(); }
    }

    private string? _clothPhysicsPath;
    /// <summary>Optional GTA cloth-physics file (.yld) for flowing garments (robes, coats, dresses).
    /// When present it is copied into the build so the cloth simulates in-game.</summary>
    public string? ClothPhysicsModelPath
    {
        get => _clothPhysicsPath;
        set { _clothPhysicsPath = value; OnPropertyChanged(); }
    }

    private int _vertexCount;
    /// <summary>High-LOD skinned vertex count (0 = unknown). Used for the FiveM performance hint.</summary>
    public int VertexCount
    {
        get => _vertexCount;
        set { _vertexCount = value; OnPropertyChanged(); }
    }

    private bool _hasSkin;
    // True when the drawable shows skin (e.g. tops that reveal arms). Controls the GTA naming
    // suffix (_r / _whi instead of _u / _uni) and the YMT propMask/texId — without it such parts
    // render invisible in-game. Auto-detected from the source filename ('..._r.ydd').
    public bool HasSkin
    {
        get => _hasSkin;
        set { _hasSkin = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// GTA convention: skin-showing component models carry a standalone "_r" name token
    /// (race/skin variant), e.g. "jbib_000_r"; non-skin ones use "_u". Token-based so it also
    /// works on our cached copies that append a hash AFTER the suffix ("m_jbib_000_r_1a2b3c4d").
    /// A bare last-character check would misfire on names like "collar" or "leather".
    /// </summary>
    /// <summary>
    /// Canonical "does this part show skin" decision shared by the FILE NAMING (ClothResourceBuilder)
    /// AND the YMT metadata (YmtGenerator), so the exported _u/_r model + _uni/_whi textures always
    /// match the YMT propMask/texId. The LAST explicit r/u token in the component part (the segment
    /// after the final '^') wins over <paramref name="fallback"/> — scanning from the end ignores a
    /// stray "r"/"u" earlier in a pack/DLC name. No token → the stored flag.
    /// </summary>
    public static bool ResolveHasSkin(string? name, bool fallback)
    {
        ReadOnlySpan<char> core = (name ?? string.Empty).AsSpan();
        int caret = core.LastIndexOf('^');
        if (caret >= 0) core = core[(caret + 1)..];
        // Scan tokens right-to-left using '_', '-', ' ' — no Split() or ToLowerInvariant() allocation.
        return ScanRUTokensRtl(core, multiSep: true, fallback);
    }

    public static bool DetectHasSkin(string? path)
    {
        // Span overload of GetFileNameWithoutExtension returns a slice — no string allocation.
        ReadOnlySpan<char> n = Path.GetFileNameWithoutExtension((path ?? string.Empty).AsSpan());
        // FiveM packs embed the component after '^' ("…frakclothing^accs_000_u") — only that part
        // carries the race suffix; the pack/DLC name before it may contain a stray "r" token.
        int caret = n.LastIndexOf('^');
        if (caret >= 0) n = n[(caret + 1)..];
        // The race/skin suffix is the LAST "r"/"u" token. Scan from end without allocating a string[].
        return ScanRUTokensRtl(n, multiSep: false, fallback: false);
    }

    /// <summary>
    /// Returns true (has skin), false (no skin), or null (no r/u token found) for the given name.
    /// Useful when callers need to distinguish "token not present" from "token says no-skin".
    /// Zero allocations — span-based, no ToLowerInvariant or Split.
    /// </summary>
    public static bool? TryDetectSkinToken(string? name)
    {
        ReadOnlySpan<char> n = (name ?? string.Empty).AsSpan();
        int caret = n.LastIndexOf('^');
        if (caret >= 0) n = n[(caret + 1)..];
        return TryScanRUTokensRtl(n, multiSep: true);
    }

    // Scan a span right-to-left for the rightmost "r" or "u" token (case-insensitive).
    // Separators: always '_'; also '-' and ' ' when multiSep is true. Zero allocations.
    // Returns null when no r/u token is found (callers that need 3-value logic use this directly).
    private static bool? TryScanRUTokensRtl(ReadOnlySpan<char> s, bool multiSep)
    {
        int end = s.Length;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            char c = s[i];
            if (c == '_' || (multiSep && (c == '-' || c == ' ')))
            {
                var tok = s[(i + 1)..end];
                if (tok.Equals("r", StringComparison.OrdinalIgnoreCase)) return true;
                if (tok.Equals("u", StringComparison.OrdinalIgnoreCase)) return false;
                end = i;
            }
        }
        var first = s[..end];
        if (first.Equals("r", StringComparison.OrdinalIgnoreCase)) return true;
        if (first.Equals("u", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private static bool ScanRUTokensRtl(ReadOnlySpan<char> s, bool multiSep, bool fallback)
        => TryScanRUTokensRtl(s, multiSep) ?? fallback;

    // Readable short name for lists: the meaningful "jbib_161_u" part after the '^' of a normalized
    // GC name, or the user's own name (e.g. "ADVHose") when it has no '^'. Full Name stays for search.
    [JsonIgnore]
    public string ShortName
    {
        get { var c = Name.LastIndexOf('^'); return c >= 0 && c < Name.Length - 1 ? Name.Substring(c + 1) : Name; }
    }

    [JsonIgnore]
    public string DisplayName => $"[{Index:D3}] {Type.Label()} — {ShortName}";

    public ObservableCollection<ClothTexture> Textures { get; } = new();

    public void SearchForTextures()
    {
        if (string.IsNullOrEmpty(FilePath)) return;

        var dir = Path.GetDirectoryName(FilePath);
        var baseName = Path.GetFileNameWithoutExtension(FilePath);
        if (dir == null) return;

        // Exact name or "name_..." only — a bare StartsWith would also grab the textures of
        // "shirt2" when this drawable is "shirt" (prefix collision between similar names).
        var ytdFiles = Directory.GetFiles(dir, "*.ytd")
            .Where(f =>
            {
                var fn = Path.GetFileNameWithoutExtension(f);
                return fn.Equals(baseName, StringComparison.OrdinalIgnoreCase)
                    || fn.StartsWith(baseName + "_", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(f => f);

        Textures.Clear();
        int i = 0;
        foreach (var ytd in ytdFiles)
            Textures.Add(new ClothTexture { FilePath = ytd, Index = i++ });
    }

    public void SearchForFirstPersonModel()
    {
        if (string.IsNullOrEmpty(FilePath)) return;

        var dir = Path.GetDirectoryName(FilePath);
        var baseName = Path.GetFileNameWithoutExtension(FilePath);
        if (dir == null) return;

        var fpModel = Path.Combine(dir, baseName + "_1.ydd");
        if (File.Exists(fpModel))
            FirstPersonModelPath = fpModel;
    }

    /// <summary>Pick up a sibling cloth-physics file (same base name, .yld) if one exists.</summary>
    public void SearchForClothPhysics()
    {
        if (string.IsNullOrEmpty(FilePath)) return;
        var dir = Path.GetDirectoryName(FilePath);
        var baseName = Path.GetFileNameWithoutExtension(FilePath);
        if (dir == null) return;
        var yld = Path.Combine(dir, baseName + ".yld");
        if (File.Exists(yld)) ClothPhysicsModelPath = yld;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
