using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GustavosClothes.App.Helpers;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

/// <summary>One archive item. <see cref="Thumb"/> is filled in lazily; clicking opens it in a studio.</summary>
public sealed class ArchiveItem : INotifyPropertyChanged
{
    public string Category { get; init; } = "";
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Raw { get; init; } = "";
    public string IconKey { get; init; } = "IcArchive";   // geometry key from Themes/Icons.xaml
    public Geometry? IconGeometry => Application.Current.TryFindResource(IconKey) as Geometry;
    public string? Model { get; init; }
    public string? ThumbSource { get; init; }
    public string FileType { get; init; } = "";
    public string Function { get; init; } = "";

    private ImageSource? _thumb;
    public ImageSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// One category of the unified archive: a viewport preview on the left, the selection list on the
/// right. Picking an asset updates the preview; "Bearbeiten" opens it in the matching studio.
/// </summary>
public partial class ArchivePage : Page, IRefreshablePage
{
    private string _category;
    private bool _suppressCategoryCombo;
    private System.Threading.CancellationTokenSource? _thumbCts;

    // The archive categories shown in the in-page dropdown (key → label), replacing the old top tabs.
    private static readonly (string key, string label)[] _catList =
    {
        ("files", "Alle Dateien"), ("clothing", "Kleidung"), ("tattoos", "Tattoo-Texturen"),
        ("vehicle", "Fahrzeuge"), ("aircraft", "Flugzeuge"), ("boat", "Boote"),
        ("weapon", "Waffen"), ("mlo", "MLOs"),
    };
    private ArchiveItem? _selected;
    private readonly DispatcherTimer _searchTimer;

    private static readonly Dictionary<string, (string title, string sub, string icon)> Meta = new()
    {
        ["clothing"] = ("KLEIDUNG",  "Alle Kleidungsteile aus den GTA-V-Dateien.", "IcClothing"),
        ["vehicle"]  = ("FAHRZEUGE", "Alle Fahrzeuge — wähle eins, um sein Camo/Livery zu gestalten.", "IcCar"),
        ["aircraft"] = ("FLUGZEUGE", "Alle Flugzeuge & Helis — Livery-Studio.", "IcPlane"),
        ["boat"]     = ("BOOTE",     "Alle Boote & Jetskis — Camo-Studio.", "IcBoat"),
        ["weapon"]   = ("WAFFEN",    "Alle Waffen — wähle eine, um ihren Skin zu gestalten.", "IcWeapon"),
        ["mlo"]      = ("MLOS",      "Interiors — Import & Retexture.", "IcMlo"),
        ["files"]    = ("ALLE DATEIEN", "Alle erkannten GTA-/FiveM-Dateien nach Funktion kategorisiert.", "IcArchive"),
        ["tattoos"]  = ("TATTOO-TEXTUREN", "Erkannte Tattoo-Dictionaries als Ausgangspunkt für das Tattoo-Studio.", "IcPen"),
    };

    public ArchivePage(string category)
    {
        InitializeComponent();
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Refresh(); };
        _category = category;
        // In-page category dropdown replaces the old top tab bar.
        _suppressCategoryCombo = true;
        foreach (var (key, label) in _catList)
            CategoryCombo.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        SelectCategoryInCombo(category);
        _suppressCategoryCombo = false;

        ApplyCategoryChrome(category);

