using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GustavosClothes.App.Helpers;
using GustavosAssetEditor.Studios.TextureEditor;
using GustavosAssetEditor.Studios.ResourceKit;
using Geometry = System.Windows.Media.Geometry;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Shared "pull a texture from the GTA files → edit it in the pro editor → build a FiveM resource" page,
/// used by the weapon-skin and vehicle/boat/aircraft-livery categories (and MLO/prop retexture). The base
/// texture is extracted from the selected model (<see cref="GtaTextureExtractor"/>) and edited in the
/// reusable <see cref="Controls.ProEditorControl"/> (layers, brush/shapes/text, adjustments, undo/redo).
/// </summary>
public partial class SkinEditorPage : Page, IRefreshablePage
{
    /// <summary>Model the archive wants pre-selected when the editor opens. Consumed on load.</summary>
    public static string? PendingModel;

    private readonly AssetCategory _category;
    private readonly ResourceKind _kind;
    private readonly bool _vehicleFamily;
    private string _baseTexName = "skin";
    private bool _building;

    public SkinEditorPage(AssetCategory category, ResourceKind kind, string iconKey,
                          string title, string subtitle, string pickLabel, string resDefault)
    {
        InitializeComponent();
        _category = category;
        _kind = kind;
        _vehicleFamily = category is AssetCategory.Vehicle or AssetCategory.Aircraft or AssetCategory.Boat;

        HeaderIcon.Data = Application.Current.TryFindResource(iconKey) as Geometry;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        PickLabel.Text = pickLabel;
        ResNameBox.Text = resDefault;
        AutoMetaPanel.Visibility = _vehicleFamily ? Visibility.Visible : Visibility.Collapsed;

        Loaded += OnLoaded;
    }

    public void OnShown() => _ = RefreshModelCatalogAsync();
    private async void OnLoaded(object sender, RoutedEventArgs e) => await RefreshModelCatalogAsync();

    private async Task RefreshModelCatalogAsync()
    {
        try
        {
            if (!AssetCatalog.IsBuilt && GameCacheService.Cache != null)
                await Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));

