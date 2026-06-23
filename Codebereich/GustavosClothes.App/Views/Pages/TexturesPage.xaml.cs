using System.IO;
using System.Windows;
using System.Windows.Controls;
using GustavosClothes.App.Helpers;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

public partial class TexturesPage : Page, IRefreshablePage
{
    public TexturesPage()
    {
        InitializeComponent();
        LoadDrawables();
    }

    // Re-pull the current project's drawables when shown (cached page reuse).
    public void OnShown() => LoadDrawables();

    private object? _lastProject;
    private int _lastDrawableCount;

    private void LoadDrawables()
    {
        var project = ProjectState.Current;
        if (project == null) return;

        int totalCount = project.MaleDrawables.Count + project.FemaleDrawables.Count;
        if (ReferenceEquals(_lastProject, project) && _lastDrawableCount == totalCount) return;

        DrawableSelector.ItemsSource = project.AllDrawables.ToList();
        DrawableSelector.DisplayMemberPath = "DisplayName";
        _lastProject = project;
        _lastDrawableCount = totalCount;
    }

    private void DrawableSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DrawableSelector.SelectedItem is ClothDrawable drawable)
        {
            NoSelectionHint.Visibility = Visibility.Collapsed;
            TextureList.Visibility = Visibility.Visible;
            TextureList.ItemsSource = drawable.Textures;
        }
    }

    private void AddTexture_Click(object sender, RoutedEventArgs e)
    {
        if (DrawableSelector.SelectedItem is not ClothDrawable drawable) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "GTA Texture Dict (*.ytd)|*.ytd",
            Multiselect = true,
            Title = $"Add Textures to {drawable.Name}"
        };

        if (dlg.ShowDialog() != true) return;

        // User items (custom imports / edited items) live in the persistent archive → copy the texture
        // IN so it survives restarts and isn't a dangling external reference, then persist the manifest.
        // Vanilla/standard parts aren't part of that library → kept in-memory (save via the project).
        bool isUserItem = ArchiveService.IsUserItemPath(drawable.FilePath);
        var itemDir = Path.GetDirectoryName(drawable.FilePath);
        int added = 0;
        foreach (var path in dlg.FileNames)
        {
            if (drawable.Textures.Count >= 26) { ToastService.Info("Maximal 26 Texturvarianten (a–z)."); break; }
            if (drawable.Textures.Any(t => t.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;

            var stored = path;
            if (isUserItem && itemDir != null)
            {
                try
                {
                    var dest = Path.Combine(itemDir,
                        $"{Path.GetFileNameWithoutExtension(drawable.FilePath)}_t{drawable.Textures.Count}.ytd");
                    File.Copy(path, dest, overwrite: true);
                    stored = dest;
                }
                catch { }
            }
            drawable.Textures.Add(new ClothTexture { FilePath = stored, Index = drawable.Textures.Count });
            added++;
        }

        if (added == 0) return;
        TextureList.Items.Refresh();
        if (isUserItem)
        {
            ArchiveService.UpdateTextures(drawable.FilePath, drawable.Textures.Select(t => t.FilePath));
            ToastService.Success($"{added} Textur(en) hinzugefügt und gespeichert.");
        }
        else
            ToastService.Info($"{added} Textur(en) hinzugefügt — mit Strg+S im Projekt sichern (für dauerhaft: Teil bearbeiten → eigenes Item).");
    }

    private void RemoveTexture_Click(object sender, RoutedEventArgs e)
    {
        if (DrawableSelector.SelectedItem is not ClothDrawable drawable) return;
        var selected = TextureList.SelectedItems.Cast<ClothTexture>().ToList();
        if (selected.Count == 0) return;

        foreach (var t in selected)
            drawable.Textures.Remove(t);

        for (int i = 0; i < drawable.Textures.Count; i++)
            drawable.Textures[i].Index = i;

        TextureList.Items.Refresh();

        // Persist the new texture set for user items so the removal survives a restart.
        if (ArchiveService.IsUserItemPath(drawable.FilePath))
            ArchiveService.UpdateTextures(drawable.FilePath, drawable.Textures.Select(t => t.FilePath));
    }

    private void RescanAll_Click(object sender, RoutedEventArgs e)
    {
        var project = ProjectState.Current;
        if (project == null) return;

        // Non-destructive: only auto-scan drawables that have NO textures yet, so manually
        // added textures are never wiped out (SearchForTextures clears the collection).
        int scanned = 0;
        foreach (var d in project.AllDrawables)
        {
            if (d.Textures.Count > 0) continue;
            d.SearchForTextures();
            if (d.Textures.Count > 0) scanned++;
        }

        if (DrawableSelector.SelectedItem is ClothDrawable selected)
            TextureList.ItemsSource = selected.Textures;

        MessageBox.Show($"Re-scan complete. Found textures for {scanned} drawable(s) that had none.",
            "Done", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
