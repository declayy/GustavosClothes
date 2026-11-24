using GustavosClothes.Builder.Manifests;
using GustavosClothes.Builder.Splitter;
using GustavosClothes.Builder.Validators;
using GustavosClothes.Builder.Ymt;
using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder;

public class ClothResourceBuilder
{
    private readonly BuildOptions _options;
    private readonly List<string> _log = new();

    public ClothResourceBuilder(BuildOptions options) => _options = options;

    private IProgress<double>? _pct;
    private int _drawablesDone, _drawablesTotal;
    private string _lodCacheDir = "";

    public async Task<BuildResult> BuildAsync(ClothProject project, IProgress<string>? progress = null,
                                              IProgress<double>? percent = null)
    {
        _pct = percent;
        _drawablesDone = 0;
        _drawablesTotal = Math.Max(1, project.MaleDrawables.Count + project.FemaleDrawables.Count);
        _log.Clear();
        Log("=== GustavosClothes Build Started ===");

        // Functional licence gate: a sealed build won't run unless the native core released a key that
        // decrypts the build seal. No managed boolean to patch — without a valid signed token the key
        // never materialises and this fails closed.
        if (BuildSeal.IsSealed && !BuildSeal.TryUnlock(_options.UnlockKey))
        {
            Log("[ABBRUCH] Lizenz konnte nicht verifiziert werden. Bitte neu einloggen und erneut bauen.");
            return BuildResult.Failure("Lizenz konnte nicht verifiziert werden — Build abgebrochen.", _log);
        }

        Log($"Project : {project.Name}");
        Log($"Platform: {_options.Platform}");
        Log($"Output  : {_options.OutputDirectory}");

        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0)
        {
            foreach (var e in errors) Log($"[ERROR] {e}");
            return BuildResult.Failure("Validation failed. See log for details.", _log);
        }

        foreach (var w in ProjectValidator.Warn(project, _options.AutoSplit)) Log($"[WARN] {w}");

        var outputFiles = new List<string>();

