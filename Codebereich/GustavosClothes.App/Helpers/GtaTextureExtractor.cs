using System.IO;
using System.Security.Cryptography;
using System.Text;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Pulls textures straight out of the loaded GTA files so any studio can use a real in-game texture as
/// its editing base ("GTA files as template"). Weapons/props embed their diffuse inside the model
/// (.ydr → <c>Drawable</c>, .yft → <c>Fragment.Drawable</c>); we read the model's embedded
/// <see cref="TextureDictionary"/>, decode the chosen texture (DDS → PNG) and cache it on disk.
/// </summary>
public static class GtaTextureExtractor
{
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "gtatex");

    /// <summary>One decoded texture pulled from a GTA model: a PNG on disk plus its in-game name/size.</summary>
    public sealed record ExtractedTexture(string PngPath, string TextureName, int Width, int Height);

    /// <summary>Best guess for the "paintable" diffuse of a model, decoded to a PNG. Null if none found.</summary>
    public static ExtractedTexture? ExtractDiffuse(AssetCategory category, string modelName)
    {
        var all = ListTextures(category, modelName);
        if (all.Count == 0) return null;
        return PickDiffuse(all);
    }

    /// <summary>Every embedded texture of a model, decoded to PNGs (for a texture picker). Cached on disk.</summary>
    public static IReadOnlyList<ExtractedTexture> ListTextures(AssetCategory category, string modelName)
    {
        var result = new List<ExtractedTexture>();
        if (string.IsNullOrWhiteSpace(modelName)) return result;

        var cache = GameCacheService.Cache;
        if (cache == null) return result;

        try
        {
            Directory.CreateDirectory(CacheDir);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1) Textures embedded in the model itself (weapons, props embed their diffuse here).
            var draw = ResolveDrawable(cache, modelName);
            AddTextures(draw?.ShaderGroup?.TextureDictionary?.Textures?.data_items, modelName, result, seen);

            // 2) Vehicles (and many assets) keep their paint/livery in an EXTERNAL <model>.ytd — the
            //    model .yft only references it. If nothing was embedded, pull the external dictionary.
            if (result.Count == 0)
            {
                foreach (var candidate in new[] { modelName, modelName + "+hi", modelName + "_hi" })
                {
                    var td = TryGetExternalYtd(cache, candidate);
                    AddTextures(td?.Textures?.data_items, modelName, result, seen);
                    if (result.Count > 0) break;
                }
            }
        }
        catch { /* a single bad model must not crash the studio */ }
        return result;
    }

    private static void AddTextures(Texture[]? texs, string modelName,
        List<ExtractedTexture> result, HashSet<string> seen)
    {
        if (texs == null) return;
        foreach (var tex in texs)
        {
            if (tex == null || string.IsNullOrEmpty(tex.Name)) continue;
            if (!seen.Add(tex.Name)) continue;
            var png = DecodeToPng(tex, modelName);
            if (png != null)
                result.Add(new ExtractedTexture(png, tex.Name, tex.Width, tex.Height));
        }
    }

    // Look up a standalone <name>.ytd texture dictionary from the cache (external vehicle/asset textures).
    private static TextureDictionary? TryGetExternalYtd(GameFileCache cache, string name)
    {
        try
        {
            var hash = JenkHash.GenHash(name.ToLowerInvariant());
            var entry = cache.GetYtdEntry(hash);
            if (entry == null) return null;
            var ytd = cache.RpfMan.GetFile<YtdFile>((RpfEntry)entry);
            return ytd?.TextureDict;
        }
        catch { return null; }
    }

    // Diffuse heuristic: skip obvious normal/spec/detail/palette maps, then take the largest remaining.
    private static ExtractedTexture PickDiffuse(IReadOnlyList<ExtractedTexture> texs)
    {
        static bool IsAux(string n)
        {
            n = n.ToLowerInvariant();
            return n.EndsWith("_n") || n.EndsWith("_s") || n.EndsWith("_normal") || n.EndsWith("_spec")
                || n.EndsWith("_detail") || n.EndsWith("_pal") || n.Contains("palette");
        }
        var pref = texs.Where(t => !IsAux(t.TextureName)).ToList();
        var pool = pref.Count > 0 ? pref : texs;
        return pool.OrderByDescending(t => (long)t.Width * t.Height).First();
    }

    // .ydr → Drawable, .yft → Fragment.Drawable. Both derive from DrawableBase (→ ShaderGroup).
    /// <summary>Resolve a model to a fully-loaded drawable, trying .ydr (weapons/props) first, then
    /// the .yft fragment (vehicles). Loads synchronously via RpfMan.GetFile — the proven path.</summary>
    public static DrawableBase? ResolveDrawable(GameFileCache cache, string modelName)
    {
        var target = Path.GetFileNameWithoutExtension(modelName).ToLowerInvariant();

        // Prefer the exact model; fall back to its high-LOD twin (…_hi) if that's all there is.
        RpfFileEntry? ydr = FindEntry(cache.YdrDict, target, ".ydr");
        if (ydr != null)
        {
            var f = cache.RpfMan.GetFile<YdrFile>((RpfEntry)ydr);
            if (f?.Drawable != null) return f.Drawable;
        }
        RpfFileEntry? yft = FindEntry(cache.YftDict, target, ".yft");
        if (yft != null)
        {
            var f = cache.RpfMan.GetFile<YftFile>((RpfEntry)yft);
            if (f?.Fragment?.Drawable != null) return f.Fragment.Drawable;
        }
        return null;
    }

    /// <summary>
    /// Load a model's .yft SYNCHRONOUSLY from its RPF entry (the same proven path the thumbnails use),
    /// bypassing the cache's async GetYft queue. Returns a fully-loaded YftFile, or null if the model
    /// isn't in the scanned index. Used by the studios to hand a ready fragment to the 3D preview.
    /// </summary>
    public static YftFile? ResolveYft(GameFileCache cache, string modelName)
    {
        try
        {
            var target = Path.GetFileNameWithoutExtension(modelName).ToLowerInvariant();
            var yft = FindEntry(cache.YftDict, target, ".yft");
            if (yft != null) return cache.RpfMan.GetFile<YftFile>((RpfEntry)yft);
        }
        catch { }
        return null;
    }

    private static RpfFileEntry? FindEntry(Dictionary<uint, RpfFileEntry>? dict, string target, string ext)
    {
        if (dict == null) return null;
        RpfFileEntry? hi = null;
        foreach (var e in dict.Values)
        {
            var n = e?.NameLower;
            if (string.IsNullOrEmpty(n) || !n.EndsWith(ext, StringComparison.Ordinal)) continue;
            var stem = Path.GetFileNameWithoutExtension(n);
            if (stem == target) return e;                                  // exact hit wins
            if (stem == target + "_hi") hi = e;                            // remember the _hi twin
        }
        return hi;
    }

    private static string? DecodeToPng(Texture tex, string modelName)
    {
        var outP = Path.Combine(CacheDir, Key(modelName + "|" + tex.Name) + ".png");
        if (File.Exists(outP)) return outP;
        try
        {
            using var img = NativeTexture.ToMagickImage(tex);   // native decode (no DDSIO)
            if (img == null) return null;
            img.Format = MagickFormat.Png32;
            img.Write(outP);
            return outP;
        }
        catch { return null; }
    }

    private static string Key(string s)
        => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
