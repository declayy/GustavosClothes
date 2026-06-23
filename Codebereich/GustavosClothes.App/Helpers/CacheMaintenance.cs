using System.IO;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Keeps the on-disk build caches from growing without bound. The texture optimiser caches one
/// optimised .ytd per source texture (keyed by content hash) in AppData\GustavosClothes\optimized —
/// repeated large-pack builds (thousands of textures each) would otherwise accumulate gigabytes that
/// are never reclaimed. Deleting cache files is always safe: they are regenerated on demand.
/// </summary>
public static class CacheMaintenance
{
    private static string AppData(string sub) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", sub);

    /// <summary>Fire-and-forget at startup: prune oldest cache files if a cache exceeds its cap.</summary>
    public static void PruneInBackground()
        => System.Threading.Tasks.Task.Run(() =>
        {
            // Optimised-texture cache: large (.ytd per source), pruned at 2 GB → 1 GB.
            try { Prune(AppData("optimized"), 2L * 1024 * 1024 * 1024, 1024L * 1024 * 1024); } catch { }
            // BuildedTxtrs PNG previews: keep a generous but bounded set, 500 MB → 250 MB.
            try { Prune(AppData("BuildedTxtrs"), 500L * 1024 * 1024, 250L * 1024 * 1024); } catch { }
            // Generated-LOD .ydd cache: one LOD'd model per source (larger than the original), 2 GB → 1 GB.
            try { Prune(AppData("lods"), 2L * 1024 * 1024 * 1024, 1024L * 1024 * 1024); } catch { }
            // Live-edit scratch (.dds/.png) — normally cleaned per session, but a crashed session can
            // leave orphans. Pure scratch (never referenced by items), so safe to prune. 200 MB → 50 MB.
            try { Prune(AppData("live"), 200L * 1024 * 1024, 50L * 1024 * 1024); } catch { }
            // Working copies (edited/imported textures) — these CAN be referenced by custom items, so we
            // prune oldest-first but NEVER delete a file still referenced by the manifest. Generous cap
            // so it only trims genuinely orphaned edits from long sessions. 2 GB → 1 GB.
            try { Prune(AppData("workingcopies"), 2L * 1024 * 1024 * 1024, 1024L * 1024 * 1024,
                        ArchiveService.ReferencedFiles()); } catch { }
        });

    private static void Prune(string dir, long capBytes, long targetBytes, HashSet<string>? keep = null)
    {
        if (!Directory.Exists(dir)) return;

        var files = new DirectoryInfo(dir).GetFiles("*", SearchOption.TopDirectoryOnly);
        long total = files.Sum(f => f.Length);
        if (total <= capBytes) return;

        // Delete oldest-first (by last write) until we're back under the target — but NEVER a file the
        // caller marked as still referenced (live item data, not regenerable scratch).
        foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= targetBytes) break;
            if (keep != null && keep.Contains(f.FullName)) continue;
            try { var len = f.Length; f.Delete(); total -= len; } catch { }
        }
    }
}
