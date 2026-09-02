using System.Windows;
using System.Windows.Controls;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Settings;
using CodeWalker.GameFiles;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

public partial class DrawablesPage : Page, IRefreshablePage
{
    private static readonly string CacheDir = ArchiveService.StandardDir;
    private bool _importBusy;

    public DrawablesPage()
    {
        InitializeComponent();
        ArchiveService.EnsureDirs();
        LoadArchiveIntoProject();
        _lastLoadedProject = ProjectState.Current;
        RefreshList();

        // Drag & drop .ydd import (sex taken from the active filter, else asked once).
        AllowDrop = true;
        Drop += Page_Drop;
        DragOver += (s, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
    }

    private async void Page_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        try
        {
            var dropped = (string[])e.Data.GetData(System.Windows.DataFormats.FileDrop);
            // CollectYdds recurses into subdirectories — large packs (thousands of files) would freeze
            // the UI thread for several seconds. Task.Run moves the filesystem scan off the dispatcher.
            var ydds = await Task.Run(() => CollectYdds(dropped));
            if (ydds.Count == 0) { ToastService.Info("Keine .ydd-Dateien gefunden (auch keine in Unterordnern)."); return; }
            await ImportYddsAsync(ydds);
        }
        catch (Exception ex)
        {
            ToastService.Error("Import fehlgeschlagen: " + ex.Message);
        }
    }

