using System.IO;
using System.Text;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Optimises a .ytd texture for export: DXT5 compression + mipmaps + power-of-two dimensions,
/// capped at a maximum size. Already-optimal textures (DXT + pow2 + within cap) are left
/// untouched so vanilla quality is never degraded by needless re-compression.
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
                int w = tex.Width, h = tex.Height;
                int tw = Clamp(NextPow2(w), maxSize);
                int th = Clamp(NextPow2(h), maxSize);
                bool needResize = tw != w || th != h;

                var dds = DDSIO.GetDDSFile(tex);
                var fourcc = FourCc(dds);

                // DXT1 (no alpha) at the right size is already the smallest form → keep as-is,
                // without even decoding it.
                if (fourcc == "DXT1" && !needResize)
                {
                    newTextures.Add(tex);
                    continue;
                }

                using var img = new MagickImage(dds);
                // Diffuse clothing textures almost never use real transparency. DXT1 is HALF the
                // size of DXT5 with no visible quality loss when there is no alpha → use it unless
                // the texture actually has non-opaque pixels (then DXT5 to preserve transparency).
                bool realAlpha = HasRealAlpha(img);
                string comp = realAlpha ? "dxt5" : "dxt1";

                // Already in the ideal compression AND size → keep the original bytes untouched.
                bool currentOptimal =
                    !needResize &&
                    ((comp == "dxt1" && fourcc == "DXT1") ||
                     (comp == "dxt5" && (fourcc == "DXT5" || fourcc == "DXT4")));
                if (currentOptimal)
                {
                    newTextures.Add(tex);
                    continue;
                }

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
                var newDds = img.ToByteArray();

                var ntex = DDSIO.GetTexture(newDds);
                ntex.Name     = tex.Name;
                ntex.NameHash = tex.NameHash;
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

    // FourCC at offset 84 of a DDS header (e.g. "DXT1", "DXT5").
    private static string FourCc(byte[] dds)
        => dds.Length < 88 ? "" : Encoding.ASCII.GetString(dds, 84, 4);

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
