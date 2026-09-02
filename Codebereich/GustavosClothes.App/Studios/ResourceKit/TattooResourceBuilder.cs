using System.Globalization;
using System.Text;
using System.Xml.Linq;
using GustavosAssetEditor.Studios.TextureEditor;
using ImageMagick;

namespace GustavosAssetEditor.Studios.ResourceKit;

public enum TattooGender { DontCare, Male, Female }

public sealed record TattooResourceOptions(
    string ResourceName,
    string CollectionName,
    string OverlayName,
    string Zone,
    TattooGender Gender,
    double UvX,
    double UvY,
    double ScaleX,
    double ScaleY,
    double Rotation,
    string Facing,
    int Price = 0);

public sealed record TattooResourceResult(string ResourcePath, string CollectionName, string OverlayName, uint CollectionHash, uint OverlayHash);
public sealed record TattooResourceInput(TattooResourceOptions Options, MagickImage Artwork);
public sealed record TattooResourceBatchResult(string ResourcePath, IReadOnlyList<TattooResourceResult> Items);

/// <summary>Builds a drop-in FiveM addon tattoo resource without external tools.</summary>
public static class TattooResourceBuilder
{
    public static TattooResourceResult Build(string outputRoot, TattooResourceOptions raw, MagickImage artwork)
    {
        var batch = BuildMany(outputRoot, new[] { new TattooResourceInput(raw, artwork) });
        return batch.Items[0];
    }

    /// <summary>Builds one FiveM tattoo resource containing every edited zone as its own overlay.</summary>
    public static TattooResourceBatchResult BuildMany(string outputRoot, IReadOnlyList<TattooResourceInput> rawItems)
    {
        ArgumentNullException.ThrowIfNull(rawItems);
        if (rawItems.Count == 0) throw new ArgumentException("Mindestens ein Tattoo-Overlay wird benötigt.", nameof(rawItems));

        var first = rawItems[0].Options;
        var resource = Sanitize(first.ResourceName, "gc_tattoos");
        var collection = Sanitize(first.CollectionName, resource + "_overlays");
        var normalized = new List<TattooResourceInput>(rawItems.Count);
        var usedOverlays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in rawItems)
        {
            ArgumentNullException.ThrowIfNull(item.Artwork);
            var overlay = Sanitize(item.Options.OverlayName, resource + "_01");
            string unique = overlay;
            for (int suffix = 2; !usedOverlays.Add(unique); suffix++) unique = overlay + "_" + suffix;
            var options = item.Options with
            {
                ResourceName = resource,
                CollectionName = collection,
                OverlayName = unique,
            };
            normalized.Add(new TattooResourceInput(options, item.Artwork));
        }

        var root = Path.Combine(outputRoot, resource);
        var stream = Path.Combine(root, "stream");
        if (Directory.Exists(stream)) Directory.Delete(stream, true);
        Directory.CreateDirectory(stream);

        foreach (var item in normalized)
        {
            string ytd = Path.Combine(stream, item.Options.OverlayName + ".ytd");
            if (!TextureEditorBuildBridge.ExportImageToYtd(item.Artwork, ytd, item.Options.OverlayName))
                throw new InvalidOperationException($"Die native YTD-Erzeugung ist für {item.Options.OverlayName} fehlgeschlagen.");
        }

