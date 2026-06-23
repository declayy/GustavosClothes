using System.Text.RegularExpressions;
using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder;

/// <summary>
/// REPLACE build: overrides existing VANILLA clothing slots instead of adding addon slots.
/// FiveM streams files named "&lt;pedname&gt;^&lt;assetname&gt;.ydd/.ytd" over the originals —
/// no YMT and no CLOTHING_FILE registration needed. Only parts whose Name still matches the
/// vanilla pattern (e.g. "jbib_017_u", "p_head_003") can be replaced; renamed/custom parts
/// are skipped with a warning (the game wouldn't know which slot they map to).
/// </summary>
public static class ReplaceResourceBuilder
{
    // Find the vanilla slot pattern ANYWHERE in the name (so edited/renamed items like
    // "jbib_026_u_advtrikot" still map to their original slot jbib_026_u for replacement).
    // jbib_017_u / uppr_003_r → comp, slot, race-suffix
    private static readonly Regex CompRx = new(@"(?<comp>[a-z]{4})_(?<slot>\d{3})_(?<race>[ur])(?![a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // p_head_003 (props have no race suffix)
    private static readonly Regex PropRx = new(@"(?<comp>p_[a-z]+)_(?<slot>\d{3})(?![a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static BuildResult Build(ClothProject project, string outputDirectory, string resourceName,
                                    string? unlockKey = null)
    {
        var log = new List<string>();
        var outputFiles = new List<string>();
        void Log(string m) => log.Add(m);

        Log("=== GustavosClothes REPLACE Build ===");

        // Same functional licence gate as the addon builder (see BuildSeal).
        if (BuildSeal.IsSealed && !BuildSeal.TryUnlock(unlockKey))
        {
            Log("[ABBRUCH] Lizenz konnte nicht verifiziert werden. Bitte neu einloggen und erneut bauen.");
            return BuildResult.Failure("Lizenz konnte nicht verifiziert werden — Build abgebrochen.", log);
        }
        var safeName = Sanitize(resourceName);
        if (string.IsNullOrEmpty(safeName)) safeName = "gc_replace";
        var resDir    = Path.Combine(outputDirectory, safeName);
        var streamDir = Path.Combine(resDir, "stream");
        Directory.CreateDirectory(streamDir);

        int done = 0, skipped = 0;
        foreach (var (sex, drawables) in new[]
                 { (ClothSex.Male, project.MaleDrawables.AsEnumerable()),
                   (ClothSex.Female, project.FemaleDrawables.AsEnumerable()) })
        {
            var pedName = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";

            foreach (var d in drawables)
            {
                // Use the ORIGINAL name (SourceName) — the normalized GC Name carries a re-sequenced
                // slot that no longer maps to the real vanilla slot. Strip cache prefixes/suffixes:
                // "m_jbib_017_u_1a2b3c4d" → "jbib_017_u".
                var core = ExtractVanillaName(d.SourceName ?? d.Name);
                Match m;
                bool isProp = false;
                if ((m = CompRx.Match(core)).Success) { }
                else if ((m = PropRx.Match(core)).Success) isProp = true;
                else
                {
                    Log($"[WARN] '{d.Name}' hat keinen Vanilla-Slot-Namen (z. B. jbib_017_u) — übersprungen. " +
                        "Replace geht nur für Teile, die aus GTA geladen wurden.");
                    skipped++;
                    continue;
                }

                if (!File.Exists(d.FilePath)) { Log($"[WARN] Datei fehlt: {d.FilePath}"); skipped++; continue; }

                var pedBase = isProp ? pedName + "_p" : pedName;
                var comp    = m.Groups["comp"].Value.ToLowerInvariant();
                var slot    = m.Groups["slot"].Value;
                var race    = isProp ? "" : "_" + m.Groups["race"].Value.ToLowerInvariant();
                var texSuf  = isProp ? "" : (m.Groups["race"].Value.Equals("r", StringComparison.OrdinalIgnoreCase) ? "_whi" : "_uni");

                // Replace overrides the EXACT vanilla file name (no '^dlc' token, no custom suffix) —
                // e.g. "mp_m_freemode_01^jbib_026_u.ydd" — so the game streams it over the original.
                var vanillaModel = isProp ? $"{comp}_{slot}" : $"{comp}_{slot}{race}";
                var yddDest = Path.Combine(streamDir, $"{pedBase}^{vanillaModel}.ydd");
                File.Copy(d.FilePath, yddDest, overwrite: true);
                outputFiles.Add(yddDest);

                int t = 0;
                foreach (var tex in d.Textures)
                {
                    if (t >= 26) break;
                    if (!File.Exists(tex.FilePath)) continue;
                    var ytdDest = Path.Combine(streamDir,
                        $"{pedBase}^{comp}_diff_{slot}_{(char)('a' + t)}{texSuf}.ytd");
                    File.Copy(tex.FilePath, ytdDest, overwrite: true);
                    outputFiles.Add(ytdDest);
                    t++;
                }

                // First-person model + cloth physics overrides — mirror the addon build so replaced
                // items keep their first-person arms and flowing cloth in-game.
                if (!isProp && d.FirstPersonModelPath != null && File.Exists(d.FirstPersonModelPath))
                {
                    var fpDest = Path.Combine(streamDir, $"{pedBase}^{vanillaModel}_1.ydd");
                    File.Copy(d.FirstPersonModelPath, fpDest, overwrite: true);
                    outputFiles.Add(fpDest);
                }
                if (d.ClothPhysicsModelPath != null && File.Exists(d.ClothPhysicsModelPath))
                {
                    var yldDest = Path.Combine(streamDir, $"{pedBase}^{vanillaModel}.yld");
                    File.Copy(d.ClothPhysicsModelPath, yldDest, overwrite: true);
                    outputFiles.Add(yldDest);
                }

                Log($"  REPLACE {sex} {vanillaModel} ← {d.Name} ({t} Textur(en))");
                done++;
            }
        }

        if (done == 0)
            return BuildResult.Failure("Kein Teil hatte einen gültigen Vanilla-Slot-Namen — nichts ersetzt.", log);

        // Minimal manifest — streamed override files need no data_file entries.
        File.WriteAllText(Path.Combine(resDir, "fxmanifest.lua"),
            "fx_version 'cerulean'\ngame 'gta5'\n\n" +
            $"description '{safeName} - Vanilla replace, built with GustavosClothes'\nversion '1.0.0'\n");
        outputFiles.Add(Path.Combine(resDir, "fxmanifest.lua"));

        Log($"=== Replace Build fertig: {done} ersetzt, {skipped} übersprungen ===");
        Log($"Einbauen: '{safeName}' nach resources/[local], dann 'ensure {safeName}'.");
        return new BuildResult { Success = true, Log = log, OutputFiles = outputFiles };
    }

    // "m_jbib_017_u_1a2b3c4d" / "f_p_head_003_9f0e1d2c" → "jbib_017_u" / "p_head_003"
    private static string ExtractVanillaName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.StartsWith("m_") || n.StartsWith("f_")) n = n[2..];
        // Drop a trailing 8-hex cache hash token if present
        var parts = n.Split('_');
        if (parts.Length > 1 && parts[^1].Length == 8 && parts[^1].All(Uri.IsHexDigit))
            n = string.Join('_', parts[..^1]);
        return n;
    }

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
}