    /// <summary>Expand dropped/picked paths into .ydd files — recursing into folders (clothing packs),
    /// and dropping first-person "_1" arm variants which aren't standalone garments.</summary>
    private static List<string> CollectYdds(IEnumerable<string> paths)
    {
        var ydds = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    WalkForYdds(p, ydds);
                else if (p.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                    ydds.Add(p);
            }
            catch { }
        }
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var f in ydds)
            if (!Path.GetFileNameWithoutExtension(f.AsSpan()).EndsWith("_1", StringComparison.OrdinalIgnoreCase)
                && seen.Add(f))
                result.Add(f);
        return result;
    }

    /// <summary>
    /// Manual, fault-tolerant recursive .ydd walk. <see cref="Directory.EnumerateFiles"/> with
    /// <see cref="SearchOption.AllDirectories"/> ABORTS the ENTIRE enumeration the moment it hits one
    /// unreadable sub-folder or a path over MAX_PATH — so on a big, deeply-nested real-world pack a
    /// single bad folder made the whole import find "0 .ydd" and silently show nothing. This walks the
    /// tree one directory at a time, skipping (not aborting on) any folder that throws, so every
    /// reachable .ydd is still collected.
    /// </summary>
    private static void WalkForYdds(string root, List<string> into)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try { foreach (var f in Directory.EnumerateFiles(dir, "*.ydd")) into.Add(f); }
            catch { /* unreadable / too-long file entry in this dir — skip just this dir's files */ }
            try { foreach (var sub in Directory.EnumerateDirectories(dir)) stack.Push(sub); }
            catch { /* can't list sub-dirs here — skip, keep walking the rest */ }
        }
    }

    /// <summary>Shared async import for drag-drop, the Add buttons and folder/pack import. Runs the
    /// (potentially thousands of) file copies on a background thread with progress so the UI never
    /// freezes, then updates the project + grid once.</summary>
    private async Task ImportYddsAsync(IReadOnlyList<string> ydds, ClothSex? forcedSex = null)
    {
        if (_importBusy) return;
        _importBusy = true;
        SetImportBusy(true);
        try { await ImportYddsCoreAsync(ydds, forcedSex); }
        finally
        {
            _importBusy = false;
            SetImportBusy(false);
        }
    }

    private void SetImportBusy(bool busy)
    {
        LoadGtaBtn.IsEnabled = !busy;
        ResetCustomBtn.IsEnabled = !busy;
        ResetArchiveBtn.IsEnabled = !busy;
        ImportFolderBtn.IsEnabled = !busy;
        AddMaleBtn.IsEnabled = !busy;
        AddFemaleBtn.IsEnabled = !busy;
        RemoveBtn.IsEnabled = !busy;
        LoadingText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        LoadingText.Text = busy ? "Import läuft …" : string.Empty;
    }

    private async Task ImportYddsCoreAsync(IReadOnlyList<string> ydds, ClothSex? forcedSex = null)
    {
        var project = ProjectState.Current;
        if (project == null) { ToastService.Error("Kein Projekt aktiv. Erstelle oder öffne eines."); return; }
        if (ydds.Count == 0) { ToastService.Info("Keine .ydd-Dateien zum Importieren."); return; }

        // The active sex filter overrides; else auto-detect per file; unclassifiable → ask once.
        ClothSex? forced = forcedSex
                         ?? (FilterMale.IsChecked == true ? ClothSex.Male
                          :  FilterFemale.IsChecked == true ? ClothSex.Female : (ClothSex?)null);
        ClothSex? askedFallback = null;

        // Pre-compute type guesses once for all files so the unknownFiles scan and the main loop
        // below don't each call GuessTypeOrNull per file (halves calls for large packs).
        var typeGuesses = ydds.Select(f => GuessTypeOrNull(Path.GetFileNameWithoutExtension(f))).ToArray();

        // Files whose category can't be detected from the name → ask the user ONCE via a dialog
        // (with a per-file dropdown + "apply to all") instead of silently dumping them into "Top".
        var unknownFiles = new List<string>();
        for (int k = 0; k < ydds.Count; k++) if (typeGuesses[k] == null) unknownFiles.Add(ydds[k]);
        Dictionary<string, DrawableType> chosenTypes = new();
        if (unknownFiles.Count > 0)
        {
            var picked = Views.Dialogs.CategoryPickerDialog.Ask(Window.GetWindow(this), unknownFiles);
            if (picked == null) return;   // user cancelled the whole import
            chosenTypes = picked;
        }

        // Pre-compute sex guesses once so the ambiguous-count dialog doesn't trigger a second
        // O(n) scan of all ydds, and so Path.GetFileNameWithoutExtension isn't called twice per file.
        // Count ambiguous files in the same pass — avoids a third O(n) scan for the dialog count.
        ClothSex?[]? sexGuesses = null;
        int ambiguousCount = 0;
        if (forced == null)
        {
            sexGuesses = new ClothSex?[ydds.Count];
            for (int k = 0; k < ydds.Count; k++)
            {
                sexGuesses[k] = GuessSex(Path.GetFileNameWithoutExtension(ydds[k]));
                if (sexGuesses[k] == null) ambiguousCount++;
            }
        }

        var items = new List<(string ydd, ClothSex sex, DrawableType type)>(ydds.Count);
        for (int i = 0; i < ydds.Count; i++)
        {
            var file = ydds[i];
            ClothSex? sex = forced ?? sexGuesses![i];
            if (sex == null)
            {
                if (askedFallback == null)
                {
                    var r = MessageBox.Show(
                        $"Bei {ambiguousCount} Datei(en) ist das " +
                        "Geschlecht nicht aus dem Namen erkennbar.\n\nDiese als MÄNNER-Teile importieren?\n\nJa = Männer, Nein = Frauen",
                        "Import — Geschlecht", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (r == MessageBoxResult.Cancel) return;
                    askedFallback = r == MessageBoxResult.Yes ? ClothSex.Male : ClothSex.Female;
                }
                sex = askedFallback;
            }
            var type = chosenTypes.TryGetValue(file, out var t) ? t : (typeGuesses[i] ?? DrawableType.Top);
            items.Add((file, sex!.Value, type));
        }

        SetLoading(true);
        LoadingText.Visibility = Visibility.Visible;
        LoadingText.Text = $"Importiere … 0/{items.Count}";
        var progress = new Progress<(int done, int total, string name)>(p =>
            LoadingText.Text = $"Importiere … {p.done}/{p.total}");

        List<ClothDrawable> imported;
        var failures = new List<string>();
        try { imported = await Task.Run(() => ArchiveService.AddCustomBulk(items, progress, failures)); }
        catch (Exception ex) { SetLoading(false); LoadingText.Visibility = Visibility.Collapsed;
                               ToastService.Info($"Import fehlgeschlagen: {ex.Message}"); return; }

        var seenMale   = new HashSet<string>(project.MaleDrawables.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var x in project.MaleDrawables) seenMale.Add(x.FilePath);
        var seenFemale = new HashSet<string>(project.FemaleDrawables.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var x in project.FemaleDrawables) seenFemale.Add(x.FilePath);
        foreach (var d in imported)
        {
            if (d.Sex == ClothSex.Male) { if (seenMale.Add(d.FilePath))   project.MaleDrawables.Add(d); }
            else                        { if (seenFemale.Add(d.FilePath)) project.FemaleDrawables.Add(d); }
        }

        SetLoading(false);
        LoadingText.Visibility = Visibility.Collapsed;
        RefreshList();
        int male = 0, noTex = 0;
        foreach (var d in imported) { if (d.Sex == ClothSex.Male) male++; if (d.Textures.Count == 0) noTex++; }
        var msg = $"{imported.Count} von {ydds.Count} Teil(en) importiert — {male} ♂, {imported.Count - male} ♀.";
        if (noTex > 0) msg += $"  ⚠ {noTex} ohne Textur (im Spiel evtl. unsichtbar).";
        if (failures.Count > 0)
        {
            // Surface the real reason instead of silently dropping files — the user reported "huge
            // pack, nothing shown"; now a partial/failed import says exactly how many and why.
            var first = failures[0];
            msg += $"  ✖ {failures.Count} fehlgeschlagen (z. B. {first}).";
            ToastService.Info(msg);
        }
        else
        {
            ToastService.Success(msg);
        }
    }

    // Import a whole pack/folder (recursively) via a folder picker.
    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Kleidungspack / Ordner wählen (wird rekursiv nach .ydd durchsucht)"
        };
        if (dlg.ShowDialog() != true) return;
        var ydds = CollectYdds(new[] { dlg.FolderName });
        if (ydds.Count == 0) { ToastService.Info("In diesem Ordner wurden keine .ydd-Dateien gefunden."); return; }
        await ImportYddsAsync(ydds);
    }

    /// <summary>Best-effort sex from a drawable file name; null when it can't be told.</summary>
    private static ClothSex? GuessSex(string name)
    {
        if (name.Contains("mp_m_", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_male", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("m_", StringComparison.OrdinalIgnoreCase)) return ClothSex.Male;
        if (name.Contains("mp_f_", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_female", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("f_", StringComparison.OrdinalIgnoreCase)) return ClothSex.Female;
        return null;
    }

    private object? _lastLoadedProject;

    // Called when this (cached) page is shown again. Only re-scan the archive when the PROJECT
    // actually changed — re-iterating thousands of archive entries on every tab switch was a
    // big part of the navigation lag. The grid itself is always cheap to refresh (virtualised).
    /// <summary>Set by the Archive launchpad: the .ydd path of a clothing item to open + select here.</summary>
    public static string? PendingSelectPath;

    public void OnShown()
    {
        if (!ReferenceEquals(_lastLoadedProject, ProjectState.Current))
        {
            LoadArchiveIntoProject();
            _lastLoadedProject = ProjectState.Current;
        }
        RefreshList();
        TrySelectPending();
    }

    // Archive → "Bearbeiten": pull the clicked standard/vanilla item into the project (it isn't
    // auto-added), then reveal + select it so the user lands right on the piece they clicked.
    private void TrySelectPending()
    {
        var path = PendingSelectPath;
        if (string.IsNullOrEmpty(path)) return;
        PendingSelectPath = null;

        var project = ProjectState.Current;
        if (project == null) return;

        var item = project.AllDrawables.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            var d = ArchiveService.GetDrawableByPath(path);
            if (d != null)
            {
                (d.Sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables).Add(d);
                item = d;
            }
        }
        if (item == null) return;

        // Make sure it's visible: no search filter, show all sexes.
        if (SearchBox != null) SearchBox.Text = "";
        FilterAll.IsChecked = true;
        RefreshList();

        // Select + scroll once the list has rendered.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            DrawablesList.SelectedItem = item;
            DrawablesList.ScrollIntoView(item);
        }), System.Windows.Threading.DispatcherPriority.Background);

        ToastService.Success($"„{item.Type.Label()} {item.Index:000}“ aus dem Archiv geöffnet.");
    }

    // Re-attach the user's OWN custom drawables (their persistent library) to the project.
    // IMPORTANT: standard vanilla GTA clothing is NOT auto-added — that would bloat every
    // project with hundreds of items and redistribute copyrighted Rockstar files on export.
    // Standard items are pulled in on demand via the "Load GTA V" buttons instead.
    private void LoadArchiveIntoProject()
    {
        var project = ProjectState.Current;
        if (project == null) return;

        foreach (var sex in new[] { ClothSex.Male, ClothSex.Female })
        {
            var collection = sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables;
            // O(1) dedup: a HashSet of existing paths instead of collection.All(...) per item, which
            // was O(n²) over a multi-thousand-item library.
            var seen = new HashSet<string>(collection.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var x in collection) seen.Add(x.FilePath);
            foreach (var d in ArchiveService.GetDrawables(sex, customOnly: true))   // build only user items
                if (seen.Add(d.FilePath))
                    collection.Add(d);
        }
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    // True while the grid is being (re)populated. The per-row Type/Sex ComboBoxes fire their
    // SelectionChanged events as they bind during rendering — without this guard, the Sex handler
    // would call RefreshList again, re-binding the combos, firing again → infinite recursion
    // (stack overflow). User-initiated changes happen after rendering, when this is false.
    // Initialized to TRUE (field initializer runs before InitializeComponent) so the combos'
    // initial SelectedIndex can't fire their Changed handlers into not-yet-built controls; the ctor
    // resets it to false once the page is loaded.
    private bool _suppressGridEvents = true;

    private void RefreshList()
    {
        var project = ProjectState.Current;
        if (project == null) return;

        IEnumerable<ClothDrawable> items = FilterAll.IsChecked == true
            ? project.AllDrawables
            : FilterMale.IsChecked == true
                ? project.MaleDrawables
                : project.FemaleDrawables;

        var term = SearchBox?.Text?.Trim();
        List<ClothDrawable> list;
        if (!string.IsNullOrEmpty(term))
        {
            list = new List<ClothDrawable>();
            foreach (var d in items)
                if (d.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || d.Type.Label().Contains(term, StringComparison.OrdinalIgnoreCase))
                    list.Add(d);
        }
        else
        {
            list = items.ToList();
        }
        if (CountText != null)
        {
            bool filtered = !string.IsNullOrEmpty(term) || FilterAll.IsChecked != true;
            CountText.Text = $"· {list.Count} Teil(e)" + (filtered ? " (gefiltert)" : "");
        }
        _suppressGridEvents = true;
        DrawablesList.ItemsSource = list;
        // Re-enable handlers only after all the binding-time SelectionChanged events have fired.
        Dispatcher.BeginInvoke(new Action(() => _suppressGridEvents = false),
            System.Windows.Threading.DispatcherPriority.Background);

        if (list.Count == 0)
        {
            EmptyHint.Visibility     = Visibility.Visible;
            DrawablesList.Visibility = Visibility.Collapsed;
        }
        else
        {
            EmptyHint.Visibility     = Visibility.Collapsed;
            DrawablesList.Visibility = Visibility.Visible;
        }
    }

    // ── Import custom .ydd ────────────────────────────────────────────────────

    private void AddMale_Click(object sender, RoutedEventArgs e)   => AddDrawables(ClothSex.Male);
    private void AddFemale_Click(object sender, RoutedEventArgs e) => AddDrawables(ClothSex.Female);

    private async void AddDrawables(ClothSex sex)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter      = "GTA Drawable (*.ydd)|*.ydd",
            Multiselect = true,
            Title       = sex == ClothSex.Male ? "Männer-Teile hinzufügen" : "Frauen-Teile hinzufügen"
        };
        if (dlg.ShowDialog() != true) return;
        var ydds = CollectYdds(dlg.FileNames);
        if (ydds.Count == 0) { ToastService.Info("Keine gültigen .ydd-Dateien gewählt."); return; }
        await ImportYddsAsync(ydds, sex);   // sex forced by which button was clicked
    }

    private static bool IsCustomPath(string path)
        => ArchiveService.IsUserItemPath(path);

    // Backwards-compatible wrapper: never-null guess (falls back to Top).
    private static DrawableType GuessType(string name) => GuessTypeOrNull(name) ?? DrawableType.Top;

    /// <summary>Returns the detected category, or null when the name carries no known component/prop
    /// token — in which case the caller should ASK the user instead of silently guessing "Top".</summary>
    private static DrawableType? GuessTypeOrNull(string name)
    {
        // FiveM pack names embed the REAL component after the last '^'
        // ("…frakclothing^accs_000_u"). Match on that segment so the pack/DLC name
        // (which may itself contain "hair", "task", …) can't cause a mis-classification.
        var caret = name.LastIndexOf('^');
        if (caret >= 0 && caret < name.Length - 1) name = name[(caret + 1)..];

        // Props first (more specific tokens) — the user can still correct via the Type dropdown.
        if (name.Contains("p_head",   StringComparison.OrdinalIgnoreCase)) return DrawableType.PropHead;
        if (name.Contains("p_eyes",   StringComparison.OrdinalIgnoreCase)) return DrawableType.PropEyes;
        if (name.Contains("p_ears",   StringComparison.OrdinalIgnoreCase)) return DrawableType.PropEar;
        if (name.Contains("p_mouth",  StringComparison.OrdinalIgnoreCase)) return DrawableType.PropMouth;
        if (name.Contains("p_lhand",  StringComparison.OrdinalIgnoreCase)) return DrawableType.PropLeftHand;
        if (name.Contains("p_rhand",  StringComparison.OrdinalIgnoreCase)) return DrawableType.PropRightHand;
        if (name.Contains("p_lwrist", StringComparison.OrdinalIgnoreCase)) return DrawableType.PropLeftWrist;
        if (name.Contains("p_rwrist", StringComparison.OrdinalIgnoreCase)) return DrawableType.PropRightWrist;
        if (name.Contains("p_hip",    StringComparison.OrdinalIgnoreCase)) return DrawableType.PropHip;
        if (name.Contains("p_lfoot",  StringComparison.OrdinalIgnoreCase)) return DrawableType.PropLeftFoot;
        if (name.Contains("p_rfoot",  StringComparison.OrdinalIgnoreCase)) return DrawableType.PropRightFoot;

        // Components
        if (name.Contains("jbib", StringComparison.OrdinalIgnoreCase)) return DrawableType.Top;
        if (name.Contains("uppr", StringComparison.OrdinalIgnoreCase)) return DrawableType.Torso;
        if (name.Contains("accs", StringComparison.OrdinalIgnoreCase)) return DrawableType.Undershirt;
        if (name.Contains("task", StringComparison.OrdinalIgnoreCase)) return DrawableType.BodyArmor;
        if (name.Contains("feet", StringComparison.OrdinalIgnoreCase)) return DrawableType.Shoes;
        if (name.Contains("lowr", StringComparison.OrdinalIgnoreCase)) return DrawableType.Leg;
        if (name.Contains("hand", StringComparison.OrdinalIgnoreCase)) return DrawableType.Bag;
        if (name.Contains("teef", StringComparison.OrdinalIgnoreCase)) return DrawableType.Accessory;
        if (name.Contains("hair", StringComparison.OrdinalIgnoreCase)) return DrawableType.Hair;
        if (name.Contains("berd", StringComparison.OrdinalIgnoreCase)) return DrawableType.Mask;
        if (name.Contains("head", StringComparison.OrdinalIgnoreCase)) return DrawableType.Head;
        if (name.Contains("decl", StringComparison.OrdinalIgnoreCase)) return DrawableType.Decal;
        return null;   // unknown — caller asks the user
    }

    // ── Load GTA V vanilla drawables ──────────────────────────────────────────

    private void ResetArchive_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(
            "Das komplette Archiv zurücksetzen?\n\n" +
            "Standard- UND eigene/bearbeitete Items werden gelöscht. Beim nächsten Laden der " +
            "GTA-V-Drawables wird alles frisch aus den GTA-Dateien aufgebaut.\n\nFortfahren?",
            "Archiv zurücksetzen", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;

        ArchiveService.ResetAll();

        // Clear the in-memory project so the grid empties immediately.
        var p = ProjectState.Current;
        if (p != null)
        {
            p.MaleDrawables.Clear();
            p.FemaleDrawables.Clear();
        }
        RefreshList();

        MessageBox.Show("Archiv zurückgesetzt. Klicke auf „Load GTA V Male/Female Drawables“, " +
                        "um es neu aufzubauen.", "Erledigt", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ResetCustom_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(
            "Nur die EIGENEN Items zurücksetzen?\n\n" +
            "Alle importierten Packs und bearbeiteten Items werden gelöscht — die geladenen " +
            "GTA-V-Standardteile bleiben erhalten. Praktisch, um ein Pack sauber NEU zu importieren " +
            "(ohne doppelte Einträge).\n\nFortfahren?",
            "Eigene Items zurücksetzen", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;

        ArchiveService.ClearCustom();

        // Drop only the user items from the in-memory project; the standard ones stay shown.
        // ObservableCollection has no RemoveAll → iterate backwards and remove in place.
        var p = ProjectState.Current;
        if (p != null)
        {
            foreach (var col in new[] { p.MaleDrawables, p.FemaleDrawables })
                for (int i = col.Count - 1; i >= 0; i--)
                    if (ArchiveService.IsUserItemPath(col[i].FilePath)) col.RemoveAt(i);
        }
        RefreshList();

        MessageBox.Show("Eigene Items zurückgesetzt. Du kannst dein Pack jetzt sauber neu importieren.",
                        "Erledigt", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ONE button: pull everything from the GTA files — clothing (M+W) + vehicles/aircraft/boats/weapons.
    private async void LoadGtaAll_Click(object sender, RoutedEventArgs e)
    {
        SetLoading(true);
        var progress = new Progress<string>(msg => Dispatcher.Invoke(() => LoadingText.Text = msg));
        try
        {
            var r = await GtaImport.LoadEverythingAsync(progress);
            if (!r.CacheReady)
            {
                MessageBox.Show("GTA-V-Ordner nicht gesetzt oder Laden fehlgeschlagen. Gehe zu Einstellungen → GTA-V-Installation.",
                    "GTA V erforderlich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Pull the freshly-archived standard clothing into the current project view.
            var project = ProjectState.Current!;
            foreach (var sex in new[] { ClothSex.Male, ClothSex.Female })
            {
                var collection = sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables;
                var seen = new HashSet<string>(collection.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var x in collection) seen.Add(x.FilePath);
                foreach (var d in ArchiveService.GetDrawables(sex, customOnly: false))
                    if (seen.Add(d.FilePath)) collection.Add(d);
            }

            RefreshList();
            ToastService.Success($"GTA-V-Assets geladen — Kleidung ins Archiv, {r.Catalog} Fahrzeuge/Waffen indexiert.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"GTA-V-Assets konnten nicht geladen werden:\n{ex.Message}",
                "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetLoading(false);
        }
    }

    private async Task LoadGtaDrawables(ClothSex sex)
    {
        var project = ProjectState.Current!;
        var collection = sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables;

        // Detect an out-of-date archive: a different schema (old limited extraction) or missing
        // component types force a full (re-)extract so the user gets the complete multi-DLC set.
        var expectedTypes = GtaDrawableLoader.SupportedComponentTypes.Select(t => (int)t).ToHashSet();
        var archivedTypes = ArchiveService.StandardTypes(sex);
        bool archiveComplete = ArchiveService.IsCurrentSchema
                               && ArchiveService.HasStandard(sex)
                               && expectedTypes.IsSubsetOf(archivedTypes);

        // Already fully archived? Load instantly from disk — no GTA scan needed.
        if (archiveComplete)
        {
            int n = 0;
            var seen = new HashSet<string>(collection.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var x in collection) seen.Add(x.FilePath);
            foreach (var d in ArchiveService.GetDrawables(sex, customOnly: false))   // build only standard items
                if (seen.Add(d.FilePath)) { collection.Add(d); n++; }
            RefreshList();
            ToastService.Success($"{(sex == ClothSex.Male ? "Männer" : "Frauen")}-Teile aus dem Archiv geladen ({n}) — sofort, kein Scan.");
            return;
        }

        SetLoading(true);
        var progress = new Progress<string>(msg => Dispatcher.Invoke(() => LoadingText.Text = msg));

        try
        {
            // Wait for cache to be fully ready (handles concurrent inits correctly)
            if (!GameCacheService.IsReady)
            {
                ((IProgress<string>)progress).Report("Initializing GTA V game files — please wait...");
                await GameCacheService.InitializeAsync(progress);
            }

            var cache = GameCacheService.Cache;
            if (cache == null || !GameCacheService.IsReady)
            {
                MessageBox.Show("GTA-V-Ordner nicht gesetzt oder Laden fehlgeschlagen. Gehe zu Optionen → GTA-V-Installation.",
                    "GTA V erforderlich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Migrate an old-format archive once: clear stale standard files so the full scan
            // replaces them cleanly (custom items are kept).
            if (!ArchiveService.IsCurrentSchema && ArchiveService.HasStandard(sex))
            {
                ((IProgress<string>)progress).Report("Upgrading archive to full multi-DLC detection...");
                ArchiveService.ClearStandard();
            }

            // FULL detection: scans every DLC (streamed to disk, so no multi-GB RAM spike).
            var drawables = await GtaDrawableLoader.ExtractAllFreemodeAsync(cache, sex, CacheDir, progress);

            if (drawables.Count == 0)
            {
                MessageBox.Show("Keine Teile gefunden. Öffne zuerst die Werkstatt, damit die GTA-V-Dateien geladen werden.",
                    "Nichts gefunden", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var seen = new HashSet<string>(collection.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var d in collection) seen.Add(d.FilePath);
            foreach (var drawable in drawables)
            {
                ArchiveService.AddStandard(drawable);   // persist into the archive
                if (seen.Add(drawable.FilePath))
                    collection.Add(drawable);
            }
            ArchiveService.Commit();        // write the manifest once
            ArchiveService.MarkSchemaCurrent();

            RefreshList();
            MessageBox.Show($"Extracted and archived {drawables.Count} GTA V {sex} clothing items (all DLCs).\n" +
                            "Next time they load instantly from the archive.",
                "Done", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"GTA-V-Teile konnten nicht geladen werden:\n{ex.Message}",
                "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetLoading(false);
        }
    }

    private static CodeWalker.GameFiles.GameFileCache? GetGameFileCache()
    {
        // PreviewPage holds the CustomPedsForm — find it via the page cache
        var frame = App.Current.MainWindow?.FindName("ContentFrame") as System.Windows.Controls.Frame;
        if (frame?.Content is Pages.PreviewPage preview)
            return preview.GetCache();

        // Fallback: check if any window has a CustomPedsForm running
        foreach (System.Windows.Window w in App.Current.Windows)
            if (w is MainWindow mw)
            {
                var cf = mw.GetCurrentCache();
                if (cf != null) return cf;
            }

        return null;
    }

    // ── Remove ────────────────────────────────────────────────────────────────

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var project = ProjectState.Current;
        if (project == null) return;

        var selected = DrawablesList.SelectedItems.Cast<ClothDrawable>().ToList();
        bool removedCustom = false;
        foreach (var d in selected)
        {
            project.MaleDrawables.Remove(d);
            project.FemaleDrawables.Remove(d);

            // Custom items also live in the archive — remove them there too, otherwise they
            // reappear on the next visit. (Standard items aren't auto-loaded, so leave them.)
            if (IsCustomPath(d.FilePath))
            {
                ArchiveService.RemoveCustom(d.FilePath, save: false);
                ArchiveService.DeleteFlatCustomFiles(d);   // also wipe flat pack-import files (no orphans)
                removedCustom = true;
            }
        }
        if (removedCustom) ArchiveService.Commit();
        RefreshList();
    }

    // ── Type editing ──────────────────────────────────────────────────────────

    // When the user corrects a drawable's component type, persist it to the archive
    // so the fix survives restarts (the model itself is already updated via two-way binding).
    private void TypeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressGridEvents) return;
        if (sender is System.Windows.Controls.ComboBox cb && cb.DataContext is ClothDrawable d)
            ArchiveService.UpdateType(d.FilePath, d.Type);
    }

    private void SexCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressGridEvents) return;
        if (sender is not System.Windows.Controls.ComboBox cb || cb.DataContext is not ClothDrawable d)
            return;
        var project = ProjectState.Current;
        if (project == null) return;

        // The build uses the Male/Female collections, so the drawable must physically move
        // between them — updating the Sex field alone would not change the exported addon.
        var target = d.Sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables;
        var other  = d.Sex == ClothSex.Male ? project.FemaleDrawables : project.MaleDrawables;

        // Only treat this as a real change if it actually MOVES the drawable. A virtualised row's combo
        // can re-fire SelectionChanged with the drawable's CURRENT sex when its container is recycled
        // (after the suppress window); without this guard that spurious fire calls RefreshList → re-binds
        // → re-fires → recursion ("loading error" / freeze when clicking through the list).
        bool moved = false;
        if (other.Contains(d)) { other.Remove(d); moved = true; }
        if (!target.Contains(d)) { target.Add(d); moved = true; }
        if (!moved) return;

        ArchiveService.UpdateSex(d.FilePath, d.Sex);
        RefreshList();
    }

    // ── Filter ────────────────────────────────────────────────────────────────

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (DrawablesList == null) return;
        RefreshList();
    }

    // Debounce search so a big archive (thousands of items) isn't re-filtered + re-bound on every
    // keystroke — only refresh once the user pauses typing.
    private System.Windows.Threading.DispatcherTimer? _searchDebounce;
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (DrawablesList == null) return;
        _searchDebounce ??= new System.Windows.Threading.DispatcherTimer
        { Interval = TimeSpan.FromMilliseconds(220) };
        _searchDebounce.Stop();
        _searchDebounce.Tick -= SearchDebounce_Tick;
        _searchDebounce.Tick += SearchDebounce_Tick;
        _searchDebounce.Start();
    }
    private void SearchDebounce_Tick(object? sender, EventArgs e)
    {
        _searchDebounce?.Stop();
        RefreshList();
    }

    // Apply a component type to all selected drawables at once.
    private void BulkSetType_Click(object sender, RoutedEventArgs e)
    {
        if (BulkTypeCombo.SelectedItem is not DrawableType type) return;
        var selected = DrawablesList.SelectedItems.Cast<ClothDrawable>().ToList();
        if (selected.Count == 0)
        {
            Helpers.ToastService.Info("Erst Teile in der Liste markieren.");
            return;
        }
        foreach (var d in selected)
        {
            d.Type = type;
            ArchiveService.UpdateType(d.FilePath, type, save: false);   // batch
        }
        ArchiveService.Commit();   // single write for the whole batch
        RefreshList();
        Helpers.ToastService.Success($"Typ '{type.Label()}' auf {selected.Count} Teil(e) gesetzt.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void SetLoading(bool loading)
    {
        LoadGtaBtn.IsEnabled       = !loading;
        ImportFolderBtn.IsEnabled  = !loading;
        AddMaleBtn.IsEnabled       = !loading;
        AddFemaleBtn.IsEnabled     = !loading;
        ResetCustomBtn.IsEnabled   = !loading;
        ResetArchiveBtn.IsEnabled  = !loading;
        RemoveBtn.IsEnabled        = !loading;
        LoadingText.Visibility     = loading ? Visibility.Visible : Visibility.Collapsed;
        LoadingText.Text = loading ? "GTA V-Archiv wird eingelesen …" : "Import bereit";
    }
}
