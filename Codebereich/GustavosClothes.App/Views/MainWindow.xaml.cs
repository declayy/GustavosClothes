using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Settings;
using GustavosClothes.App.Updater;
using GustavosClothes.License;
using Button = System.Windows.Controls.Button;
using Page = System.Windows.Controls.Page;

namespace GustavosClothes.App.Views;

/// <summary>Implemented by cached pages that must re-pull current project data each time shown.</summary>
public interface IRefreshablePage { void OnShown(); }

public partial class MainWindow : Window
{
    private readonly Dictionary<string, Button> _navButtons;
    // Pages are created once and reused — re-parsing XAML and rebuilding lists on every tab
    // switch was the cause of slow navigation. Refreshable pages re-pull current data on show.
    private readonly Dictionary<string, Page> _pageCache = new();
    private string _activePage = "preview";

    public MainWindow(LicenseResult license)
    {
        InitializeComponent();
        AppState.License = license;

        _navButtons = new()
        {
            ["dashboard"]  = NavDashboard,
            ["drawables"]  = NavDrawables,
            ["preview"]    = NavPreview,
            ["texeditor"]  = NavTexEditor,
            ["embroidery"] = NavEmbroidery,
            ["tattoo"]     = NavTattoo,
            ["build"]      = NavBuild,
            ["settings"]   = NavSettings,
        };

        Helpers.ToastService.Host = ToastHost;   // enable in-app toast notifications

        // Restore the last window size (clamped to the current screen, so it never opens off-screen).
        var s = AppState.Settings;
        if (s.WindowWidth  >= MinWidth  && s.WindowWidth  <= SystemParameters.VirtualScreenWidth)  Width  = s.WindowWidth;
        if (s.WindowHeight >= MinHeight && s.WindowHeight <= SystemParameters.VirtualScreenHeight) Height = s.WindowHeight;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        UserBadge.Text = $"👤 {license.Username}";
        LicenseTierText.Text = license.Tier.ToString().ToUpper();
        LicenseExpiryText.Text = license.ExpiresAt.HasValue
            ? $"Läuft ab {license.ExpiresAt.Value:dd.MM.yyyy}"
            : "Lifetime";

        // Auto-open last project
        if (AppState.Settings.RememberLastProject &&
            !string.IsNullOrEmpty(AppState.Settings.LastProjectPath) &&
            File.Exists(AppState.Settings.LastProjectPath))
        {
            try
            {
                AppState.CurrentProject = Core.Models.ClothProject.Load(AppState.Settings.LastProjectPath);
                AppState.CurrentProject.PruneMissingDrawables();
            }
            catch { }
        }

        // Crash recovery: if an autosave exists that's newer than the last saved project, offer it.
        TryOfferAutosaveRecovery();

        NavigateTo("dashboard");

        // Auto-save every 2 minutes: to the project file if it has one, else to the recovery slot.
        var autosave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        autosave.Tick += (_, _) => AutoSaveTick();
        autosave.Start();

        Instance = this;

        if (!AppState.Settings.FirstRunDone)
        {
            AppState.Settings.FirstRunDone = true;
            AppState.SaveSettings();
            OnboardingOverlay.Visibility = Visibility.Visible;
        }

        if (AppState.Settings.CheckUpdatesOnStartup)
            _ = CheckForUpdatesAsync();

        // Initialize GTA V game file cache in background
        _ = InitGameCacheAsync();

        Closing += MainWindow_Closing;
        SourceInitialized += (_, _) => HookMaximizeFix();
        StateChanged += (_, _) => UpdateMaxGlyph();
        UpdateMaxGlyph();

        // Ctrl+S → save the current project.
        PreviewKeyDown += (_, ev) =>
        {
            if (ev.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SaveCurrentProject();
                ev.Handled = true;
            }
        };
    }

    public static MainWindow? Instance { get; private set; }

    /// <summary>Global footer status line — pages report their last action here.</summary>
    public static void SetStatus(string text)
    {
        try { Instance?.Dispatcher.Invoke(() => Instance.GlobalStatusText.Text = text); } catch { }
    }

    private void OnboardingClose_Click(object sender, RoutedEventArgs e)
        => OnboardingOverlay.Visibility = Visibility.Collapsed;

