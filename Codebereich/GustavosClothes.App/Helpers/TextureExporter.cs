using System.IO;
using System.Linq;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Exports a built .ytd's diffuse texture as a PNG into the BuildedTxtrs folder (next to the live
/// folder). Gives the user a flat, browsable set of every texture that actually shipped in a build.
/// </summary>
public static class TextureExporter
{
    public static readonly string BuildedDir = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "BuildedTxtrs");

    // Building a large pack emits hundreds of these previews. Firing an unbounded Task.Run per texture
    // floods the thread pool with heavy DDS→PNG decodes that fight the running build for cores. Cap the
    // background concurrency so previews stay a quiet side-effect and never make the build feel sluggish.
    private static readonly SemaphoreSlim _exportGate = new(Math.Max(1, Environment.ProcessorCount / 4));

    /// <summary>Fire-and-forget PNG export, throttled so it can't thrash the CPU during a build.</summary>
    public static void QueueExport(string ytdPath, string pngBaseName)
    {
        _ = Task.Run(async () =>
        {
            await _exportGate.WaitAsync().ConfigureAwait(false);
            try { ExportYtdToPng(ytdPath, pngBaseName); }
            finally { _exportGate.Release(); }
        });
    }

    public static void ExportYtdToPng(string ytdPath, string pngBaseName)
    {
        try
        {
            if (!File.Exists(ytdPath)) return;
            var ytd = LoadYtd(ytdPath);
            var tex = ytd?.TextureDict?.Textures?.data_items?.FirstOrDefault(t => t != null);
            if (tex == null) return;

            var dds = DDSIO.GetDDSFile(tex);
            using var img = new MagickImage(dds);
            img.Format = MagickFormat.Png;

            Directory.CreateDirectory(BuildedDir);
            var name = string.Concat((pngBaseName ?? "texture").Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '^' || c == '-' ? c : '_'));
            img.Write(Path.Combine(BuildedDir, name + ".png"));
        }
        catch { /* a preview PNG is best-effort — never fail the build over it */ }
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
}
