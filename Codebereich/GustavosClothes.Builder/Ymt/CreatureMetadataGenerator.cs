using System.Xml;
using System.Xml.Linq;
using CodeWalker.GameFiles;
using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Ymt;

/// <summary>
/// Generates the mp_creaturemetadata_{m|f}_{project}.ymt (RBF format) that GTA needs for
/// expression-driven parts: high-heel shoes (foot lift) and head props (hair scaling under
/// hats). Without it such parts load but the expression doesn't apply (heels sink into the
/// floor, hair clips through hats). Mirrors grzyClothTool's generator structure 1:1.
/// </summary>
public static class CreatureMetadataGenerator
{
    /// <returns>true if a file was written (only when at least one part needs it).</returns>
    public static bool Generate(
        string streamDir,
        string projectName,
        ClothSex sex,
        IReadOnlyList<ClothDrawable> components,
        IReadOnlyList<ClothDrawable> props)
    {
        var heelShoes = components.Where(c => c.Type == DrawableType.Shoes && c.IsHighHeel).ToList();
        var headProps = props.Where(p => p.Type == DrawableType.PropHead).ToList();
        if (heelShoes.Count == 0 && headProps.Count == 0) return false;

        XElement xml = new("CCreatureMetaData");

        var pedComp = new XElement("pedCompExpressions");
        foreach (var shoe in heelShoes)
        {
            var item = new XElement("Item");
            item.Add(new XElement("pedCompID", new XAttribute("value", "0x6")));                     // feet slot
            item.Add(new XElement("pedCompVarIndex", new XAttribute("value", $"0x{shoe.Index:X}")));
            item.Add(new XElement("pedCompExpressionIndex", new XAttribute("value", "0x4")));
            item.Add(new XElement("tracks", new XAttribute("content", "char_array"), 33));
            item.Add(new XElement("ids", new XAttribute("content", "short_array"), 28462));
            item.Add(new XElement("types", new XAttribute("content", "char_array"), 2));
            item.Add(new XElement("components", new XAttribute("content", "char_array"), 1));
            pedComp.Add(item);
        }
        xml.Add(pedComp);

        var pedProp = new XElement("pedPropExpressions");
        if (headProps.Count > 0)
        {
            // Vanilla files always carry this leading -1 entry; omitting it has caused FiveM crashes.
            var first = new XElement("Item");
            first.Add(new XElement("pedPropID", new XAttribute("value", "0x0")));
            first.Add(new XElement("pedPropVarIndex", new XAttribute("value", "0xFFFFFFFF")));
            first.Add(new XElement("pedPropExpressionIndex", new XAttribute("value", "0xFFFFFFFF")));
            first.Add(new XElement("tracks", new XAttribute("content", "char_array"), 33));
            first.Add(new XElement("ids", new XAttribute("content", "short_array"), 13201));
            first.Add(new XElement("types", new XAttribute("content", "char_array"), 2));
            first.Add(new XElement("components", new XAttribute("content", "char_array"), 1));
            pedProp.Add(first);

            foreach (var prop in headProps)
            {
                var item = new XElement("Item");
                item.Add(new XElement("pedPropID", new XAttribute("value", "0x0")));                 // p_head anchor
                item.Add(new XElement("pedPropVarIndex", new XAttribute("value", $"0x{prop.Index:X}")));
                item.Add(new XElement("pedPropExpressionIndex", new XAttribute("value", "0x0")));
                item.Add(new XElement("tracks", new XAttribute("content", "char_array"), 33));
                item.Add(new XElement("ids", new XAttribute("content", "short_array"), 13201));
                item.Add(new XElement("types", new XAttribute("content", "char_array"), 2));
                item.Add(new XElement("components", new XAttribute("content", "char_array"), 1));
                pedProp.Add(item);
            }
        }
        xml.Add(pedProp);

        var xmldoc = new XmlDocument();
        xmldoc.Load(xml.CreateReader());
        RbfFile rbf = XmlRbf.GetRbf(xmldoc);

        var genderLetter = sex == ClothSex.Male ? "m" : "f";
        var path = Path.Combine(streamDir, $"mp_creaturemetadata_{genderLetter}_{projectName}.ymt");
        File.WriteAllBytes(path, rbf.Save());
        return true;
    }
}
