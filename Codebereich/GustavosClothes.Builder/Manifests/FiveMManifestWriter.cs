using System.Text;
using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Manifests;

public static class FiveMManifestWriter
{
    // addonProjectName MUST match the per-addon name the builder used for the YMT filename + dlcName.
    // firstPersonAssets: the "<ped>_<dlc>/<comp>_NNN_x" asset names (caret already turned into '/')
    //   of every drawable that shipped a first-person _1.ydd — drives the FirstPersonAlternateData meta.
    public static void Write(string resourceDir, ClothProject project, string addonProjectName,
                             List<ClothDrawable> drawables, List<string>? firstPersonAssets = null,
                             string? altVarMeta = null)
    {
        var safeProject = Sanitize(addonProjectName);

        var maleComp   = drawables.Where(d => d.Sex == ClothSex.Male   && d.Type.IsComponent()).ToList();
        var femaleComp = drawables.Where(d => d.Sex == ClothSex.Female && d.Type.IsComponent()).ToList();

        // The component-variation YMTs live in stream/ (auto-streamed). The clothing only actually
        // REGISTERS (and its drawables append after vanilla) when a ShopPedApparel meta is declared
        // as SHOP_PED_APPAREL_META_FILE — this is the GTA DLC registration.
        var metaFiles = new List<string>();
        if (maleComp.Count   > 0) metaFiles.Add(WriteShopMeta(resourceDir, "mp_m_freemode_01", safeProject, "SCR_CHAR_MULTIPLAYER",   "m", maleComp));
        if (femaleComp.Count > 0) metaFiles.Add(WriteShopMeta(resourceDir, "mp_f_freemode_01", safeProject, "SCR_CHAR_MULTIPLAYER_F", "f", femaleComp));

        // First-person alternates: when any part shipped a _1.ydd, GTA needs this meta to know which
        // base asset has a first-person variant, otherwise the FP arms aren't swapped in 1st person.
        string? fpMeta = null;
        if (firstPersonAssets is { Count: > 0 })
            fpMeta = WriteFirstPersonMeta(resourceDir, safeProject, firstPersonAssets);

        var sb = new StringBuilder();
        sb.AppendLine("fx_version 'cerulean'");
        sb.AppendLine("game 'gta5'");
        sb.AppendLine();
        sb.AppendLine($"author '{EscapeLua(project.Author)}'");
        sb.AppendLine($"description '{EscapeLua(addonProjectName)} - Built with GustavosClothes'");
        sb.AppendLine("version '1.0.0'");
        sb.AppendLine();

        var allFiles = new List<string>(metaFiles);
        if (fpMeta != null) allFiles.Add(fpMeta);
        if (altVarMeta != null) allFiles.Add(altVarMeta);

        if (allFiles.Count > 0)
        {
            sb.AppendLine("files {");
            for (int i = 0; i < allFiles.Count; i++)
                sb.AppendLine($"    '{allFiles[i]}'{(i < allFiles.Count - 1 ? "," : "")}");
            sb.AppendLine("}");
            sb.AppendLine();
            foreach (var m in metaFiles)
                sb.AppendLine($"data_file 'SHOP_PED_APPAREL_META_FILE' '{m}'");
            if (fpMeta != null)
                sb.AppendLine($"data_file 'PED_FIRST_PERSON_ALTERNATE_DATA' '{fpMeta}'");
            if (altVarMeta != null)
                sb.AppendLine($"data_file 'ALTERNATE_VARIATIONS_FILE' '{altVarMeta}'");
        }

        File.WriteAllText(Path.Combine(resourceDir, "fxmanifest.lua"), sb.ToString());
    }

