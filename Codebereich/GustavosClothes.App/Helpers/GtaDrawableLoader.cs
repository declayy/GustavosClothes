using System.Security.Cryptography;
using System.Text;
using CodeWalker;
using CodeWalker.GameFiles;
using GustavosClothes.App.Settings;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Helpers;

public class GtaVanillaDrawable
{
    public string Name      { get; init; } = string.Empty;
    public DrawableType Type { get; init; }
    public ClothSex Sex     { get; init; }
    public int Index        { get; init; }
    public byte[] YddData   { get; init; } = Array.Empty<byte>();
    public List<(string Name, byte[] Data)> Textures { get; init; } = new();
    public RpfFileEntry? YddEntry { get; init; }
    public RpfFileEntry? YtdEntry { get; init; }
}

public static class GtaDrawableLoader
{
    // Maps a cached drawable file path → its original RPF entries, so the 3D preview can
    // load the LIVE drawable directly from the game cache (avoids the Save/Load round-trip
    // that corrupts LOD data and causes striping/z-fighting on previewed items).
    public static readonly Dictionary<string, (RpfFileEntry Ydd, RpfFileEntry? Ytd)> PreviewEntries
        = new(StringComparer.OrdinalIgnoreCase);

    // All clothing-relevant component AND prop types (full GTA ped set, minus head which is
    // the face model and not normally customised). Suffix → our DrawableType.
    // Prop suffixes carry the "p_" prefix and are stored as Prop* types in the archive.
    private static readonly (string Suffix, DrawableType Type)[] Components =
    {
        // ── Components ──
        ("uppr", DrawableType.Torso),       // torso / arms — the main upper-body slot
        ("jbib", DrawableType.Top),         // tops / jackets
        ("lowr", DrawableType.Leg),         // legs / trousers
        ("feet", DrawableType.Shoes),       // shoes
        ("accs", DrawableType.Undershirt),  // accessories / undershirts
        ("task", DrawableType.BodyArmor),   // body armor / vests
        ("hand", DrawableType.Bag),         // bags / parachutes
        ("teef", DrawableType.Accessory),   // neck accessories / chains
        ("hair", DrawableType.Hair),        // hair
        ("berd", DrawableType.Mask),        // masks / facial hair
        ("decl", DrawableType.Decal),       // decals / badges
        // ── Props ──
        ("p_head",   DrawableType.PropHead),       // hats / helmets
        ("p_eyes",   DrawableType.PropEyes),       // glasses
        ("p_ears",   DrawableType.PropEar),        // earrings
        ("p_mouth",  DrawableType.PropMouth),
        ("p_lhand",  DrawableType.PropLeftHand),
        ("p_rhand",  DrawableType.PropRightHand),
        ("p_lwrist", DrawableType.PropLeftWrist),  // watches
        ("p_rwrist", DrawableType.PropRightWrist), // bracelets
        ("p_hip",    DrawableType.PropHip),
        ("p_lfoot",  DrawableType.PropLeftFoot),
        ("p_rfoot",  DrawableType.PropRightFoot),
    };

    /// <summary>
    /// The COMPONENT types this loader extracts — used to detect an out-of-date archive.
    /// Props are extracted opportunistically (they may not exist in every install), so they are
    /// intentionally excluded here: requiring them would make the archive look perpetually
    /// incomplete and force a full re-scan on every load.
    /// </summary>
    public static IEnumerable<DrawableType> SupportedComponentTypes
        => Components.Select(c => c.Type).Where(t => t.IsComponent());

    // Pre-computed "suffix_" prefix strings so the inner RPF-scan loop doesn't allocate a new
    // string for each of the 21 suffixes on every .ydd entry (~126 K allocations per full scan).
    private static readonly (string Prefix, string Suffix, DrawableType Type)[] ComponentPrefixes
        = Components.Select(c => (c.Suffix + "_", c.Suffix, c.Type)).ToArray();