        var optionsList = normalized.Select(item => item.Options).ToArray();
        File.WriteAllText(Path.Combine(stream, collection + ".xml"), OverlayXml(optionsList), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(stream, "shop_tattoo.meta"), ShopMeta(optionsList), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "fxmanifest.lua"), FxManifest(optionsList[0]), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "client.lua"), ClientLua(optionsList), new UTF8Encoding(false));

        var results = optionsList.Select(o => new TattooResourceResult(root, collection, o.OverlayName,
            Joaat(collection), Joaat(o.OverlayName))).ToArray();
        return new TattooResourceBatchResult(root, results);
    }

    private static string OverlayXml(IReadOnlyList<TattooResourceOptions> options)
    {
        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("PedDecorationCollection",
                new XElement("bRequiredForSync", new XAttribute("value", "true")),
                new XElement("presets", options.Select(PresetXml))));
        return doc.ToString();
    }

    private static XElement PresetXml(TattooResourceOptions o)
    {
        string gender = o.Gender switch { TattooGender.Male => "GENDER_MALE", TattooGender.Female => "GENDER_FEMALE", _ => "GENDER_DONTCARE" };
        return new XElement("Item",
            Vec("uvPos", o.UvX, o.UvY),
            Vec("scale", o.ScaleX, o.ScaleY),
            new XElement("rotation", new XAttribute("value", F(o.Rotation))),
            new XElement("nameHash", o.OverlayName),
            new XElement("txdHash", o.OverlayName),
            new XElement("txtHash", o.OverlayName),
            new XElement("zone", o.Zone),
            new XElement("type", "TYPE_TATTOO"),
            new XElement("faction", "FM"),
            new XElement("garment", "All"),
            new XElement("gender", gender),
            new XElement("award"),
            new XElement("awardLevel"));
    }

    private static string ShopMeta(IReadOnlyList<TattooResourceOptions> options)
    {
        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("TattooShopItemArray",
                new XElement("TattooShopItems", options.Select(ShopItemXml))));
        return doc.ToString();
    }

    private static XElement ShopItemXml(TattooResourceOptions o)
    {
        string faction = o.Gender == TattooGender.Female ? "TATTOO_MP_FM_F" : "TATTOO_MP_FM";
        string pdz = o.Zone.Replace("ZONE_", "PDZ_", StringComparison.Ordinal);
        return new XElement("Item",
            new XElement("id", new XAttribute("value", Joaat(o.OverlayName) & 0x7FFFFFFFu)),
            new XElement("cost", new XAttribute("value", Math.Max(0, o.Price))),
            new XElement("textLabel", o.OverlayName.ToUpperInvariant()),
            new XElement("collection", o.CollectionName),
            new XElement("preset", o.OverlayName),
            new XElement("zone", pdz),
            new XElement("eFacing", o.Facing),
            new XElement("updateGroup", UpdateGroup(o.Zone)),
            new XElement("eFaction", faction),
            new XElement("lockHash"));
    }

    private static string FxManifest(TattooResourceOptions o) => $$"""
fx_version 'cerulean'
game 'gta5'

author 'Gustavos Multi Fivemtool'
description 'Native addon tattoo: {{o.OverlayName}}'
version '1.0.0'

files {
    'stream/{{o.CollectionName}}.xml',
    'stream/shop_tattoo.meta'
}

data_file 'PED_OVERLAY_FILE' 'stream/{{o.CollectionName}}.xml'
data_file 'TATTOO_SHOP_DLC_FILE' 'stream/shop_tattoo.meta'

client_script 'client.lua'
""";

    private static string ClientLua(IReadOnlyList<TattooResourceOptions> options)
    {
        var lines = new StringBuilder();
        lines.AppendLine("local tattoos = {");
        for (int i = 0; i < options.Count; i++)
        {
            var o = options[i];
            lines.AppendLine($"    {{ collection = '{o.CollectionName}', overlay = '{o.OverlayName}', zone = '{o.Zone}' }},");
        }
        lines.AppendLine("}");
        lines.AppendLine();
        lines.AppendLine("exports('getTattoos', function()");
        lines.AppendLine("    return tattoos");
        lines.AppendLine("end)");
        lines.AppendLine();
        lines.AppendLine("exports('applyTattoo', function(ped, index)");
        lines.AppendLine("    ped = ped or PlayerPedId()");
        lines.AppendLine("    local tattoo = tattoos[index or 1]");
        lines.AppendLine("    if tattoo then AddPedDecorationFromHashes(ped, joaat(tattoo.collection), joaat(tattoo.overlay)) end");
        lines.AppendLine("end)");
        lines.AppendLine();
        lines.AppendLine($"exports('getTattoo', function() return tattoos[1] end)");
        return lines.ToString();
    }

    private static XElement Vec(string name, double x, double y) => new(name, new XAttribute("x", F(x)), new XAttribute("y", F(y)));
    private static string F(double value) => Math.Clamp(value, -10, 10).ToString("0.000000", CultureInfo.InvariantCulture);
    private static string UpdateGroup(string zone) => zone switch
    {
        "ZONE_LEFT_ARM" => "ARM_LEFT_LOWER_SLEEVE",
        "ZONE_RIGHT_ARM" => "ARM_RIGHT_LOWER_SLEEVE",
        "ZONE_LEFT_LEG" => "LEG_LEFT",
        "ZONE_RIGHT_LEG" => "LEG_RIGHT",
        "ZONE_HEAD" => "Face",
        _ => "TORSO",
    };

    private static string Sanitize(string value, string fallback)
    {
        var s = new string((value ?? "").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray()).Trim('_');
        return string.IsNullOrEmpty(s) ? fallback : s;
    }

    public static uint Joaat(string value)
    {
        uint hash = 0;
        foreach (char c in value.ToLowerInvariant()) { hash += c; hash += hash << 10; hash ^= hash >> 6; }
        hash += hash << 3; hash ^= hash >> 11; hash += hash << 15;
        return hash;
    }
}
