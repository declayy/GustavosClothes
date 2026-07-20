using System.Text;

namespace GustavosAssetEditor.Studios.Framework;

// ─────────────────────────────────────────────────────────────────────────────
//  Framework config for the leapfrog asset types — vehicles & weapons.
//
//  Same "last mile" idea as the clothing exporter, extended to the asset types
//  the competitor doesn't create: vehicle shop catalogs (qb-vehicleshop style)
//  and weapon skin/tint catalogs. Pure string generation → harness-testable.
// ─────────────────────────────────────────────────────────────────────────────

public sealed record VehicleAsset(string Model, string Label, string Brand, string Category, int Price, int LiveryCount);
public sealed record WeaponAsset(string Name, string Label, string Category, int SkinCount);

public enum DataFormat { Lua, Sql, Json }

public static class VehicleWeaponExporter
{
    // ── vehicles (qb-vehicleshop shared/vehicles.lua style) ──────────────────────
    public static string ExportVehicles(IEnumerable<VehicleAsset> vehicles, DataFormat fmt)
    {
        var list = vehicles.ToList();
        var sb = new StringBuilder();
        switch (fmt)
        {
            case DataFormat.Lua:
                sb.AppendLine("-- GustavosAssetEditor vehicle catalog (qb-vehicleshop shared/vehicles.lua format)");
                sb.AppendLine("return {");
                foreach (var v in list)
                    sb.AppendLine($"    {{ model = {Lua(v.Model)}, name = {Lua(v.Label)}, brand = {Lua(v.Brand)}, " +
                                  $"price = {v.Price}, category = {Lua(v.Category)}, liveries = {v.LiveryCount} }},");
                sb.AppendLine("}");
                break;
            case DataFormat.Sql:
                sb.AppendLine("CREATE TABLE IF NOT EXISTS `gc_vehicles` (");
                sb.AppendLine("  `id` INT AUTO_INCREMENT PRIMARY KEY, `model` VARCHAR(64) NOT NULL,");
                sb.AppendLine("  `label` VARCHAR(128) NOT NULL, `brand` VARCHAR(64), `category` VARCHAR(32),");
                sb.AppendLine("  `price` INT NOT NULL DEFAULT 0, `liveries` INT NOT NULL DEFAULT 0);");
                if (list.Count > 0)
                {
                    sb.AppendLine("INSERT INTO `gc_vehicles` (`model`,`label`,`brand`,`category`,`price`,`liveries`) VALUES");
                    for (int k = 0; k < list.Count; k++)
                    {
                        var v = list[k];
                        sb.Append($"  ({Sql(v.Model)},{Sql(v.Label)},{Sql(v.Brand)},{Sql(v.Category)},{v.Price},{v.LiveryCount})");
                        sb.AppendLine(k == list.Count - 1 ? ";" : ",");
                    }
                }
                break;
            default:
                sb.AppendLine("[");
                for (int k = 0; k < list.Count; k++)
                {
                    var v = list[k];
                    sb.Append($"  {{\"model\":{Json(v.Model)},\"label\":{Json(v.Label)},\"brand\":{Json(v.Brand)}," +
                              $"\"category\":{Json(v.Category)},\"price\":{v.Price},\"liveries\":{v.LiveryCount}}}");
                    sb.AppendLine(k == list.Count - 1 ? "" : ",");
                }
                sb.AppendLine("]");
                break;
        }
        return sb.ToString();
    }

    // ── weapons (skin / tint catalog) ────────────────────────────────────────────
    public static string ExportWeapons(IEnumerable<WeaponAsset> weapons, DataFormat fmt)
    {
        var list = weapons.ToList();
        var sb = new StringBuilder();
        switch (fmt)
        {
            case DataFormat.Lua:
                sb.AppendLine("-- GustavosAssetEditor weapon skin catalog");
                sb.AppendLine("return {");
                foreach (var w in list)
                    sb.AppendLine($"    {{ name = {Lua(w.Name)}, label = {Lua(w.Label)}, " +
                                  $"category = {Lua(w.Category)}, skins = {w.SkinCount} }},");
                sb.AppendLine("}");
                break;
            case DataFormat.Sql:
                sb.AppendLine("CREATE TABLE IF NOT EXISTS `gc_weapons` (");
                sb.AppendLine("  `id` INT AUTO_INCREMENT PRIMARY KEY, `name` VARCHAR(64) NOT NULL,");
                sb.AppendLine("  `label` VARCHAR(128) NOT NULL, `category` VARCHAR(32), `skins` INT NOT NULL DEFAULT 0);");
                if (list.Count > 0)
                {
                    sb.AppendLine("INSERT INTO `gc_weapons` (`name`,`label`,`category`,`skins`) VALUES");
                    for (int k = 0; k < list.Count; k++)
                    {
                        var w = list[k];
                        sb.Append($"  ({Sql(w.Name)},{Sql(w.Label)},{Sql(w.Category)},{w.SkinCount})");
                        sb.AppendLine(k == list.Count - 1 ? ";" : ",");
                    }
                }
                break;
            default:
                sb.AppendLine("[");
                for (int k = 0; k < list.Count; k++)
                {
                    var w = list[k];
                    sb.Append($"  {{\"name\":{Json(w.Name)},\"label\":{Json(w.Label)}," +
                              $"\"category\":{Json(w.Category)},\"skins\":{w.SkinCount}}}");
                    sb.AppendLine(k == list.Count - 1 ? "" : ",");
                }
                sb.AppendLine("]");
                break;
        }
        return sb.ToString();
    }

    // Control-char-safe escaping lives in FrameworkEscape (shared with FrameworkExporter).
    private static string Lua(string s)  => FrameworkEscape.Lua(s);
    private static string Sql(string s)  => FrameworkEscape.Sql(s);
    private static string Json(string s) => FrameworkEscape.Json(s);
}