    public static async Task<List<GtaVanillaDrawable>> LoadFreemodeDrawablesAsync(
        GameFileCache cache,
        ClothSex sex,
        IProgress<string>? progress = null)
    {
        var results = new List<GtaVanillaDrawable>();
        var pedName = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";

        await Task.Run(() =>
        {
            if (cache.PedDrawableDicts == null || cache.PedDrawableDicts.Count == 0)
            {
                progress?.Report("Initializing ped data...");
                cache.InitPeds();
            }

            if (cache.PedDrawableDicts == null)
            {
                progress?.Report("Ped data unavailable.");
                return;
            }

            MetaHash pedHash = JenkHash.GenHash(pedName);

            if (!cache.PedDrawableDicts.TryGetValue(pedHash, out var drawableDict)
                || drawableDict == null || drawableDict.Count == 0)
            {
                progress?.Report($"No drawable dict found for {pedName}.");
                return;
            }

            cache.PedTextureDicts.TryGetValue(pedHash, out var textureDict);

            progress?.Report($"Found {drawableDict.Count} entries for {pedName}");

            foreach (var (suffix, type) in Components)
            {
                var yddEntries = drawableDict.Values
                    .Where(e => e.NameLower.StartsWith(suffix + "_") && e.NameLower.EndsWith(".ydd"))
                    .OrderBy(e => e.NameLower)
                    .ToList();

                if (yddEntries.Count == 0) continue;
                progress?.Report($"Loading {suffix} ({yddEntries.Count} slots)...");

                int slot = 0;
                foreach (var yddEntry in yddEntries)
                {
                    try
                    {
                        // Load via RpfMan — handles GTA V resource decompression correctly
                        var ydd = cache.RpfMan.GetFile<YddFile>((RpfEntry)yddEntry);
                        if (ydd?.Drawables == null || ydd.Drawables.Length == 0) { slot++; continue; }

                        var yddData = ydd.Save();
                        if (yddData == null || yddData.Length == 0) { slot++; continue; }

                        // Find matching textures
                        var textures = new List<(string, byte[])>();
                        RpfFileEntry? firstYtdEntry = null;
                        // Slot number = the token right AFTER the (possibly multi-token) suffix.
                        // e.g. "jbib_000_u" → "000",  "p_head_000_u" → "000".
                        // Use span slice + IndexOf instead of Substring + Split to avoid two allocations.
                        var baseNoExtLocal = Path.GetFileNameWithoutExtension(yddEntry.NameLower).AsSpan();
                        string slotNum;
                        if (baseNoExtLocal.StartsWith(suffix, StringComparison.Ordinal)
                            && baseNoExtLocal.Length > suffix.Length && baseNoExtLocal[suffix.Length] == '_')
                        {
                            var ap = baseNoExtLocal[(suffix.Length + 1)..];
                            int si = ap.IndexOf('_');
                            slotNum = (si >= 0 ? ap[..si] : ap).ToString();
                        }
                        else slotNum = "";
                        // Guard: without a valid slot number an empty prefix would grab EVERY
                        // texture of the component → wrong textures attached to the drawable.
                        if (textureDict != null && slotNum.Length > 0)
                        {
                            var texPrefix = $"{suffix}_diff_{slotNum}_";

                            foreach (var ytdEntry in textureDict.Values
                                .Where(t => t.NameLower.StartsWith(texPrefix) && t.NameLower.EndsWith(".ytd")))
                            {
                                try
                                {
                                    var ytd = cache.RpfMan.GetFile<YtdFile>((RpfEntry)ytdEntry);
                                    var ytdData = ytd?.Save();
                                    if (ytdData != null && ytdData.Length > 0)
                                    {
                                        textures.Add((ytdEntry.Name, ytdData));
                                        firstYtdEntry ??= ytdEntry;
                                    }
                                }
                                catch { }
                            }
                        }

                        results.Add(new GtaVanillaDrawable
                        {
                            Name     = Path.GetFileNameWithoutExtension(yddEntry.Name),
                            Type     = type,
                            Sex      = sex,
                            Index    = slot,
                            YddData  = yddData,
                            Textures = textures,
                            YddEntry = yddEntry,
                            YtdEntry = firstYtdEntry,
                        });
                    }
                    catch (Exception ex)
                    {
                        progress?.Report($"[skip] {yddEntry.Name}: {ex.Message}");
                    }
                    slot++;
                }
            }

            progress?.Report($"Done — {results.Count} drawables loaded.");
        });

        return results;
    }

