using System.IO;
using System.Security.Cryptography;
using System.Text;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Renders + caches small preview thumbnails for the unified archive. Clothing items get a real
/// thumbnail from their diffuse .ytd (decoded to PNG, once, then reused). Throttled so a big archive
/// can't thrash the CPU. Vehicle/weapon 3D thumbnails come later (they need the DirectX renderer).
/// </summary>
public static class ThumbnailService
{
    public static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "thumbs");

    private static readonly SemaphoreSlim _gate = new(Math.Max(1, Environment.ProcessorCount / 2));

    /// <summary>Cached PNG path if it already exists (no work), else null.</summary>
    public static string? Cached(string? ytdPath)
    {
        if (string.IsNullOrEmpty(ytdPath)) return null;
        var p = Path.Combine(CacheDir, Key(ytdPath) + ".png");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Path where the isolated 3D render for this item is (or will be) cached. The "g" suffix
    /// version = garment-only renders (no ped body); bumping it invalidates the older with-body cache.</summary>
    public static string Path3D(string key) => Path.Combine(CacheDir, Key(key) + "_3dg.png");

    /// <summary>Cached 3D-render PNG path if it already exists, else null.</summary>
    public static string? Cached3D(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var p = Path3D(key);
        return File.Exists(p) ? p : null;
    }

    /// <summary>Get (generating once, then cached) a small PNG thumbnail for a diffuse .ytd.</summary>
    public static async Task<string?> ForTextureAsync(string? ytdPath)
    {
        if (string.IsNullOrEmpty(ytdPath) || !File.Exists(ytdPath)) return null;
        var outP = Path.Combine(CacheDir, Key(ytdPath) + ".png");
        if (File.Exists(outP)) return outP;

        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => Render(ytdPath, outP)); }
        finally { _gate.Release(); }
    }

    /// <summary>Cached model thumbnail (weapon / vehicle / prop): the model's diffuse texture decoded
    /// and downscaled once, then reused. Returns null when the model has no usable texture.</summary>
    public static async Task<string?> ForModelAsync(AssetCategory category, string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        var outP = Path.Combine(CacheDir, Key($"model::{category}::{modelName}") + ".png");
        if (File.Exists(outP)) return outP;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    var tex = GtaTextureExtractor.ExtractDiffuse(category, modelName);
                    if (tex == null || !File.Exists(tex.PngPath)) return null;
                    using var img = new MagickImage(tex.PngPath);
                    img.Resize(192, 192);
                    img.Format = MagickFormat.Png;
                    Directory.CreateDirectory(CacheDir);
                    img.Write(outP);
                    return outP;
                }
                catch { return null; }
            });
        }
        finally { _gate.Release(); }
    }

    /// <summary>Cached model thumbnail if it already exists on disk (no work), else null.</summary>
    public static string? CachedModel(AssetCategory category, string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        var p = Path.Combine(CacheDir, Key($"model::{category}::{modelName}") + ".png");
        return File.Exists(p) ? p : null;
    }

    private static string? Render(string ytdPath, string outP)
    {
        try
        {
            var ytd = LoadYtd(ytdPath);
            var tex = ytd?.TextureDict?.Textures?.data_items?.FirstOrDefault(t => t != null);
            if (tex == null) return null;

            using var img = NativeTexture.ToMagickImage(tex);   // native BC/DDS decode (no DDSIO)
            if (img == null) return null;
            img.Resize(192, 192);              // fits within 192px, keeps aspect
            img.Format = MagickFormat.Png;
            Directory.CreateDirectory(CacheDir);
            img.Write(outP);
            return outP;
        }
        catch { return null; }
    }

    // Built .ytd files are saved as RPF resources; load raw first, else decompress as a resource.
    private static YtdFile? LoadYtd(string path)
    {
        var data = File.ReadAllBytes(path);
        try { var f = new YtdFile(); f.Load(data); if (f.TextureDict != null) return f; } catch { }
        try
        {
            var e = RpfFile.CreateResourceFileEntry(ref data, 0);
            return RpfFile.GetFile<YtdFile>(e, ResourceBuilder.Decompress(data));
        }
        catch { return null; }
    }

    private static string Key(string s)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