        Loaded += async (_, _) =>
        {
            if ((!AssetCatalog.IsBuilt || (_category == "files" && !AssetCatalog.HasFileIndex))
                && GameCacheService.Cache != null)
                await System.Threading.Tasks.Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));
            Refresh();
        };
    }

    // Implement IRefreshablePage: refresh archive list when tab is shown again
    public void OnShown()
    {
        Refresh();
    }

    private void SelectCategoryInCombo(string category)
    {
        foreach (ComboBoxItem it in CategoryCombo.Items)
            if ((string?)it.Tag == category) { CategoryCombo.SelectedItem = it; return; }
        if (CategoryCombo.Items.Count > 0) CategoryCombo.SelectedIndex = 0;
    }

    private void ApplyCategoryChrome(string category)
    {
        var (title, _, _) = Meta.TryGetValue(category, out var m) ? m : (category, "", "IcArchive");
        CatTitle.Text = title;
        // 3D GENERATE stays fixed in the header next to GTA V LADEN; enabled only where 3D makes sense.
        bool can3d = category == "clothing" || _categoryToAsset.ContainsKey(category);
        Gen3DAllBtn.Visibility = Visibility.Visible;
        Gen3DAllBtn.IsEnabled = can3d;
        Gen3DAllBtn.Opacity = can3d ? 1.0 : 0.4;
    }

    private async void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCategoryCombo) return;
        if (CategoryCombo.SelectedItem is not ComboBoxItem it || it.Tag is not string key || key == _category) return;
        _category = key;
        _selected = null;
        ApplyCategoryChrome(key);
        _suppressCategoryCombo = true;
        if (SearchBox != null) SearchBox.Text = "";
        _suppressCategoryCombo = false;
        if ((!AssetCatalog.IsBuilt || (key == "files" && !AssetCatalog.HasFileIndex)) && GameCacheService.Cache != null)
            await System.Threading.Tasks.Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));
        Refresh();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void LoadGta_Click(object sender, RoutedEventArgs e)
    {
        LoadBtn.IsEnabled = false;
        try
        {
            if (GameCacheService.Cache == null)
            {
                CountLabel.Text = "Fehler: GTA-V-Cache nicht vorbereitet. Gehe zu Einstellungen.";
                return;
            }
            var progress = new Progress<string>(msg => Dispatcher.Invoke(() => CountLabel.Text = msg));
            var result = await GtaImport.LoadEverythingAsync(progress);
            if (!result.CacheReady)
            {
                CountLabel.Text = "GTA-V-Ordner nicht gesetzt — Einstellungen öffnen.";
                return;
            }
            if ((_category is "files" or "tattoos") && GameCacheService.Cache != null)
                await Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));
            Refresh();
        }
        catch (Exception ex)
        {
            CountLabel.Text = $"Fehler beim Laden: {ex.Message}";
            ToastService.Error($"GTA Import fehlgeschlagen: {ex.Message}");
        }
        finally
        {
            LoadBtn.IsEnabled = true;
        }
    }

    private bool _gen3DRunning, _gen3DCancel;

    // Prepare 3D previews for ALL clothing (both sexes, every category) in one go, so 100% of the archive
    // is ready — not just whatever category happens to be filtered. Loads the matching ped per sex.
    private async void Gen3DAll_Click(object sender, RoutedEventArgs e)
    {
        if (_gen3DRunning) { _gen3DCancel = true; Gen3DProgress.Text = "Wird abgebrochen …"; return; }
        if (GameCacheService.Cache == null)
        {
            Gen3DProgress.Visibility = Visibility.Visible;
            Gen3DProgress.Text = "GTA-V-Cache nicht bereit — erst GTA V laden.";
            return;
        }

        _gen3DRunning = true; _gen3DCancel = false;
        Gen3DProgress.Visibility = Visibility.Visible;
        Gen3DProgress.Text = "3D-Ansicht wird vorbereitet …";
        int done = 0, made = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (_category == "clothing")
        {
            var bySex = new[]
            {
                (sex: ClothSex.Male,   label: "Männer", items: ArchiveService.GetDrawables(ClothSex.Male).Where(d => d.Textures.Count > 0).ToList()),
                (sex: ClothSex.Female, label: "Frauen", items: ArchiveService.GetDrawables(ClothSex.Female).Where(d => d.Textures.Count > 0).ToList()),
            };
            int total = bySex.Sum(b => b.items.Count);
            foreach (var grp in bySex)
            {
                if (_gen3DCancel || grp.items.Count == 0) continue;
                Gen3DProgress.Text = $"Lade {grp.label}-Ped …";
                if (!await PreviewPage.EnsurePedForSexAsync(grp.sex))
                { Gen3DProgress.Text = $"{grp.label}-Ped konnte nicht geladen werden (GTA V geladen?)."; continue; }

                foreach (var cd in grp.items)
                {
                    if (_gen3DCancel) break;
                    done++;
                    if (done % 3 == 0 || done == total) Gen3DProgress.Text = $"3D-Vorschau {done}/{total} — {made} erzeugt …";
                    try { if (await PreviewPage.GenerateThumbAsync(cd) != null) made++; } catch { }
                }
            }
        }
        else if (_categoryToAsset.TryGetValue(_category, out var ac))
        {
            var models = AssetCatalog.Get(ac).Select(e => e.ModelName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            int total = models.Count;
            foreach (var name in models)
            {
                if (_gen3DCancel) break;
                done++;
                if (done % 3 == 0 || done == total) Gen3DProgress.Text = $"3D-Vorschau {done}/{total} — {made} erzeugt …";
                try { if (await PreviewPage.GenerateModelThumbAsync(ac, name) != null) made++; } catch { }
            }
        }

        sw.Stop();
        Gen3DProgress.Text = _gen3DCancel
            ? $"Abgebrochen ({made} erzeugt)."
            : $"Fertig: {made} 3D-Vorschauen in {sw.Elapsed.TotalMinutes:F1} min.";
        _gen3DRunning = false;
        StartThumbnails((SelectionList.ItemsSource as IEnumerable<ArchiveItem>)?.Take(200).ToList() ?? new());
    }

    // Archive category string → renderer asset category (for the 3D model thumbnail batch).
    private static readonly Dictionary<string, AssetCategory> _categoryToAsset = new()
    {
        ["vehicle"]  = AssetCategory.Vehicle,
        ["aircraft"] = AssetCategory.Aircraft,
        ["boat"]     = AssetCategory.Boat,
        ["weapon"]   = AssetCategory.Weapon,
        ["mlo"]      = AssetCategory.Mlo,
    };

    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        _selected = SelectionList.SelectedItem as ArchiveItem;
        UpdatePreview();
    }

    private void Selection_DoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();
    private void Edit_Click(object sender, RoutedEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (_selected != null)
            MainWindow.Instance?.OpenAssetInStudio(_selected.Category, _selected.Model);
    }

    private void UpdatePreview()
    {
        var it = _selected;
        PreviewEmptyHint.Visibility = it == null ? Visibility.Visible : Visibility.Collapsed;
        EditBtn.IsEnabled = it != null && it.Category is not ("files" or "tattoos");

        if (it == null)
        {
            PreviewIcon.Visibility = Visibility.Collapsed;
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewName.Text = "—";
            PreviewSub.Text = "";
            return;
        }

        PreviewName.Text = it.Name;
        PreviewSub.Text = it.Category is "files" or "tattoos"
            ? $"{it.FileType}   ·   {it.Function}   ·   Archivübersicht"
            : string.IsNullOrEmpty(it.Raw) ? it.Subtitle : $"model: {it.Raw}   ·   {it.Subtitle}";

        // A cached 3D render (already loaded into Thumb, or resolvable for a model) wins over the icon.
        if (it.Thumb == null && _categoryToAsset.TryGetValue(it.Category, out var ac) && !string.IsNullOrEmpty(it.Model))
        {
            var p3d = ThumbnailService.Cached3D($"m3d::{ac}::{it.Model}");
            if (p3d != null) it.Thumb = LoadFrozen(p3d);
        }

        if (it.Thumb != null)
        {
            PreviewIcon.Visibility = Visibility.Collapsed;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewImage.Source = it.Thumb;
        }
        else if (it.Category == "clothing" && !string.IsNullOrEmpty(it.ThumbSource))
        {
            PreviewIcon.Visibility = Visibility.Collapsed;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewImage.Source = null; LoadPreviewThumb(it);
        }
        else
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewIcon.Data = it.IconGeometry;
            PreviewIcon.Visibility = Visibility.Visible;
        }
    }

    private async void LoadPreviewThumb(ArchiveItem it)
    {
        try
        {
            var png = await ThumbnailService.ForTextureAsync(it.ThumbSource);
            if (png == null || !ReferenceEquals(_selected, it)) return;
            var bmp = LoadFrozen(png);
            if (bmp == null) return;
            it.Thumb = bmp;
            PreviewImage.Source = bmp;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_selected, it))
                PreviewSub.Text = $"Vorschau nicht verfügbar: {ex.Message}";
        }
    }

    private void Refresh()
    {
        var selectedRaw = _selected?.Raw;
        var all = BuildItems(_category);
        var q = SearchBox?.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(q)
            ? all
            : all.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || i.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || i.Raw.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || i.FileType.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || i.Function.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var shown = filtered;
        SelectionList.ItemsSource = shown;

        CountLabel.Text = all.Count == 0
            ? "LEER — GTA V LADEN (erster Scan ~1–2 MIN)"
            : $"{filtered.Count} EINTRÄGE";

        if (!string.IsNullOrEmpty(selectedRaw))
            SelectionList.SelectedItem = shown.FirstOrDefault(item =>
                string.Equals(item.Raw, selectedRaw, StringComparison.OrdinalIgnoreCase));
        else
            SelectionList.SelectedIndex = -1;

        _selected = SelectionList.SelectedItem as ArchiveItem;
        UpdatePreview();

        StartThumbnails(shown.Take(100).ToList());
    }

    private static List<ArchiveItem> BuildItems(string cat)
    {
        var list = new List<ArchiveItem>();

        if (cat == "clothing")
        {
            foreach (var sex in new[] { ClothSex.Male, ClothSex.Female })
                foreach (var d in ArchiveService.GetDrawables(sex))
                    list.Add(new ArchiveItem
                    {
                        Category = "clothing",
                        Name = $"{d.Type} {d.Index:000}",
                        Subtitle = d.Sex == ClothSex.Male ? "Männer" : "Frauen",
                        Raw = d.Name,
                        IconKey = "IcClothing",
                        Model = d.FilePath,
                        ThumbSource = d.Textures.FirstOrDefault()?.FilePath,
                    });
            return list;
        }

        if (cat == "mlo")
        {
            foreach (var e in AssetCatalog.Get(AssetCategory.Mlo))
                list.Add(new ArchiveItem
                {
                    Category = "mlo", Name = e.DisplayName, Subtitle = "Interior",
                    Raw = e.ModelName, IconKey = "IcMlo", Model = e.ModelName,
                });
            return list;
        }

        if (cat is "files" or "tattoos")
        {
            var files = cat == "tattoos"
                ? AssetCatalog.GetFiles("Tattoo Studio / Texturen")
                : AssetCatalog.GetFiles();
            foreach (var file in files)
                list.Add(new ArchiveItem
                {
                    Category = cat,
                    Name = Path.GetFileName(file.Name),
                    Subtitle = $"{file.Function}  ·  .{file.Extension.ToLowerInvariant()}",
                    Raw = file.Name,
                    IconKey = "IcArchive",
                    FileType = file.Extension,
                    Function = file.Function
                });
            return list;
        }

        var (ac, icon) = cat switch
        {
            "vehicle"  => (AssetCategory.Vehicle,  "IcCar"),
            "aircraft" => (AssetCategory.Aircraft, "IcPlane"),
            "boat"     => (AssetCategory.Boat,     "IcBoat"),
            "weapon"   => (AssetCategory.Weapon,   "IcWeapon"),
            _          => (AssetCategory.Vehicle,  "IcArchive"),
        };
        foreach (var e in AssetCatalog.Get(ac))
            list.Add(new ArchiveItem
            {
                Category = cat,
                Name = e.DisplayName,
                Subtitle = string.IsNullOrEmpty(e.Make) ? e.ModelName : $"{e.ModelName} · {e.Make}",
                Raw = e.ModelName,
                IconKey = icon,
                Model = e.ModelName,
            });
        return list;
    }

    private void StartThumbnails(List<ArchiveItem> items)
    {
        _thumbCts?.Cancel();
        var cts = _thumbCts = new System.Threading.CancellationTokenSource();
        var token = cts.Token;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            foreach (var item in items)
            {
                if (token.IsCancellationRequested) return;
                if (item.Thumb != null) continue;

                // Prefer a cached isolated 3D render (clothing keyed by its ytd path; models by name).
                string? key3d = item.Category == "clothing"
                    ? item.ThumbSource
                    : (_categoryToAsset.TryGetValue(item.Category, out var ac) && !string.IsNullOrEmpty(item.Model))
                        ? $"m3d::{ac}::{item.Model}" : null;

                string? png = key3d != null ? ThumbnailService.Cached3D(key3d) : null;
                if (png == null && item.Category == "clothing" && !string.IsNullOrEmpty(item.ThumbSource))
                {
                    try { png = await ThumbnailService.ForTextureAsync(item.ThumbSource); } catch { }
                }
                if (png == null || token.IsCancellationRequested) continue;

                var bmp = await Dispatcher.InvokeAsync(() => LoadFrozen(png));
                if (bmp != null) item.Thumb = bmp;
            }
        }, token);
    }

    private static BitmapImage? LoadFrozen(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
