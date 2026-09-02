using System.Text;

namespace GustavosAssetEditor.Studios.ResourceKit;

// ─────────────────────────────────────────────────────────────────────────────
//  Meta generator for vehicle liveries — carcols.meta (livery modkit) +
//  carvariations.meta (links the model to the kit). Pure string generation →
//  harness-testable. The output is a STANDARD, well-formed template: the livery
//  textures still have to exist in the model's .ytd and the result must be
//  validated in-game per model (kit ids must be unique on the server).
// ─────────────────────────────────────────────────────────────────────────────
public static class MetaGenerator
{
    /// <summary>
    /// carcols.meta with one livery modkit for <paramref name="model"/> exposing
    /// <paramref name="liveryCount"/> livery slots (VMT_LIVERY_MOD).
    /// </summary>
    public static string Carcols(string model, int kitId, int liveryCount)
    {
        model = Clean(model);
        liveryCount = Math.Clamp(liveryCount, 1, 64);
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<CVehicleModelInfoVarGlobal>");
        sb.AppendLine("  <Kits>");
        sb.AppendLine("    <Item>");
        sb.AppendLine($"      <kitName>{kitId}_{model}_modkit</kitName>");
        sb.AppendLine($"      <id value=\"{kitId}\" />");
        sb.AppendLine("      <visibleMods>");
        for (int i = 0; i < liveryCount; i++)
        {
            sb.AppendLine("        <Item>");
            sb.AppendLine("          <modelName />");
            sb.AppendLine($"          <modShopLabel>{model.ToUpperInvariant()}_LIVERY_{i + 1}</modShopLabel>");
            sb.AppendLine("          <linkedModels />");
            sb.AppendLine("          <turnOffBones />");
            sb.AppendLine("          <type>VMT_LIVERY_MOD</type>");
            sb.AppendLine("          <bone>chassis</bone>");
            sb.AppendLine("          <collisionBone>chassis</collisionBone>");
            sb.AppendLine("          <cameraPos>VMCP_DEFAULT</cameraPos>");
            sb.AppendLine("          <audioApply value=\"1.000000\" />");
            sb.AppendLine("          <weight value=\"0\" />");
            sb.AppendLine($"          <weaponSlot value=\"{i}\" />");
            sb.AppendLine("          <bAllowBonnetSlide value=\"true\" />");
            sb.AppendLine("        </Item>");
        }
        sb.AppendLine("      </visibleMods>");
        sb.AppendLine("      <linkMods />");
        sb.AppendLine("      <statMods />");
        sb.AppendLine("      <slotNames />");
        sb.AppendLine("      <liveryFlags value=\"0\" />");
        sb.AppendLine("    </Item>");
        sb.AppendLine("  </Kits>");
        sb.AppendLine("  <Lights />");
        sb.AppendLine("</CVehicleModelInfoVarGlobal>");
        return sb.ToString();
    }

    /// <summary>
    /// carvariations.meta entry linking <paramref name="model"/> to its livery modkit,
    /// with a <c>liveries</c> bit-list sized to <paramref name="liveryCount"/> (all enabled).
    /// </summary>
    public static string Carvariations(string model, int kitId, int liveryCount)
    {
        model = Clean(model);
        liveryCount = Math.Clamp(liveryCount, 1, 64);
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<CVehicleModelInfoVariation>");
        sb.AppendLine("  <variationData>");
        sb.AppendLine("    <Item>");
        sb.AppendLine($"      <modelName>{model}</modelName>");
        sb.AppendLine("      <colors>");
        sb.AppendLine("        <Item>");
        sb.AppendLine("          <indices content=\"char_array\">");
        sb.AppendLine("            0 0 0 0");
        sb.AppendLine("          </indices>");
        sb.AppendLine("          <liveries>");
        for (int i = 0; i < liveryCount; i++)
            sb.AppendLine("            <Item value=\"true\" />");
        sb.AppendLine("          </liveries>");
        sb.AppendLine("        </Item>");
        sb.AppendLine("      </colors>");
        sb.AppendLine($"      <kits>\n        <Item>{kitId}_{model}_modkit</Item>\n      </kits>");
        sb.AppendLine("      <windowsWithExposedEdges />");
        sb.AppendLine("      <plateProbabilities>");
        sb.AppendLine("        <Probabilities />");
        sb.AppendLine("      </plateProbabilities>");
        sb.AppendLine("      <lightSettings value=\"0\" />");
        sb.AppendLine("      <sirenSettings value=\"0\" />");
        sb.AppendLine("    </Item>");
        sb.AppendLine("  </variationData>");
        sb.AppendLine("</CVehicleModelInfoVariation>");
        return sb.ToString();
    }

    // Model names are [a-z0-9_]; strip anything else so the generated XML/kit names stay valid.
    private static string Clean(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "vehicle";
        var cleaned = new string(s.Trim().Select(c =>
            (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z') || (c is >= '0' and <= '9') || c == '_' ? c : '_').ToArray());
        return cleaned.Trim('_').ToLowerInvariant() is { Length: > 0 } r ? r : "vehicle";
    }
}
