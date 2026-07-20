using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GustavosAssetEditor.Studios.TextureEditor;
using GustavosAssetEditor.Studios.ResourceKit;
using ImageMagick;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Texture Editor UI — wires the <see cref="LayerCanvas"/> compositor to a page: pick a base colour,
/// add decal/logo/patch layers, adjust transform/opacity/blend/effects per layer with a live preview,
/// and export the flattened result as a GTA .ytd. Numeric controls (no canvas dragging yet) keep it
/// fully deterministic. The compositing engine lives in GustavosAssetEditor.Studios.TextureEditor.
/// </summary>
public partial class TextureEditorPage : Page
{
    private const int CanvasSize = 1024;
    private LayerCanvas? _canvas;
    private Layer? _selected;
    private bool _suppress;

    public TextureEditorPage()
    {
        InitializeComponent();
        foreach (var b in Enum.GetNames<BlendMode>()) BlendCombo.Items.Add(b);
        BlendCombo.SelectedItem = nameof(BlendMode.Normal);
        NewCanvas();
        Unloaded += (_, _) => { _canvas?.Dispose(); _canvas = null; };
    }

    private void NewCanvas()
    {
        _canvas?.Dispose();
        _canvas = new LayerCanvas(CanvasSize, CanvasSize, SelectedGarment());
        _selected = null;
        SyncSliderRanges();
        RefreshLayers();
        SelectLayer(null);
        RebuildPreview();
    }

    // Load an existing garment diffuse as the (locked) bottom layer, sizing the canvas to it — the real
    // "put my logo on this texture" workflow. Aspect is preserved; the base fills the canvas.
    private void LoadBase_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            Title = "Basis-Textur (Garment-Diffuse) wählen",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            int w, h;
            using (var probe = new MagickImage(dlg.FileName)) { w = (int)probe.Width; h = (int)probe.Height; }
            double s = Math.Min(1.0, 2048.0 / Math.Max(w, h));   // cap the working canvas
            int cw = Math.Max(1, (int)Math.Round(w * s)), ch = Math.Max(1, (int)Math.Round(h * s));

            _canvas?.Dispose();
            _canvas = new LayerCanvas(cw, ch, null);   // transparent under the base
            var baseLayer = Layer.FromFile(dlg.FileName);
            baseLayer.Name = "Basis";
            baseLayer.Locked = true;
            baseLayer.Scale = (double)cw / baseLayer.Image.Width;
            baseLayer.X = 0; baseLayer.Y = 0;
            _canvas.Add(baseLayer);

