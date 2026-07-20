using System.Text;

namespace GustavosAssetEditor.Studios.Framework;

// ─────────────────────────────────────────────────────────────────────────────
//  Framework integration — the moat.
//
//  A built clothing asset is only useful once it's wired into the server's
//  appearance/clothing script. This turns the item list into ready-to-drop config
//  for the common FiveM frameworks (illenium-/fivem-appearance stores, a generic
//  SQL catalog for qb/esx, and a neutral JSON manifest). A pure asset builder
//  (like the competitor) stops at the stream files; this closes the last mile.
//
//  Dependency-free (string generation only) → harness-testable.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>One catalog entry. GTA component id + prop flag are supplied by the caller (mapped from the drawable).</summary>
public sealed record AssetItem(
    string Name, string Label, string Sex, int Component, bool IsProp, int Drawable, int TextureCount);

public enum ExportTarget { StoreLua, CatalogSql, Json }

public static class FrameworkExporter
{
    public static string Export(IEnumerable<AssetItem> items, ExportTarget target) => target switch
    {
        ExportTarget.StoreLua   => Lua(items),
        ExportTarget.CatalogSql => Sql(items),
        ExportTarget.Json       => Json(items),
        _ => string.Empty,
    };

    // ── illenium- / fivem-appearance style clothing store table ──────────────────
    private static string Lua(IEnumerable<AssetItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- GustavosAssetEditor clothing export (illenium- / fivem-appearance store format)");
        sb.AppendLine("-- Drop into your store resource and require() it.");
        sb.AppendLine("return {");
        foreach (var sex in new[] { "male", "female" })
        {
            var list = items.Where(i => string.Equals(i.Sex, sex, StringComparison.OrdinalIgnoreCase)).ToList();
            if (list.Count == 0) continue;
            sb.AppendLine($"    {sex} = {{");
            foreach (var i in list)
                sb.AppendLine($"        {{ label = {LuaStr(i.Label)}, component = {i.Component}, " +
                              $"is_prop = {(i.IsProp ? "true" : "false")}, drawable = {i.Drawable}, " +
                              $"textures = {i.TextureCount} }},");
            sb.AppendLine("    },");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    // ── generic catalog table for qb/esx-style clothing shops ────────────────────
    private static string Sql(IEnumerable<AssetItem> items)
    {
        var list = items.ToList();
        var sb = new StringBuilder();
        sb.AppendLine("-- GustavosAssetEditor clothing catalog");
        sb.AppendLine("CREATE TABLE IF NOT EXISTS `gc_clothing` (");
        sb.AppendLine("  `id` INT AUTO_INCREMENT PRIMARY KEY,");
        sb.AppendLine("  `name` VARCHAR(64) NOT NULL,");
        sb.AppendLine("  `label` VARCHAR(128) NOT NULL,");
        sb.AppendLine("  `gender` VARCHAR(8) NOT NULL,");
        sb.AppendLine("  `component` INT NOT NULL,");
        sb.AppendLine("  `is_prop` TINYINT(1) NOT NULL DEFAULT 0,");
        sb.AppendLine("  `drawable` INT NOT NULL,");
        sb.AppendLine("  `textures` INT NOT NULL DEFAULT 1");
        sb.AppendLine(");");
        if (list.Count == 0) return sb.ToString();

        sb.AppendLine("INSERT INTO `gc_clothing` " +
                      "(`name`,`label`,`gender`,`component`,`is_prop`,`drawable`,`textures`) VALUES");
        for (int k = 0; k < list.Count; k++)
        {
            var i = list[k];
            sb.Append($"  ({SqlStr(i.Name)},{SqlStr(i.Label)},{SqlStr(i.Sex)},{i.Component}," +
                      $"{(i.IsProp ? 1 : 0)},{i.Drawable},{i.TextureCount})");
            sb.AppendLine(k == list.Count - 1 ? ";" : ",");
        }
        return sb.ToString();
    }

    // ── neutral JSON manifest ────────────────────────────────────────────────────
    private static string Json(IEnumerable<AssetItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[");
        var list = items.ToList();
        for (int k = 0; k < list.Count; k++)
        {
            var i = list[k];
            sb.Append("  {");
            sb.Append($"\"name\":{JsonStr(i.Name)},\"label\":{JsonStr(i.Label)},\"sex\":{JsonStr(i.Sex)},");
            sb.Append($"\"component\":{i.Component},\"isProp\":{(i.IsProp ? "true" : "false")},");
            sb.Append($"\"drawable\":{i.Drawable},\"textures\":{i.TextureCount}");
            sb.Append('}');
            sb.AppendLine(k == list.Count - 1 ? "" : ",");
        }
        sb.AppendLine("]");
        return sb.ToString();
    }

    // ── escaping (shared, control-char-safe — see FrameworkEscape) ────────────────
    private static string LuaStr(string s)  => FrameworkEscape.Lua(s);
    private static string SqlStr(string s)  => FrameworkEscape.Sql(s);
    private static string JsonStr(string s) => FrameworkEscape.Json(s);
}
