using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GustavosClothes.App.Helpers;
using GustavosAssetEditor.Studios.TextureEditor;
using ImageMagick;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// Clothing texture editor — hosts the reusable pro editor (<see cref="Controls.ProEditorControl"/>:
/// layers, brush/eraser/fill/eyedropper, HSV picker, undo/redo, zoom/pan) and wires the clothing
/// round-trip: load the active Anprobe variant (GTA .ytd → decoded), edit it, and apply it back as a new
/// variant that shows up in the Anprobe and the build.
/// </summary>
public partial class TextureEditorPage : Page, IRefreshablePage
{
    public TextureEditorPage()
    {
        InitializeComponent();
        ClothingWorkbenchState.ContextChanged += (_, _) => Dispatcher.Invoke(UpdateStatus);
    }

    public void OnShown() => UpdateStatus();

    private void UpdateStatus()
    {
        if (Editor.HasContent) return;
        StatusText.Text = ClothingWorkbenchState.CurrentTexture == null
            ? "Basis laden oder in der Anprobe eine Variante wählen."
            : "Anprobe-Variante bereit — klicke 'Aktuelle Anprobe-Textur übernehmen'.";
    }

    // ── load base ────────────────────────────────────────────────────────────────
    private void LoadFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        { Filter = "Bilder (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = "Basis-Bild wählen" };
        if (dlg.ShowDialog() == true) LoadImage(dlg.FileName);
    }

    private void LoadCurrentAsset_Click(object sender, RoutedEventArgs e)
    {
        var path = ClothingWorkbenchState.CurrentTexture?.FilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText.Text = "Keine aktuelle Anprobe-Textur. Wähle zuerst ein Teil und eine Variante in der Anprobe.";
            return;
        }
        LoadImage(path);
    }

    // Loads an image (or a GTA .ytd, decoded first) as the editor's base layer.
    private void LoadImage(string path)
    {
        string img = path; string? tmp = null;
        if (path.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
        {
            tmp = TextureExporter.DecodeYtdToTempPng(path);
            if (tmp == null) { StatusText.Text = "Konnte die .ytd-Textur nicht dekodieren."; return; }
            img = tmp;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(img);
            bmp.EndInit();
            bmp.Freeze();
            Editor.LoadBaseImage(bmp);
            StatusText.Text = $"Basis geladen — {bmp.PixelWidth}×{bmp.PixelHeight}. Malen, Ebenen, dann 'In Anprobe übernehmen'.";
        }
        catch (Exception ex) { StatusText.Text = "Fehler beim Laden: " + ex.Message; }
        finally { if (tmp != null) { try { File.Delete(tmp); } catch { } } }
    }

    // ── apply back to the active clothing variant ─────────────────────────────────
    private void ApplyToVariant_Click(object sender, RoutedEventArgs e)
    {
        var drawable = ClothingWorkbenchState.CurrentDrawable;
        if (drawable == null || !Editor.HasContent)
        {
            StatusText.Text = "Kein Kleidungsstück aktiv — zuerst in der Anprobe ein Teil wählen und eine Basis laden.";
            ToastService.Info("Zuerst in der Anprobe ein Kleidungsstück auswählen.");
            return;
        }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "workingcopies");
            Directory.CreateDirectory(dir);
            var baseName = Path.GetFileNameWithoutExtension(drawable.FilePath);
            var ytd = Path.Combine(dir, $"edit_{baseName}_{DateTime.Now:HHmmssfff}.ytd");

            using (var flat = Editor.FlattenToMagick())
                if (!TextureEditorBuildBridge.ExportImageToYtd(flat, ytd, baseName))
                { StatusText.Text = "Konnte die Textur nicht als .ytd schreiben."; return; }

            var newTex = new GustavosClothes.Core.Models.ClothTexture { FilePath = ytd, Index = drawable.Textures.Count };
            drawable.Textures.Add(newTex);
            if (ArchiveService.IsUserItemPath(drawable.FilePath))
                ArchiveService.UpdateTextures(drawable.FilePath, drawable.Textures.Select(t => t.FilePath), save: true);

            ClothingWorkbenchState.SetSelection(drawable, newTex);
            int idx = drawable.Textures.IndexOf(newTex);
            StatusText.Text = $"Als neue Variante {(char)('A' + idx)} übernommen — in der Anprobe wählbar und im Build aktiv.";
            ToastService.Success("Textur als neue Variante übernommen.");
        }
        catch (Exception ex) { StatusText.Text = "Übernehmen fehlgeschlagen: " + ex.Message; }
    }

    // ── export ───────────────────────────────────────────────────────────────────
    private void ExportYtd_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.HasContent) { StatusText.Text = "Zuerst eine Basis laden."; return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "GTA Textur-Dictionary (*.ytd)|*.ytd", FileName = "texture.ytd", Title = "Als .ytd exportieren" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            using var flat = Editor.FlattenToMagick();
            bool ok = TextureEditorBuildBridge.ExportImageToYtd(flat, dlg.FileName, Path.GetFileNameWithoutExtension(dlg.FileName));
            StatusText.Text = ok ? $".ytd gespeichert: {Path.GetFileName(dlg.FileName)}" : "Export fehlgeschlagen.";
            if (ok) ToastService.Success(".ytd exportiert.");
        }
        catch (Exception ex) { StatusText.Text = "Export fehlgeschlagen: " + ex.Message; }
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.HasContent) { StatusText.Text = "Zuerst eine Basis laden."; return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "PNG (*.png)|*.png", FileName = "texture.png", Title = "Als PNG speichern" };
        if (dlg.ShowDialog() != true) return;
        try { using var flat = Editor.FlattenToMagick(); flat.Write(dlg.FileName); StatusText.Text = "PNG gespeichert."; }
        catch (Exception ex) { StatusText.Text = "Export fehlgeschlagen: " + ex.Message; }
    }
}
