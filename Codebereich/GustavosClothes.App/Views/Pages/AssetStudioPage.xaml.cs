using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GustavosClothes.App.Helpers;
using Geometry = System.Windows.Media.Geometry;

namespace GustavosClothes.App.Views.Pages;

/// <summary>One model card in the studio archive. <see cref="Thumb"/> fills in lazily.</summary>
public sealed class ModelCard : INotifyPropertyChanged
{
    public string Model { get; init; } = "";
    public string Display { get; init; } = "";
    public string IconKey { get; init; } = "IcArchive";
    public Geometry? IconGeometry => Application.Current.TryFindResource(IconKey) as Geometry;

    private ImageSource? _thumb;
    public ImageSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// The shared "studio" screen for every model-based category (weapons, vehicles, boats, aircraft,
/// MLO props): a live 3D viewport on the left and an image archive on the right — exactly the
/// clothing workflow. Clicking a card shows that model in 3D; right-click (or the buttons) opens it
/// in the texture editor or the 3D model editor. The 3D window is the ONE shared CodeWalker
/// renderer, pinned over <c>PreviewHost</c> via <see cref="RenderOverlay"/>.
/// </summary>
public partial class AssetStudioPage : Page, IRefreshablePage
{
    private readonly AssetCategory _category;
    private readonly string _editRoute;
    private readonly string _iconKey;
    private List<ModelCard> _all = new();
    private DispatcherTimer? _syncTimer;
    private DispatcherTimer? _searchDebounce;
    private CancellationTokenSource? _thumbCts;
    private string? _selectedModel;
    private bool _catalogLoaded;

