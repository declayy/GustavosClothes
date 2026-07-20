using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GustavosAssetEditor.Studios.Embroidery;
using ImageMagick;
// WinForms + WPF are both referenced by the app → disambiguate these to the WPF types.
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Embroidery Studio UI — wires the verified <see cref="EmbroideryGenerator"/> engine to a page:
/// pick artwork, generate the stitched maps, preview on fabric, export a GTA .ytd. The heavy
/// generation runs off the UI thread; the engine itself lives in GustavosAssetEditor.Studios.Embroidery.
/// </summary>
public partial class EmbroideryPage : Page
{
    private string? _sourcePath;
    private EmbroideryResult? _result;     // kept alive for export; disposed on regen / unload
    private BitmapImage? _diffuseBmp;
    private BitmapImage? _fabricBmp;
    private List<ThreadSpec>? _threads;    // editable per-thread material; reused across re-generates
    private bool _busy;

    private sealed class ThreadRow
    {
        public required ThreadSpec Spec { get; init; }
        public string Hex { get; init; } = "";
        public Brush Brush { get; init; } = Brushes.Gray;
    }

    public EmbroideryPage()
    {
        InitializeComponent();

        foreach (var p in EmbroideryStudio.Presets) PresetCombo.Items.Add(p.Name);
        PresetCombo.SelectedIndex = 0;
        foreach (var s in Enum.GetNames<StitchStyle>()) StyleCombo.Items.Add(s);
        StyleCombo.SelectedItem = nameof(StitchStyle.Satin);

        Unloaded += (_, _) => { _result?.Dispose(); _result = null; };
    }