    // ShopPedApparel registration meta. pedComponents is now FILLED with one <Item> per component
    // drawable (matching real packs from Durty/grzy), which explicitly registers each variation.
    private static string WriteShopMeta(string resourceDir, string pedName, string project, string eChar,
                                        string g, List<ClothDrawable> components)
    {
        var fileName = $"{pedName}_{project}.meta";
        var gUp = g.ToUpperInvariant();

        var items = new StringBuilder();
        foreach (var d in components.OrderBy(x => x.Type).ThenBy(x => x.Index))
        {
            var comp = ECompType(d.Type);
            // Unique-but-stable label key per item. Without a GXT entry it isn't a readable name, but
            // it registers the item (same role as Durty's CLO_DCT_* hashes).
            var hash = $"GC_{ComponentSuffix(d.Type).ToUpperInvariant()}_{d.Index}_{gUp}";
            items.Append(
$@"        <Item>
            <lockHash />
            <cost value=""0"" />
            <textLabel />
            <uniqueNameHash>{hash}</uniqueNameHash>
            <eShopEnum>CLO_SHOP_NONE</eShopEnum>
            <locate value=""-99"" />
            <scriptSaveData value=""0"" />
            <restrictionTags />
            <forcedComponents />
            <variantComponents />
            <drawableIndex value=""0"" />
            <localDrawableIndex value=""{d.Index}"" />
            <eCompType>{comp}</eCompType>
            <textureIndex value=""0"" />
            <isInOutfit value=""false"" />
        </Item>
");
        }

        var xml =
$@"<?xml version=""1.0"" encoding=""UTF-8""?>
<ShopPedApparel>
  <pedName>{pedName}</pedName>
  <dlcName>{project}</dlcName>
  <fullDlcName>{pedName}_{project}</fullDlcName>
  <eCharacter>{eChar}</eCharacter>
  <creatureMetaData>mp_creaturemetadata_{g}_{project}</creatureMetaData>
  <pedOutfits />
  <pedComponents>
{items}  </pedComponents>
  <pedProps />
</ShopPedApparel>";
        File.WriteAllText(Path.Combine(resourceDir, fileName), xml);
        return fileName;
    }

    private static string WriteFirstPersonMeta(string resourceDir, string project, List<string> assets)
    {
        var fileName = $"first_person_alternates_{project}.meta";
        var items = new StringBuilder();
        foreach (var a in assets)
            items.Append(
$@"      <Item>
        <assetName>{a}</assetName>
        <alternate value=""1"" />
      </Item>
");
        var xml =
$@"<?xml version=""1.0"" encoding=""UTF-8""?>
<FirstPersonAlternateData>
  <alternates>
{items}  </alternates>
</FirstPersonAlternateData>";
        File.WriteAllText(Path.Combine(resourceDir, fileName), xml);
        return fileName;
    }

    // DrawableType → GTA PV_COMP_* enum used in ShopPedApparel.
    private static string ECompType(DrawableType type) => type switch
    {
        DrawableType.Head       => "PV_COMP_HEAD",
        DrawableType.Mask       => "PV_COMP_BERD",
        DrawableType.Hair       => "PV_COMP_HAIR",
        DrawableType.Torso      => "PV_COMP_UPPR",
        DrawableType.Leg        => "PV_COMP_LOWR",
        DrawableType.Bag        => "PV_COMP_HAND",
        DrawableType.Shoes      => "PV_COMP_FEET",
        DrawableType.Accessory  => "PV_COMP_TEEF",
        DrawableType.Undershirt => "PV_COMP_ACCS",
        DrawableType.BodyArmor  => "PV_COMP_TASK",
        DrawableType.Decal      => "PV_COMP_DECL",
        DrawableType.Top        => "PV_COMP_JBIB",
        _ => "PV_COMP_UPPR"
    };

    private static string ComponentSuffix(DrawableType type) => type.GetComponentSuffix();   // shared Core mapping

    private static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var result = string.Create(name.Length, name, static (span, s) =>
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                span[i] = char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_';
            }
        });
        return result.Trim('_');
    }

    // Single-quoted Lua string body for the fxmanifest. Backslash first (don't double-escape our own
    // escapes), then the apostrophe, then fold newlines to a space — a raw backslash or newline in the
    // author/description would break the line and stop the whole resource from loading.
    private static string EscapeLua(string s)
        => (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", " ").Replace("\n", " ");
}