    public AssetStudioPage(AssetCategory category, string editRoute, string iconKey,
                           string title, string subtitle, string panelTitle)
    {
        InitializeComponent();
        _category = category;
        _editRoute = editRoute;
        _iconKey = iconKey;

        HeaderIcon.Data = Application.Current.TryFindResource(iconKey) as Geometry;
        PanelIcon.Data = HeaderIcon.Data;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        PanelTitle.Text = panelTitle;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnShown() { if (!_catalogLoaded) _ = LoadCatalogAsync(); }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RenderOverlay.Claim(this);          // this page now drives the shared 3D window
        StartSyncLoop();
        EnsureRenderer();
        if (!_catalogLoaded) await LoadCatalogAsync();
        // Returning from the editor: re-show the model that was being worked on.
        if (_selectedModel != null) ShowModel(_selectedModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _syncTimer?.Stop();
        _thumbCts?.Cancel();
        RenderOverlay.Release(this);
        try
        {
            var form = PreviewPage.GcSharedForm;
            if (form is { IsDisposed: false })
                form.BeginInvoke(new Action(() => { try { form.GcClearModel(); form.Hide(); } catch { } }));
        }
        catch { }
    }

    // ── 3D plumbing ─────────────────────────────────────────────────────────────
    private void StartSyncLoop()
    {
        _syncTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _syncTimer.Tick -= Sync_Tick;
        _syncTimer.Tick += Sync_Tick;
        _syncTimer.Start();
    }

    private void Sync_Tick(object? sender, EventArgs e)
    {
        if (!RenderOverlay.OwnedBy(this)) return;
        RenderOverlay.Sync(PreviewPage.GcSharedForm, PreviewHost, Window.GetWindow(this));
    }

    /// <summary>Bring the shared renderer up (once). Shows guidance while the game cache is loading.</summary>
    private bool EnsureRenderer()
    {
        var form = PreviewPage.EnsureSharedForm();
        if (form == null)
        {
            PlaceholderText.Text = GameCacheService.IsReady
                ? "3D-Renderer konnte nicht gestartet werden. Prüfe die GTA-V-Installation in den Einstellungen."
                : "GTA-V-Dateien werden noch geladen — die 3D-Vorschau startet automatisch, sobald sie bereit sind.";
            return false;
        }
        return true;
    }

    private void RenderRegion_Changed(object sender, SizeChangedEventArgs e) => Sync_Tick(null, EventArgs.Empty);

    /// <summary>Load + display a model in the shared 3D viewport.</summary>
    private void ShowModel(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return;
        _selectedModel = model;
        SelectedName.Text = model;
        EditBtn.IsEnabled = ModelEditBtn.IsEnabled = true;

        if (!EnsureRenderer()) { StatusText.Text = "3D-Renderer noch nicht bereit."; return; }
        var form = PreviewPage.GcSharedForm!;
        var cache = GameCacheService.Cache;
        if (cache == null) { StatusText.Text = "GTA-Cache noch nicht bereit."; return; }
        StatusText.Text = "Lade Modell …";
        _ = LoadAndShowAsync(model, form, cache);
    }

    // Load the model's drawable SYNCHRONOUSLY off the UI thread — .ydr (weapons/props) OR .yft
    // (vehicles), via the proven RpfMan.GetFile path — then show it. NOT the async GetYft queue,
    // which never completed for on-demand models.
    private async Task LoadAndShowAsync(string model, CodeWalker.CustomPedsForm form, CodeWalker.GameFiles.GameFileCache cache)
    {
        CodeWalker.GameFiles.DrawableBase? dr = null;
        try { dr = await Task.Run(() => GtaTextureExtractor.ResolveDrawable(cache, model)); }
        catch { }
        if (_selectedModel != model) return;   // user picked another model meanwhile

        if (dr == null)
        {
            StatusText.Text = $"Modell '{model}' nicht im Index gefunden (evtl. Add-on/DLC nötig).";
            return;
        }
        try { form.BeginInvoke(new Action(() => { try { ShowDrawable(form, dr); form.GcSetBackground(1); } catch { } })); } catch { }
        PlaceholderPanel.Visibility = Visibility.Collapsed;
        PreviewHost.Visibility = Visibility.Visible;
        StatusText.Text = "3D-Vorschau aktiv — Maus: drehen/zoomen.";
        Sync_Tick(null, EventArgs.Empty);
    }

    // Show ANY drawable (ydr weapon/prop or yft-fragment vehicle) in the shared renderer. The form
    // only exposes GcShowModel(YftFile); for a plain drawable we set its model fields via reflection —
    // read-only against the CodeWalker DLL, so no fork/rebuild is needed. Must run on the form thread.
    private static readonly System.Reflection.BindingFlags _pf =
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    private static void ShowDrawable(CodeWalker.CustomPedsForm form, CodeWalker.GameFiles.DrawableBase dr)
    {
        var t = form.GetType();
        void Set(string f, object? v) { try { t.GetField(f, _pf)?.SetValue(form, v); } catch { } }
        var txd = (dr as CodeWalker.GameFiles.Drawable)?.ShaderGroup?.TextureDictionary;
        Set("_gcModelLiveDir", null);
        Set("_gcModelLiveTex", null);
        Set("_gcLiveTexCache", null);
        Set("_gcModelTxd", txd);
        Set("_gcModelDrawable", dr);
        Set("_gcModelMode", true);
        try { t.GetMethod("MoveCameraToView", _pf)?.Invoke(form, new object[] { dr.BoundingCenter, dr.BoundingSphereRadius }); }
        catch { }
    }

    // ── catalog + thumbnails ────────────────────────────────────────────────────
    private async Task LoadCatalogAsync()
    {
        try
        {
            if (!AssetCatalog.IsBuilt && GameCacheService.Cache != null)
                await Task.Run(() => AssetCatalog.Build(GameCacheService.Cache));

            var entries = AssetCatalog.Get(_category);
            _all = entries.Select(e => new ModelCard
            {
                Model = e.ModelName,
                Display = string.IsNullOrWhiteSpace(e.DisplayName) ? e.ModelName : e.DisplayName,
                IconKey = _iconKey,
            }).ToList();

            if (_all.Count > 0) _catalogLoaded = true;
            ApplyFilter();

            // Honor a model pre-selected by the archive ("Im Studio öffnen").
            var pending = SkinEditorPage.PendingModel;
            if (!string.IsNullOrWhiteSpace(pending))
            {
                SkinEditorPage.PendingModel = null;
                var card = _all.FirstOrDefault(c => string.Equals(c.Model, pending, StringComparison.OrdinalIgnoreCase));
                if (card != null) { ModelList.SelectedItem = card; ModelList.ScrollIntoView(card); }
            }
        }
        catch (Exception ex)
        {
            CountText.Text = "Katalog konnte nicht geladen werden.";
            StatusText.Text = ex.Message;
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Stop();
        _searchDebounce.Tick -= SearchTick;
        _searchDebounce.Tick += SearchTick;
        _searchDebounce.Start();
    }
    private void SearchTick(object? s, EventArgs e) { _searchDebounce?.Stop(); ApplyFilter(); }

    private void ApplyFilter()
    {
        var q = SearchBox?.Text?.Trim();
        var shown = string.IsNullOrEmpty(q)
            ? _all
            : _all.Where(c => c.Model.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.Display.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ModelList.ItemsSource = shown;
        CountText.Text = _all.Count == 0
            ? "LEER — GTA V im Archiv laden"
            : $"{shown.Count} MODELLE" + (shown.Count != _all.Count ? $" (von {_all.Count})" : "");
        StartThumbnails(shown.Take(60).ToList());
    }

    // Model thumbnails are expensive (each opens a .yft/.ytd), so they load lazily, throttled,
    // cached on disk, and only for the first screenful of the CURRENT filter.
    private void StartThumbnails(List<ModelCard> items)
    {
        _thumbCts?.Cancel();
        var cts = _thumbCts = new CancellationTokenSource();
        var token = cts.Token;

        foreach (var it in items)
        {
            if (it.Thumb != null) continue;
            // Prefer the isolated 3D render (produced by the archive's "3D GENERATE"), like the clothing
            // cards; fall back to the flat diffuse-texture thumbnail.
            var p3d = ThumbnailService.Cached3D($"m3d::{_category}::{it.Model}");
            var cached = p3d ?? ThumbnailService.CachedModel(_category, it.Model);
            if (cached != null) it.Thumb = LoadFrozen(cached);
        }

        _ = Task.Run(async () =>
        {
            foreach (var item in items)
            {
                if (token.IsCancellationRequested) return;
                if (item.Thumb != null) continue;
                string? png;
                try { png = await ThumbnailService.ForModelAsync(_category, item.Model); }
                catch { continue; }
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
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(path); b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    private void Background_Changed(object sender, SelectionChangedEventArgs e)
    {
        var form = PreviewPage.GcSharedForm;
        if (form is not { IsDisposed: false } || BackgroundCombo == null) return;
        int mode = BackgroundCombo.SelectedIndex + 1;   // 1=dark, 2=studio grey, 3=deep blue, 4=white
        try { form.BeginInvoke(new Action(() => { try { form.GcSetBackground(mode); } catch { } })); } catch { }
    }

    // ── interactions ────────────────────────────────────────────────────────────
    private void Model_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelList.SelectedItem is ModelCard c) ShowModel(c.Model);
    }

    private static ModelCard? CardOf(object sender) => (sender as FrameworkElement)?.DataContext as ModelCard;

    private void CardShow_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } c) ModelList.SelectedItem = c;
    }

    private void CardEdit_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } c) return;
        ModelList.SelectedItem = c;
        OpenTextureEditor(c.Model);
    }

    private void CardModelEdit_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } c) return;
        ModelList.SelectedItem = c;
        OpenModelEditor(c.Model);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedModel != null) OpenTextureEditor(_selectedModel);
    }

    private void ModelEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedModel != null) OpenModelEditor(_selectedModel);
    }

    private void OpenTextureEditor(string model)
    {
        SkinEditorPage.PendingModel = model;
        MainWindow.Instance?.GoTo(_editRoute);
    }

    // The 3D model editor (remove/add parts) is being built on the NATIVE asset engine — it must not
    // depend on the CodeWalker renderer/serializer at runtime. Wired up once the native mesh layer lands.
    private void OpenModelEditor(string model)
        => StatusText.Text = "Modell-Editor: wird auf der nativen Engine aufgebaut (siehe Architektur-Plan).";
}