            IReadOnlyList<string> names = AssetCatalog.ModelNames(_category);
            if (_category == AssetCategory.Mlo && PropCatalog.IsBuilt)
                names = names.Concat(PropCatalog.Names()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ModelCombo.ItemsSource = names;
            CatalogCount.Text = names.Count > 0
                ? $"{names.Count} Modelle im Katalog"
                : "Katalog leer — bitte GTA V laden (Archiv), dann erneut öffnen.";

            if (!string.IsNullOrWhiteSpace(PendingModel)) { ModelCombo.Text = PendingModel; PendingModel = null; }
            else if (string.IsNullOrWhiteSpace(ModelCombo.Text) && names.Count > 0) ModelCombo.Text = names[0];
        }
        catch (Exception ex) { CatalogCount.Text = "Katalog konnte nicht geladen werden."; Status(ex.Message); }
    }

    private void BackToStudio_Click(object sender, RoutedEventArgs e)
    {
        var route = _category switch
        {
            AssetCategory.Vehicle  => "cat_vehicles",
            AssetCategory.Aircraft => "cat_air",
            AssetCategory.Boat     => "cat_boats",
            AssetCategory.Weapon   => "cat_weapons",
            _                      => "cat_vehicles",
        };
        MainWindow.Instance?.GoTo(route);
    }

    // ── load base texture from the GTA files ────────────────────────────────────
    private async void LoadFromGta_Click(object sender, RoutedEventArgs e)
    {
        var model = ModelCombo.Text?.Trim();
        if (string.IsNullOrWhiteSpace(model)) { Status("Bitte ein Modell wählen."); return; }
        if (GameCacheService.Cache == null) { Status("GTA V nicht geladen — bitte im Archiv laden."); return; }

        LoadTextureBtn.IsEnabled = false;
        Status("Extrahiere Texturen aus dem GTA-Modell…");
        IReadOnlyList<GtaTextureExtractor.ExtractedTexture> texs = Array.Empty<GtaTextureExtractor.ExtractedTexture>();
        try { texs = await Task.Run(() => GtaTextureExtractor.ListTextures(_category, model)); }
        catch (Exception ex) { Status("Fehler: " + ex.Message); LoadTextureBtn.IsEnabled = true; return; }

        if (texs.Count == 0)
        {
            Status($"Keine Textur in '{model}' gefunden. Anderes Modell versuchen.");
            TextureList.ItemsSource = null; LoadTextureBtn.IsEnabled = true; return;
        }

        TextureList.ItemsSource = texs;
        TextureList.DisplayMemberPath = nameof(GtaTextureExtractor.ExtractedTexture.TextureName);
        var diffuse = GtaTextureExtractor.ExtractDiffuse(_category, model) ?? texs[0];
        TextureList.SelectedItem = texs.FirstOrDefault(t => t.TextureName == diffuse.TextureName) ?? texs[0];
        if (_vehicleFamily && string.IsNullOrWhiteSpace(LiveryModel.Text)) LiveryModel.Text = model;
        LoadTextureBtn.IsEnabled = true;
    }

    private void TextureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TextureList.SelectedItem is GtaTextureExtractor.ExtractedTexture t) LoadBase(t);
    }

    private void LoadBase(GtaTextureExtractor.ExtractedTexture t)
    {
        try
        {
            _baseTexName = t.TextureName;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(t.PngPath);
            bmp.EndInit();
            bmp.Freeze();
            Editor.LoadBaseImage(bmp);
            Status($"Basis '{t.TextureName}' geladen — {bmp.PixelWidth}×{bmp.PixelHeight}. Jetzt im Editor bearbeiten.");
        }
        catch (Exception ex) { Status("Fehler beim Laden: " + ex.Message); }
    }

    // ── build the FiveM resource ──────────────────────────────────────────────────
    private void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_building) return;
        if (!Editor.HasContent) { Status("Zuerst eine Textur aus GTA laden."); return; }
        _building = true; BuildBtn.IsEnabled = false;
        string resName = string.IsNullOrWhiteSpace(ResNameBox.Text) ? "gae_skin" : ResNameBox.Text.Trim();
        var outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "GustavosAssetEditor");
        var tmpYtd = Path.Combine(Path.GetTempPath(), $"gae_{Guid.NewGuid():N}_{_baseTexName}.ytd");
        var metaFiles = new List<string>();
        try
        {
            using (var flat = Editor.FlattenToMagick())
                if (!TextureEditorBuildBridge.ExportImageToYtd(flat, tmpYtd, _baseTexName))
                { Status("Export fehlgeschlagen (.ytd)."); return; }

            if (_vehicleFamily && AutoMeta.IsChecked == true)
            {
                var model = string.IsNullOrWhiteSpace(LiveryModel.Text) ? "vehicle" : LiveryModel.Text.Trim();
                int liveries = int.TryParse(LiveryCount.Text, out var lc) ? Math.Clamp(lc, 1, 64) : 1;
                int kitId = int.TryParse(KitId.Text, out var ki) ? ki : 900;
                var metaDir = Path.Combine(Path.GetTempPath(), "gae_meta_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(metaDir);
                var carcols = Path.Combine(metaDir, "carcols.meta");
                var carvars = Path.Combine(metaDir, "carvariations.meta");
                File.WriteAllText(carcols, MetaGenerator.Carcols(model, kitId, liveries));
                File.WriteAllText(carvars, MetaGenerator.Carvariations(model, kitId, liveries));
                metaFiles.Add(carcols); metaFiles.Add(carvars);
            }

            Directory.CreateDirectory(outDir);
            var res = StreamResourceBuilder.Build(outDir, resName, _kind, new[] { tmpYtd }, metaFiles);
            Status($"Resource gebaut: {Path.GetFileName(res.ResourcePath)} - Textur '{_baseTexName}' - server.cfg: {res.EnsureLine}");
            ToastService.Success("Resource gebaut.");
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{res.ResourcePath}\"") { UseShellExecute = true }); } catch { }
        }
        catch (Exception ex) { Status("Fehler: " + ex.Message); }
        finally { try { File.Delete(tmpYtd); } catch { } _building = false; BuildBtn.IsEnabled = true; }
    }

    private void Status(string msg) => StatusText.Text = msg;
}
