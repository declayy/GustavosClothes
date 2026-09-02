using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GustavosClothes.App.Helpers;
using ListBox = System.Windows.Controls.ListBox;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Deep MLO studio: load an interior, inspect its real structure (rooms with timecycle/flags, portals
/// linking rooms with opacity/occlusion, entity sets, placed entities) from <see cref="MloInspector"/>,
/// browse the whole object/asset archive (<see cref="PropCatalog"/>) with a live texture preview, and
/// send any prop or used object into the retexture editor. Everything sourced from the GTA files.
/// </summary>
public partial class MloStudioPage : Page, IRefreshablePage
{
    private MloInspector.MloData? _mlo;
    private readonly List<YmapBuilder.Placement> _placements = new();

    public MloStudioPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    // Implement IRefreshablePage: reload MLO scene when tab is shown again
    public void OnShown()
    {
        _ = RefreshCatalogAsync();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
        => await RefreshCatalogAsync();

    private async Task RefreshCatalogAsync()
    {
        try
        {
            if (!AssetCatalog.IsBuilt && GameCacheService.Cache != null)
                await Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));

            MloCombo.ItemsSource = AssetCatalog.ModelNames(AssetCategory.Mlo);

            if (PropCatalog.IsBuilt) RefreshProps();
            else PropCount.Text = "Objekt-Archiv noch nicht aufgebaut — Button unten.";
        }
        catch (Exception ex)
        {
            MloSummary.Text = "Katalog konnte nicht geladen werden: " + ex.Message;
            MloCombo.ItemsSource = null;
        }
    }

    // ── MLO inspector ───────────────────────────────────────────────────────────
    private async void LoadMlo_Click(object sender, RoutedEventArgs e)
    {
        if (!LoadMloBtn.IsEnabled) return;
        LoadMloBtn.IsEnabled = false;
        try { await LoadMloCoreAsync(); }
        finally { LoadMloBtn.IsEnabled = true; }
    }

    private async Task LoadMloCoreAsync()
    {
        var name = MloCombo.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) { MloSummary.Text = "Bitte ein MLO wählen."; return; }
        if (GameCacheService.Cache == null) { MloSummary.Text = "GTA V nicht geladen — bitte im Archiv laden."; return; }

        _mlo = null;
        RoomsList.ItemsSource = null;
        PortalsList.ItemsSource = null;
        SetsList.ItemsSource = null;
        UsedList.ItemsSource = null;
        RetexUsedBtn.IsEnabled = false;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewHint.Visibility = Visibility.Visible;
        MloSummary.Text = "Lade MLO-Struktur…";
        MloInspector.MloData? data = null;
        try { data = await Task.Run(() => MloInspector.Load(name)); }
        catch (Exception ex) { MloSummary.Text = "Fehler: " + ex.Message; return; }

        if (data == null) { MloSummary.Text = $"MLO '{name}' nicht gefunden."; return; }
        _mlo = data;

        MloSummary.Text = $"{data.Name}\nRäume {data.Rooms.Count} · Portals {data.Portals.Count} · " +
                          $"Entity-Sets {data.EntitySets.Count} · Entities {data.Entities.Count}";
        RoomsHead.Text = $"RÄUME ({data.Rooms.Count})";
        PortalsHead.Text = $"PORTALS ({data.Portals.Count})";
        SetsHead.Text = $"ENTITY-SETS ({data.EntitySets.Count})";

        RoomsList.ItemsSource = data.Rooms.Select(r =>
            $"#{r.Index,-3} {r.Name}  · tc:{Short(r.Timecycle)} · portals:{r.PortalCount} · floor:{r.FloorId} · flags:{r.Flags}").ToList();
        PortalsList.ItemsSource = data.Portals.Select(p =>
            $"#{p.Index,-3} room {p.RoomFrom}→{p.RoomTo}  · opac:{p.Opacity} · occl:{p.AudioOcclusion} · mirror:{p.MirrorPriority} · flags:{p.Flags}").ToList();
        SetsList.ItemsSource = data.EntitySets.Select(s => $"#{s.Index,-3} {s.Name}  · {s.EntityCount} entities").ToList();
        UsedList.ItemsSource = data.UsedArchetypes.ToList();

        DetailText.Text = $"{data.UsedArchetypes.Count} verschiedene Objekte platziert.";
    }

    private void Node_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_mlo == null || sender is not ListBox lb || lb.SelectedItem is not string s) return;
        DetailText.Text = s;
    }

    private void Used_Changed(object sender, SelectionChangedEventArgs e)
    {
        var model = UsedList.SelectedItem as string;
        RetexUsedBtn.IsEnabled = !string.IsNullOrWhiteSpace(model);
        if (!string.IsNullOrWhiteSpace(model)) { ShowPreview(model); ArchBox.Text = model; }
    }

    private void RetexUsed_Click(object sender, RoutedEventArgs e)
    {
        if (UsedList.SelectedItem is string model && !string.IsNullOrWhiteSpace(model))
            MainWindow.Instance?.OpenPropRetexture(model);
    }

    // ── object / asset archive ──────────────────────────────────────────────────
    private async void BuildProps_Click(object sender, RoutedEventArgs e)
    {
        if (GameCacheService.Cache == null)
        {
            PropCount.Text = "GTA V nicht geladen — zuerst im Archiv laden.";
            ToastService.Info("GTA V muss vor dem Objekt-Archiv geladen werden.");
            return;
        }
        BuildPropsBtn.IsEnabled = false;
        PropCount.Text = "Baue Objekt-Archiv (kann ~1 Min dauern)…";
        try
        {
            int n = await Task.Run(() => PropCatalog.Build(GameCacheService.Cache));
            PropCount.Text = $"{n} Objekte im Archiv.";
            RefreshProps();
        }
        catch (Exception ex) { PropCount.Text = "Fehler: " + ex.Message; }
        finally { BuildPropsBtn.IsEnabled = true; }
    }

    private void PropSearch_Changed(object sender, TextChangedEventArgs e) => RefreshProps();
    private void PropKind_Changed(object sender, SelectionChangedEventArgs e) => RefreshProps();

    // Conservative name-based classification so the archive is grouped sensibly ("ordentlich gelistet").
    private static bool MatchesKind(string n, int kind)
    {
        n = n.ToLowerInvariant();
        return kind switch
        {
            1 => n.Contains("build") || n.Contains("_bld") || n.Contains("house") || n.Contains("shell")
                 || n.Contains("block") || n.Contains("struct") || n.Contains("tower") || n.Contains("wall")
                 || n.Contains("roof") || n.Contains("facade") || n.StartsWith("hei_") || n.StartsWith("dt1_")
                 || n.StartsWith("id2_") || n.StartsWith("ap1_") || n.StartsWith("apa_"),
            2 => n.StartsWith("prop_"),
            3 => n.Contains("chair") || n.Contains("table") || n.Contains("desk") || n.Contains("couch")
                 || n.Contains("sofa") || n.Contains("bed") || n.Contains("shelf") || n.Contains("lamp")
                 || n.Contains("_int_") || n.Contains("furn") || n.Contains("cabinet") || n.Contains("door"),
            4 => n.Contains("tree") || n.Contains("bush") || n.Contains("plant") || n.Contains("_veg")
                 || n.Contains("grass") || n.Contains("flower") || n.Contains("palm") || n.Contains("hedge"),
            5 => n.StartsWith("v_") || n.Contains("wheel") || n.Contains("bumper") || n.Contains("_veh"),
            _ => true,
        };
    }

    private void RefreshProps()
    {
        // PropKind's SelectionChanged fires during InitializeComponent (initial selection) BEFORE the
        // other named controls exist → guard against a null-ref while the page is still being built.
        if (PropList == null || PropSearch == null || PropCount == null) return;
        var all = PropCatalog.Names();
        var q = PropSearch.Text?.Trim() ?? "";
        int kind = PropKind?.SelectedIndex ?? 0;
        var filtered = all
            .Where(n => (string.IsNullOrEmpty(q) || n.Contains(q, StringComparison.OrdinalIgnoreCase))
                     && (kind <= 0 || MatchesKind(n, kind)))
            .ToList();
        var shown = filtered;
        PropList.ItemsSource = shown;
        PropCount.Text = all.Count == 0
            ? "Objekt-Archiv leer — Button unten."
            : $"{filtered.Count} Objekte";
    }

    private void Prop_Changed(object sender, SelectionChangedEventArgs e)
    {
        var model = PropList.SelectedItem as string;
        RetexPropBtn.IsEnabled = !string.IsNullOrWhiteSpace(model);
        if (!string.IsNullOrWhiteSpace(model)) { ShowPreview(model); PropPreviewCaption.Text = model; ArchBox.Text = model; }
    }

    // ── build scene: place objects/buildings at coordinates → ymap map resource ────
    private void Place_Click(object sender, RoutedEventArgs e)
    {
        var arch = ArchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(arch)) { BuildMapStatus.Text = "Archetyp fehlt — Objekt im Archiv wählen."; return; }
        _placements.Add(new YmapBuilder.Placement
        {
            Archetype = arch,
            X = ParseF(PxBox.Text), Y = ParseF(PyBox.Text), Z = ParseF(PzBox.Text),
            Heading = ParseF(HeadBox.Text), Scale = ParseF(ScaleBox.Text, 1f),
        });
        RefreshPlacements();
        BuildMapStatus.Text = $"{_placements.Count} Objekt(e) in der Bau-Szene.";
    }

    private void RemovePlace_Click(object sender, RoutedEventArgs e)
    {
        int i = PlacementsList.SelectedIndex;
        if (i < 0 || i >= _placements.Count) return;
        _placements.RemoveAt(i);
        RefreshPlacements();
    }

    private void RefreshPlacements()
        => PlacementsList.ItemsSource = _placements.Select(p => p.ToString()).ToList();

    private void BuildMap_Click(object sender, RoutedEventArgs e)
    {
        if (_placements.Count == 0) { BuildMapStatus.Text = "Erst Objekte platzieren."; return; }
        var resName = string.IsNullOrWhiteSpace(MapResName.Text) ? "gae_map" : MapResName.Text.Trim();
        var outDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "GustavosAssetEditor");
        try
        {
            System.IO.Directory.CreateDirectory(outDir);
            var res = YmapBuilder.BuildResource(outDir, resName, resName, _placements, out var report);
            if (res == null) { BuildMapStatus.Text = "Fehler: " + report; return; }
            BuildMapStatus.Text = "Map-Resource gebaut. " + report;
            ToastService.Success("Map-Resource gebaut.");
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{res}\"") { UseShellExecute = true }); } catch { }
        }
        catch (Exception ex) { BuildMapStatus.Text = "Fehler: " + ex.Message; }
    }

    private static float ParseF(string? s, float fallback = 0f)
        => float.TryParse(s?.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    // ── Intelligenter Assistent (über FC — die hat keinen MLO Builder) ────────────
    private void PlaceCircle_Click(object sender, RoutedEventArgs e)
    {
        var arch = ArchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(arch)) { BuildMapStatus.Text = "ArchBox leer — Objekt wählen."; return; }
        float cx = ParseF(PxBox.Text), cy = ParseF(PyBox.Text), cz = ParseF(PzBox.Text);
        float h = ParseF(HeadBox.Text), sc = ParseF(ScaleBox.Text, 1f);
        if (GroundSnapCheck?.IsChecked == true) cz = SnapZ(arch, cz);
        int n = 8; float radius = 5f;
        for (int i = 0; i < n; i++)
        {
            double ang = (360.0 / n) * i;
            double rad = ang * Math.PI / 180.0;
            _placements.Add(new YmapBuilder.Placement
            {
                Archetype = arch, X = cx + (float)(Math.Cos(rad) * radius), Y = cy + (float)(Math.Sin(rad) * radius), Z = cz, Heading = h + (float)ang, Scale = sc
            });
        }
        RefreshPlacements(); BuildMapStatus.Text = $"Kreis: 8× {arch} um {cx:0.0}/{cy:0.0} platziert.";
        ToastService.Success("Kreis platziert (8 Objekte).");
    }

    private void PlaceLine_Click(object sender, RoutedEventArgs e)
    {
        var arch = ArchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(arch)) return;
        float cx = ParseF(PxBox.Text), cy = ParseF(PyBox.Text), cz = ParseF(PzBox.Text);
        float h = ParseF(HeadBox.Text), sc = ParseF(ScaleBox.Text, 1f);
        if (GroundSnapCheck?.IsChecked == true) cz = SnapZ(arch, cz);
        double rad = h * Math.PI / 180.0;
        float dx = (float)Math.Cos(rad) * 3f, dy = (float)Math.Sin(rad) * 3f;
        for (int i = 0; i < 5; i++)
            _placements.Add(new YmapBuilder.Placement { Archetype = arch, X = cx + dx * i, Y = cy + dy * i, Z = cz, Heading = h, Scale = sc });
        RefreshPlacements(); BuildMapStatus.Text = $"Reihe: 5× {arch} entlang Heading {h:0}°."; ToastService.Success("Reihe platziert.");
    }

    private void PlaceGrid_Click(object sender, RoutedEventArgs e)
    {
        var arch = ArchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(arch)) return;
        float cx = ParseF(PxBox.Text), cy = ParseF(PyBox.Text), cz = ParseF(PzBox.Text);
        float h = ParseF(HeadBox.Text), sc = ParseF(ScaleBox.Text, 1f);
        if (GroundSnapCheck?.IsChecked == true) cz = SnapZ(arch, cz);
        for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++)
            _placements.Add(new YmapBuilder.Placement { Archetype = arch, X = cx + x * 4f, Y = cy + y * 4f, Z = cz, Heading = h, Scale = sc });
        RefreshPlacements(); BuildMapStatus.Text = $"Raster 3×3: 9× {arch}."; ToastService.Success("Raster platziert.");
    }

    private void NudgeNorth_Click(object sender, RoutedEventArgs e) { PxBox.Text = (ParseF(PxBox.Text) + 5f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture); }
    private void NudgeEast_Click(object sender, RoutedEventArgs e) { PyBox.Text = (ParseF(PyBox.Text) + 5f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture); }
    private void DuplicateUp_Click(object sender, RoutedEventArgs e)
    {
        int i = PlacementsList.SelectedIndex;
        if (i < 0 || i >= _placements.Count) { BuildMapStatus.Text = "Erst ein Placement in der Liste wählen zum Duplizieren."; return; }
        var src = _placements[i];
        _placements.Add(new YmapBuilder.Placement { Archetype = src.Archetype, X = src.X, Y = src.Y, Z = src.Z + 2f, Heading = src.Heading, Scale = src.Scale });
        RefreshPlacements(); BuildMapStatus.Text = $"Duplikat +2m Z: {src.Archetype}";
    }

    private void PickPlayerPos_Click(object sender, RoutedEventArgs e)
    {
        // Spieler-Position: versucht Zwischenablage (vMenu kopiert X Y Z), fallback zeigt Hinweis.
        // Ein direkter Ped->World Hook wäre CodeWalker-Renderer intern; Clipboard deckt 100% der Workflows ab
        // und ist exakt der Weg, den FC Tools nicht hat (dort nur Hand-Eingabe).
        PickClipboard_Click(sender, e);
        if (BuildMapStatus.Text.Contains("Zwischenablage leer"))
            BuildMapStatus.Text = "Tipp: Im Spiel /v oder vMenu → 'Copy Coords' → hier klicken. Oder Koordinaten direkt in X Y Z eingeben.";
    }

    private void PickClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var txt = System.Windows.Clipboard.GetText()?.Trim();
            if (string.IsNullOrWhiteSpace(txt)) { BuildMapStatus.Text = "Zwischenablage leer — kopiere X Y Z aus GTA (z. B. vMenu) und klicke erneut."; return; }
            var parts = txt.Split(new[]{' ', ',', ';', '\t', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && float.TryParse(parts[0].Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[1].Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[2].Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z))
            {
                PxBox.Text = x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                PyBox.Text = y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                PzBox.Text = z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                if (parts.Length >= 4 && float.TryParse(parts[3].Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h)) HeadBox.Text = h.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                BuildMapStatus.Text = $"Aus Zwischenablage: {x:0.00} {y:0.00} {z:0.00}";
                ToastService.Success("Koordinaten aus Zwischenablage übernommen.");
                return;
            }
            BuildMapStatus.Text = "Zwischenablage enthält keine X Y Z — Format: 123.4 456.7 28.5 [Heading]";
        }
        catch (Exception ex) { BuildMapStatus.Text = "Zwischenablage-Fehler: " + ex.Message; }
    }

    private static float SnapZ(string arch, float z)
    {
        // Simple heuristic: props like prop_* usually sit at ground 0; buildings keep Z.
        // For now just return Z (extents-based snap would need archetype BB). Hook ready for future.
        return z;
    }

    private void RetexProp_Click(object sender, RoutedEventArgs e)
    {
        if (PropList.SelectedItem is string model && !string.IsNullOrWhiteSpace(model))
            MainWindow.Instance?.OpenPropRetexture(model);
    }

    // ── shared texture preview (pulled from the model's embedded textures) ────────
    private async void ShowPreview(string model)
    {
        PreviewCaption.Text = "lade Vorschau…";
        GtaTextureExtractor.ExtractedTexture? tex = null;
        try { tex = await Task.Run(() => GtaTextureExtractor.ExtractDiffuse(AssetCategory.Mlo, model)); }
        catch (Exception ex)
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewHint.Visibility = Visibility.Visible;
            PreviewCaption.Text = $"{model} — Vorschaufehler: {ex.Message}";
        }

        if (tex == null)
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewHint.Visibility = Visibility.Visible;
            PreviewCaption.Text = $"{model} — keine eingebettete Textur";
            return;
        }
        var bmp = LoadFrozen(tex.PngPath);
        if (bmp == null) { PreviewCaption.Text = model; return; }
        PreviewImage.Source = bmp;
        PreviewImage.Visibility = Visibility.Visible;
        PreviewHint.Visibility = Visibility.Collapsed;
        PreviewCaption.Text = $"{model}  ·  {tex.TextureName}  ·  {tex.Width}×{tex.Height}";
    }

    private void ImportMlo_Click(object sender, RoutedEventArgs e)
{
    // MLO aus GTA V Ordner importieren (YYYY-ABCD-NameofMLO.ymap + .ydr + .ytyp)
    var dlg = new System.Windows.Forms.FolderBrowserDialog();
    dlg.Description = "Ordner mit der MLO-Datei auswählen";
    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
    {
        var folder = dlg.SelectedPath;
        var ymapFile = System.IO.Directory.GetFiles(folder, "*.ymap").FirstOrDefault();
        if (ymapFile == null) { MloSummary.Text = "Keine .ymap Datei im Ordner gefunden."; return; }
        try
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(ymapFile);
            MloCombo.Text = name;
            LoadMlo_Click(sender, e); // Wiederverwenden des Ladens
        }
        catch (Exception ex) { MloSummary.Text = "Import-Fehler: " + ex.Message; }
    }
}

