using System.IO;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Interne GTA-Textur-Brücke — früher "PhotoshopBridge", jetzt vollständig intern.
/// Der Name bleibt aus Kompatibilität, die Photoshop-Abhängigkeit ist entfernt:
/// Alle Konvertierungen laufen über den eigenen ProEditor (WPF) + ImageMagick/CodeWalker.
/// Kein externes Photoshop, kein Live-Watcher, kein Registry-Scan mehr.
/// </summary>
public static class PhotoshopBridge
{
    /// <summary>Returns the internal name of the first (diffuse) texture in a .ytd, or null.</summary>
    public static string? GetPrimaryTextureName(string ytdPath)
    {
        try
        {
            if (!File.Exists(ytdPath)) return null;
            var ytd = new YtdFile();
            ytd.Load(File.ReadAllBytes(ytdPath));
            return ytd.TextureDict?.Textures?.data_items?.FirstOrDefault()?.Name;
        }
        catch { return null; }
    }

    /// <summary>Convert any image (png/jpg/dds) or copy a .ytd into a working-copy .ytd.</summary>
    public static bool ImportTextureToYtd(string sourcePath, string targetYtdPath, string textureName)
    {
        try
        {
            if (Path.GetExtension(sourcePath).Equals(".ytd", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePath, targetYtdPath, overwrite: true);
                return true;
            }

            var ddsBytes = BuildBgraDds(sourcePath);
            if (ddsBytes == null) return false;

            var tex = DDSIO.GetTexture(ddsBytes);
            tex.Name = textureName;
            tex.NameHash = JenkHash.GenHash(textureName.ToLowerInvariant());

            MergeTextureIntoYtd(targetYtdPath, tex, textureName);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Write a texture into a .ytd, preserving any OTHER textures already in the target dictionary
    /// (normal/specular maps etc.). Replaces the texture with the matching name, or — if there is
    /// no match — the sole/first texture, so additional maps are never silently dropped.
    /// </summary>
    private static void MergeTextureIntoYtd(string targetYtdPath, Texture tex, string textureName)
    {
        List<Texture> list = new();

        if (File.Exists(targetYtdPath))
        {
            try
            {
                var existing = new YtdFile();
                existing.Load(File.ReadAllBytes(targetYtdPath));
                var items = existing.TextureDict?.Textures?.data_items;
                if (items != null) list = items.ToList();
            }
            catch { list = new(); }
        }

        if (list.Count == 0)
        {
            list.Add(tex);
        }
        else
        {
            int idx = list.FindIndex(t =>
                string.Equals(t.Name, textureName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list[idx] = tex;
            else if (list.Count == 1) list[0] = tex;
            else list.Add(tex);
        }

        var nytd = new YtdFile { TextureDict = new TextureDictionary() };
        nytd.TextureDict.BuildFromTextureList(list);
        File.WriteAllBytes(targetYtdPath, nytd.Save());
    }

    /// <summary>
    /// Build a proper DXT5 DDS (legacy FourCC) that CodeWalker's DDSIO reads — same settings
    /// grzyClothTool uses. Power-of-two sizing + numeric mipmap count.
    /// </summary>
    public static byte[]? BuildBgraDds(string imagePath)
    {
        try
        {
            using var img = new MagickImage(imagePath);
            img.Alpha(AlphaOption.Set);

            uint w = NextPow2((int)img.Width), h = NextPow2((int)img.Height);
            if (w != img.Width || h != img.Height)
                img.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true });

            int mips = Math.Max(1, System.Numerics.BitOperations.Log2(Math.Min(w, h)) - 1);

            img.Format = MagickFormat.Dds;
            img.Settings.SetDefine(MagickFormat.Dds, "compression", "dxt5");
            img.Settings.SetDefine(MagickFormat.Dds, "cluster-fit", "true");
            img.Settings.SetDefine(MagickFormat.Dds, "mipmaps", mips.ToString());
            return img.ToByteArray();
        }
        catch { return null; }
    }

    private static uint NextPow2(int v)
    {
        uint p = 1;
        while (p < v) p <<= 1;
        return p;
    }

    /// <summary>Working canvas size for internal editing. Small source textures are upscaled for painting.</summary>
    public static int EditResolution = 2048;
}