        try
        {
            // Only export drawables that actually have a texture. A drawable without a .ytd cannot
            // be exported correctly — skip it (with a warning) instead of failing the WHOLE build.
            var maleOk   = project.MaleDrawables.Where(d => d.Textures.Count > 0).ToList();
            var femaleOk = project.FemaleDrawables.Where(d => d.Textures.Count > 0).ToList();
            int skipped  = (project.MaleDrawables.Count - maleOk.Count) + (project.FemaleDrawables.Count - femaleOk.Count);
            if (skipped > 0) Log($"[WARN] Skipped {skipped} drawable(s) without a texture (cannot be exported).");

            _drawablesTotal = Math.Max(1, maleOk.Count + femaleOk.Count);
            if (maleOk.Count == 0 && femaleOk.Count == 0)
                return BuildResult.Failure("No exportable drawables (none have a texture).", _log);

            // PERF: warm the texture-optimiser cache in PARALLEL before the (sequential) copy below.
            // The DXT/mipmap encoding is the build's one CPU-bound hot spot and used to run on a single
            // core, one texture at a time. TextureOptimizer.Optimize is a pure, content-addressed
            // function (src .ytd → cached .ytd path), so running it concurrently here only POPULATES the
            // cache; the copy loop then gets instant cache hits. Because it touches none of the builder's
            // shared state (log, counters, output list), it needs no locking — spreading it across all
            // cores is the single biggest build speed-up (≈ proportional to core count on large packs).
            if (_options.OptimizeTextures && _options.TextureProcessor is { } processor)
            {
                var texSources = maleOk.Concat(femaleOk)
                    .SelectMany(d => d.Textures)
                    .Select(t => t.FilePath)
                    .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (texSources.Count > 0)
                {
                    Log($"Pre-optimising {texSources.Count} unique texture(s) on up to {Environment.ProcessorCount} core(s)…");
                    int optDone = 0;
                    await Task.Run(() => Parallel.ForEach(
                        texSources,
                        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                        src =>
                        {
                            // Swallow failures: the copy loop re-runs the processor and falls back to
                            // the original texture, so a failed pre-warm never blocks the build.
                            try { processor(src); } catch { }
                            int n = Interlocked.Increment(ref optDone);
                            if (n % 10 == 0 || n == texSources.Count)
                                progress?.Report($"Texturen optimiert: {n}/{texSources.Count}");
                        }));
                }
            }

            // PERF: same parallel pre-pass for LOD generation. Generating Med/Low/VLow loads+simplifies+
            // saves a whole .ydd per model — heavy, and it used to run one model at a time inside the
            // sequential copy loop. LodGenerator.ProcessToCache is pure + content-addressed, so spreading
            // it across cores here only fills the LOD cache; the copy loop then just copies the cached file.
            _lodCacheDir = !string.IsNullOrEmpty(_options.LodCacheDir)
                ? _options.LodCacheDir!
                : Path.Combine(Path.GetTempPath(), "gc_lods");
            if (_options.GenerateLods)
            {
                var lodSources = maleOk.Concat(femaleOk)
                    .Select(d => d.FilePath)
                    .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (lodSources.Count > 0)
                {
                    Log($"Pre-generating LODs for {lodSources.Count} model(s) on up to {Environment.ProcessorCount} core(s)…");
                    int lodDone = 0, lodWith = 0;
                    await Task.Run(() => Parallel.ForEach(
                        lodSources,
                        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                        src =>
                        {
                            var outPath = LodGenerator.ProcessToCache(src, _lodCacheDir);
                            if (!string.Equals(outPath, src, StringComparison.OrdinalIgnoreCase))
                                Interlocked.Increment(ref lodWith);
                            int n = Interlocked.Increment(ref lodDone);
                            if (n % 10 == 0 || n == lodSources.Count)
                                progress?.Report($"LODs erzeugt: {n}/{lodSources.Count}");
                        }));
                    Log($"LODs: {lodWith}/{lodSources.Count} Modell(e) haben jetzt zusätzliche Stufen.");
                }
            }

            // PERF: same parallel pre-pass for the textures EMBEDDED in the models (the normal/spec maps
            // inside each drawable's shader group). Packs routinely ship those at 2048x2048, which makes a
            // single clothing model ~2 MB even though its mesh is tiny — on a typical pack this is the
            // single biggest size win, and TextureProcessor cannot see it because it only opens .ytd files.
            // ResolveModelSource is pure + content-addressed (LODs first, then the shrink), so running it
            // here only fills the caches; the copy loop then gets instant hits.
            if (_options.OptimizeTextures && _options.DrawableProcessor != null)
            {
                var modelSources = maleOk.Concat(femaleOk)
                    .SelectMany(d => new[] { (path: d.FilePath, lods: true),
                                             (path: d.FirstPersonModelPath, lods: false) })
                    .Where(x => !string.IsNullOrEmpty(x.path) && File.Exists(x.path))
                    .DistinctBy(x => x.path!.ToLowerInvariant())
                    .ToList();

                if (modelSources.Count > 0)
                {
                    Log($"Pre-shrinking embedded model textures in {modelSources.Count} model(s) on up to {Environment.ProcessorCount} core(s)…");
                    int embDone = 0, embHit = 0;
                    long saved = 0;
                    await Task.Run(() => Parallel.ForEach(
                        modelSources,
                        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                        m =>
                        {
                            // Swallow failures: the copy loop re-runs the chain and falls back to the
                            // original model, so a failed pre-warm never blocks the build.
                            try
                            {
                                var outPath = ResolveModelSource(m.path, m.lods);
                                if (!string.Equals(outPath, m.path, StringComparison.OrdinalIgnoreCase)
                                    && File.Exists(outPath))
                                {
                                    Interlocked.Increment(ref embHit);
                                    Interlocked.Add(ref saved,
                                        new FileInfo(m.path!).Length - new FileInfo(outPath).Length);
                                }
                            }
                            catch { }
                            int n = Interlocked.Increment(ref embDone);
                            if (n % 10 == 0 || n == modelSources.Count)
                                progress?.Report($"Modell-Texturen verkleinert: {n}/{modelSources.Count}");
                        }));
                    if (saved > 0)
                        Log($"Eingebettete Texturen: {embHit}/{modelSources.Count} Modell(e) verkleinert — {saved / 1024.0 / 1024.0:F1} MB gespart.");
                    else
                        Log($"Eingebettete Texturen: nichts zu verkleinern ({modelSources.Count} Modell(e) bereits optimal).");
                }
            }

            var maleSplits = _options.AutoSplit
                ? AddonSplitter.Split(maleOk, _options.MaxDrawablesPerAddon)
                : new List<List<ClothDrawable>> { maleOk };

            var femaleSplits = _options.AutoSplit
                ? AddonSplitter.Split(femaleOk, _options.MaxDrawablesPerAddon)
                : new List<List<ClothDrawable>> { femaleOk };

            // Work on CLONES: the build renumbers Index per chunk, and mutating the caller's
            // drawables would permanently shuffle the user's project/archive indices on every
            // build. Cloning also drops textures whose files vanished (warn instead of failing).
            maleSplits   = maleSplits.Select(c => c.Select(CloneForBuild).Where(x => x.Textures.Count > 0).ToList()).ToList();
            femaleSplits = femaleSplits.Select(c => c.Select(CloneForBuild).Where(x => x.Textures.Count > 0).ToList()).ToList();

            int totalAddons = Math.Max(maleSplits.Count, femaleSplits.Count);
            Log($"Addon chunks: {totalAddons}");
            var addonNames = new List<string>(totalAddons);

            // Pre-compute once — SanitizeName(project.Name) is constant across all addon iterations.
            var safeName = SanitizeName(project.Name);
            if (string.IsNullOrEmpty(safeName)) safeName = "gustavosclothes";

            for (int i = 0; i < totalAddons; i++)
            {
                // The addon folder name IS the resource name on FiveM/alt:V/RageMP — it must be
                // filesystem- and resource-safe (no spaces or special chars), otherwise the
                // server refuses to load it. Always sanitise it (stream files are already safe).
                var addonName = totalAddons == 1 ? safeName : $"{safeName}_{i + 1}";
                addonNames.Add(addonName);
                Log($"\n--- Building: {addonName} ---");
                progress?.Report($"Building {addonName}...");

                // Per-addon project name. For multi-addon packs each addon MUST get a unique name,
                // otherwise every addon shares the same YMT dlcName hash AND the same file tokens
                // → the addons collide in-game. The folder name is already unique; this keeps the
                // dlcName + stream-file naming unique and consistent too.
                var addonProjectName = totalAddons == 1 ? project.Name : $"{project.Name}_{i + 1}";

                var addonDir  = Path.Combine(_options.OutputDirectory, addonName);
                var streamDir = Path.Combine(addonDir, "stream");
                Directory.CreateDirectory(streamDir);

                var maleChunk   = i < maleSplits.Count   ? maleSplits[i]   : new List<ClothDrawable>();
                var femaleChunk = i < femaleSplits.Count ? femaleSplits[i] : new List<ClothDrawable>();

                // Assign sequential per-component addon indices so file names AND the YMT match.
                RenumberPerComponent(maleChunk);
                RenumberPerComponent(femaleChunk);

                // Copy drawables with correct GTA V naming
                progress?.Report("Copying drawables...");
                var firstPersonAssets = new List<string>();
                await CopyDrawablesAsync(maleChunk,   streamDir, addonProjectName, ClothSex.Male,   outputFiles, firstPersonAssets);
                await CopyDrawablesAsync(femaleChunk, streamDir, addonProjectName, ClothSex.Female, outputFiles, firstPersonAssets);

                // Generate YMT files
                progress?.Report("Generating YMT metadata...");
                GenerateYmt(streamDir, addonProjectName, ClothSex.Male,   maleChunk,   outputFiles);
                GenerateYmt(streamDir, addonProjectName, ClothSex.Female, femaleChunk, outputFiles);

                // Manifests
                if (_options.GenerateManifest)
                {
                    var allChunk = maleChunk.Concat(femaleChunk).ToList();
                    switch (_options.Platform)
                    {
                        case TargetPlatform.FiveM:
                            // Hair/mask alternate variations (only emitted if the pack has hairs or
                            // masks flagged "hides hair") — must be declared in the manifest too.
                            var altVarMeta = Ymt.PedAltVarGenerator.Generate(
                                addonDir, SanitizeName(addonProjectName), maleChunk, femaleChunk);
                            FiveMManifestWriter.Write(addonDir, project, addonProjectName, allChunk, firstPersonAssets, altVarMeta);
                            outputFiles.Add(Path.Combine(addonDir, "fxmanifest.lua"));
                            if (firstPersonAssets.Count > 0)
                                Log($"Generated first_person_alternates ({firstPersonAssets.Count} asset(s))");
                            if (altVarMeta != null)
                            {
                                outputFiles.Add(Path.Combine(addonDir, altVarMeta));
                                Log($"Generated {altVarMeta} (hair/mask alternate variations)");
                            }
                            Log("Generated fxmanifest.lua");
                            break;
                        case TargetPlatform.AltV:
                            AltVManifestWriter.Write(addonDir, project, addonName);
                            outputFiles.Add(Path.Combine(addonDir, "resource.cfg"));
                            Log("Generated resource.cfg + stream.cfg");
                            break;
                        case TargetPlatform.RageMP:
                            RageMPManifestWriter.Write(addonDir, project, addonName);
                            outputFiles.Add(Path.Combine(addonDir, "meta.json"));
                            Log("Generated meta.json");
                            break;
                    }
                }

                WriteInstallNote(addonDir, addonName, maleChunk.Concat(femaleChunk).ToList());
                Log($"Addon '{addonName}' complete. Male: {maleChunk.Count}  Female: {femaleChunk.Count}");
            }

            // For a multi-addon pack, drop ONE consolidated guide at the output root with every
            // ensure-line ready to paste — otherwise the user would open all N folders by hand.
            if (addonNames.Count > 1)
            {
                try
                {
                    var ensures = string.Join("\n", addonNames.Select(a => $"ensure {a}"));
                    var note =
$@"== {project.Name} — {addonNames.Count} Addons einbauen (FiveM) ==

1. ALLE {addonNames.Count} Ordner nach <server>/resources/[local]/ kopieren.
2. Diese Zeilen in die server.cfg einfügen:

{ensures}

3. Server neu laden (refresh; ensure …) bzw. im GustavosServerManager 'Pack neu laden'.
";
                    var p = Path.Combine(_options.OutputDirectory, "_ALLE_ADDONS_EINBAUEN.txt");
                    File.WriteAllText(p, note);
                    outputFiles.Add(p);
                    Log($"Sammel-Einbauanleitung geschrieben: {Path.GetFileName(p)} ({addonNames.Count} ensure-Zeilen)");
                }
                catch { }
            }

            Log("\n=== Build Successful ===");
            Log($"Total files: {outputFiles.Count}");
            Log("Einbauen: Ordner in resources/[local] kopieren und 'ensure <ordnername>' in server.cfg eintragen.");
            return new BuildResult { Success = true, Log = _log, OutputFiles = outputFiles };
        }
        catch (Exception ex)
        {
            Log($"[FATAL] {ex.Message}");
            return BuildResult.Failure(ex.Message, _log);
        }
    }

    // Drop a short install guide next to the resource so users know exactly what to do with it.
    private void WriteInstallNote(string addonDir, string addonName, List<ClothDrawable> parts)
    {
        try
        {
            // Reference table so the user can find each named part in-game (it appears under its
            // category at the given variant number — highest numbers are the freshly-added ones).
            var sb = new System.Text.StringBuilder();
            foreach (var sexGroup in parts.GroupBy(p => p.Sex))
            {
                sb.AppendLine($"  {(sexGroup.Key == ClothSex.Male ? "Maenner" : "Frauen")}:");
                foreach (var p in sexGroup.OrderBy(p => p.Type).ThenBy(p => p.Index))
                    sb.AppendLine($"    • {p.Name}  →  {p.Type.Label()}, Variante {p.Index:D3}");
            }
            var nameTable = sb.Length > 0 ? sb.ToString() : "    (keine)\n";

            var note =
$@"== {addonName} — Installation (FiveM) ==

1. Diesen GANZEN Ordner ('{addonName}') nach: <server>/resources/[local]/ kopieren.
2. In der server.cfg eintragen:
       ensure {addonName}
3. Server starten/neu laden:
       refresh
       ensure {addonName}
   (Im GustavosServerManager: 'Pack neu laden'.)
4. In FiveM verbinden, vMenu (Taste M) -> Player Appearance -> Clothing.
   Deine Teile haengen HINTEN an (hoechste Nummern).

== Deine Teile ==
{nameTable}
Tipp: Oberteile die Haut/Arme zeigen brauchen in GustavosClothes das Haekchen
'Zeigt Haut / Arme', sonst sind sie im Spiel unsichtbar.";
            File.WriteAllText(Path.Combine(addonDir, "INSTALL_GustavosClothes.txt"), note);
        }
        catch { /* note is optional — never fail the build over it */ }
    }

    // ── YMT ──────────────────────────────────────────────────────────────────

    private void GenerateYmt(string streamDir, string projectName, ClothSex sex, List<ClothDrawable> drawables, List<string> outputFiles)
    {
        if (drawables.Count == 0) return;

        try
        {
            var components = drawables.Where(d => d.Type.IsComponent()).ToList();
            var props      = drawables.Where(d => d.Type.IsProp()).ToList();

            YmtGenerator.Generate(streamDir, projectName, sex, components, props);

            var pedName     = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
            var safeProject = SanitizeName(projectName); // computed once — reused three times below
            var ymtPath     = Path.Combine(streamDir, $"{pedName}_{safeProject}.ymt");
            outputFiles.Add(ymtPath);
            Log($"Generated YMT: {Path.GetFileName(ymtPath)}");

            // High-heel shoes / head props additionally need the creature-metadata YMT,
            // otherwise their expressions (foot lift, hair scale) don't apply in-game.
            try
            {
                if (CreatureMetadataGenerator.Generate(streamDir, safeProject, sex, components, props))
                {
                    var genderLetter = sex == ClothSex.Male ? "m" : "f";
                    var cmPath = Path.Combine(streamDir, $"mp_creaturemetadata_{genderLetter}_{safeProject}.ymt");
                    outputFiles.Add(cmPath);
                    Log($"Generated creature metadata: {Path.GetFileName(cmPath)}");
                }
            }
            catch (Exception cmEx) { Log($"[WARN] Creature metadata generation failed: {cmEx.Message}"); }
        }
        catch (Exception ex)
        {
            Log($"[WARN] YMT generation failed for {sex}: {ex.Message}");
        }
    }

    // ── File copy with GTA V naming ──────────────────────────────────────────

    /// <summary>
    /// The model a drawable actually ships: original → (+ generated LODs) → (+ shrunk embedded textures).
    /// Both stages are pure, content-addressed src→path functions that return their INPUT path when there
    /// was nothing to do or something failed, so this always yields a usable model — and calling it from
    /// the parallel pre-passes merely warms the caches the sequential copy then hits.
    /// </summary>
    /// <param name="allowLods">False for first-person models, which never got LOD generation.</param>
    private string ResolveModelSource(string? filePath, bool allowLods)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return filePath ?? string.Empty;

        var path = filePath;
        if (allowLods && _options.GenerateLods)
            path = LodGenerator.ProcessToCache(path, _lodCacheDir);

        if (_options.OptimizeTextures && _options.DrawableProcessor is { } shrink)
        {
            try { path = shrink(path); } catch { /* keep the previous stage's path */ }
        }
        return path;
    }

    private async Task CopyDrawablesAsync(
        List<ClothDrawable> drawables,
        string streamDir,
        string projectName,
        ClothSex sex,
        List<string> outputFiles,
        List<string> firstPersonAssets)
    {
        var pedName    = sex == ClothSex.Male ? "mp_m_freemode_01" : "mp_f_freemode_01";
        var safeProject = SanitizeName(projectName);

        foreach (var drawable in drawables)
        {
            // GTA V addon naming.
            //   Components: mp_m_freemode_01_project^{comp}_{NNN}_u.ydd
            //   Props:      mp_m_freemode_01_p_project^p_{anchor}_{NNN}_u.ydd  (note the _p_ infix)
            bool isProp  = drawable.Type.IsProp();
            var pedBase  = isProp ? $"{pedName}_p" : pedName;
            var comp     = isProp ? $"p_{PropSuffix(drawable.Type)}" : ComponentSuffix(drawable.Type);
            // GTA naming: components that show skin (e.g. tops revealing arms) use the '_r' model
            // suffix and '_whi' texture suffix; otherwise '_u' / '_uni'. PROPS use NO race suffix
            // at all ("p_head_000.ydd" / "p_head_diff_000_a.ytd") — appending one breaks them.
            //
            // CRITICAL: a model copied from a vanilla "_u" part is NOT a skin model — renaming it
            // "_r" makes it invisible in-game. So an explicit u/r token in the item name ALWAYS
            // wins over the HasSkin flag (which the user may have mis-toggled).
            // Shared canonical resolver (the exact same one the YMT uses → file naming + metadata always
            // agree). An explicit r/u token in the component part wins over the (possibly mis-toggled)
            // flag; the LAST token wins so a stray "r"/"u" in a pack/DLC name can't flip a _u item to _r.
            bool hasSkin = ClothDrawable.ResolveHasSkin(drawable.Name, drawable.HasSkin);
            var modelSuffix = hasSkin ? "r" : "u";
            var texSuffix   = isProp ? "" : "_" + (hasSkin ? "whi" : "uni");
            var baseName = isProp
                ? $"{pedBase}_{safeProject}^{comp}_{drawable.Index:D3}"
                : $"{pedBase}_{safeProject}^{comp}_{drawable.Index:D3}_{modelSuffix}";

            // Organise like real packs: stream/[male|female]/<category>/<files>. FiveM scans stream/
            // recursively, so the subfolders are purely organisational and match grzy/Durty output.
            var partDir  = Path.Combine(streamDir, sex == ClothSex.Male ? "[male]" : "[female]", isProp ? "props" : comp);
            Directory.CreateDirectory(partDir);
            var yddDest  = Path.Combine(partDir, baseName + ".ydd");

            // Write the model. ResolveModelSource returns the processed .ydd from the caches filled by the
            // parallel pre-passes above (LODs added, embedded normal/spec maps shrunk). Every stage falls
            // back to its input path when it had nothing to do or failed, so this always copies a valid model.
            var modelSrc = ResolveModelSource(drawable.FilePath, allowLods: true);
            bool wrote = await CopyFileAsync(modelSrc, yddDest);

            if (wrote)
                outputFiles.Add(yddDest);
            else
            {
                // Source model is gone → it would NOT be written but the .ymt still references it
                // (broken item in-game). Warn loudly + skip the rest of this drawable.
                Log($"[FEHLER] Modell-Datei fehlt — „{drawable.Name}\" NICHT gebaut: {drawable.FilePath}");
                _drawablesDone++;
                _pct?.Report(Math.Min(1.0, _drawablesDone / (double)_drawablesTotal));
                continue;
            }

            // First-person model
            if (drawable.FirstPersonModelPath != null)
            {
                var fpDest = Path.Combine(partDir, baseName + "_1.ydd");
                // Same embedded-texture shrink as the main model (but no LOD generation, as before).
                var fpSrc  = ResolveModelSource(drawable.FirstPersonModelPath, allowLods: false);
                if (await CopyFileAsync(fpSrc, fpDest))
                {
                    outputFiles.Add(fpDest);
                    // Register the BASE asset (caret → slash) for the FirstPersonAlternateData meta.
                    firstPersonAssets.Add(baseName.Replace("^", "/"));
                }
            }

            // Cloth physics (.yld) — same base name, simulates flowing garments in-game.
            if (drawable.ClothPhysicsModelPath != null && File.Exists(drawable.ClothPhysicsModelPath))
            {
                var yldDest = Path.Combine(partDir, baseName + ".yld");
                await CopyFileAsync(drawable.ClothPhysicsModelPath, yldDest);
                outputFiles.Add(yldDest);
                Log($"  + cloth physics: {baseName}.yld");
            }

            // Textures: mp_m_freemode_01_project^{comp}_diff_{NNN}_{a}_uni.ytd
            // GTA clothing texture variations are a single letter a–z (26 max). Going past 'z'
            // would emit OS-invalid characters ('{','|','}', …) → ERROR_INVALID_NAME on Windows
            // and would not be loadable in-game anyway.
            int texIdx = 0;
            foreach (var tex in drawable.Textures)
            {
                if (texIdx >= 26)
                {
                    Log($"[WARN] {baseName}: more than 26 texture variations — {drawable.Textures.Count - 26} extra skipped (GTA limit a–z).");
                    break;
                }
                var texName = $"{pedBase}_{safeProject}^{comp}_diff_{drawable.Index:D3}_{(char)('a' + texIdx)}{texSuffix}.ytd";
                var ytdDest = Path.Combine(partDir, texName);

                // Optimise (DXT5 + mipmaps + pow2 + size cap) if a processor is provided. If the
                // optimiser returns an empty/missing path, fall back to the original texture.
                var srcTex = tex.FilePath;
                if (_options.OptimizeTextures && _options.TextureProcessor != null && File.Exists(srcTex))
                {
                    try { var opt = _options.TextureProcessor(srcTex); if (!string.IsNullOrEmpty(opt) && File.Exists(opt)) srcTex = opt; } catch { }
                }

                if (await CopyFileAsync(srcTex, ytdDest))
                {
                    outputFiles.Add(ytdDest);
                    // Drop a PNG preview of the built texture into BuildedTxtrs (app provides the decoder).
                    try { _options.ExportTexturePng?.Invoke(ytdDest, Path.GetFileNameWithoutExtension(texName)); } catch { }
                }
                else Log($"[FEHLER] Textur fehlt — NICHT gebaut: {texName} ({srcTex})");
                texIdx++;
            }

            Log($"  {sex} [{drawable.Index:D3}] {drawable.Name} → {baseName}.ydd ({drawable.Textures.Count} tex)");

            _drawablesDone++;
            _pct?.Report(Math.Min(1.0, _drawablesDone / (double)_drawablesTotal));
        }
    }

    // Returns true only if the source existed and was copied — lets the caller report an HONEST
    // file count + warn on missing sources (instead of silently counting files it never wrote).
    private static async Task<bool> CopyFileAsync(string? src, string dest)
    {
        if (string.IsNullOrEmpty(src) || !File.Exists(src)) return false;
        await Task.Run(() => File.Copy(src, dest, overwrite: true));
        return true;
    }

    // Build-local copy so renumbering/index changes never leak back into the user's project.
    // Textures whose files no longer exist are skipped here (logged by the validator as warning).
    private ClothDrawable CloneForBuild(ClothDrawable d)
    {
        var c = new ClothDrawable
        {
            FilePath = d.FilePath,
            Name     = d.Name,
            SourceName = d.SourceName,
            Type     = d.Type,
            Sex      = d.Sex,
            Index    = d.Index,
            IsHighHeel = d.IsHighHeel,
            HasSkin  = d.HasSkin,
            FirstPersonModelPath = d.FirstPersonModelPath,
            ClothPhysicsModelPath = d.ClothPhysicsModelPath,
        };
        foreach (var t in d.Textures)
        {
            if (File.Exists(t.FilePath)) c.Textures.Add(t);
            else Log($"[WARN] Texture missing, skipped: {t.FilePath}");
        }
        return c;
    }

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

    // Assign sequential 0-based indices per component type (the addon's drawable index).
    // In-place sort avoids the intermediate enumerator that OrderBy() allocates.
    private static void RenumberPerComponent(List<ClothDrawable> drawables)
    {
        drawables.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        var counters = new Dictionary<DrawableType, int>();
        foreach (var d in drawables)
        {
            counters.TryGetValue(d.Type, out var n);
            d.Index = n;
            counters[d.Type] = n + 1;
        }
    }

    // Single source of truth (Core) — was a duplicated switch that had to stay in sync with the
    // archive naming + ShopPedApparel meta by hand.
    private static string ComponentSuffix(DrawableType type) => type.GetComponentSuffix();
    private static string PropSuffix(DrawableType type) => type.GetPropSuffix();

    private void Log(string msg) => _log.Add(msg);
}
