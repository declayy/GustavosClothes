using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using GustavosClothes.App.Settings;
using GustavosClothes.License;

namespace GustavosClothes.App.Views;

public partial class LoginWindow : Window
{
    private readonly LicenseService _licenseService =
        new(Settings.AppConfig.LicenseApiBase, Settings.AppConfig.Product);

    // Guard against a race where the validation finishes AFTER the window was closed/shutdown: the
    // continuation would try to Show() a main window on a dead dispatcher and resurrect the app.
    private volatile bool _closed;
    private readonly System.Threading.CancellationTokenSource _cts = new();

    public LoginWindow()
    {
        InitializeComponent();
        Closed += (_, _) => { _closed = true; _cts.Cancel(); };
        BuyLink.NavigateUri = new Uri(Settings.AppConfig.BuyUrl);   // single source of truth
        if (AppState.Settings.ShowHwidOnLogin)
            HwidText.Text = HwidProvider.GetHwid();
        else
            HwidPanel.Visibility = Visibility.Collapsed;

        // Enter in the key field triggers login.
        LicenseKeyBox.KeyDown += (s, ev) =>
        {
            if (ev.Key == System.Windows.Input.Key.Enter) LoginButton_Click(s, new RoutedEventArgs());
        };

        // Pre-fill saved key and auto-login if one is saved
        if (!string.IsNullOrEmpty(AppState.Settings.LicenseKey))
        {
            LicenseKeyBox.Text = AppState.Settings.LicenseKey;
            Loaded += async (_, _) => await TryAutoLogin();
        }
    }

    private async Task TryAutoLogin()
    {
        if (IsLoginInFlight()) return;   // a manual login is already running
        var key = AppState.Settings.LicenseKey;
        if (string.IsNullOrEmpty(key)) return;

        SetLoading(true);
        LoadingPanel.Visibility = Visibility.Visible;
        LicenseResult result;
        try
        {
            result = await _licenseService.ValidateAsync(key, AppState.Settings.LicenseToken)
                                        .WaitAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            SetLoading(false);
            return;
        }
        catch (Exception ex)
        {
            SetLoading(false);
            if (!_closed) ShowError("Lizenzprüfung nicht möglich: " + ex.Message);
            return;
        }

        if (_closed) return;   // user closed the window while validating → nothing to open

        if (result.IsValid)
        {
            PersistToken(result);
            var main = new MainWindow(result);
            main.Show();
            Close();
        }
        else
        {
            // Saved key no longer valid → stay on login screen
            SetLoading(false);
            ShowError(result.ErrorMessage ?? "Gespeicherte Lizenz ist nicht mehr gültig. Bitte erneut eingeben.");
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => DragMove();

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Application.Current.Shutdown();

    private bool _loginInFlight;
    private bool IsLoginInFlight() => _loginInFlight;

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loginInFlight) return;   // ignore double-clicks during validation
        var key = LicenseKeyBox.Text.Trim();
        if (string.IsNullOrEmpty(key))
        {
            ShowError("Bitte gib deinen Lizenz-Key ein.");
            return;
        }

        _loginInFlight = true;
        SetLoading(true);
        LicenseResult result;
        try
        {
            result = await _licenseService.ValidateAsync(key, AppState.Settings.LicenseToken)
                                        .WaitAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            SetLoading(false);
            return;
        }
        catch (Exception ex)
        {
            SetLoading(false);
            if (!_closed) ShowError("Lizenzprüfung nicht möglich: " + ex.Message);
            return;
        }
        finally { _loginInFlight = false; }
        SetLoading(false);

        if (_closed) return;

        if (result.IsValid)
        {
            // Persist key + signed token for next launch / offline use
            AppState.Settings.LicenseKey = key;
            PersistToken(result);

            var main = new MainWindow(result);
            main.Show();
            Close();
        }
        else
        {
            ShowError(result.ErrorMessage ?? "License validation failed.");
        }
    }

    private void BuyLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    // Save the freshly-issued offline token (only when we actually got one from the server).
    private static void PersistToken(LicenseResult result)
    {
        if (!string.IsNullOrEmpty(result.Token))
            AppState.Settings.LicenseToken = result.Token;
        AppState.SaveSettings();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void SetLoading(bool loading)
    {
        LoginButton.IsEnabled = !loading;
        LoadingPanel.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
    }
}
