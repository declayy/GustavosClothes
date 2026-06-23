using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Splitter;

public static class AddonSplitter
{
    /// <summary>
    /// Splits drawables into addon chunks. GTA's limit is per COMPONENT TYPE (max 128 drawables
    /// of each type per addon), NOT a total per addon. So we chunk each component type into
    /// groups of <paramref name="maxPerType"/> and pack one group of every type into each addon.
    /// A pack only splits into multiple addons when some single type exceeds the limit — different
    /// types (Tops, Legs, Shoes, …) stay together in one addon instead of fragmenting needlessly.
    /// </summary>
    public static List<List<ClothDrawable>> Split(IEnumerable<ClothDrawable> drawables, int maxPerType)
    {
        var list = drawables.ToList();
        if (list.Count == 0) return new List<List<ClothDrawable>>();
        if (maxPerType < 1) maxPerType = 1;

        // Preserve input order within each component type.
        var byType = list.GroupBy(d => d.Type).Select(g => g.ToList()).ToList();

        int addonCount = byType.Max(g => (int)Math.Ceiling(g.Count / (double)maxPerType));

        var chunks = new List<List<ClothDrawable>>();
        for (int i = 0; i < addonCount; i++)
        {
            var chunk = new List<ClothDrawable>();
            foreach (var group in byType)
                chunk.AddRange(group.Skip(i * maxPerType).Take(maxPerType));
            if (chunk.Count > 0)
                chunks.Add(chunk);
        }

        return chunks;
    }
}