    private void ScaleSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ScaleValueText != null) ScaleValueText.Text = e.NewValue.ToString("0.0");
    }

    private void PickImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            Title = "Vorlage für die Stickerei wählen",
        };
        if (dlg.ShowDialog() != true) return;

        _sourcePath = dlg.FileName;
        _threads = null;                    // new artwork → re-detect threads on next generate
        ThreadsList.ItemsSource = null;
        SourceNameText.Text = Path.GetFileName(_sourcePath);
        GenerateBtn.IsEnabled = true;

        // Show the raw source until the user generates.
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 1400;   // don't decode a full 3000² source on the UI thread (avoids a hitch)
            bmp.UriSource = new Uri(_sourcePath);
            bmp.EndInit();
            bmp.Freeze();
            _diffuseBmp = bmp; _fabricBmp = null;
            ShowPreview(bmp);
            StatusText.Text = "Bereit — klicke „Generieren“.";
        }
        catch { }
    }

    // (image→bitmap moved to Helpers.MagickWpf.ToBitmap — shared across studios)

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrEmpty(_sourcePath)) return;
        _busy = true;
        SetControlsEnabled(false);
        StatusText.Text = "Generiere Stickerei …";

        var opt = BuildOptions();
        var fabric = SelectedFabric();
        string path = _sourcePath;
        var presetName = PresetCombo.SelectedItem as string ?? "Patch";

        // Reuse the user's edited threads; re-detect only for a new image or a changed thread count.
        var existing = _threads;
        if (existing != null && existing.Count != opt.ThreadCount) existing = null;

        try
        {
            var (result, diffuse, fabricBmp, threads, rows) = await Task.Run(() =>
            {
                using var src = new MagickImage(path);
                var th = existing ?? EmbroideryGenerator.DetectThreads(src, opt.ThreadCount);
                if (existing == null)
                {
                    var preset = EmbroideryStudio.GetPreset(presetName);
                    if (preset.ThreadMetallic > 0 || preset.ThreadRoughness != 1.0)
                        foreach (var t in th) { t.Roughness = preset.ThreadRoughness; t.Metallic = preset.ThreadMetallic; }
                }

                var res = EmbroideryGenerator.Generate(src, opt, th);
                var d = Helpers.MagickWpf.ToBitmap(res.Diffuse);
                using var fab = EmbroideryGenerator.CompositeOnFabric(res, fabric);
                var f = Helpers.MagickWpf.ToBitmap(fab);
                var rowList = th.Select(t =>
                {
                    var b = new SolidColorBrush(Color.FromRgb(t.Color.R, t.Color.G, t.Color.B));
                    b.Freeze();
                    return new ThreadRow { Spec = t, Hex = $"#{t.Color.R:X2}{t.Color.G:X2}{t.Color.B:X2}", Brush = b };
                }).ToList();
                return (res, d, f, th, rowList);
            });

            _result?.Dispose();
            _result = result;
            _diffuseBmp = diffuse;
            _fabricBmp = fabricBmp;
            _threads = threads;
            ThreadsList.ItemsSource = rows;
            ShowPreview(_fabricBmp);

            ExportYtdBtn.IsEnabled = true;
            ExportPngBtn.IsEnabled = true;
            StatusText.Text = $"Fertig — {rows.Count} Faden/Fäden, {_result.Width}×{_result.OutputHeight}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Fehler: " + ex.Message;
        }
        finally
        {
            _busy = false;
            SetControlsEnabled(true);
        }
    }

    private void ShowFabric_Click(object sender, RoutedEventArgs e) { if (_fabricBmp != null) ShowPreview(_fabricBmp); }
    private void ShowDiffuse_Click(object sender, RoutedEventArgs e) { if (_diffuseBmp != null) ShowPreview(_diffuseBmp); }

    private void ExportYtd_Click(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "GTA Textur-Dictionary (*.ytd)|*.ytd",
            FileName = (Path.GetFileNameWithoutExtension(_sourcePath) ?? "embroidery") + ".ytd",
            Title = "Als .ytd exportieren",
        };
        if (dlg.ShowDialog() != true) return;
        var name = Path.GetFileNameWithoutExtension(dlg.FileName);
        bool ok = EmbroideryBuildBridge.ExportDiffuseToYtd(_result, dlg.FileName, name);
        StatusText.Text = ok ? $".ytd gespeichert: {Path.GetFileName(dlg.FileName)}" : "Export fehlgeschlagen.";
        if (ok) Helpers.ToastService.Success(".ytd exportiert."); else Helpers.ToastService.Info("Export fehlgeschlagen.");
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG (*.png)|*.png",
            FileName = (Path.GetFileNameWithoutExtension(_sourcePath) ?? "embroidery") + "_diffuse.png",
            Title = "Diffuse als PNG speichern",
        };
        if (dlg.ShowDialog() != true) return;
        try { _result.Diffuse.Write(dlg.FileName); StatusText.Text = "PNG gespeichert."; }
        catch (Exception ex) { StatusText.Text = "Fehler: " + ex.Message; }
    }

    // ── helpers ───────────────────────────────────────────────────────────────
    private EmbroideryOptions BuildOptions()
    {
        var preset = EmbroideryStudio.GetPreset(PresetCombo.SelectedItem as string ?? "Patch");
        var opt = preset.Options.Clone();
        opt.Scale = ScaleSlider.Value;
        opt.OutputSize = 1024;
        if (Enum.TryParse<StitchStyle>(StyleCombo.SelectedItem as string, out var style)) opt.Style = style;
        opt.BorderEnabled = BorderCheck.IsChecked == true;
        opt.BorderColor = (BorderCheck.IsChecked == true && BorderWhiteCheck.IsChecked == true)
            ? MagickColors.White : null;
        opt.AutoRemoveBackground = BgRemoveCheck.IsChecked == true;
        return opt;
    }

    private MagickColor SelectedFabric() => (FabricCombo.SelectedIndex switch
    {
        1 => new MagickColor(18, 18, 22),      // Schwarz
        2 => new MagickColor(225, 225, 228),   // Weiß
        3 => new MagickColor(90, 92, 100),     // Grau
        4 => new MagickColor(120, 30, 34),     // Rot
        _ => new MagickColor(28, 32, 44),      // Navy
    });

    private void ShowPreview(BitmapImage bmp)
    {
        PreviewImage.Source = bmp;
        PreviewImage.Visibility = Visibility.Visible;
        EmptyHint.Visibility = Visibility.Collapsed;
    }

    private void SetControlsEnabled(bool on)
    {
        GenerateBtn.IsEnabled = on && _sourcePath != null;
        PresetCombo.IsEnabled = StyleCombo.IsEnabled = ScaleSlider.IsEnabled =
            FabricCombo.IsEnabled = BorderCheck.IsEnabled = BorderWhiteCheck.IsEnabled =
            BgRemoveCheck.IsEnabled = on;
    }

}
