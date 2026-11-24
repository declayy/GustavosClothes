using System.Windows;
using System.Windows.Controls;
using CodeWalker;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Settings;
using GustavosClothes.License;

namespace GustavosClothes.App.Views.Pages;

public partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        LoadSettings();
    }

    private void LoadSettings()
    {
        var s = AppState.Settings;
        CheckUpdatesCheck.IsChecked    = s.CheckUpdatesOnStartup;
        RememberProjectCheck.IsChecked = s.RememberLastProject;
        ShowHwidCheck.IsChecked        = s.ShowHwidOnLogin;
        GtaFolderBox.Text              = s.GtaVFolder ?? "Nicht gesetzt — wird automatisch gesucht; sonst hier „Wählen“.";

        var license = AppState.License;
        if (license != null && license.IsValid)
        {
            LicenseStatusText.Text = $"Lizenz aktiv — {license.Tier.ToString().ToUpper()} ({license.Username})";
            if (license.ExpiresAt.HasValue)
                LicenseStatusText.Text += $"  •  Läuft ab {license.ExpiresAt.Value:dd.MM.yyyy}";
        }
        else
        {
            LicenseStatusText.Text = "Keine aktive Lizenz";
            LicenseStatusText.Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush");
        }
    }

    private void SaveSettings()
    {
        AppState.Settings.CheckUpdatesOnStartup = CheckUpdatesCheck.IsChecked == true;
        AppState.Settings.RememberLastProject = RememberProjectCheck.IsChecked == true;
        AppState.Settings.ShowHwidOnLogin = ShowHwidCheck.IsChecked == true;
        AppState.SaveSettings();
    }

    private async void BrowseGtaFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "GTA-V-Installationsordner wählen (muss GTA5.exe enthalten)"
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        if (!GtaDetector.IsValid(dlg.SelectedPath))
        {
            MessageBox.Show("In diesem Ordner wurde keine GTA5.exe gefunden. Bitte den richtigen GTA-V-Installationsordner wählen.",
                "Ungültiger Ordner", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            BrowseGtaButton.IsEnabled = false;
            GTAFolder.SetGTAFolder(dlg.SelectedPath);
            AppState.Settings.GtaVFolder = dlg.SelectedPath;
            AppState.SaveSettings();
            GameCacheService.Reset();   // force a fresh init against the newly chosen folder
            await GameCacheService.InitializeAsync();   // start loading now so the preview recovers
            GtaFolderBox.Text = dlg.SelectedPath;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Der GTA-V-Ordner konnte nicht gesetzt werden:\n" + ex.Message,
                "Einstellungen konnten nicht gespeichert werden", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally { BrowseGtaButton.IsEnabled = true; }
        MessageBox.Show("GTA-V-Ordner gesetzt und Cache geladen. Die 3D-Werkstatt ist bereit.",
            "Fertig", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Deactivate_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Lizenz auf diesem Gerät wirklich deaktivieren?\nBeim nächsten Start musst du deinen Key erneut eingeben.",
            "Lizenz deaktivieren",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;
        DeactivateButton.IsEnabled = false;

        // Release the server-side HWID binding first, so the license can move to another PC.
        var key = AppState.Settings.LicenseKey;
        if (!string.IsNullOrEmpty(key))
        {
            var svc = new LicenseService(Settings.AppConfig.LicenseApiBase, Settings.AppConfig.Product);
            var (success, message) = await svc.DeactivateAsync(key);

            if (!success)
            {
                var proceed = MessageBox.Show(
                    $"Die Geräte-Bindung konnte auf dem Server nicht gelöst werden:\n{message}\n\n" +
                    "Lizenz trotzdem von DIESEM Gerät entfernen? (Der Server-Slot bleibt evtl. gebunden — " +
                    "du kannst es erneut versuchen, wenn du wieder online bist.)",
                    "Server nicht erreichbar", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (proceed != MessageBoxResult.Yes) return;
            }
        }

        AppState.Settings.LicenseKey = null;
        AppState.Settings.LicenseToken = null;   // also drop the signed offline token
        AppState.SaveSettings();
        Application.Current.Shutdown();
        // Note: no code after Shutdown here — these lines were previously unreachable.
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettings();
        Helpers.ToastService.Success("Einstellungen gespeichert.");
    }

    private static string AppDataDir => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GustavosClothes");

    private static void OpenDir(string path)
    {
        try
        {
            System.IO.Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\""));
        }
        catch { }
    }

    private void OpenAppData_Click(object sender, RoutedEventArgs e) => OpenDir(AppDataDir);
    private void OpenLogs_Click(object sender, RoutedEventArgs e)    => OpenDir(System.IO.Path.Combine(AppDataDir, "logs"));
    private void OpenWork_Click(object sender, RoutedEventArgs e)    => OpenDir(System.IO.Path.Combine(AppDataDir, "workingcopies"));
}
