using CodeWalker.GameFiles;
using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Ymt;

/// <summary>
/// Generates the main ped-variation YMT (component peds metadata) using CodeWalker's
/// proven MetaBuilder + CPedVariationInfo pipeline — the same approach grzyClothTool uses.
/// This replaces the earlier RageLib Unk_*-based generator, which produced incorrect
/// component/texture counts for multi-drawable packs.
/// </summary>
public static class YmtGenerator
{
    public static void Generate(
        string outputDir,
        string projectName,
        ClothSex sex,
        IReadOnlyList<ClothDrawable> components,
        IReadOnlyList<ClothDrawable> props)
    {
        var pedName     = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
        var safeProject = SanitizeName(projectName);
        var ymtName     = $"{pedName}_{safeProject}";

        var data = Build(safeProject, components, props);

        var outputPath = Path.Combine(outputDir, $"{ymtName}.ymt");
        File.WriteAllBytes(outputPath, data);
    }

    private static byte[] Build(
        string dlcName,
        IReadOnlyList<ClothDrawable> components,
        IReadOnlyList<ClothDrawable> props)
    {
        var mb = new MetaBuilder();
        mb.EnsureBlock(MetaName.CPedVariationInfo);

        var CPed = new CPedVariationInfo
        {
            bHasDrawblVariations = 1,
            bHasTexVariations    = 1,
            bHasLowLODs          = 0,
            bIsSuperLOD          = 0,
        };

        // Pre-group components by TypeId, sorted by Index — eliminates repeated
        // Where()+OrderBy() scans inside the loop that follows (was O(n × 12)).
        var compsByType = new Dictionary<int, List<ClothDrawable>>(12);
        foreach (var d in components)
        {
            int tid = d.Type.GetTypeId();
            if (!compsByType.TryGetValue(tid, out var list))
                compsByType[tid] = list = new List<ClothDrawable>(4);
            list.Add(d);
        }
        foreach (var list in compsByType.Values)
            list.Sort(static (a, b) => a.Index.CompareTo(b.Index));

        // availComp: for each of the 12 component slots, the index into aComponentData3,
        // or 255 if that component type is unused. Must be built in slot order (0..11).
        var availComp = new ArrayOfBytes12();
        var generatedAvailComp = GenerateAvailComp(compsByType);
        availComp.SetBytes(generatedAvailComp);
        CPed.availComp = availComp;

        // ── Per-component drawable + texture data ────────────────────────────
        var componentData = new List<CPVComponentData>(compsByType.Count);
        for (byte i = 0; i < generatedAvailComp.Length; i++)
        {
            if (generatedAvailComp[i] == 255) continue;

            var drawablesOfType = compsByType[i]; // O(1) — already sorted by Index

            var drawblData = new CPVDrawblData[drawablesOfType.Count];
            int totalTex = 0;
            for (int d = 0; d < drawblData.Length; d++)
            {
                var drawable = drawablesOfType[d];

                bool hasSkin = ResolveHasSkin(drawable);
                drawblData[d].propMask        = (byte)(hasSkin ? 17 : 1);  // 17 (0x11) = uses skin
                drawblData[d].numAlternatives = (byte)(drawable.FirstPersonModelPath != null ? 1 : 0);
                drawblData[d].clothData       = new CPVDrawblData__CPVClothComponentData { ownsCloth = 0 };

                var texCount = Math.Min(Math.Max(drawable.Textures.Count, 1), 26); // a–z, matches exported files
                totalTex += texCount;
                var texData  = new CPVTextureData[texCount];
                for (int t = 0; t < texData.Length; t++)
                {
                    texData[t].texId        = (byte)(hasSkin ? 1 : 0);
                    texData[t].distribution = 255; // always 255
                }
                drawblData[d].aTexData = mb.AddItemArrayPtr(MetaName.CPVTextureData, texData);
            }

            componentData.Add(new CPVComponentData
            {
                numAvailTex  = (byte)Math.Min(totalTex, 255),
                aDrawblData3 = mb.AddItemArrayPtr(MetaName.CPVDrawblData, drawblData),
            });
        }
        CPed.aComponentData3 = mb.AddItemArrayPtr(MetaName.CPVComponentData, componentData.ToArray());

        // ── compInfos: one CComponentInfo per component drawable ─────────────
        // Build in type-then-index order from the already-sorted pre-grouped dictionary.
        var compInfos = new CComponentInfo[components.Count];
        int ci = 0;
        for (int slot = 0; slot < 12; slot++)
        {
            if (!compsByType.TryGetValue(slot, out var slotList)) continue;
            foreach (var drawable in slotList)
            {
                compInfos[ci].pedXml_audioID        = JenkHash.GenHash("none");
                compInfos[ci].pedXml_audioID2       = JenkHash.GenHash("none");
                compInfos[ci].pedXml_expressionMods = new ArrayOfFloats5
                {
                    f0 = 0, f1 = 0, f2 = 0, f3 = 0,
                    f4 = drawable.IsHighHeel ? 1.0f : 0f,
                };
                compInfos[ci].flags          = 0;
                compInfos[ci].inclusions     = 0;
                compInfos[ci].exclusions     = 0;
                compInfos[ci].pedXml_vfxComps = ePedVarComp.PV_COMP_HEAD;
                compInfos[ci].pedXml_flags    = 0;
                compInfos[ci].pedXml_compIdx  = (byte)drawable.Type.GetTypeId();
                compInfos[ci].pedXml_drawblIdx = (byte)drawable.Index;
                ci++;
            }
        }
        CPed.compInfos = mb.AddItemArrayPtr(MetaName.CComponentInfo, compInfos);

        // ── Props ────────────────────────────────────────────────────────────
        var propInfo = new CPedPropInfo { numAvailProps = (byte)props.Count };

        // Pre-group props by anchor TypeId, sorted by Index — same pattern as components above.
        var propsByType = new Dictionary<int, List<ClothDrawable>>();
        foreach (var p in props)
        {
            int tid = p.Type.GetTypeId();
            if (!propsByType.TryGetValue(tid, out var list))
                propsByType[tid] = list = new List<ClothDrawable>(4);
            list.Add(p);
        }
        foreach (var list in propsByType.Values)
            list.Sort(static (a, b) => a.Index.CompareTo(b.Index));

        // Sorted anchor keys — iterated in type-ID order for stable output.
        var anchorKeys = new List<int>(propsByType.Keys);
        anchorKeys.Sort();

        // orderedProps in anchor-then-index order
        var propMeta = new CPedPropMetaData[props.Count];
        int pi = 0;
        foreach (int key in anchorKeys)
        {
            foreach (var prop in propsByType[key])
            {
                propMeta[pi].audioId        = JenkHash.GenHash("none");
                propMeta[pi].expressionMods = new ArrayOfFloats5();

                var texCount = Math.Min(Math.Max(prop.Textures.Count, 1), 26); // a–z, matches exported files
                var texData  = new CPedPropTexData[texCount];
                for (int t = 0; t < texData.Length; t++)
                {
                    texData[t].inclusions   = 0;
                    texData[t].exclusions   = 0;
                    texData[t].texId        = (byte)t;
                    texData[t].inclusionId  = 0;
                    texData[t].exclusionId  = 0;
                    texData[t].distribution = 255;
                }

                propMeta[pi].texData        = mb.AddItemArrayPtr(MetaName.CPedPropTexData, texData);
                propMeta[pi].renderFlags    = 0;
                propMeta[pi].propFlags      = 0;
                propMeta[pi].flags          = 0;
                propMeta[pi].anchorId       = (byte)prop.Type.GetTypeId();
                propMeta[pi].propId         = (byte)prop.Index;
                propMeta[pi].Unk_2894625425 = 0;
                pi++;
            }
        }
        propInfo.aPropMetaData = mb.AddItemArrayPtr(MetaName.CPedPropMetaData, propMeta);

        // Anchors: one per distinct prop anchor type, holding per-prop texture counts.
        // Groups already available from propsByType — no GroupBy() needed.
        var anchors = new CAnchorProps[anchorKeys.Count];
        for (int i = 0; i < anchorKeys.Count; i++)
        {
            var group = propsByType[anchorKeys[i]];
            var items = new byte[group.Count];
            for (int j = 0; j < group.Count; j++)
                items[j] = (byte)Math.Min(Math.Max(group[j].Textures.Count, 1), 26);
            anchors[i].props  = mb.AddByteArrayPtr(items);
            anchors[i].anchor = (eAnchorPoints)anchorKeys[i];
        }
        propInfo.aAnchors = mb.AddItemArrayPtr(MetaName.CAnchorProps, anchors);

        CPed.propInfo = propInfo;
        CPed.dlcName  = JenkHash.GenHash(dlcName);

        mb.AddItem(MetaName.CPedVariationInfo, CPed);

        mb.AddStructureInfo(MetaName.CPedVariationInfo);
        mb.AddStructureInfo(MetaName.CPedPropInfo);
        mb.AddStructureInfo(MetaName.CPedPropTexData);
        mb.AddStructureInfo(MetaName.CAnchorProps);
        mb.AddStructureInfo(MetaName.CComponentInfo);
        mb.AddStructureInfo(MetaName.CPVComponentData);
        mb.AddStructureInfo(MetaName.CPVDrawblData);
        mb.AddStructureInfo(MetaName.CPVDrawblData__CPVClothComponentData);
        mb.AddStructureInfo(MetaName.CPVTextureData);
        mb.AddStructureInfo(MetaName.CPedPropMetaData);
        mb.AddEnumInfo(MetaName.ePedVarComp);
        mb.AddEnumInfo(MetaName.eAnchorPoints);
        mb.AddEnumInfo(MetaName.ePropRenderFlags);

        Meta meta = mb.GetMeta();
        meta.Name = dlcName;

        return ResourceBuilder.Build(meta, 2);
    }

    // For each of the 12 component slots, assign a sequential index if any drawable of
    // that type exists, otherwise 255 (unused). Mirrors grzy's GenerateAvailComp.
    // Accepts the pre-grouped dictionary to avoid 12× Any() scans over all components.
    private static byte[] GenerateAvailComp(Dictionary<int, List<ClothDrawable>> compsByType)
    {
        var avail = new byte[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 };
        byte count = 0;
        for (int i = 0; i < avail.Length; i++)
        {
            if (compsByType.ContainsKey(i))
                avail[i] = count++;
        }
        return avail;
    }

    // Use the SHARED canonical resolver so the YMT propMask/texId always agree with the file naming
    // the builder produced (it used to use an "any token == r" check that disagreed with the builder's
    // caret-aware last-token logic for names with a stray r/u token before the '^').
    private static bool ResolveHasSkin(ClothDrawable d)
        => ClothDrawable.ResolveHasSkin(d.Name, d.HasSkin);

    private static string SanitizeName(string name)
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
}
