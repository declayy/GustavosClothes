using System.Collections.Generic;
using System.Linq;
using GustavosClothes.Core.Models;
using GustavosClothes.License;

namespace GustavosClothes.App.Settings;

public static class AppState
{
    public static AppSettings Settings { get; private set; } = AppSettings.Load();
    public static LicenseResult? License { get; set; }
    public static ClothProject? CurrentProject { get; set; } = new ClothProject();

    // Drawables (by file path) the user explicitly pushed to the build list from the 3D preview.
    // ONLY these appear in Build & Export — the imported library can be thousands of parts, but the
    // build list is the curated set the user actually chose.
    public static readonly HashSet<string> BuildSelection =
        new(StringComparer.OrdinalIgnoreCase);

    // For a build-list item with multiple colour variants: the ONE variant index the user chose to
    // build (absence = build all variants). Lets a 3-colourway item ship just the edited colour.
    public static readonly Dictionary<string, int> BuildVariant =
        new(StringComparer.OrdinalIgnoreCase);

    // The chosen variant's actual TEXTURE FILE PATH (drawable path → texture path). More robust than
    // the index: the build re-resolves drawables from the manifest, where texture order can shift
    // (missing files skipped) or an in-memory import on a VANILLA item isn't persisted — the index
    // would then point at the wrong/standard texture. Matching by path (and injecting the texture if
    // the resolved drawable lacks it) builds exactly the colour the user picked. Persisted across
    // restarts via Settings.BuildVariantTextures (imported textures live on disk in workingcopies).
    public static readonly Dictionary<string, string> BuildVariantTex =
        new(StringComparer.OrdinalIgnoreCase);

    // Restore the persisted build list once at startup so it survives restarts (and the dev loop's
    // app relaunches) — otherwise the user's "Auf Build-Liste" additions silently vanish on relaunch.
    public static void LoadBuildList()
    {
        BuildSelection.Clear(); BuildVariant.Clear(); BuildVariantTex.Clear();
        foreach (var p in Settings.BuildList) BuildSelection.Add(p);
        foreach (var kv in Settings.BuildVariants) BuildVariant[kv.Key] = kv.Value;
        foreach (var kv in Settings.BuildVariantTextures) BuildVariantTex[kv.Key] = kv.Value;
    }

    // Persist the current build list + variant choices. Call after every add/clear.
    public static void SaveBuildList()
    {
        Settings.BuildList = BuildSelection.ToList();
        Settings.BuildVariants = new Dictionary<string, int>(BuildVariant);
        Settings.BuildVariantTextures = new Dictionary<string, string>(BuildVariantTex);
        Settings.Save();
    }

    public static void SaveSettings() => Settings.Save();
}