    /// <summary>
    /// FULL detection: scans EVERY RPF (base game + all DLCs) for this ped's component and prop
    /// drawables, instead of CodeWalker's name-keyed dict which collapses same-named DLC files.
    /// Streams to disk (one item's bytes at a time → no multi-GB RAM spike) and returns lightweight
    /// ClothDrawable references (no byte arrays retained). Files get a per-source-path unique suffix
    /// so identically-named drawables from different DLCs never overwrite each other.
    /// </summary>
    public static async Task<List<ClothDrawable>> ExtractAllFreemodeAsync(
        GameFileCache cache,
        ClothSex sex,
        string cacheDir,
        IProgress<string>? progress = null)
    {
        var results   = new List<ClothDrawable>();
        var pedName    = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
        var sexPrefix  = sex == ClothSex.Male ? "m_" : "f_";

        await Task.Run(() =>
        {
            var rpfs = cache.AllRpfs;
            if (rpfs == null || rpfs.Count == 0)
            {
                progress?.Report("No RPF archives loaded.");
                return;
            }

            Directory.CreateDirectory(cacheDir);

            // Wipe THIS sex's previously extracted standard files so the re-scan produces a clean,
            // orphan-free archive. Files now live in per-category sub-folders with the normalized GC
            // name (mp_f_freemode_01_mp_f_GC2^accs_001_u…), so match recursively on the ped name
            // (which carries the sex). Also remove any legacy flat "{m_|f_}…" files from older builds.
            try
            {
                IEnumerable<string> stale = Array.Empty<string>();
                foreach (var ext in new[] { "ydd", "ytd", "yld" })
                    stale = stale
                        .Concat(Directory.EnumerateFiles(cacheDir, $"{pedName}_*.{ext}", SearchOption.AllDirectories))
                        .Concat(Directory.EnumerateFiles(cacheDir, $"{sexPrefix}*.{ext}"));
                foreach (var old in stale.Distinct())
                    try { File.Delete(old); } catch { }
            }
            catch { }

            var seenPaths   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var typeCounter = new Dictionary<DrawableType, int>();
            int found = 0, scannedRpfs = 0;

            foreach (var rpf in rpfs)
            {
                scannedRpfs++;
                if (scannedRpfs % 50 == 0)
                    progress?.Report($"Scanning archives… {scannedRpfs}/{rpfs.Count} • {found} clothing items found");

                var entries = rpf.AllEntries;
                if (entries == null) continue;

                foreach (var rentry in entries)
                {
                    if (rentry is not RpfFileEntry fe) continue;
                    var nl = fe.NameLower;
                    if (nl == null || !nl.EndsWith(".ydd")) continue;

                    // Belongs to this ped if the FULL path (containing rpf + internal path) references
                    // it. Base game uses a "mp_m_freemode_01" subfolder; DLC componentpeds rpfs store
                    // the .ydd at their root but the rpf path still contains the ped name. This catches
                    // both, and keeps male/female separate (mp_m vs mp_f).
                    // Check each path segment independently (OrdinalIgnoreCase) to avoid allocating a
                    // concatenated string + ToLowerInvariant copy for every .ydd in every RPF.
                    if (!(rpf.Path ?? "").Contains(pedName, StringComparison.OrdinalIgnoreCase)
                     && !fe.Path.Contains(pedName, StringComparison.OrdinalIgnoreCase)) continue;

                    // Skip first-person (FPS arms) variants — "..._u_1.ydd". They are not standalone
                    // clothing; listing them shows a broken "arms only" model.
                    var baseNoExt = Path.GetFileNameWithoutExtension(nl);
                    if (baseNoExt.EndsWith("_1")) continue;

                    // Match a clothing component/prop suffix using pre-computed prefixes (Ordinal is
                    // safe since nl is already lowercased via NameLower).
                    string? matchSuffix = null;
                    DrawableType matchType = default;
                    foreach (var (prefix, suffix, type) in ComponentPrefixes)
                        if (nl.StartsWith(prefix, StringComparison.Ordinal)) { matchSuffix = suffix; matchType = type; break; }
                    if (matchSuffix == null) continue;

                    // Unique per PHYSICAL file: RpfEntry.Path is only relative INSIDE its rpf, so the
                    // same name (mp_m_freemode_01\jbib_000_u.ydd) repeats in every DLC. Combine it
                    // with the containing rpf's path so each DLC's variant is kept (not collapsed).
                    var uniqueKey = (rpf.Path ?? "") + "|" + fe.Path;
                    if (!seenPaths.Add(uniqueKey)) continue; // skip only TRUE exact duplicates

                    try
                    {
                        var ydd = cache.RpfMan.GetFile<YddFile>((RpfEntry)fe);
                        if (ydd?.Drawables == null || ydd.Drawables.Length == 0) continue;

                        // Components must be SKINNED to be wearable. Non-skinned meshes are helper/
                        // proxy/LOD data that the game hides via metadata; if we kept them they would
                        // render as detached "grey squares". Drop them at the source. (Props are
                        // legitimately unskinned — they attach to bones — so they're exempt.)
                        var isComp = matchType.IsComponent();
                        if (isComp && !YddHasSkinnedModel(ydd)) continue;

                        var yddData = ydd.Save();
                        if (yddData == null || yddData.Length == 0) continue;

                        // baseNoExt is already computed above (used for the _1 FPS check) — reuse it.

                        // Per-category sequential slot (also the drawable Index). Assigned up front
                        // because it's baked into the normalized archive name.
                        typeCounter.TryGetValue(matchType, out var slot);
                        typeCounter[matchType] = slot + 1;

                        bool isProp  = matchType.IsProp();
                        bool hasSkin = ClothDrawable.DetectHasSkin(baseNoExt);   // from the ORIGINAL in-game name
                        var  gcDlc   = sex == ClothSex.Male ? "mp_m_GC2" : "mp_f_GC2";
                        var  pedBase = isProp ? $"{pedName}_p" : pedName;
                        var  raceSfx = isProp ? "" : (hasSkin ? "_r" : "_u");

                        // Normalized, FiveM-addon-style name so the archive is clean + custom-extendable:
                        //   mp_f_freemode_01_mp_f_GC2^accs_001_u
                        var baseName = $"{pedBase}_{gcDlc}^{matchSuffix}_{slot:D3}{raceSfx}";

                        // One sub-folder per category (the GTA component/prop token: jbib, accs, p_head…).
                        var catDir = Path.Combine(cacheDir, matchSuffix);
                        Directory.CreateDirectory(catDir);

                        var yddPath = Path.Combine(catDir, baseName + ".ydd");
                        if (!File.Exists(yddPath)) File.WriteAllBytes(yddPath, yddData);

                        // Slot number in the ORIGINAL name → used to find the matching diffuse textures.
                        // nl already starts with matchSuffix + "_" (guaranteed by ComponentPrefixes match),
                        // so the redundant StartsWith is removed; extract the slot with IndexOf (no Split).
                        var afterPrefix = baseNoExt.AsSpan()[(matchSuffix.Length + 1)..];
                        int sepIdx = afterPrefix.IndexOf('_');
                        var slotNum = (sepIdx >= 0 ? afterPrefix[..sepIdx] : afterPrefix).ToString();

                        var drawable = new ClothDrawable
                        {
                            FilePath = yddPath,
                            Name     = baseName,
                            SourceName = baseNoExt,                 // original vanilla name (for REPLACE build)
                            Sex      = sex,
                            Type     = matchType,
                            HasSkin  = hasSkin,
                            Index    = slot,
                            VertexCount = CountHighVertices(ydd),   // for the FiveM performance hint
                        };

                        // Textures from the SAME RPF folder (same DLC) → correct pairing. Each variant
                        // is renamed to the matching normalized diffuse name, stored beside its model:
                        //   mp_f_freemode_01_mp_f_GC2^accs_diff_001_a_uni.ytd
                        RpfFileEntry? firstYtd = null;
                        if (slotNum.Length > 0 && fe.Parent is RpfDirectoryEntry dir && dir.Files != null)
                        {
                            var texPrefix = $"{matchSuffix}_diff_{slotNum}_";
                            var texSfx    = isProp ? "" : (hasSkin ? "_whi" : "_uni");
                            int variant   = 0;
                            foreach (var tf in dir.Files)
                            {
                                if (tf.NameLower == null || !tf.NameLower.StartsWith(texPrefix) || !tf.NameLower.EndsWith(".ytd"))
                                    continue;
                                if (variant >= 26) break;   // GTA allows a–z texture variations
                                try
                                {
                                    var ytd = cache.RpfMan.GetFile<YtdFile>((RpfEntry)tf);
                                    var data = ytd?.Save();
                                    if (data == null || data.Length == 0) continue;
                                    char letter  = (char)('a' + variant);
                                    var  texName = $"{pedBase}_{gcDlc}^{matchSuffix}_diff_{slot:D3}_{letter}{texSfx}.ytd";
                                    var  texPath = Path.Combine(catDir, texName);
                                    if (!File.Exists(texPath)) File.WriteAllBytes(texPath, data);
                                    drawable.Textures.Add(new ClothTexture { FilePath = texPath, Index = drawable.Textures.Count });
                                    if (firstYtd == null) firstYtd = tf;
                                    variant++;
                                }
                                catch { }
                            }
                        }

                        // Let the preview load the live drawable straight from the cache (clean LODs).
                        PreviewEntries[yddPath] = (fe, firstYtd);

                        results.Add(drawable);
                        found++;
                    }
                    catch { }
                }
            }

            progress?.Report($"Done — {results.Count} clothing items found across all DLCs.");
        });

        return results;
    }