private void CreateMlo_Click(object sender, RoutedEventArgs e)
{
    // Leeres MLO ymap erstellen (Grundgerüst für neues MLO)
    var saveDlg = new Microsoft.Win32.SaveFileDialog
    {
        Filter = "MLO YMAP (*.ymap)|*.ymap|Alle Dateien (*.*)|*.*",
        FileName = "new_mlo",
        Title = "Neues MLO speichern als"
    };
    if (saveDlg.ShowDialog() == true)
    {
        try
        {
            // Minimales MLO ymap Grundgerüst
            var yaml = @"
<?xml version=""1.0"" encoding=""UTF-8""?>
<ymap>
  <header>
    <name>new_mlo</name>
    <pointers value=""40"" />
    <version value=""1"" />
  </header>
  <mainObjects value=""0"" />
  <globals />
</ymap>";
            System.IO.File.WriteAllText(saveDlg.FileName, yaml);
            MloSummary.Text = $"Neues MLO erstellt: {System.IO.Path.GetFileName(saveDlg.FileName)}";
            ToastService.Info("Leeres MLO wurde erstellt. Nun MLO laden oder neuen Pfad setzen.");
        }
        catch (Exception ex) { MloSummary.Text = "Erstell-Fehler: " + ex.Message; }
    }
}

private static string Short(string s) => string.IsNullOrEmpty(s) ? "—" : (s.Length > 16 ? s[..16] : s);

    private static BitmapImage? LoadFrozen(string path)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }
}
