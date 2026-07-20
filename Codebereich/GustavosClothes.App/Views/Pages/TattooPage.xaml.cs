using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GustavosAssetEditor.Studios.TextureEditor;
using ImageMagick;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Tattoo Studio — places tattoo designs onto a body base (ink overlay) via the shared
/// <see cref="LayerCanvas"/> compositor, and exports the result as a GTA .ytd. A focused variant of
/// the texture editor: skin-tone base, ink-appropriate blend defaults, no decorative layer styles.
/// (3D-on-ped placement is a later renderer integration; v1 edits the flat body texture.)
/// </summary>
public partial class TattooPage : Page
{
    private const int CanvasSize = 1024;
    private LayerCanvas? _canvas;
    private Layer? _selected;
    private bool _suppress;

    public TattooPage()
    {
        InitializeComponent();
        foreach (var b in Enum.GetNames<BlendMode>()) BlendCombo.Items.Add(b);
        BlendCombo.SelectedItem = nameof(BlendMode.Multiply);
        NewCanvas();
        Unloaded += (_, _) => { _canvas?.Dispose(); _canvas = null; };
    }

    private void NewCanvas()
    {
        _canvas?.Dispose();
        _canvas = new LayerCanvas(CanvasSize, CanvasSize, SelectedSkin());
        _selected = null;
        SyncSliderRanges();
        RefreshLayers();
        SelectLayer(null);
        RebuildPreview();
    }

    private void Skin_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_canvas == null) return;
        _canvas.Background = SelectedSkin();
        RebuildPreview();
    }

    private MagickColor SelectedSkin() => SkinCombo?.SelectedIndex switch
    {
        1 => new MagickColor(198, 150, 110),  // mittel
        2 => new MagickColor(120, 84, 58),    // dunkel
        _ => new MagickColor(232, 196, 166),  // hell
    };

    private void LoadBase_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            Title = "Körper-Basis (Ped-Diffuse) wählen",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            int w, h;
            using (var probe = new MagickImage(dlg.FileName)) { w = (int)probe.Width; h = (int)probe.Height; }
            double s = Math.Min(1.0, 2048.0 / Math.Max(w, h));
            int cw = Math.Max(1, (int)Math.Round(w * s)), ch = Math.Max(1, (int)Math.Round(h * s));

            _canvas?.Dispose();
            _canvas = new LayerCanvas(cw, ch, null);
            var baseLayer = Layer.FromFile(dlg.FileName);
            baseLayer.Name = "Körper";
            baseLayer.Locked = true;
            baseLayer.Scale = (double)cw / baseLayer.Image.Width;
            _canvas.Add(baseLayer);

            _selected = null;
            SyncSliderRanges();
            RefreshLayers();
            SelectLayer(null);
            RebuildPreview();
            StatusText.Text = $"Basis geladen — {cw}×{ch}.";
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
    }

    private void AddTattoo_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            Title = "Tattoo-Design wählen",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var l = Layer.FromFile(dlg.FileName);
            double longest = Math.Max((int)l.Image.Width, (int)l.Image.Height);
            double fit = Math.Min(_canvas.Width, _canvas.Height) * 0.32;
            double sc = longest > 0 ? fit / longest : 1.0;
            l.Scale = sc;
            l.X = (_canvas.Width - l.Image.Width * sc) / 2.0;
            l.Y = (_canvas.Height - l.Image.Height * sc) / 2.0;
            l.Blend = BlendMode.Multiply;   // ink sinks into skin
            l.Opacity = 0.9;
            _canvas.Add(l);
            RefreshLayers();
            LayersList.SelectedItem = l;
            RebuildPreview();
            StatusText.Text = $"{_canvas.Layers.Count(x => !x.Locked)} Tattoo(s).";
        }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
    }

    private void RemoveLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null || _selected == null) return;
        if (_selected.Locked) { StatusText.Text = "Körper-Basis kann nicht entfernt werden."; return; }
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
        LayersList.ItemsSource = Enumerable.Reverse(_canvas.Layers).ToList();
    }

    private void SelectLayer(Layer? l)
    {
        _selected = l;
        bool editable = l is { Locked: false };
        PropPanel.IsEnabled = editable;
        RemoveLayerBtn.IsEnabled = editable;
        if (l == null) return;

        _suppress = true;
        PosXSlider.Value = l.X;
        PosYSlider.Value = l.Y;
        ScaleSlider.Value = Math.Clamp(l.Scale, ScaleSlider.Minimum, ScaleSlider.Maximum);
        RotSlider.Value = l.RotationDeg;
        OpacitySlider.Value = l.Opacity;
        BlendCombo.SelectedItem = l.Blend.ToString();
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

    private void ExportYtd_Click(object sender, RoutedEventArgs e)
    {
        if (_canvas == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "GTA Textur-Dictionary (*.ytd)|*.ytd", FileName = "tattoo.ytd", Title = "Als .ytd exportieren" };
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
        { Filter = "PNG (*.png)|*.png", FileName = "tattoo.png", Title = "Als PNG speichern" };
        if (dlg.ShowDialog() != true) return;
        StatusText.Text = TextureEditorBuildBridge.ExportToPng(_canvas, dlg.FileName)
            ? "PNG gespeichert." : "Export fehlgeschlagen.";
    }

    private void SyncSliderRanges()
    {
        if (_canvas == null) return;
        PosXSlider.Maximum = _canvas.Width;
        PosYSlider.Maximum = _canvas.Height;
    }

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

        bool hasTattoo = _canvas.Layers.Any(x => !x.Locked);
        ExportYtdBtn.IsEnabled = hasTattoo;
        ExportPngBtn.IsEnabled = hasTattoo;
    }
}
