using System.Windows;
using System.Windows.Controls;
using GustavosClothes.App.Settings;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Pages;

public partial class ProjectPage : Page, IRefreshablePage
{
    public ProjectPage()
    {
        InitializeComponent();
        Refresh();
    }

    // Re-pull current project info when shown (cached page reuse).
    public void OnShown() => Refresh();

    private void Refresh()
    {
        var project = AppState.CurrentProject;
        if (project == null) return;

        ProjectNameBox.Text = project.Name;
        AuthorBox.Text = project.Author;
        MaleCountText.Text   = project.MaleDrawables.Count.ToString();
        FemaleCountText.Text = project.FemaleDrawables.Count.ToString();
        TextureCountText.Text = project.AllDrawables.Sum(d => d.Textures.Count).ToString();
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Create a new project? Unsaved changes will be lost.",
            "New Project", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        AppState.CurrentProject = new ClothProject { Name = "New Project", Author = "" };
        AppState.Settings.LastProjectPath = null;
        AppState.SaveSettings();
        Refresh();

        // Notify MainWindow to update the title bar
        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshTitleBar();

        MessageBox.Show("Neues Projekt erstellt. Füge deine Teile in der Bibliothek hinzu.",
            "Fertig", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "GustavosClothes Projekt (*.gcproj)|*.gcproj",
            Title  = "Projekt öffnen"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AppState.CurrentProject = ClothProject.Load(dlg.FileName);
            var pruned = AppState.CurrentProject.PruneMissingDrawables();
            AppState.Settings.LastProjectPath = dlg.FileName;
            AppState.SaveSettings();
            Refresh();
            if (pruned > 0)
                Helpers.ToastService.Info($"{pruned} fehlende Teil(e) entfernt (Dateien nicht mehr vorhanden).");

            if (Window.GetWindow(this) is MainWindow mw)
                mw.RefreshTitleBar();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Projekt konnte nicht geöffnet werden:\n{ex.Message}", "Fehler",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        var project = AppState.CurrentProject;
        if (project == null) return;

        project.Name   = ProjectNameBox.Text.Trim();
        project.Author = AuthorBox.Text.Trim();

        var path = project.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter   = "GustavosClothes Project (*.gcproj)|*.gcproj",
                FileName = project.Name
            };
            if (dlg.ShowDialog() != true) return;
            path = dlg.FileName;
        }

        project.Save(path);
        AppState.Settings.LastProjectPath = path;
        AppState.SaveSettings();

        if (Window.GetWindow(this) is MainWindow mw)
            mw.RefreshTitleBar();

        Helpers.ToastService.Success("Projekt gespeichert.");
    }
}
