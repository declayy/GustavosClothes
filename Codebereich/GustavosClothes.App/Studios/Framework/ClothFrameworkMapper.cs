using GustavosClothes.Core.Models;

namespace GustavosAssetEditor.Studios.Framework;

/// <summary>
/// Maps real GC clothing drawables to <see cref="AssetItem"/> catalog entries and writes the whole
/// framework bundle (store.lua + catalog.sql + manifest.json) next to a build. Kept separate from
/// <see cref="FrameworkExporter"/> so that stays dependency-free/harness-testable; this file is the
/// only one that knows about the GC <see cref="ClothDrawable"/> model.
/// </summary>
public static class ClothFrameworkMapper
{
    public static List<AssetItem> Map(IEnumerable<ClothDrawable> drawables)
    {
        var items = drawables as IList<ClothDrawable> ?? drawables.ToList();

        // The in-game slot per item is its ordinal within its (sex, DrawableType) group,
        // items sorted by original archive index — this mirrors the builder's
        // RenumberPerComponent EXACTLY. Using the raw d.Index here would make the
        // catalog's `drawable` fields point at the wrong in-game clothing item.
        var ordinal = new Dictionary<ClothDrawable, int>();
        foreach (var grp in items.GroupBy(d => ((int)d.Sex, d.Type)))
        {
            int i = 0;
            foreach (var d in grp.OrderBy(d => d.Index)) ordinal[d] = i++;
        }

        var list = new List<AssetItem>(items.Count);
        foreach (var d in items)
        {
            list.Add(new AssetItem(
                Name: d.Name,
                Label: !string.IsNullOrWhiteSpace(d.SourceName) ? d.SourceName! : d.Name,
                Sex: d.Sex == ClothSex.Male ? "male" : "female",
                Component: d.Type.GetTypeId(),      // GTA component / prop id
                IsProp: d.Type.IsProp(),
                Drawable: ordinal[d],
                TextureCount: Math.Max(1, d.Textures.Count)));
        }
        return list;
    }

    /// <summary>Write store.lua + catalog.sql + manifest.json for these items into <paramref name="outDir"/>.</summary>
    public static void ExportAll(IEnumerable<ClothDrawable> drawables, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var items = Map(drawables);
        File.WriteAllText(Path.Combine(outDir, "store.lua"),    FrameworkExporter.Export(items, ExportTarget.StoreLua));
        File.WriteAllText(Path.Combine(outDir, "catalog.sql"),  FrameworkExporter.Export(items, ExportTarget.CatalogSql));
        File.WriteAllText(Path.Combine(outDir, "manifest.json"), FrameworkExporter.Export(items, ExportTarget.Json));
    }
}
