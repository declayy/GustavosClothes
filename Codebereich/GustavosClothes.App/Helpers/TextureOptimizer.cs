using System.IO;
using System.Text;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Optimises textures for export: DXT compression + mipmaps + power-of-two dimensions, capped at a
/// maximum size. Already-optimal textures (DXT + pow2 + within cap) are left untouched so vanilla
/// quality is never degraded by needless re-compression.
///
/// Two entry points, same rules:
///   <see cref="Optimize"/>         — the textures of a standalone .ytd (the diffuse variations).
///   <see cref="OptimizeDrawable"/> — the textures EMBEDDED in a .ydd's shader group (normal/spec
///                                    maps). Packs routinely ship those at 2048x2048, which makes a
///                                    single clothing model ~2 MB even though its mesh is tiny — by
///                                    far the biggest win on a typical pack, and invisible to
///                                    <see cref="Optimize"/> because it never opens a .ydd.
/// </summary>
public static class TextureOptimizer
{
    /// <returns>Path to the optimised .ytd (a new file in <paramref name="outDir"/>),
    /// or the original path if no optimisation was needed / possible.</returns>
    public static string Optimize(string ytdPath, int maxSize, string outDir)
    {
        try
        {
            // Cache key: source path + content timestamp + size cap. This (a) prevents two
            // same-named .ytd files from different folders overwriting each other in outDir,
            // and (b) lets unchanged textures skip re-encoding entirely on repeat builds.
            var src = new FileInfo(ytdPath);
            // v2 = DXT1-for-no-alpha optimiser; bumping invalidates older DXT5 cache entries.
            var key = $"v2|{ytdPath.ToLowerInvariant()}|{src.LastWriteTimeUtc.Ticks}|{maxSize}";
            var tag = Convert.ToHexString(
                System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(key)), 0, 4)
                .ToLowerInvariant();
            var cachedPath = Path.Combine(outDir, $"{tag}_{Path.GetFileName(ytdPath)}");
            if (File.Exists(cachedPath)) return cachedPath;

            var ytd = new YtdFile();
            ytd.Load(File.ReadAllBytes(ytdPath));
            var texItems = ytd.TextureDict?.Textures?.data_items;
            if (texItems == null || texItems.Length == 0) return ytdPath;

            // Process EVERY texture in the dictionary (diffuse, normal, specular, …). Taking only
            // the first and rebuilding from it would silently drop the others and corrupt the item.
            var newTextures = new List<Texture>(texItems.Length);
            bool changed = false;

            foreach (var tex in texItems)
            {
                var ntex = Reencode(tex, maxSize);
                if (ntex == null) { newTextures.Add(tex); continue; }   // already optimal / undecodable
                newTextures.Add(ntex);
                changed = true;
            }

            // Nothing needed re-encoding → keep the original file untouched.
            if (!changed) return ytdPath;

            var nytd = new YtdFile { TextureDict = new TextureDictionary() };
            nytd.TextureDict.BuildFromTextureList(newTextures);

            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(cachedPath, nytd.Save());
            return cachedPath;
        }
        catch
        {
            return ytdPath; // never block a build on an optimisation failure
        }
    }

    /// <summary>
    /// Shrinks the textures EMBEDDED in a .ydd's shader group (the normal + specular maps that ship
    /// inside the model rather than in a .ytd). Same rules as <see cref="Optimize"/>, but with its own
    /// cap: normal/spec maps carry far less visible detail than the diffuse, so they can be capped
    /// much harder (512 is the vanilla-GTA norm) for a large win on pack size.
    /// </summary>
    /// <returns>Path to the optimised .ydd (a new file in <paramref name="outDir"/>), or the original
    /// path if nothing needed re-encoding / the model could not be processed.</returns>
    public static string OptimizeDrawable(string yddPath, int maxSize, string outDir)
    {
        try
        {
            // Same content-addressed cache contract as Optimize: a pure src→cached-path function, so
            // the builder can warm it in parallel and then get instant hits in the sequential copy.
            var src = new FileInfo(yddPath);
            var key = $"emb1|{yddPath.ToLowerInvariant()}|{src.LastWriteTimeUtc.Ticks}|{maxSize}";
            var tag = Convert.ToHexString(
                System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(key)), 0, 4)
                .ToLowerInvariant();
            var cachedPath = Path.Combine(outDir, $"{tag}_{Path.GetFileName(yddPath)}");
            if (File.Exists(cachedPath)) return cachedPath;

            var ydd = new YddFile();
            ydd.Load(File.ReadAllBytes(yddPath));
            if (ydd.Drawables == null || ydd.Drawables.Length == 0) return yddPath;

            bool changed = false;
            foreach (var d in ydd.Drawables)
            {
                var items = d?.ShaderGroup?.TextureDictionary?.Textures?.data_items;
                if (items == null) continue;

                foreach (var tex in items)
                {
                    var ntex = Reencode(tex, maxSize);
                    if (ntex == null) continue;   // already optimal / undecodable → leave it alone

                    // Mutate IN PLACE instead of swapping the object in. The shader parameters hold
                    // direct references to this Texture (bumpsampler/specsampler); replacing it in the
                    // dictionary would leave those params pointing at the old, now-orphaned texture.
                    tex.Width  = ntex.Width;
                    tex.Height = ntex.Height;
                    tex.Depth  = ntex.Depth;
                    tex.Levels = ntex.Levels;
                    tex.Format = ntex.Format;
                    tex.Stride = ntex.Stride;
                    tex.Data   = ntex.Data;
                    changed = true;
                }
            }

            if (!changed) return yddPath;

            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(cachedPath, ydd.Save());
            return cachedPath;
        }
        catch
        {
            return yddPath; // never block a build on an optimisation failure
        }
    }

    /// <summary>
    /// The one place the optimisation rules live, shared by the .ytd and the .ydd path: power-of-two,
    /// capped at <paramref name="maxSize"/>, DXT1 when there is no real alpha (half the size of DXT5
    /// at identical RGB quality — DXT5 only adds an alpha block), DXT5 when there is, full mip chain.
    /// </summary>
    /// <returns>The re-encoded texture, or <c>null</c> when the original is already optimal or cannot
    /// be decoded — in both cases the caller must keep the original bytes untouched.</returns>
    private static Texture? Reencode(Texture tex, int maxSize)
    {
        int w = tex.Width, h = tex.Height;
        int tw = Clamp(NextPow2(w), maxSize);
        int th = Clamp(NextPow2(h), maxSize);
        bool needResize = tw != w || th != h;

        var fourcc = NativeTexture.FourCcOf(tex.Format);   // read format directly (no DDSIO)

        // DXT1 (no alpha) at the right size is already the smallest form → keep as-is,
        // without even decoding it.
        if (fourcc == "DXT1" && !needResize) return null;

        using var img = NativeTexture.ToMagickImage(tex);   // native decode (no DDSIO)
        if (img == null) return null;                       // unsupported format → keep original untouched

        // Diffuse clothing textures almost never use real transparency. DXT1 is HALF the size of DXT5
        // with no visible quality loss when there is no alpha → use it unless the texture actually has
        // non-opaque pixels (then DXT5 to preserve transparency). This also keeps DXT5nm-style normal
        // maps (X stored in alpha) on DXT5, because their alpha is not constant.
        bool realAlpha = HasRealAlpha(img);
        string comp = realAlpha ? "dxt5" : "dxt1";

        // Already in the ideal compression AND size → keep the original bytes untouched.
        bool currentOptimal =
            !needResize &&
            ((comp == "dxt1" && fourcc == "DXT1") ||
             (comp == "dxt5" && (fourcc == "DXT5" || fourcc == "DXT4")));
        if (currentOptimal) return null;

        // Force exact dimensions; a plain Resize preserves aspect ratio → non-pow2 output.
        if (needResize)
            img.Resize(new MagickGeometry((uint)tw, (uint)th) { IgnoreAspectRatio = true });

        // Exact integer log2 — floating-point Math.Log(pow2, 2) can land just under the
        // integer and silently drop a mip level (same hardening as PhotoshopBridge).
        int mips = Math.Max(1, System.Numerics.BitOperations.Log2((uint)Math.Min(tw, th)) - 1);

        img.Format = MagickFormat.Dds;
        img.Settings.SetDefine(MagickFormat.Dds, "compression", comp);
        img.Settings.SetDefine(MagickFormat.Dds, "cluster-fit", "true");
        img.Settings.SetDefine(MagickFormat.Dds, "mipmaps", mips.ToString());

        var ntex = DDSIO.GetTexture(img.ToByteArray());
        if (ntex == null) return null;

        ntex.Name     = tex.Name;
        ntex.NameHash = tex.NameHash;
        return ntex;
    }

    // True only if the image has an alpha channel AND some pixels are actually non-opaque.
    // (A DXT5 with a fully-opaque alpha channel can safely become DXT1.)
    private static bool HasRealAlpha(MagickImage img)
    {
        if (!img.HasAlpha) return false;
        try
        {
            var a = img.Statistics().GetChannel(PixelChannel.Alpha);
            return a == null || a.Minimum < Quantum.Max;   // unknown → assume alpha (keep DXT5)
        }
        catch { return true; }
    }

    private static int NextPow2(int v)
    {
        int p = 1;
        while (p < v) p <<= 1;
        return p;
    }

    private static int Clamp(int v, int max) => v > max ? max : (v < 4 ? 4 : v);
}