    private void SaveCurrentProject()
    {
        var p = AppState.CurrentProject;
        if (p == null) return;
        if (string.IsNullOrEmpty(p.FilePath))
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            { Filter = "GustavosClothes Projekt (*.gcproj)|*.gcproj", FileName = p.Name };
            if (dlg.ShowDialog() != true) return;
            p.FilePath = dlg.FileName;
        }
        try
        {
            p.Save(p.FilePath!);
            AppState.Settings.LastProjectPath = p.FilePath;
            AppState.SaveSettings();
            Helpers.ToastService.Success("Projekt gespeichert (Strg+S).");
        }
        catch (Exception ex) { Helpers.ToastService.Error("Speichern fehlgeschlagen: " + ex.Message); }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Remember window size/state for next launch.
        try
        {
            AppState.Settings.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal)
            {
                AppState.Settings.WindowWidth  = Width;
                AppState.Settings.WindowHeight = Height;
            }
            AppState.SaveSettings();
        }
        catch { }

        var project = AppState.CurrentProject;
        if (project == null || !project.IsDirty) return;

        var result = MessageBox.Show(
            "Ungespeicherte Änderungen vorhanden. Projekt vor dem Schließen speichern?",
            "Ungespeicherte Änderungen", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel) { e.Cancel = true; return; }
        if (result != MessageBoxResult.Yes) return;

        // Save: reuse the existing path, or prompt for one.
        var path = project.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter   = "GustavosClothes Projekt (*.gcproj)|*.gcproj",
                FileName = project.Name
            };
            if (dlg.ShowDialog() != true) { e.Cancel = true; return; }
            path = dlg.FileName;
        }
        try { project.Save(path); }
        catch (Exception ex)
        {
            MessageBox.Show($"Speichern fehlgeschlagen:\n{ex.Message}\n\nTrotzdem schließen?", "Speichern fehlgeschlagen",
                MessageBoxButton.OKCancel, MessageBoxImage.Error);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (WindowState != WindowState.Maximized) DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();  // routes through MainWindow_Closing so unsaved changes are caught

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // Keep the maximize/restore glyph in sync (Segoe MDL2: E922 maximize, E923 restore).
    private void UpdateMaxGlyph()
    {
        if (MaximizeButton != null)
        {
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "" : "";
            MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "Wiederherstellen" : "Maximieren";
        }
    }

    // A WindowStyle=None window maximizes over the taskbar by default. Constrain the maximized size
    // to the monitor's WORK AREA so the taskbar stays visible.
    private void HookMaximizeFix()
    {
        var src = (System.Windows.Interop.HwndSource?)PresentationSource.FromVisual(this);
        src?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            const int MONITOR_DEFAULTTONEAREST = 0x2;
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                GetMonitorInfo(monitor, ref mi);
                var work = mi.rcWork; var area = mi.rcMonitor;
                mmi.ptMaxPosition.X = work.Left - area.Left;
                mmi.ptMaxPosition.Y = work.Top  - area.Top;
                mmi.ptMaxSize.X     = work.Right  - work.Left;
                mmi.ptMaxSize.Y     = work.Bottom - work.Top;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            NavigateTo(tag);
    }

    private async Task InitGameCacheAsync()
    {
        // Auto-detect the GTA V install on first launch (registry/Steam/Epic/Rockstar/drive scan).
        // This runs on a background thread so a slow drive scan can never freeze the UI.
        if (string.IsNullOrEmpty(AppState.Settings.GtaVFolder))
        {
            var found = await Task.Run(() => Helpers.GtaDetector.Detect());
            if (string.IsNullOrEmpty(found)) return;   // no GTA → preview shows guidance, no spinner
        }

        // GTA folder is known → mark it ready in the UI immediately.
        Dispatcher.Invoke(() =>
        {
            ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
            UserBadge.Text = $"👤 {AppState.License?.Username}  •  GTA V ✓";
        });

        // FAST PATH: an archive already exists → the library loads from disk instantly and the preview
        // reads its files directly. DEFER the slow full RPF scan until it's actually needed (opening the
        // 3D preview, or re-extracting via "GTA V laden"). This makes every launch after the first one
        // instant instead of waiting 1–2 min for the scan.
        if (ArchiveService.HasUsableArchive())
            return;

        ProjectNameText.Text = "GTA-V-Dateien werden geladen …";
        var progress = new Progress<string>(msg =>
            Dispatcher.Invoke(() => ProjectNameText.Text = $"GTA V: {msg}"));

        await GameCacheService.InitializeAsync(progress);

        Dispatcher.Invoke(() =>
            ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt");
    }

    // ── Auto-save / crash recovery ───────────────────────────────────────────

    private static string AutosavePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "autosave.gcproj");

    private void AutoSaveTick()
    {
        try
        {
            var p = AppState.CurrentProject;
            if (p == null || !p.IsDirty) return;
            if (!string.IsNullOrEmpty(p.FilePath))
            {
                p.Save(p.FilePath);
                Helpers.ToastService.Info("Projekt automatisch gespeichert.");
            }
            else
            {
                // Unsaved project → recovery slot (keeps IsDirty so the user still saves properly).
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(p, Newtonsoft.Json.Formatting.Indented);
                Directory.CreateDirectory(Path.GetDirectoryName(AutosavePath)!);
                File.WriteAllText(AutosavePath, json);
            }
        }
        catch { }
    }

    private void TryOfferAutosaveRecovery()
    {
        try
        {
            if (!File.Exists(AutosavePath)) return;
            var r = MessageBox.Show(
                "Es wurde eine automatische Sicherung eines UNGESPEICHERTEN Projekts gefunden\n" +
                "(vermutlich von einem Absturz).\n\nWiederherstellen?",
                "Wiederherstellung", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes)
            {
                AppState.CurrentProject = Core.Models.ClothProject.Load(AutosavePath);
                AppState.CurrentProject.FilePath = null;   // still unsaved — user picks a real path
                AppState.CurrentProject.IsDirty = true;
            }
            File.Delete(AutosavePath);
        }
        catch { }
    }

    public CodeWalker.GameFiles.GameFileCache? GetCurrentCache()
    {
        if (ContentFrame.Content is Pages.PreviewPage p)
            return p.GetCache();
        return null;
    }

    public void RefreshTitleBar()
    {
        ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
    }

    private async Task CheckForUpdatesAsync()
    {
        var update = await UpdateChecker.CheckAsync();
        // Need a real, directly-downloadable asset — otherwise stay silent (never open a page).
        if (update == null || !update.IsNewer || string.IsNullOrWhiteSpace(update.DownloadUrl)) return;

        var accepted = Dispatcher.Invoke(() => MessageBox.Show(
            $"GustavosClothes v{update.Version} ist verfügbar.\n\n{update.ReleaseNotes}\n\nJetzt installieren?",
            "Update verfügbar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information) == MessageBoxResult.Yes);
        if (!accepted) return;

        // Direct in-app download (no browser, no page) → swap exe → restart.
        var path = await UpdateChecker.DownloadAsync(update);
        if (path == null)
        {
            Dispatcher.Invoke(() => MessageBox.Show(
                "Update-Download fehlgeschlagen. Bitte später erneut versuchen.",
                "Update", MessageBoxButton.OK, MessageBoxImage.Warning));
            return;
        }

        Dispatcher.Invoke(() => UpdateChecker.ApplyAndRestart(path));
    }

    /// <summary>Navigate the shell from anywhere (e.g. the Dashboard quick-start cards).</summary>
    public void GoTo(string tag) => NavigateTo(tag);

    private void NavigateTo(string tag)
    {
        _activePage = tag;

        foreach (var (key, btn) in _navButtons)
        {
            btn.Style = key == tag
                ? (Style)FindResource("NavItemActiveStyle")
                : (Style)FindResource("NavItemStyle");
        }

        // All pages are cached (incl. the 3D preview, which now re-shows its singleton render
        // form on re-navigation) — recreating heavy pages was the cause of slow tab switching.
        bool cacheable = true;

        if (!cacheable || !_pageCache.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "dashboard" => new Pages.DashboardPage(),
                "drawables" => new Pages.DrawablesPage(),
                "preview"   => new Pages.PreviewPage(),
                "embroidery"=> new Pages.EmbroideryPage(),
                "tattoo"    => new Pages.TattooPage(),
                "texeditor" => new Pages.TextureEditorPage(),
                "build"     => new Pages.BuildPage(),
                "settings"  => new Pages.SettingsPage(),
                _ => null
            };
            if (page != null && cacheable) _pageCache[tag] = page;
        }

        if (page != null)
        {
            // Reused pages re-pull the current project's data so nothing is stale.
            (page as IRefreshablePage)?.OnShown();
            ContentFrame.Navigate(page);

            // Subtle fade + slight upward slide on every page change.
            ContentFrame.Opacity = 0;
            ContentFrame.RenderTransform = new System.Windows.Media.TranslateTransform(0, 12);
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1,
                new Duration(TimeSpan.FromMilliseconds(220)))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            var slide = new System.Windows.Media.Animation.DoubleAnimation(12, 0,
                new Duration(TimeSpan.FromMilliseconds(260)))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            ContentFrame.BeginAnimation(System.Windows.Controls.Frame.OpacityProperty, fade);
            ((System.Windows.Media.TranslateTransform)ContentFrame.RenderTransform)
                .BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
        }

        ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
    }

    // ── Title-bar project actions (Project page merged into the header) ──────

    private void ProjectNew_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Neues Projekt anlegen? Ungespeicherte Änderungen gehen verloren.",
                "Neues Projekt", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        AppState.CurrentProject = new Core.Models.ClothProject { Name = "Neues Projekt" };
        RefreshTitleBar();
        NavigateTo(_activePage);   // cached pages re-pull data via OnShown
        Helpers.ToastService.Success("Neues Projekt angelegt.");
    }

    private void ProjectOpen_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        { Filter = "GustavosClothes Projekt (*.gcproj)|*.gcproj", Title = "Projekt öffnen" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            AppState.CurrentProject = Core.Models.ClothProject.Load(dlg.FileName);
            var pruned = AppState.CurrentProject.PruneMissingDrawables();
            AppState.Settings.LastProjectPath = dlg.FileName;
            AppState.SaveSettings();
            RefreshTitleBar();
            NavigateTo(_activePage);
            if (pruned > 0) Helpers.ToastService.Info($"{pruned} fehlende Teil(e) entfernt.");
            Helpers.ToastService.Success("Projekt geöffnet.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Projekt konnte nicht geöffnet werden:\n{ex.Message}", "Fehler",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ProjectSave_Click(object sender, RoutedEventArgs e) => SaveCurrentProject();
}
