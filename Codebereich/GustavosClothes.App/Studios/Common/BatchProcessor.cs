using ImageMagick;
using GustavosAssetEditor.Studios.Embroidery;

namespace GustavosAssetEditor.Studios.Common;

// ─────────────────────────────────────────────────────────────────────────────
//  Batch pipeline — run the studios over a whole folder in one shot.
//
//  Composes the verified engines (embroidery + normal/spec derivation) into a
//  fault-tolerant bulk processor: point it at a folder of logos/artwork and get a
//  ready output tree of patches + maps. Usable headless (CLI/automation) even
//  before the WPF UI exists, and directly answers "immens verbesserte
//  Verarbeitung" at scale. Dependency-free beyond the studio modules it composes.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class BatchOptions
{
    public bool Embroidery { get; set; } = true;
    public string EmbroideryPreset { get; set; } = "Patch";
    public bool NormalSpec { get; set; } = false;
    public MagickColor Fabric { get; set; } = new(28, 32, 44);
    public string[] Extensions { get; set; } = { ".png", ".jpg", ".jpeg", ".webp" };
    public bool Recursive { get; set; } = true;
}

public sealed record BatchItemResult(string Source, bool Ok, string? Error, int Outputs);

public sealed class BatchReport
{
    public int Total { get; set; }
    public int Ok { get; set; }
    public int Failed { get; set; }
    public List<BatchItemResult> Items { get; } = new();
}

public static class BatchProcessor
{
    public static BatchReport Run(string inputDir, string outputDir, BatchOptions? options = null,
                                  Action<int, int, string>? progress = null)
    {
        var opt = options ?? new BatchOptions();
        Directory.CreateDirectory(outputDir);
        var files = CollectImages(inputDir, opt);
        var report = new BatchReport { Total = files.Count };

        int done = 0;
        var usedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var name = Path.GetFileNameWithoutExtension(f);
            // Two sources can share a base name (logo.png + logo.jpg, or a/logo.png +
            // b/logo.png). Without disambiguation they'd map to the same folder and the
            // later one would silently overwrite the earlier one's outputs.
            var itemDir = UniqueDir(outputDir, Sanitize(name), usedDirs);
            int outputs = 0; bool ok = true; string? err = null;
            try
            {
                Directory.CreateDirectory(itemDir);
                if (opt.Embroidery)
                {
                    var run = EmbroideryStudio.Process(f, EmbroideryStudio.GetPreset(opt.EmbroideryPreset),
                                                       Path.Combine(itemDir, "embroidery"), opt.Fabric);
                    outputs += run.WrittenFiles.Count;
                }
                if (opt.NormalSpec)
                {
                    using var img = new MagickImage(f);
                    using var n = TextureMaps.NormalFromDiffuse(img);
                    using var s = TextureMaps.SpecFromDiffuse(img);
                    n.Write(Path.Combine(itemDir, "normal.png"));
                    s.Write(Path.Combine(itemDir, "spec.png"));
                    outputs += 2;
                }
            }
            catch (Exception ex) { ok = false; err = ex.Message; }

            report.Items.Add(new BatchItemResult(f, ok, err, outputs));
            if (ok) report.Ok++; else report.Failed++;
            done++;
            progress?.Invoke(done, files.Count, name);
        }
        return report;
    }

    // Fault-tolerant image walk (skips unreadable/over-MAX_PATH folders instead of aborting).
    private static List<string> CollectImages(string root, BatchOptions opt)
    {
        var exts = new HashSet<string>(opt.Extensions, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (exts.Contains(Path.GetExtension(f))) result.Add(f);
            }
            catch { }
            if (!opt.Recursive) break;
            try { foreach (var sub in Directory.EnumerateDirectories(dir)) stack.Push(sub); }
            catch { }
        }
        return result;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "image" : cleaned;
    }

    // A per-source output folder that is unique both within this run (usedDirs) and
    // against folders already on disk (so a second run doesn't clobber the first).
    private static string UniqueDir(string outputDir, string baseName, HashSet<string> used)
    {
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(outputDir, i == 1 ? baseName : $"{baseName} ({i})");
            if (!used.Contains(candidate) && !Directory.Exists(candidate))
            {
                used.Add(candidate);
                return candidate;
            }
        }
    }
}
