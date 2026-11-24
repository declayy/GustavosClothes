using System.IO;
using GustavosClothes.Core.Models;
using Newtonsoft.Json;

namespace GustavosClothes.App.Helpers;

public class ArchiveEntry
{
    public string Name { get; set; } = string.Empty;
    public string? SourceName { get; set; }   // original vanilla/pack name (for the REPLACE build)
    public int Type { get; set; }
    public int Sex { get; set; }
    public int Index { get; set; }
    public string Ydd { get; set; } = string.Empty;        // absolute path
    public List<string> Textures { get; set; } = new();    // absolute paths
    public bool IsCustom { get; set; }
    public bool HasSkin { get; set; }
    public bool IsHighHeel { get; set; }
    public int VertexCount { get; set; }
}

/// <summary>
/// Persistent clothing archive. Standard GTA clothing is extracted once and reused forever;
/// custom drawables the user adds are copied in and persist across sessions. Backed by a JSON
/// manifest so everything is instantly available on the next launch — no GTA re-scan needed.
/// </summary>
public static class ArchiveService
{
    private static readonly string Root =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     "GustavosClothes", "archive");
    public static readonly string StandardDir = Path.Combine(Root, "standard");
    public static readonly string CustomDir   = Path.Combine(Root, "custom");
    // One folder per user item: model.ydd + a.ytd..z.ytd + item.json (REDESIGN P2 layout).
    public static readonly string ItemsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "items");

    /// <summary>True if the path belongs to a USER item (edited copy or import) — i.e. not vanilla.</summary>
    public static bool IsUserItemPath(string? path)
        => !string.IsNullOrEmpty(path)
           && (path.StartsWith(CustomDir, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(ItemsDir, StringComparison.OrdinalIgnoreCase));
    private static readonly string ManifestPath = Path.Combine(Root, "index.json");  // legacy (read-only migration)
    private static readonly string BinPath      = Path.Combine(Root, "index.bin");   // current compact binary format

    private static List<ArchiveEntry>? _entries;

    // Serialises all access to the static manifest: the background GTA extraction adds standard items
    // on a worker thread while the UI thread reads/edits the same list — without this the concurrent
    // access could throw "Collection was modified" or corrupt the manifest. Monitor is reentrant, so
    // public methods can safely call one another (e.g. AddCustom → AddCustomNoSave → Save).
    private static readonly object _gate = new();

    // Path → entry index for O(1) lookups. The list used to be scanned linearly on every
    // Update*/Remove/AddStandard, which is O(n²) across a bulk import or batch edit of a ~6000-entry
    // manifest. The index points at the SAME entry objects the list holds, so the Update* methods
    // (which mutate a field, not the Ydd key) keep it valid automatically; only add/remove touch it.
    private static Dictionary<string, ArchiveEntry>? _index;

    private static List<ArchiveEntry> Entries
    {
        get
        {
            if (_entries == null)
            {
                try
                {
                    // Prefer the compact binary manifest; fall back to the legacy index.json once (it
                    // gets rewritten as index.bin on the next save → automatic migration).
                    _entries = File.Exists(BinPath)
                        ? ReadBinary(BinPath)
                        : File.Exists(ManifestPath)
                            ? JsonConvert.DeserializeObject<List<ArchiveEntry>>(File.ReadAllText(ManifestPath)) ?? new()
                            : new();
                }
                catch { _entries = new(); }
                _index = null;   // rebuild the index for the freshly loaded list
            }
            return _entries;
        }
    }

    private static Dictionary<string, ArchiveEntry> Index
    {
        get
        {
            if (_index == null)
            {
                _index = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in Entries) _index[e.Ydd] = e;   // last wins if a path somehow repeats
            }
            return _index;
        }
    }

    private static ArchiveEntry? Find(string yddPath)
        => Index.TryGetValue(yddPath, out var e) ? e : null;

    private static void AddEntry(ArchiveEntry e)
    {
        Entries.Add(e);
        Index[e.Ydd] = e;
    }

    // Remove the (unique-path) entry for this Ydd. Returns 1 if removed. O(1) lookup; the List.Remove
    // is O(n) but only runs when an entry actually existed (re-import / removal), not on every add.
    private static int RemoveEntryByYdd(string yddPath, Func<ArchiveEntry, bool>? predicate = null)
    {
        if (Index.TryGetValue(yddPath, out var e) && (predicate == null || predicate(e)))
        {
            Entries.Remove(e);
            Index.Remove(yddPath);
            return 1;
        }
        return 0;
    }

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(StandardDir);
        Directory.CreateDirectory(CustomDir);
        Directory.CreateDirectory(ItemsDir);
    }

    // Immediate, durable write — compact binary, replaced atomically via a temp file. Used by the
    // infrequent, must-not-lose operations (bulk import, add/remove/edit, Commit).
    private static void Save()
    {
        lock (_existenceLock) _existenceCache = null;   // archive files changed → next GetDrawables() rescans
        try
        {
            Directory.CreateDirectory(Root);
            var tmp = BinPath + ".tmp";
            WriteBinary(tmp, Entries);
            File.Move(tmp, BinPath, overwrite: true);   // near-atomic replace (no half-written manifest)
            _dirty = false;
        }
        catch { }
    }

    // High-frequency edits (per-row Type/Sex/HasSkin/HighHeel toggles) used to rewrite the WHOLE
    // manifest synchronously on the UI thread every single time. Now they just mark dirty and a single
    // trailing-debounced write coalesces a burst of edits into one — no UI jank on a big archive.
    private static volatile bool _dirty;
    private static System.Threading.Timer? _flushTimer;

    private static void SaveCoalesced()
    {
        _dirty = true;
        _flushTimer ??= new System.Threading.Timer(_ => Flush(), null,
            System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        _flushTimer.Change(500, System.Threading.Timeout.Infinite);
    }

    /// <summary>Force any pending coalesced manifest write to disk now. Call on app exit so the last
    /// metadata edits aren't lost if the user closes within the debounce window.</summary>
    public static void Flush()
    {
        lock (_gate) { if (_dirty) Save(); }
    }

    // ── Binary manifest (compact, fast — replaces multi-MB indented JSON) ──────
    private const uint BinMagic = 0x31414347;   // 'GCA1'

    private static void WriteBinary(string path, List<ArchiveEntry> entries)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, System.Text.Encoding.UTF8);
        bw.Write(BinMagic);
        bw.Write(1);                 // format version
        bw.Write(entries.Count);
        foreach (var e in entries)
        {
            bw.Write(e.Name ?? "");
            bw.Write(e.SourceName ?? "");      // "" round-trips back to null on read
            bw.Write(e.Type);
            bw.Write(e.Sex);
            bw.Write(e.Index);
            bw.Write(e.Ydd ?? "");
            var tex = e.Textures ?? new List<string>();
            bw.Write(tex.Count);
            foreach (var t in tex) bw.Write(t ?? "");
            bw.Write(e.IsCustom);
            bw.Write(e.HasSkin);
            bw.Write(e.IsHighHeel);
            bw.Write(e.VertexCount);
        }
    }

    private static List<ArchiveEntry> ReadBinary(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, System.Text.Encoding.UTF8);
        if (br.ReadUInt32() != BinMagic) throw new InvalidDataException("Not a GC archive manifest.");
        _ = br.ReadInt32();          // format version (only 1 so far)
        int count = br.ReadInt32();
        if (count < 0 || count > 5_000_000) throw new InvalidDataException("Implausible entry count.");
        var list = new List<ArchiveEntry>(count);
        for (int i = 0; i < count; i++)
        {
            var e = new ArchiveEntry
            {
                Name       = br.ReadString(),
                SourceName = NullIfEmpty(br.ReadString()),
                Type       = br.ReadInt32(),
                Sex        = br.ReadInt32(),
                Index      = br.ReadInt32(),
                Ydd        = br.ReadString(),
            };
            int tc = br.ReadInt32();
            for (int j = 0; j < tc; j++) e.Textures.Add(br.ReadString());
            e.IsCustom    = br.ReadBoolean();
            e.HasSkin     = br.ReadBoolean();
            e.IsHighHeel  = br.ReadBoolean();
            e.VertexCount = br.ReadInt32();
            list.Add(e);
        }
        return list;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    // Bumped when the extraction format changes so old archives get rebuilt once.
    // v2 = first multi-DLC attempt. v3 = fixed dedup. v4 = match by full path. v5 = skip
    // first-person (_1) variants. v6 = drop non-skinned component meshes (the "grey square" items).
    // v7 = drop near-empty skinned placeholders (the "no top" jbib slots / proxy meshes).
    // 8 = per-category sub-folders + normalized GC naming (mp_f_freemode_01_mp_f_GC2^accs_001_u).
    // Bumping this makes the next "GTA V laden" auto-ClearStandard old flat-named files and rebuild.
    public const int CurrentSchema = 8;
    private static readonly string VersionPath = Path.Combine(Root, "schema.txt");

    public static bool IsCurrentSchema
    {
        get
        {
            try
            {
                return File.Exists(VersionPath)
                    && int.TryParse(File.ReadAllText(VersionPath).Trim(), out var v)
                    && v >= CurrentSchema;
            }
            catch { return false; }
        }
    }

    public static void MarkSchemaCurrent()
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(VersionPath, CurrentSchema.ToString());
        }
        catch { }
    }

    /// <summary>Remove all STANDARD (non-custom) entries + files so a fresh full scan can rebuild them. Custom items are untouched.</summary>
    public static void ClearStandard()
    {
        lock (_gate)
        {
            try
            {
                if (Directory.Exists(StandardDir)) Directory.Delete(StandardDir, recursive: true);
                Directory.CreateDirectory(StandardDir);
            }
            catch { }
            Entries.RemoveAll(e => !e.IsCustom);
            _index = null;   // bulk removal → rebuild the index lazily on next access
            Save();
        }
    }

    /// <summary>Remove all CUSTOM/user items (pack imports + edited items) + their files so the user
    /// can cleanly RE-import a pack without piling up duplicate slots — while keeping the slow standard
    /// GTA extraction intact (the mirror of <see cref="ClearStandard"/>).</summary>
    public static void ClearCustom()
    {
        lock (_gate)
        {
            foreach (var dir in new[] { CustomDir, ItemsDir })
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                    Directory.CreateDirectory(dir);
                }
                catch { }
            }
            // IsUserItemPath covers both the flat CustomDir imports and the items/<name>/ edited items;
            // the legacy IsCustom flag is also honoured so nothing user-made survives.
            Entries.RemoveAll(e => e.IsCustom || IsUserItemPath(e.Ydd));
            _index = null;   // bulk removal → rebuild the index lazily on next access
            Save();
        }
    }

    /// <summary>
    /// FULL reset: deletes the entire archive (standard + custom + user items + manifest + schema)
    /// so the next "Load GTA V" rebuilds everything from scratch. Irreversible — custom items and
    /// edited items are removed too. Use <see cref="ClearStandard"/> to keep custom items.
    /// </summary>
    public static void ResetAll()
    {
        lock (_gate)
        {
            _entries = new();
            _index = null;
            foreach (var dir in new[] { Root, ItemsDir })
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
                catch { }
            }
            EnsureDirs();
        }
    }

    public static bool HasStandard(ClothSex sex)
    {
        lock (_gate) return Entries.Any(e => !e.IsCustom && e.Sex == (int)sex);
    }

    /// <summary>True if ANY standard archive exists on disk (either sex), regardless of schema. When
    /// true the library loads from disk instantly and the preview reads its files directly, so the
    /// slow GTA-V RPF scan can be DEFERRED until actually needed (opening the 3D preview / re-extracting).
    /// NOTE: schema is deliberately NOT required here — an old-schema archive is still perfectly usable
    /// for a fast launch; the schema migration (re-extract to the GC layout) happens lazily on the next
    /// "GTA V laden", not at startup. (Requiring current schema made every launch slow until the user
    /// happened to re-extract.)</summary>
    public static bool HasUsableArchive()
        => HasStandard(ClothSex.Male) || HasStandard(ClothSex.Female);

    /// <summary>The distinct component types already extracted to the standard archive for a sex.</summary>
    public static HashSet<int> StandardTypes(ClothSex sex)
    {
        lock (_gate)
        {
            var result = new HashSet<int>();
            foreach (var e in Entries)
                if (!e.IsCustom && e.Sex == (int)sex)
                    result.Add(e.Type);
            return result;
        }
    }

    /// <summary>Add a freshly-extracted standard drawable to the archive (files already in StandardDir).</summary>
    public static void AddStandard(ClothDrawable d)
    {
        lock (_gate)
        {
            // O(1) presence check via the index (was a linear Any() per item → O(n²) over a full extract).
            if (Find(d.FilePath) is { IsCustom: false }) return;
            AddEntry(ToEntry(d, isCustom: false));
        }
    }

    /// <summary>Copy a custom drawable (+textures) into the archive so it persists.</summary>
    public static ClothDrawable AddCustom(string yddPath, ClothSex sex, DrawableType type)
    {
        lock (_gate)
        {
            var d = AddCustomNoSave(yddPath, sex, type, null);
            Save();
            return d;
        }
    }

    /// <summary>
    /// Bulk import (e.g. a whole FiveM clothing pack) — copies + pairs textures for every item but
    /// writes the archive index ONLY ONCE at the end. A per-item Save() made large packs O(n²) and
    /// effectively froze. Folder texture listings are cached per directory so a 2400-item pack
    /// doesn't re-enumerate a 7000-file folder thousands of times. Returns the imported drawables.
    /// </summary>
    public static List<ClothDrawable> AddCustomBulk(
        IEnumerable<(string ydd, ClothSex sex, DrawableType type)> items,
        IProgress<(int done, int total, string name)>? progress = null,
        IList<string>? failures = null)
    {
        EnsureDirs();
        var list   = items.ToList();
        var result = new List<ClothDrawable>(list.Count);
        var dirYtdCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var slotCounter = new Dictionary<(int, int), int>();   // next GC slot per (sex, type)
        int done = 0;
        lock (_gate)
        {
            foreach (var (ydd, sex, type) in list)
            {
                // Per-item isolation so one bad .ydd can't abort the whole pack — but record WHY it
                // failed instead of swallowing it, so "0 imported" can tell the user the real reason
                // (locked file, bad model, out of disk) rather than silently showing nothing.
                try { result.Add(AddCustomNoSave(ydd, sex, type, dirYtdCache, slotCounter)); }
                catch (Exception ex)
                {
                    failures?.Add($"{Path.GetFileName(ydd)}: {ex.GetType().Name} — {ex.Message}");
                }
                done++;
                if (done % 20 == 0 || done == list.Count)
                    progress?.Report((done, list.Count, Path.GetFileNameWithoutExtension(ydd)));
            }
            Save();   // write the index exactly once
        }
        return result;
    }

    private static ClothDrawable AddCustomNoSave(string yddPath, ClothSex sex, DrawableType type,
                                                 Dictionary<string, string[]>? dirYtdCache,
                                                 Dictionary<(int sex, int type), int>? slotCounter = null)
    {
        EnsureDirs();
        var srcName = Path.GetFileNameWithoutExtension(yddPath);
        bool hasSkin = ClothDrawable.DetectHasSkin(yddPath);   // from the ORIGINAL file name

        // Normalize into the SAME clean GC scheme + per-category sub-folder as the standard archive,
        // so custom imports extend the archive consistently:  mp_f_freemode_01_mp_f_GC2^accs_034_u
        var ped     = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
        var gcDlc   = sex == ClothSex.Male ? "mp_m_GC2" : "mp_f_GC2";
        var token   = type.GtaToken();                         // jbib, accs, p_head, …
        bool isProp = type.IsProp();
        var pedBase = isProp ? $"{ped}_p" : ped;
        var raceSfx = isProp ? "" : (hasSkin ? "_r" : "_u");
        int slot    = NextCustomSlot(sex, type, slotCounter);  // continues AFTER existing items
        var baseName = $"{pedBase}_{gcDlc}^{token}_{slot:D3}{raceSfx}";

        var catDir  = Path.Combine(CustomDir, token);
        Directory.CreateDirectory(catDir);
        var destYdd = Path.Combine(catDir, baseName + ".ydd");
        File.Copy(yddPath, destYdd, overwrite: true);

        var drawable = new ClothDrawable
        {
            FilePath = destYdd,
            Name     = baseName,
            SourceName = srcName,   // original pack name (for REPLACE build slot mapping)
            Sex      = sex,
            Type     = type,
            Index    = slot,
            HasSkin  = hasSkin,
        };

        var srcDir = Path.GetDirectoryName(yddPath);
        if (srcDir != null)
        {
            string[] ytds;
            if (dirYtdCache != null)
            {
                if (!dirYtdCache.TryGetValue(srcDir, out ytds!))
                    dirYtdCache[srcDir] = ytds = Directory.GetFiles(srcDir, "*.ytd");
            }
            else ytds = Directory.GetFiles(srcDir, "*.ytd");

            // Pair textures off the ORIGINAL name, then rename each variant to the GC diffuse name.
            var texSfx  = isProp ? "" : (hasSkin ? "_whi" : "_uni");
            int variant = 0;
            foreach (var ytd in MatchSiblingTextures(ytds, srcName))
            {
                if (variant >= 26) break;   // GTA allows a–z texture variations
                char letter  = (char)('a' + variant);
                var  texName = $"{pedBase}_{gcDlc}^{token}_diff_{slot:D3}_{letter}{texSfx}.ytd";
                var  destTex = Path.Combine(catDir, texName);
                try { File.Copy(ytd, destTex, overwrite: true); } catch { continue; }
                drawable.Textures.Add(new ClothTexture { FilePath = destTex, Index = drawable.Textures.Count });
                variant++;
            }

            // First-person (FPS arms) model "{srcName}_1.ydd" — without it, imported items show the
            // default arms in first person in-game. Renamed to the GC base + "_1".
            var fpSrc = Path.Combine(srcDir, srcName + "_1.ydd");
            if (File.Exists(fpSrc))
            {
                var fpDest = Path.Combine(catDir, baseName + "_1.ydd");
                try { File.Copy(fpSrc, fpDest, overwrite: true); drawable.FirstPersonModelPath = fpDest; } catch { }
            }

            // Cloth-physics "{srcName}.yld" — flowing garments (skirts, coats) need this in-game.
            var yldSrc = Path.Combine(srcDir, srcName + ".yld");
            if (File.Exists(yldSrc))
            {
                var yldDest = Path.Combine(catDir, baseName + ".yld");
                try { File.Copy(yldSrc, yldDest, overwrite: true); drawable.ClothPhysicsModelPath = yldDest; } catch { }
            }
        }

        RemoveEntryByYdd(destYdd);                       // O(1): drop a prior entry at this exact path
        AddEntry(ToEntry(drawable, isCustom: true));
        return drawable;
    }

    // Next free GC slot for a category. Continues AFTER the highest existing slot (standard + custom)
    // so custom imports cleanly extend the archive. During a bulk import the counter is shared so
    // every item in the batch gets a distinct slot without re-saving the manifest each time.
    private static int NextCustomSlot(ClothSex sex, DrawableType type, Dictionary<(int sex, int type), int>? counter)
    {
        var key = ((int)sex, (int)type);
        int next;
        if (counter != null && counter.TryGetValue(key, out next))
        {
            counter[key] = next + 1;
            return next;
        }
        next = 0;
        foreach (var e in Entries)
            if (e.Sex == (int)sex && e.Type == (int)type && e.Index >= next) next = e.Index + 1;
        if (counter != null) counter[key] = next + 1;
        return next;
    }

    // Pair the DIFFUSE-variant .ytds for a drawable. Handles vanilla naming (jbib_016_u →
    // jbib_diff_016_*), FiveM-pack naming (…^accs_000_u → …^accs_diff_000_*) AND props, whose names
    // carry NO _u/_r race suffix (…^p_head_000 → …^p_head_diff_000_*). The trailing race suffix is
    // therefore OPTIONAL in the regex below — without that, every prop imported with ZERO textures
    // (invisible in-game): on a real pack that silently dropped ~100 prop textures.
    // Falls back to "texture shares the .ydd base name" if nothing matches.
    // Compiled once — avoids instantiating a new Regex on every MatchSiblingTextures call.
    private static readonly System.Text.RegularExpressions.Regex _ytdPrefixRegex =
        new(@"^(.*?)(\d{1,4})(?:_[a-z]+)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Compiled);

    private static List<string> MatchSiblingTextures(string[] dirYtds, string yddNameNoExt)
    {
        // Index width varies across packs (jbib_016_u, shirt_5_u, accs_0001_u, p_head_000). Match
        // 1–4 digits with an OPTIONAL trailing `_<suffix>`; the end anchor still pins this to the
        // FINAL "<NNN>[_<suffix>]" group, so numbers earlier in the name (e.g. "freemode_01") can't
        // be mis-captured, while suffix-less prop names (p_head_000) now match too.
        var m = _ytdPrefixRegex.Match(yddNameNoExt);
        if (m.Success)
        {
            var texPrefix = m.Groups[1].Value + "diff_" + m.Groups[2].Value + "_";
            var diff = new List<string>();
            foreach (var f in dirYtds)
                if (Path.GetFileName(f.AsSpan()).StartsWith(texPrefix, StringComparison.OrdinalIgnoreCase))
                    diff.Add(f);
            if (diff.Count > 0) return diff;
        }
        // Exact name or "name_…" only — a bare StartsWith would also grab "shirt2"'s textures when
        // this drawable is "shirt" (prefix collision between similarly-named items).
        var underscorePrefix = yddNameNoExt + "_";   // hoisted to avoid one alloc per file in the loop
        var fallback = new List<string>();
        foreach (var f in dirYtds)
        {
            var fn = Path.GetFileNameWithoutExtension(f.AsSpan());
            if (fn.Equals(yddNameNoExt, StringComparison.OrdinalIgnoreCase)
                || fn.StartsWith(underscorePrefix, StringComparison.OrdinalIgnoreCase))
                fallback.Add(f);
        }
        return fallback;
    }

    /// <summary>Persist the manifest after a batch of standard items was added.</summary>
    public static void Commit() { lock (_gate) Save(); }

    /// <summary>Remove a CUSTOM drawable from the archive so it doesn't reappear after removal.</summary>
    public static void RemoveCustom(string yddPath, bool save = true)
    {
      lock (_gate)
      {
        int n = RemoveEntryByYdd(yddPath, e => e.IsCustom);
        // items/<name>/-style items own their folder — remove it with the entry.
        try
        {
            var dir = Path.GetDirectoryName(yddPath);
            if (n > 0 && dir != null && dir.StartsWith(ItemsDir, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch { }
        if (n > 0 && save) Save();
      }
    }

    /// <summary>Delete the actual files of a FLAT custom import (CustomDir) — its .ydd, paired
    /// textures, FP model and cloth physics. Without this, removing pack-imported items left their
    /// files on disk (a 2400-item pack = gigabytes of orphans). items/&lt;name&gt;/ items are skipped
    /// here because <see cref="RemoveCustom"/> already deletes their whole folder.</summary>
    public static void DeleteFlatCustomFiles(ClothDrawable d)
    {
        try
        {
            var dir = Path.GetDirectoryName(d.FilePath);
            if (dir == null || !dir.StartsWith(CustomDir, StringComparison.OrdinalIgnoreCase)) return;
            SafeDelete(d.FilePath);
            foreach (var t in d.Textures) SafeDelete(t.FilePath);
            SafeDelete(d.FirstPersonModelPath);
            SafeDelete(d.ClothPhysicsModelPath);
        }
        catch { }
    }
    private static void SafeDelete(string? p)
    { try { if (!string.IsNullOrEmpty(p) && File.Exists(p)) File.Delete(p); } catch { } }

    /// <summary>Update the stored component type for an archived drawable (matched by file path).
    /// Pass save:false inside bulk loops and call <see cref="Commit"/> once at the end (the manifest
    /// holds thousands of entries, so saving per item is O(N²)).</summary>
    public static void UpdateType(string yddPath, DrawableType type, bool save = true)
    {
        lock (_gate)
        {
            var entry = Find(yddPath);
            if (entry == null || entry.Type == (int)type) return;
            entry.Type = (int)type;
            if (save) SaveCoalesced();
        }
    }

    /// <summary>Update the stored sex for an archived drawable (matched by file path).</summary>
    public static void UpdateSex(string yddPath, ClothSex sex, bool save = true)
    {
        lock (_gate)
        {
            var entry = Find(yddPath);
            if (entry == null || entry.Sex == (int)sex) return;
            entry.Sex = (int)sex;
            if (save) SaveCoalesced();
        }
    }

    /// <summary>
    /// Persist a drawable's current texture set (e.g. after a Photoshop edit / import / new
    /// variant) so it survives restarts. Only meaningful for CUSTOM items — standard entries
    /// stay pristine; edits to those become new items via <see cref="AddEdited"/>.
    /// </summary>
    public static void UpdateTextures(string yddPath, IEnumerable<string> texturePaths, bool save = true)
    {
        lock (_gate)
        {
            var entry = Find(yddPath);
            if (entry == null) return;
            entry.Textures = texturePaths.ToList();
            if (save) SaveCoalesced();
        }
    }

    /// <summary>
    /// Saves an EDITED copy of a (standard) drawable as a NEW custom item: the .ydd and the
    /// CURRENT texture files (incl. working copies) are copied into the custom folder under the
    /// chosen name. The original archive entry stays untouched; the new item persists restarts
    /// and appears in the build list like any user item.
    /// </summary>
    /// <param name="onlyVariant">When set, save ONLY that one texture variant (the one the user
    /// edited) instead of all the source's colorways — so editing one variant doesn't ship 13
    /// untouched vanilla colorways alongside it.</param>
    public static ClothDrawable AddEdited(ClothDrawable source, string newName, int? onlyVariant = null)
    {
        EnsureDirs();
        var safe = string.Create(newName.Length, newName, static (span, s) =>
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                span[i] = char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_';
            }
        }).Trim('_');
        if (safe.Length == 0) safe = "edited_item";
        var prefix  = source.Sex == ClothSex.Male ? "m_" : "f_";
        var itemDir = Path.Combine(ItemsDir, prefix + safe);
        Directory.CreateDirectory(itemDir);

        var destYdd = Path.Combine(itemDir, "model.ydd");
        File.Copy(source.FilePath, destYdd, overwrite: true);

        // Lock HasSkin to the SOURCE part's true nature (its u/r name token) rather than the
        // possibly mis-toggled UI flag — so the item builds correctly even if the user renames it
        // to something without a u/r token (would otherwise turn invisible in-game). Resolve from the
        // LAST r/u token of the component part (not "any token", which a stray "r" in a pack name trips).
        bool resolvedSkin = ClothDrawable.ResolveHasSkin(source.Name, source.HasSkin);

        var drawable = new ClothDrawable
        {
            FilePath = destYdd,
            Name     = safe,
            // Keep the original vanilla/pack slot name so an EDITED standard item can still be used in
            // the REPLACE build (which maps a part back to its real slot via SourceName — the GC Name
            // carries a re-sequenced slot that no longer matches the game). Without this an edited
            // vanilla part was silently skipped by the replace builder.
            SourceName = source.SourceName ?? source.Name,
            Sex      = source.Sex,
            Type     = source.Type,
            HasSkin  = resolvedSkin,
            IsHighHeel = source.IsHighHeel,
        };

        var texSource = (onlyVariant is int ov && ov >= 0 && ov < source.Textures.Count)
            ? new[] { source.Textures[ov] }.Where(t => File.Exists(t.FilePath))
            : source.Textures.Where(t => File.Exists(t.FilePath));
        int i = 0;
        foreach (var tex in texSource)
        {
            var destTex = Path.Combine(itemDir, $"{(char)('a' + i)}.ytd");
            File.Copy(tex.FilePath, destTex, overwrite: true);
            drawable.Textures.Add(new ClothTexture { FilePath = destTex, Index = i });
            i++;
        }

        // Self-describing item metadata (used by the library view + future migrations).
        try
        {
            File.WriteAllText(Path.Combine(itemDir, "item.json"), JsonConvert.SerializeObject(new
            {
                name = safe,
                baseName = source.Name,
                type = (int)source.Type,
                sex = (int)source.Sex,
                hasSkin = resolvedSkin,   // match the stored entry (resolved from the part's u/r token)
                isHighHeel = source.IsHighHeel,
                variants = i,
                created = DateTime.Now,
            }, Formatting.Indented));
        }
        catch { }

        // Replace an existing item of the same name (re-save), then persist.
        lock (_gate)
        {
            RemoveEntryByYdd(destYdd);
            AddEntry(ToEntry(drawable, isCustom: true));
            Save();
        }
        return drawable;
    }

    /// <summary>Update the stored high-heel flag for an archived drawable (matched by file path).</summary>
    public static void UpdateHighHeel(string yddPath, bool isHighHeel, bool save = true)
    {
        lock (_gate)
        {
            var entry = Find(yddPath);
            if (entry == null || entry.IsHighHeel == isHighHeel) return;
            entry.IsHighHeel = isHighHeel;
            if (save) SaveCoalesced();
        }
    }

    /// <summary>Update the stored "shows skin" flag for an archived drawable (matched by file path).</summary>
    public static void UpdateHasSkin(string yddPath, bool hasSkin, bool save = true)
    {
        lock (_gate)
        {
            var entry = Find(yddPath);
            if (entry == null || entry.HasSkin == hasSkin) return;
            entry.HasSkin = hasSkin;
            if (save) SaveCoalesced();
        }
    }

    /// <summary>Rebuild ClothDrawable list for a sex from the archive (instant, no GTA).</summary>
    /// <summary>
    /// Rebuild the drawables for a sex. <paramref name="customOnly"/>: true = only user items, false =
    /// only standard/vanilla, null = both. CRITICAL: the filter is applied at the ENTRY level (before
    /// building) — callers used to do `GetDrawables(sex).Where(...)`, which built a ClothDrawable for
    /// every one of the thousands of entries (each with file checks) only to discard most. That
    /// build-and-discard, on the UI thread, was the "library tab hangs on open" lag.
    /// </summary>
    public static List<ClothDrawable> GetDrawables(ClothSex sex, bool? customOnly = null)
    {
        // Snapshot the relevant entries under the lock, then build the drawables OUTSIDE it — building
        // touches the filesystem and is the slow part, and entry fields are only ever replaced (never
        // mutated in place), so reading them lock-free is safe. Filter by PATH (same criterion the
        // callers used) so behaviour is unchanged even if an IsCustom flag is ever stale.
        List<ArchiveEntry> snapshot;
        lock (_gate)
        {
            var entries = Entries;
            snapshot = new List<ArchiveEntry>(entries.Count / 2);
            foreach (var e in entries)
                if (e.Sex == (int)sex && (customOnly == null || IsUserItemPath(e.Ydd) == customOnly.Value))
                    snapshot.Add(e);
        }

        // One directory sweep into a HashSet instead of a File.Exists syscall per .ydd AND per texture —
        // and only over the dirs we'll actually read (skip the thousands of standard files when we only
        // want user items, and vice-versa).
        var existing = BuildExistenceSet(customOnly);

        var result = new List<ClothDrawable>(snapshot.Count);
        foreach (var e in snapshot)
        {
            var d = EntryToDrawable(e, existing);
            if (d != null) result.Add(d);
        }
        return result;
    }

    // Cached per (customOnly bucket): key -1=null/all, 0=standard-only, 1=custom-only.
    // Populated on first GetDrawables() call after a Save() (or on first launch).
    // Invalidated in Save() — the only code path that adds/removes archive files.
    // Eliminates the repeated full-directory sweep that caused 100–200 ms lag on every tab switch.
    private static Dictionary<int, HashSet<string>>? _existenceCache;
    private static readonly object _existenceLock = new();   // guards lazy build + Save() invalidation

    private static int ExistenceKey(bool? customOnly) => customOnly switch { true => 1, false => 0, _ => -1 };

    // Files under the relevant archive dirs, gathered in one recursive sweep per folder (a readdir, not
    // a stat() per file). Scoped to what the caller needs so a custom-only load doesn't sweep the
    // thousands of standard files.
    private static HashSet<string> BuildExistenceSet(bool? customOnly = null)
    {
        // UI-thread reads and background-import writes can hit this concurrently — the dictionary and
        // its lazy fill must be under one lock (a plain Dictionary is not safe for concurrent access).
        lock (_existenceLock)
        {
            _existenceCache ??= new Dictionary<int, HashSet<string>>();
            if (_existenceCache.TryGetValue(ExistenceKey(customOnly), out var cached)) return cached;

            var roots = customOnly switch
            {
                true  => new[] { CustomDir, ItemsDir },              // user items only
                false => new[] { StandardDir },                      // standard only
                _     => new[] { StandardDir, CustomDir, ItemsDir },
            };
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                try
                {
                    if (Directory.Exists(root))
                        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                            set.Add(f);
                }
                catch { }
            }
            _existenceCache[ExistenceKey(customOnly)] = set;
            return set;
        }
    }

    /// <summary>Resolve a SINGLE archived drawable by its .ydd path (any sex), or null if the manifest
    /// has no live entry for it. Cheap O(manifest) lookup — avoids rebuilding the whole library just to
    /// resolve one path (e.g. a build-list item not currently in the project).</summary>
    public static ClothDrawable? GetDrawableByPath(string yddPath)
    {
        ArchiveEntry? e;
        lock (_gate) e = Find(yddPath);
        return e == null ? null : EntryToDrawable(e);
    }

    private static ClothDrawable? EntryToDrawable(ArchiveEntry e, HashSet<string>? existing = null)
    {
        bool Exists(string p) => existing?.Contains(p) ?? File.Exists(p);
        if (!Exists(e.Ydd)) return null;
        var d = new ClothDrawable
        {
            FilePath = e.Ydd,
            Name     = e.Name,
            SourceName = e.SourceName,
            Sex      = (ClothSex)e.Sex,
            Type     = (DrawableType)e.Type,
            Index    = e.Index,
            // Older manifests had no HasSkin flag → fall back to filename detection.
            HasSkin  = e.HasSkin || ClothDrawable.DetectHasSkin(e.Ydd),
            IsHighHeel = e.IsHighHeel,
            VertexCount = e.VertexCount,
        };
        foreach (var t in e.Textures)
            if (Exists(t)) d.Textures.Add(new ClothTexture { FilePath = t, Index = d.Textures.Count });
        // Re-discover sibling first-person model (_1.ydd) + cloth physics (.yld) — they're stored next
        // to the .ydd with matching names but aren't in the manifest, so they'd otherwise be lost on
        // restart and silently dropped from the build. Only CUSTOM imports can have these siblings.
        if (e.IsCustom)
        {
            d.SearchForFirstPersonModel();
            d.SearchForClothPhysics();
        }
        return d;
    }

    /// <summary>Every file the manifest references (models + textures), for SAFE cache pruning — a
    /// cleanup must never delete one of these (they're live item data, not regenerable scratch).</summary>
    public static HashSet<string> ReferencedFiles()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
            foreach (var e in Entries)
            {
                if (!string.IsNullOrEmpty(e.Ydd)) set.Add(e.Ydd);
                foreach (var t in e.Textures) if (!string.IsNullOrEmpty(t)) set.Add(t);
            }
        return set;
    }

    private static ArchiveEntry ToEntry(ClothDrawable d, bool isCustom) => new()
    {
        Name     = d.Name,
        SourceName = d.SourceName,
        Type     = (int)d.Type,
        Sex      = (int)d.Sex,
        Index    = d.Index,
        Ydd      = d.FilePath,
        Textures = d.Textures.Select(t => t.FilePath).ToList(),
        IsCustom = isCustom,
        HasSkin  = d.HasSkin,
        IsHighHeel = d.IsHighHeel,
        VertexCount = d.VertexCount,
    };
}