    // True if the YDD has a skinned high-LOD model with MEANINGFUL geometry — i.e. an actual
    // wearable garment, not one of GTA's many empty "no jacket" jbib placeholders / proxy meshes.
    // Those placeholders are skinned but have ~0 vertices and render as nothing, which is exactly
    // the "tons of tops at the end that load no top" the user sees. A real garment has hundreds of
    // vertices, so a small threshold cleanly drops the empties without touching genuine items.
    private const int MinSkinnedVertices = 24;
    private static bool YddHasSkinnedModel(YddFile ydd)
    {
        if (ydd.Drawables == null) return false;
        foreach (var d in ydd.Drawables)
        {
            var models = d?.DrawableModels?.High;
            if (models == null) continue;
            foreach (var m in models)
            {
                if (m == null || m.HasSkin != 1 || m.Geometries == null) continue;
                int verts = 0;
                foreach (var g in m.Geometries) verts += g?.VerticesCount ?? 0;
                if (verts >= MinSkinnedVertices) return true;
            }
        }
        return false;
    }

    // Total high-LOD vertices across all drawables in a YDD (for the performance hint).
    private static int CountHighVertices(YddFile ydd)
    {
        int total = 0;
        if (ydd.Drawables == null) return 0;
        foreach (var d in ydd.Drawables)
        {
            var models = d?.DrawableModels?.High;
            if (models == null) continue;
            foreach (var m in models)
                if (m?.Geometries != null)
                    foreach (var g in m.Geometries) total += g?.VerticesCount ?? 0;
        }
        return total;
    }

