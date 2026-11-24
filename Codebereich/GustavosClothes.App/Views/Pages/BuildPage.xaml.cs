using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Services.Build;
using GustavosClothes.App.Settings;
using GustavosClothes.Builder;
using GustavosClothes.Core.Models;
using GustavosAssetEditor.Studios.Framework;

namespace GustavosClothes.App.Views.Pages;

public partial class BuildPage : Page, IRefreshablePage
{
    public bool HasSuccessfulBuild { get; private set; }
    private List<BuildItem> _parts = new();

    public BuildPage()
    {
        InitializeComponent();
        ClothingWorkbenchState.ContextChanged += (_, _) => Dispatcher.Invoke(UpdateSummary);
        LoadSettings();
        LoadParts();
    }

    // Re-pull the current project's drawables when shown (cached page reuse).
    public void OnShown()
    {
        var active = ClothingWorkbenchState.CurrentDrawable;
        if (active != null && !AppState.BuildSelection.Contains(active.FilePath))
            SelectionSummary.Text = $"Aktive Anprobe: {active.Name} — noch nicht auf der Build-Liste.";
        LoadParts();
        UpdateSummary();
    }

    // ── Part selection ──────────────────────────────────────────────────────────

    private void LoadParts()
    {
        // The "only custom" checkbox fires Checked during InitializeComponent (IsChecked="True"),
        // before PartsList exists. Bail out until the page is fully built.
        if (PartsList == null) return;
        
        var project = ProjectState.Current;
        if (project == null) 
        { 
            PartsList.ItemsSource = null;
            ToastService.Info("Kein Projekt aktiv.");
            return;
        }
        var previouslyUnchecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _parts)
            if (!p.IsSelected) previouslyUnchecked.Add(p.Drawable.FilePath);

        bool onlyBuildList = ShowOnlyCustomCheck?.IsChecked == true;
        _parts = new List<BuildItem>();

