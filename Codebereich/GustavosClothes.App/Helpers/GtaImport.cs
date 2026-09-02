using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// One entry point for "get everything from the GTA files": clothing (both sexes) into the clothing
/// archive, plus vehicles / aircraft / boats / weapons into the asset catalog. This is the single
/// "GTA V laden" action — no male/female split, no separate catalog step for the user.
/// </summary>
public static class GtaImport
{
    public sealed record Result(int Clothing, int Catalog, bool CacheReady);

    public static async Task<Result> LoadEverythingAsync(IProgress<string>? progress = null)
    {
        progress ??= new Progress<string>();

        if (!GameCacheService.IsReady)
        {
            progress.Report("GTA-V-Dateien werden geladen …");
            await GameCacheService.InitializeAsync(progress);
        }

        var cache = GameCacheService.Cache;
        if (cache == null || !GameCacheService.IsReady)
            return new Result(0, 0, CacheReady: false);

        // ── Clothing: both sexes, extracted once, then reused from the archive ──────────────────
        int clothing = 0;
        var expected = GtaDrawableLoader.SupportedComponentTypes.Select(t => (int)t).ToHashSet();
        foreach (var sex in new[] { ClothSex.Male, ClothSex.Female })
        {
            bool complete = ArchiveService.IsCurrentSchema
                            && ArchiveService.HasStandard(sex)
                            && expected.IsSubsetOf(ArchiveService.StandardTypes(sex));
            if (complete) continue;

            if (!ArchiveService.IsCurrentSchema && ArchiveService.HasStandard(sex))
                ArchiveService.ClearStandard();

            progress.Report($"Kleidung wird extrahiert ({(sex == ClothSex.Male ? "Männer" : "Frauen")}) …");
            var drawables = await GtaDrawableLoader.ExtractAllFreemodeAsync(
                cache, sex, ArchiveService.StandardDir, progress);
            foreach (var d in drawables) ArchiveService.AddStandard(d);
            clothing += drawables.Count;
        }
        ArchiveService.Commit();
        ArchiveService.MarkSchemaCurrent();

        // ── Vehicles / aircraft / boats / weapons ──────────────────────────────────────────────
        progress.Report("Fahrzeuge & Waffen werden indexiert …");
        int catalog = await Task.Run(() => AssetCatalog.Build(cache));

        return new Result(clothing, catalog, CacheReady: true);
    }
}