    // Stable 8-hex-char hash of a string (stable across process runs, unlike string.GetHashCode).
    private static string ShortHash(string s)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    public static ClothDrawable ToClothDrawable(GtaVanillaDrawable vanilla, string cacheDir)
    {
        // GTA uses the SAME short names (e.g. uppr_000_u) for male and female.
        // Prefix the cache files per-sex so male/female never collide on disk.
        var sexPrefix = vanilla.Sex == ClothSex.Male ? "m_" : "f_";

        // Persistent standard-clothing library: write each file ONCE. On later loads the
        // existing copy is reused → instant, and the user only needs to add custom clothing.
        var yddPath = Path.Combine(cacheDir, sexPrefix + vanilla.Name + ".ydd");
        if (!File.Exists(yddPath))
            File.WriteAllBytes(yddPath, vanilla.YddData);

        // Register original RPF entries so the preview can load the live drawable (no round-trip)
        if (vanilla.YddEntry != null)
            PreviewEntries[yddPath] = (vanilla.YddEntry, vanilla.YtdEntry);

        var drawable = new ClothDrawable
        {
            FilePath = yddPath,
            Name     = vanilla.Name,
            Sex      = vanilla.Sex,
            Type     = vanilla.Type,
            Index    = vanilla.Index,
            HasSkin  = ClothDrawable.DetectHasSkin(vanilla.Name),
        };

        foreach (var (texName, texData) in vanilla.Textures)
        {
            var texPath = Path.Combine(cacheDir, sexPrefix + texName);
            if (!File.Exists(texPath))
                File.WriteAllBytes(texPath, texData);

            drawable.Textures.Add(new ClothTexture
            {
                FilePath = texPath,
                Index    = drawable.Textures.Count
            });
        }

        return drawable;
    }
}