            _selected = null;
            SyncSliderRanges();
            RefreshLayers();
            SelectLayer(null);
            RebuildPreview();
            StatusText.Text = $"Basis geladen — {cw}×{ch}. Jetzt Decals hinzufügen.";
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
    }

    private void SyncSliderRanges()
    {
        if (_canvas == null) return;
        PosXSlider.Maximum = _canvas.Width;
        PosYSlider.Maximum = _canvas.Height;
    }

    // ── base ──────────────────────────────────────────────────────────────────
    private void Garment_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_canvas == null) return;
        _canvas.Background = SelectedGarment();
        RebuildPreview();
    }

    private MagickColor SelectedGarment() => GarmentCombo?.SelectedIndex switch
    {
        1 => new MagickColor(235, 235, 238),  // Weiß
        2 => new MagickColor(28, 32, 44),     // Navy
        3 => new MagickColor(90, 92, 100),    // Grau
        4 => new MagickColor(120, 30, 34),    // Rot
        _ => new MagickColor(18, 18, 22),     // Schwarz
    };

    // ── layers ────────────────────────────────────────────────────────────────
    private void AddDecal_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            Title = "Decal / Logo / Patch wählen",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var l = Layer.FromFile(dlg.FileName);
            double longest = Math.Max((int)l.Image.Width, (int)l.Image.Height);
            double fit = Math.Min(_canvas.Width, _canvas.Height) * 0.38;
            double sc = longest > 0 ? fit / longest : 1.0;
            l.Scale = sc;
            l.X = (_canvas.Width - l.Image.Width * sc) / 2.0;
            l.Y = (_canvas.Height - l.Image.Height * sc) / 2.0;
            _canvas.Add(l);
            RefreshLayers();
            LayersList.SelectedItem = l;   // → LayersList_SelectionChanged → SelectLayer
            RebuildPreview();
            StatusText.Text = $"{_canvas.Layers.Count} Ebene(n).";
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
    }

    private void RemoveLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null || _selected == null) return;
        if (_selected.Locked) { StatusText.Text = "Basis-Ebene kann nicht entfernt werden."; return; }
        _canvas.Layers.Remove(_selected);
        _selected.Dispose();
        _selected = null;
        RefreshLayers();
        SelectLayer(null);
        RebuildPreview();
    }

    private void LayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => SelectLayer(LayersList.SelectedItem as Layer);

    private void RefreshLayers()
    {
        if (_canvas == null) return;
        LayersList.ItemsSource = Enumerable.Reverse(_canvas.Layers).ToList();   // top layer first
    }

    private void SelectLayer(Layer? l)
    {
        _selected = l;
        bool has = l != null;
        PropPanel.IsEnabled = has;
        RemoveLayerBtn.IsEnabled = has;
        if (!has) return;

        _suppress = true;
        PosXSlider.Value = l!.X;
        PosYSlider.Value = l.Y;
        ScaleSlider.Value = Math.Clamp(l.Scale, ScaleSlider.Minimum, ScaleSlider.Maximum);
        RotSlider.Value = l.RotationDeg;
        OpacitySlider.Value = l.Opacity;
        BlendCombo.SelectedItem = l.Blend.ToString();
        VisibleCheck.IsChecked = l.Visible;
        StrokeCheck.IsChecked = l.Style?.StrokeEnabled == true;
        ShadowCheck.IsChecked = l.Style?.ShadowEnabled == true;
        GlowCheck.IsChecked = l.Style?.GlowEnabled == true;
        UpdateSliderReadouts();
        _suppress = false;
    }

    // Keeps the numeric value labels next to each slider in sync.
    private void UpdateSliderReadouts()
    {
        PosXVal.Text = ((int)Math.Round(PosXSlider.Value)).ToString();
        PosYVal.Text = ((int)Math.Round(PosYSlider.Value)).ToString();
        ScaleVal.Text = $"{Math.Round(ScaleSlider.Value * 100)} %";
        RotVal.Text = $"{Math.Round(RotSlider.Value)}°";
        OpacityVal.Text = $"{Math.Round(OpacitySlider.Value * 100)} %";
    }

    // ── per-layer property edits ────────────────────────────────────────────────
    private void LayerProp_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress || _selected == null) return;
        _selected.X = PosXSlider.Value;
        _selected.Y = PosYSlider.Value;
        _selected.Scale = ScaleSlider.Value;
        _selected.RotationDeg = RotSlider.Value;
        _selected.Opacity = OpacitySlider.Value;
        UpdateSliderReadouts();
        RebuildPreview();
    }

    private void Blend_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _selected == null) return;
        if (Enum.TryParse<BlendMode>(BlendCombo.SelectedItem as string, out var bm)) _selected.Blend = bm;
        RebuildPreview();
    }

    private void VisibleOrStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || _selected == null) return;
        _selected.Visible = VisibleCheck.IsChecked == true;

        bool anyStyle = StrokeCheck.IsChecked == true || ShadowCheck.IsChecked == true || GlowCheck.IsChecked == true;
        if (anyStyle)
        {
            var s = _selected.Style ??= new LayerStyle();
            s.StrokeEnabled = StrokeCheck.IsChecked == true;
            s.StrokeColor = MagickColors.White;
            s.StrokeWidth = 6;
            s.ShadowEnabled = ShadowCheck.IsChecked == true;
            s.GlowEnabled = GlowCheck.IsChecked == true;
        }
        else _selected.Style = null;
        RebuildPreview();
    }

    // ── export ──────────────────────────────────────────────────────────────────
    private void ExportYtd_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "GTA Textur-Dictionary (*.ytd)|*.ytd", FileName = "texture.ytd", Title = "Als .ytd exportieren" };
        if (dlg.ShowDialog() != true) return;
        var name = Path.GetFileNameWithoutExtension(dlg.FileName);
        bool ok = TextureEditorBuildBridge.ExportToYtd(_canvas, dlg.FileName, name);
        StatusText.Text = ok ? $".ytd gespeichert: {Path.GetFileName(dlg.FileName)}" : "Export fehlgeschlagen.";
        if (ok) Helpers.ToastService.Success(".ytd exportiert."); else Helpers.ToastService.Info("Export fehlgeschlagen.");
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "PNG (*.png)|*.png", FileName = "texture.png", Title = "Als PNG speichern" };
        if (dlg.ShowDialog() != true) return;
        StatusText.Text = TextureEditorBuildBridge.ExportToPng(_canvas, dlg.FileName)
            ? "PNG gespeichert." : "Export fehlgeschlagen.";
    }

    // Flatten → .ytd → package as a drop-in FiveM weapon-skin / vehicle / generic resource.
    private void PackResource_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var folder = new Microsoft.Win32.OpenFolderDialog { Title = "Ausgabeordner für die Resource wählen" };
        if (folder.ShowDialog() != true) return;

        string name = string.IsNullOrWhiteSpace(ResNameBox.Text) ? "gae_skin" : ResNameBox.Text.Trim();
        var kind = ResKindCombo.SelectedIndex switch
        {
            1 => ResourceKind.Weapon,
            2 => ResourceKind.Vehicle,
            _ => ResourceKind.Generic,
        };

        var tmp = Path.Combine(Path.GetTempPath(), name + ".ytd");
        try
        {
            if (!TextureEditorBuildBridge.ExportToYtd(_canvas, tmp, name))
            { StatusText.Text = "Verpacken fehlgeschlagen (Textur-Export)."; return; }

            var res = StreamResourceBuilder.Build(folder.FolderName, name, kind, new[] { tmp });
            StatusText.Text = $"Resource verpackt: {Path.GetFileName(res.ResourcePath)} — server.cfg: {res.EnsureLine}";
            Helpers.ToastService.Success("FiveM-Resource verpackt.");
            try { System.Diagnostics.Process.Start("explorer.exe", $"\"{res.ResourcePath}\""); } catch { }
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    // ── preview ─────────────────────────────────────────────────────────────────
    private void RebuildPreview()
    {
        if (_canvas == null) return;
        try
        {
            using var flat = _canvas.Flatten();
            PreviewImage.Source = Helpers.MagickWpf.ToBitmap(flat);
            PreviewImage.Visibility = Visibility.Visible;
            EmptyHint.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }

        bool hasLayers = _canvas.Layers.Count > 0;
        ExportYtdBtn.IsEnabled = hasLayers;
        ExportPngBtn.IsEnabled = hasLayers;
        PackResourceBtn.IsEnabled = hasLayers;
    }
}
