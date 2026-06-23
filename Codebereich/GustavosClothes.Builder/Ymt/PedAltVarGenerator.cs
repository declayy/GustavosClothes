using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Ymt;

/// <summary>
/// Generates pedalternativevariations_{project}.meta (CAlternateVariations) so that base-game and
/// custom hairs switch to bald when a mask/helmet that hides hair is worn — and vice versa. Only
/// emits the file when the pack actually contains a hair (component 2) or a mask flagged
/// <see cref="ClothDrawable.HidesHair"/> (component "berd" = 1). Ported from grzyClothTool.
/// </summary>
public static class PedAltVarGenerator
{
    public static string? Generate(string resourceDir, string projectName,
                                   List<ClothDrawable> maleDrawables, List<ClothDrawable> femaleDrawables)
    {
        var pav = new PedAlternativeVariations();

        foreach (var (sex, drawables) in new[]
                 {
                     (ClothSex.Male,   maleDrawables),
                     (ClothSex.Female, femaleDrawables),
                 })
        {
            var masksHideHair = drawables.Where(d => d.Type == DrawableType.Mask && d.HidesHair).ToList();
            var hairs         = drawables.Where(d => d.Type == DrawableType.Hair).ToList();
            if (masksHideHair.Count == 0 && hairs.Count == 0) continue;

            var pedName = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
            var ped = new PedVariation { Name = pedName };

            // Masks that hide hair → switch EVERY (base-game + custom) hair to alt (bald) when worn.
            if (masksHideHair.Count != 0)
            {
                var hairEntries = sex == ClothSex.Male
                    ? PedAlternateVariationsConstants.MaleHairs
                    : PedAlternateVariationsConstants.FemaleHairs;

                foreach (var hairEntry in hairEntries)
                    foreach (var hairIndex in hairEntry.Indices)
                        ped.Switches.Add(new AlternateSwitch
                        {
                            DlcNameHash = string.IsNullOrEmpty(hairEntry.DlcNameHash) ? null : hairEntry.DlcNameHash,
                            Component = 2, Index = hairIndex, Alt = 1,
                            SourceAssets = masksHideHair
                                .Select(m => new SourceAsset { DlcNameHash = projectName, Component = 1, Index = m.Index })
                                .ToList(),
                        });

                foreach (var hair in hairs)
                    ped.Switches.Add(new AlternateSwitch
                    {
                        DlcNameHash = projectName, Component = 2, Index = hair.Index, Alt = 1,
                        SourceAssets = masksHideHair
                            .Select(m => new SourceAsset { DlcNameHash = projectName, Component = 1, Index = m.Index })
                            .ToList(),
                    });
            }

            // Custom hairs → switch to bald when ANY base-game hair-hiding mask is worn.
            if (hairs.Count != 0)
            {
                var maskEntries = sex == ClothSex.Male
                    ? PedAlternateVariationsConstants.MaleMasks
                    : PedAlternateVariationsConstants.FemaleMasks;

                foreach (var hair in hairs)
                {
                    var sourceAssets = new List<SourceAsset>();
                    foreach (var maskEntry in maskEntries)
                        sourceAssets.AddRange(maskEntry.Indices.Select(mi =>
                            new SourceAsset { DlcNameHash = maskEntry.DlcNameHash, Component = 1, Index = mi }));

                    ped.Switches.Add(new AlternateSwitch
                    {
                        DlcNameHash = projectName, Component = 2, Index = hair.Index, Alt = 1,
                        SourceAssets = sourceAssets,
                    });
                }
            }

            pav.Peds.Add(ped);
        }

        if (pav.Peds.Count == 0) return null;

        var fileName = $"pedalternativevariations_{projectName}.meta";
        pav.ToXml().Save(Path.Combine(resourceDir, fileName));
        return fileName;
    }
}