        void AddItem(ClothDrawable d, bool selected)
        {
            var item = new BuildItem(d) { IsSelected = selected };
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BuildItem.IsSelected)) UpdateSummary(); };
            _parts.Add(item);
        }

        if (onlyBuildList)
        {
            // Try the archive index first (O(1) per item — all committed drawables live there).
            // Fall back to a project scan only for items not yet committed to the archive (rare edge
            // case: in-session adds before the first Commit). This avoids enumerating 5 000+ project
            // drawables just to look up a handful of build-list entries.
            Dictionary<string, ClothDrawable>? projectFallback = null;
            foreach (var path in AppState.BuildSelection.ToList())
            {
                var d = ArchiveService.GetDrawableByPath(path);
                if (d == null)
                {
                    projectFallback ??= new Dictionary<string, ClothDrawable>(StringComparer.OrdinalIgnoreCase);
                    if (project != null && projectFallback.Count == 0)
                        foreach (var x in project.AllDrawables) projectFallback[x.FilePath] = x;
                    projectFallback.TryGetValue(path, out d);
                }
                if (d == null) continue;
                AddItem(d, !previouslyUnchecked.Contains(d.FilePath));
            }
        }
        else if (project != null)
        {
            // Box off → whole library, so the user can tick more parts directly here.
            foreach (var d in project.MaleDrawables.Concat(project.FemaleDrawables))
            {
                bool pushed = AppState.BuildSelection.Contains(d.FilePath);
                AddItem(d, pushed && !previouslyUnchecked.Contains(d.FilePath));
            }
        }

        PartsList.ItemsSource = _parts;
        UpdateSummary();
    }

    private void ShowOnlyCustom_Changed(object sender, RoutedEventArgs e) => LoadParts();

    // True = build EVERY colour variant of each item (opt-in checkbox). Default false → ship one.
    private static bool _buildAllVariants;

    private static ClothDrawable ReduceToChosenVariant(ClothDrawable d)
    {
        VariantResolver.BuildAllVariants = _buildAllVariants;
        return VariantResolver.ReduceToChosenVariant(d);
    }
    private static ClothDrawable CloneShell(ClothDrawable d) => VariantResolver.CloneShell(d);
    private static bool IsCustom(ClothDrawable d) => VariantResolver.IsCustom(d);

    private bool _suppressSummaryUpdate;
    private bool _buildRunning;

    private void UpdateSummary()
    {
        if (_suppressSummaryUpdate) return;
        int sel = _parts.Count(p => p.IsSelected);
        var active = ClothingWorkbenchState.CurrentDrawable;
        var activeHint = active != null && !AppState.BuildSelection.Contains(active.FilePath)
            ? $"  · Aktive Anprobe nicht auf Build-Liste: {active.Name}"
            : string.Empty;
        int replace = _parts.Count(p => p.IsSelected && p.IsReplace);
        int addon = sel - replace;
        var modeHint = sel > 0
            ? $"  · {addon} Add-on, {replace} Replace · " +
              (BuildAllVariantsCheck?.IsChecked == true ? "alle Varianten" : "gewählte Variante")
            : string.Empty;
        SelectionSummary.Text = $"{sel} von {_parts.Count} Teil(en) ausgewählt"
            + (sel == 0 ? "  —  bitte mindestens ein Teil wählen." : "") + activeHint + modeHint;
        if (BuildButton != null) BuildButton.IsEnabled = sel > 0 && !_buildRunning;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _suppressSummaryUpdate = true;
        foreach (var p in _parts) p.IsSelected = true;
        _suppressSummaryUpdate = false;
        UpdateSummary();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        _suppressSummaryUpdate = true;
        foreach (var p in _parts) p.IsSelected = false;
        _suppressSummaryUpdate = false;
        UpdateSummary();
    }

    private void SelectCustom_Click(object sender, RoutedEventArgs e)
    {
        _suppressSummaryUpdate = true;
        foreach (var p in _parts) p.IsSelected = IsCustom(p.Drawable);
        _suppressSummaryUpdate = false;
        UpdateSummary();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        AppState.BuildSelection.Clear();
        AppState.BuildVariant.Clear();
        AppState.BuildVariantTex.Clear();
        AppState.SaveBuildList();
        _suppressSummaryUpdate = true;
        foreach (var p in _parts) p.IsSelected = false;
        _suppressSummaryUpdate = false;
        LoadParts();
        MainWindow.SetStatus("Build-Liste geleert.");
    }

    private void AddActiveToBuild_Click(object sender, RoutedEventArgs e)
    {
        var active = ClothingWorkbenchState.CurrentDrawable;
        if (active == null)
        {
            ToastService.Info("Wähle zuerst ein Kleidungsstück in der Anprobe.");
            return;
        }

        AppState.BuildSelection.Add(active.FilePath);
        if (ClothingWorkbenchState.CurrentTexture != null)
        {
            AppState.BuildVariantTex[active.FilePath] = ClothingWorkbenchState.CurrentTexture.FilePath;
            var index = active.Textures.IndexOf(ClothingWorkbenchState.CurrentTexture);
            if (index >= 0) AppState.BuildVariant[active.FilePath] = index;
        }
        AppState.SaveBuildList();
        LoadParts();
        var added = _parts.FirstOrDefault(item => string.Equals(item.Drawable.FilePath, active.FilePath, StringComparison.OrdinalIgnoreCase));
        if (added != null)
        {
            added.IsSelected = true;
            PartsList.SelectedItem = added;
            PartsList.ScrollIntoView(added);
        }
        ToastService.Success($"{active.Name} zur Build-Liste hinzugefügt.");
    }

    private void LoadSettings()
    {
        var s = AppState.Settings;
        AutoSplitCheck.IsChecked = s.AutoSplit;
        OptimizeTexturesCheck.IsChecked = s.OptimizeTextures;
        GenerateManifestCheck.IsChecked = s.GenerateManifest;
        GenerateLodsCheck.IsChecked = s.GenerateLods;
        AskBuildNamesCheck.IsChecked = s.AskBuildNames;
        MaxTexSizeCombo.SelectedIndex = s.MaxTextureSize switch { 1024 => 0, 4096 => 2, _ => 1 };
        MaxEmbeddedTexSizeCombo.SelectedIndex = s.MaxEmbeddedTextureSize switch { 256 => 0, 1024 => 2, 2048 => 3, _ => 1 };
        OutputPathBox.Text = s.LastOutputDirectory ?? string.Empty;

        PlatformFiveM.IsChecked = s.DefaultPlatform == "FiveM";
        PlatformAltV.IsChecked = s.DefaultPlatform == "AltV";
        PlatformRageMP.IsChecked = s.DefaultPlatform == "RageMP";

        // Direct-deploy: use the saved path, else auto-detect the GSM test server.
        DeployCheck.IsChecked = s.DeployToTestServer;
        DeployPathBox.Text = s.TestServerLocalDir ?? AutoDetectTestServer() ?? string.Empty;
        UpdateDeployHint();
    }

    // GSM writes its resources/[local] path here on setup so GC can offer one-click deploy.
    private static string? AutoDetectTestServer()
    {
        try
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "testserver_local.txt");
            if (File.Exists(f))
            {
                var p = File.ReadAllText(f).Trim();
                if (Directory.Exists(p)) return p;
            }
        }
        catch { }
        return null;
    }

    private void Deploy_Changed(object sender, RoutedEventArgs e)
    {
        AppState.Settings.DeployToTestServer = DeployCheck.IsChecked == true;
        AppState.SaveSettings();
        UpdateDeployHint();
    }

    private void BrowseDeploy_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "resources/[local] des Testservers wählen" };
        if (!string.IsNullOrEmpty(DeployPathBox.Text)) dlg.SelectedPath = DeployPathBox.Text;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            DeployPathBox.Text = dlg.SelectedPath;
            AppState.Settings.TestServerLocalDir = dlg.SelectedPath;
            AppState.SaveSettings();
            UpdateDeployHint();
        }
    }

    private void UpdateDeployHint()
    {
        if (DeployCheck.IsChecked != true) { DeployHint.Text = ""; return; }
        DeployHint.Text = string.IsNullOrEmpty(DeployPathBox.Text)
            ? "Kein Testserver-Ordner gewählt — starte GSM-Setup oder wähle resources/[local] manuell."
            : "Nach dem Build werden die Packs hierhin kopiert. Danach in GSM „Pack neu laden\" klicken.";
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Ausgabeordner wählen"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            OutputPathBox.Text = dlg.SelectedPath;
            AppState.Settings.LastOutputDirectory = dlg.SelectedPath;
            AppState.SaveSettings();
        }
    }

    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_buildRunning) return;
        _buildRunning = true;
        BuildButton.IsEnabled = false;
        BuildSuccessPanel.Visibility = Visibility.Collapsed;
        HasSuccessfulBuild = false;
        try
        {
            await BuildCoreAsync();
        }
        catch (Exception ex)
        {
            BuildButton.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed;
            Log("[FEHLER] Unerwarteter Build-Fehler: " + ex.Message);
            ToastService.Error("Build fehlgeschlagen: " + ex.Message);
        }
        finally
        {
            _buildRunning = false;
            UpdateSummary();
        }
    }

    private async Task BuildCoreAsync()
    {
        var project = ProjectState.Current;
        if (project == null) return;

        // Only build the parts the user ticked.
        var chosen = _parts.Where(p => p.IsSelected).Select(p => p.Drawable).ToList();
        if (chosen.Count == 0)
        {
            MessageBox.Show("Bitte mindestens ein Teil zum Builden auswählen.", "Keine Teile gewählt",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // Pre-flight validation: catch broken/invisible/perf-heavy parts BEFORE building a resource
        // that would fail silently on the server.
        var issues = Helpers.BuildValidator.Validate(chosen);
        if (issues.Count > 0)
        {
            int errors = issues.Count(i => i.Level == Helpers.IssueLevel.Error);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(errors > 0
                ? $"{errors} Fehler und {issues.Count - errors} Warnung(en) gefunden:\n"
                : $"{issues.Count} Hinweis(e) vor dem Build:\n");
            foreach (var i in issues.OrderByDescending(i => i.Level).Take(20))
                sb.AppendLine($"{(i.Level == Helpers.IssueLevel.Error ? "✖" : "⚠")} {i.Item}: {i.Message}");
            if (issues.Count > 20) sb.AppendLine($"… und {issues.Count - 20} weitere.");

            if (errors > 0)
            {
                sb.AppendLine("\nFehler müssen behoben werden (Teile mit fehlendem Modell werden sonst nicht gebaut).\nTrotzdem fortfahren (fehlerhafte Teile werden übersprungen)?");
                if (MessageBox.Show(sb.ToString(), "Build-Prüfung", MessageBoxButton.YesNo, MessageBoxImage.Error) != MessageBoxResult.Yes)
                    return;
            }
            else
            {
                sb.AppendLine("\nTrotzdem builden?");
                if (MessageBox.Show(sb.ToString(), "Build-Prüfung", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
            }
        }

        // Per-part naming: ask the user what each part should be called (e.g. "ADVHose") before
        // building. Names are written back onto the drawables (persist in project + library) and
        // appear in the build's install note. Skippable via the dialog's "don't ask again".
        if (AskBuildNamesCheck.IsChecked == true)
        {
            if (!Views.Dialogs.BuildNamingDialog.Ask(Window.GetWindow(this), chosen, out var dontAsk))
                return;   // user cancelled the build
            if (dontAsk) AskBuildNamesCheck.IsChecked = false;
            AppState.Settings.AskBuildNames = AskBuildNamesCheck.IsChecked == true;
            AppState.SaveSettings();
            // Names were written onto the live drawables; persist them if the project has a file.
            try { if (!string.IsNullOrEmpty(project.FilePath)) project.Save(project.FilePath!); } catch { }
        }

        if (string.IsNullOrEmpty(OutputPathBox.Text))
        {
            MessageBox.Show("Bitte einen Ausgabeordner wählen.", "Ausgabeordner fehlt",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Safety: never let the user export INTO their GTA V installation — we only ever
        // read game files, never write to them. Catch this before any file is created.
        var gtaFolder = AppState.Settings.GtaVFolder;
        if (!string.IsNullOrEmpty(gtaFolder) && IsInside(OutputPathBox.Text, gtaFolder))
        {
            MessageBox.Show(
                "Der Ausgabeordner liegt INNERHALB deiner GTA-V-Installation.\n\n" +
                "GustavosClothes verändert deine Spieldateien nie — wähle einen separaten Ordner " +
                "(z. B. deinen FiveM-resources-Ordner).",
                "Ungültiger Ausgabeordner", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!Directory.Exists(OutputPathBox.Text))
        {
            try { Directory.CreateDirectory(OutputPathBox.Text); }
            catch (Exception ex)
            {
                MessageBox.Show($"Ausgabeordner nicht nutzbar:\n{ex.Message}",
                    "Ungültiger Ausgabeordner", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        var platform = PlatformAltV.IsChecked == true ? TargetPlatform.AltV
            : PlatformRageMP.IsChecked == true ? TargetPlatform.RageMP
            : TargetPlatform.FiveM;

        var optimize = OptimizeTexturesCheck.IsChecked == true;
        var maxTexSize = MaxTexSizeCombo.SelectedIndex switch { 0 => 1024, 2 => 4096, _ => 2048 };
        // Cap for the normal/spec maps embedded in the .ydd models (2048 = leave them alone).
        var maxEmbTexSize = MaxEmbeddedTexSizeCombo.SelectedIndex switch { 0 => 256, 2 => 1024, 3 => 2048, _ => 512 };
        var optDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GustavosClothes", "optimized");

        var options = new BuildOptions
        {
            Platform = platform,
            OutputDirectory = OutputPathBox.Text,
            AutoSplit = AutoSplitCheck.IsChecked == true,
            OptimizeTextures = optimize,
            GenerateManifest = GenerateManifestCheck.IsChecked == true,
            GenerateLods = GenerateLodsCheck.IsChecked == true,
            LodCacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "lods"),
            // Texture optimisation lives in the app layer (ImageMagick + CodeWalker)
            TextureProcessor = optimize
                ? (src => GustavosClothes.App.Helpers.TextureOptimizer.Optimize(src, maxTexSize, optDir))
                : null,
            // The normal/spec maps embedded in the .ydd models — usually the biggest part of a pack, and
            // invisible to TextureProcessor because that one only opens .ytd files.
            DrawableProcessor = optimize
                ? (src => GustavosClothes.App.Helpers.TextureOptimizer.OptimizeDrawable(src, maxEmbTexSize, optDir))
                : null,
            // Drop a browsable PNG of every built texture into %AppData%\GustavosClothes\BuildedTxtrs.
            // Fire-and-forget on a background thread so the (heavy) DDS→PNG decode never slows the build;
            // the output .ytd is already persisted, so it's safe to read after the copy returns.
            ExportTexturePng = (ytd, name) =>
                GustavosClothes.App.Helpers.TextureExporter.QueueExport(ytd, name),
        };

        // Functional licence gate: ask the native core for the build-unlock key carried in the signed
        // login token. On a sealed build the builders refuse to run without it (see BuildSeal).
        options.UnlockKey = GustavosClothes.License.LicenseService.GetBuildUnlock(AppState.License?.Token);

        // Save settings
        AppState.Settings.DefaultPlatform = platform.ToString();
        AppState.Settings.AutoSplit = options.AutoSplit;
        AppState.Settings.OptimizeTextures = options.OptimizeTextures;
        AppState.Settings.MaxTextureSize = maxTexSize;
        AppState.Settings.MaxEmbeddedTextureSize = maxEmbTexSize;
        AppState.Settings.GenerateManifest = options.GenerateManifest;
        AppState.Settings.GenerateLods = options.GenerateLods;
        AppState.Settings.AskBuildNames = AskBuildNamesCheck.IsChecked == true;
        AppState.SaveSettings();

        BuildButton.IsEnabled = false;
        BuildLogPanel.Visibility = Visibility.Visible;
        BuildLog.Text = string.Empty;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressFill.Width = 0;
        ProgressText.Text = "0%";

        var progress = new Progress<string>(msg => Log(msg));
        var percent  = new Progress<double>(v =>
        {
            ProgressFill.Width = Math.Max(0, ProgressPanel.ActualWidth * v);
            ProgressText.Text  = $"{(int)(v * 100)}%";
        });
        // Per-item mode: addon items go through the normal builder, replace items override
        // their vanilla slots via the replace builder. Both can run in one build.
        // ReduceToChosenVariant: if the user picked a single colour variant for an item, build only
        // that one (must be applied HERE — these lists are what actually reach the builders).
        _buildAllVariants = BuildAllVariantsCheck.IsChecked == true;   // off (default) → one variant/item
        var addonChosen   = new List<ClothDrawable>();
        var replaceChosen = new List<ClothDrawable>();
        foreach (var p in _parts)
        {
            if (!p.IsSelected) continue;
            var d = ReduceToChosenVariant(p.Drawable);
            if (p.IsReplace) replaceChosen.Add(d);
            else             addonChosen.Add(d);
        }

        ClothProject MakeProject(IEnumerable<ClothDrawable> items)
        {
            var pr = new ClothProject { Name = project.Name, Author = project.Author };
            foreach (var d in items)
                (d.Sex == ClothSex.Male ? pr.MaleDrawables : pr.FemaleDrawables).Add(d);
            return pr;
        }

        var sw = Stopwatch.StartNew();
        BuildResult result;
        var combinedLog = new List<string>();
        var combinedFiles = new List<string>();
        bool ok = true; string? err = null;

        if (addonChosen.Count > 0)
        {
            var r = await new ClothResourceBuilder(options).BuildAsync(MakeProject(addonChosen), progress, percent);
            combinedLog.AddRange(r.Log); combinedFiles.AddRange(r.OutputFiles);
            if (!r.Success) { ok = false; err = r.ErrorMessage; }
        }
        if (replaceChosen.Count > 0)
        {
            var r = await Task.Run(() => ReplaceResourceBuilder.Build(
                MakeProject(replaceChosen), options.OutputDirectory, (project.Name ?? "gc") + "_replace",
                options.UnlockKey));
            combinedLog.AddRange(r.Log); combinedFiles.AddRange(r.OutputFiles);
            if (!r.Success) { ok = false; err ??= r.ErrorMessage; }
        }

        sw.Stop();
        combinedLog.Add($"Dauer: {sw.Elapsed.TotalSeconds:F1} s");
        result = ok
            ? new BuildResult { Success = true, Log = combinedLog, OutputFiles = combinedFiles }
            : BuildResult.Failure(err ?? "Build fehlgeschlagen.", combinedLog);
        MainWindow.SetStatus(ok
            ? $"Build fertig: {combinedFiles.Count} Dateien in {sw.Elapsed.TotalSeconds:F1} s."
            : "Build fehlgeschlagen — siehe Log.");

        foreach (var line in result.Log)
            BuildLog.Text += line + "\n";

        // Persist the full build log next to the output (support/debug) — never fail the build on it.
        try
        {
            File.WriteAllLines(Path.Combine(OutputPathBox.Text,
                $"build_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt"), result.Log);
        }
        catch { }

        ProgressFill.Width = result.Success ? ProgressPanel.ActualWidth : ProgressFill.Width;
        ProgressText.Text  = result.Success ? "100% ✓" : ProgressText.Text;
        BuildButton.IsEnabled = true;

        if (result.Success)
        {
            BuildSuccessPanel.Visibility = Visibility.Visible;
            HasSuccessfulBuild = true;
            BuildSuccessPath.Text = OutputPathBox.Text;
            BuildSuccessFiles.Text = $"{result.OutputFiles.Count} Datei(en) erzeugt.";
            BuildSuccessServerLine.Text = result.Log.LastOrDefault(line => line.Contains("ensure", StringComparison.OrdinalIgnoreCase)
                || line.Contains("server.cfg", StringComparison.OrdinalIgnoreCase)) ?? "server.cfg-Zeile im Build-Log prüfen.";
            // Framework "last mile": drop a ready-to-use store.lua / catalog.sql / manifest.json next
            // to the pack so the built items wire straight into illenium/qb/esx. Never fails the build.
            if (FrameworkExportCheck.IsChecked == true)
            {
                try
                {
                    // Only ADDON items are new shop entries; replace items override existing vanilla
                    // slots and don't belong in a catalog.
                    ExportFrameworkConfig(addonChosen, System.IO.Path.Combine(OutputPathBox.Text, "framework"));
                    BuildLog.Text += $"Framework-Config exportiert ({addonChosen.Count} Einträge) → framework/\n";
                }
                catch (Exception fx) { BuildLog.Text += "[WARN] Framework-Export: " + fx.Message + "\n"; }
            }

            int deployed = 0;
            if (DeployCheck.IsChecked == true && !string.IsNullOrEmpty(DeployPathBox.Text))
                deployed = DeployBuilt(OutputPathBox.Text, DeployPathBox.Text, result);

            var msg = $"Build abgeschlossen!\n{result.OutputFiles.Count} Datei(en) geschrieben.";
            if (deployed > 0) msg += $"\n{deployed} Pack(s) in den Testserver kopiert — in GSM „Pack neu laden\" klicken.";
            msg += "\n\nAusgabeordner öffnen?";
            var open = MessageBox.Show(msg, "Build erfolgreich", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (open == MessageBoxResult.Yes)
                Process.Start("explorer.exe", $"\"{OutputPathBox.Text}\"");
        }
        else
        {
            CleanupFailedOutputs(result.OutputFiles);
            MessageBox.Show($"Build fehlgeschlagen:\n{result.ErrorMessage}", "Build fehlgeschlagen",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenBuildOutput_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(OutputPathBox.Text))
            Process.Start("explorer.exe", $"\"{OutputPathBox.Text}\"");
    }

    private static void CleanupFailedOutputs(IEnumerable<string> files)
    {
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }
    }

    // True if 'path' is the same as, or nested inside, 'root'.
    private static bool IsInside(string path, string root)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            var baseRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            return full.Equals(baseRoot, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(baseRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // Write store.lua + catalog.sql + manifest.json for the built items. The per-(sex,component)
    // renumbering that maps each item to its real in-game slot lives in ClothFrameworkMapper —
    // the single source of truth — so this and the batch/studio paths can never diverge.
    private static void ExportFrameworkConfig(List<ClothDrawable> items, string outDir)
        => ClothFrameworkMapper.ExportAll(items, outDir);

    // Copy each freshly-built addon folder into the test server's resources/[local].
    private int DeployBuilt(string outputDir, string targetLocal, BuildResult result)
    {
        try
        {
            Directory.CreateDirectory(targetLocal);
            // Addon folders are the direct children of the output dir that contain produced files.
            var outFull = Path.GetFullPath(outputDir).TrimEnd(Path.DirectorySeparatorChar);
            var addonNames = result.OutputFiles
                .Select(f => Path.GetFullPath(f))
                .Where(f => f.StartsWith(outFull, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Substring(outFull.Length).TrimStart(Path.DirectorySeparatorChar)
                              .Split(Path.DirectorySeparatorChar)[0])
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int n = 0;
            foreach (var name in addonNames)
            {
                var src = Path.Combine(outputDir, name);
                if (!Directory.Exists(src)) continue;
                var dst = Path.Combine(targetLocal, name);
                if (Directory.Exists(dst)) Directory.Delete(dst, true);   // replace cleanly
                CopyDir(src, dst);
                Log($"Deployed → {dst}");
                n++;
            }
            return n;
        }
        catch (Exception ex) { Log("Deploy-Fehler: " + ex.Message); return 0; }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(src, dst));
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(src, dst), overwrite: true);
    }

    private void Log(string message)
    {
        BuildLog.Text += $"[{DateTime.Now:HH:mm:ss}] {message}\n";
        BuildLog.ScrollToEnd();
    }
}

// Checkbox row for the "parts to build" list.
public class BuildItem : INotifyPropertyChanged
{
    public ClothDrawable Drawable { get; }
    public string Label { get; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    private bool _isReplace;
    public bool IsReplace
    {
        get => _isReplace;
        set { if (_isReplace != value) { _isReplace = value; OnPropertyChanged(); } }
    }

    public BuildItem(ClothDrawable d)
    {
        Drawable = d;
        var sex = d.Sex == ClothSex.Male ? "♂" : "♀";
        // Show what will ACTUALLY be built. By default the build ships ONE variant per item (the
        // chosen one if the user picked it, else the first) — NOT all colourways. Reflect that here
        // so a 17-variant item doesn't misleadingly read "17 tex" when only one will be built.
        string texInfo;
        if (d.Textures.Count <= 1)
            texInfo = $"{d.Textures.Count} tex";
        else if (AppState.BuildVariant.TryGetValue(d.FilePath, out var vi) && vi >= 0 && vi < d.Textures.Count)
            texInfo = $"baut Variante {(char)('A' + vi)} von {d.Textures.Count}";
        else
            texInfo = $"baut Variante A von {d.Textures.Count}  (im Build-Tab: 'Alle Farbvarianten' = alle)";
        Label = $"{sex}  {d.DisplayName}  ({texInfo})";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
