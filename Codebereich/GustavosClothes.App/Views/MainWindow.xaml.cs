using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Services.Navigation;
using GustavosClothes.App.Services.Workbench;
using GustavosClothes.App.Settings;
using GustavosClothes.App.Updater;
using GustavosClothes.App.Views.Pages;
using GustavosClothes.License;
using System.Windows.Threading;
using System.Windows.Interop;
using Button = System.Windows.Controls.Button;
using Page = System.Windows.Controls.Page;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using Orientation = System.Windows.Controls.Orientation;
using FontFamily = System.Windows.Media.FontFamily;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace GustavosClothes.App.Views;

/// <summary>Implemented by cached pages that must re-pull current project data each time shown.</summary>
public interface IRefreshablePage { void OnShown(); }

public partial class MainWindow : Window
{
    // Two-level navigation: 7 top category buttons, and a left sub-nav rebuilt per category.
    private readonly Dictionary<string, Button> _topButtons = new();
    private readonly Dictionary<string, Button> _railButtons = new();
    private readonly Dictionary<string, Button> _navButtons = new();   // current left sub-tabs (rebuilt in SelectCategory)
    private string _activeCat = "kleidung";
    // Pages are created once and reused — re-parsing XAML and rebuilding lists on every tab
    // switch was the cause of slow navigation. Refreshable pages re-pull current data on show.
    private readonly Dictionary<string, Page> _pageCache = new();
    private string _activePage = "preview";

    private sealed record SubTab(string Route, string Label, string Icon);
    private sealed record TopCat(string Key, string Title, SubTab[] Tabs);

    // Single Source of Truth delegiert an CategoryRegistry — keine Duplikate mehr.
    private static TopCat[] _cats => CategoryRegistry.All.Select(c => new TopCat(c.Key, c.Title, c.Tabs.Select(t => new SubTab(t.Route, t.Label, t.Icon)).ToArray())).ToArray();

    public MainWindow(LicenseResult license)
    {
        InitializeComponent();
        AppState.License = license;

        _topButtons["kleidung"]  = TopKleidung;
        _topButtons["tattoo"]    = TopTattoo;
        _topButtons["fahrzeuge"] = TopFahrzeuge;
        _topButtons["flugzeuge"] = TopFlugzeuge;
        _topButtons["archiv"]    = TopArchiv;
        _topButtons["waffen"]    = TopWaffen;
        _topButtons["boote"]     = TopBoote;
        _topButtons["mlo"]       = TopMlo;

        // The persistent category rail was removed — category switching goes through the dashboard.
        // (_railButtons stays empty; the highlight loops over it are harmless no-ops.)

        Helpers.ToastService.Host = ToastHost;   // enable in-app toast notifications

        // Restore the last window size (clamped to the current screen, so it never opens off-screen).
        var s = AppState.Settings;
        if (s.WindowWidth  >= MinWidth  && s.WindowWidth  <= SystemParameters.VirtualScreenWidth)  Width  = s.WindowWidth;
        if (s.WindowHeight >= MinHeight && s.WindowHeight <= SystemParameters.VirtualScreenHeight) Height = s.WindowHeight;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        // TODO: UserBadge and ProjectNameText moved to TopBar - integrate later
        // UserBadge.Text = license.Username;
        // LicenseTierText.Text = license.Tier.ToString().ToUpper();
        // LicenseExpiryText.Text = license.ExpiresAt.HasValue
        //     ? $"Läuft ab {license.ExpiresAt.Value:dd.MM.yyyy}"
        //     : "Lifetime";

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

        EnterDashboard();   // land on the dashboard main menu; categories are entered from there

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
            if (ev.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (ContentFrame.Content is DashboardPage dashboard)
                    dashboard.FocusSearch();
                else
                {
                    EnterDashboard();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ContentFrame.Content is DashboardPage page) page.FocusSearch();
                    }), DispatcherPriority.Loaded);
                }
                ev.Handled = true;
                return;
            }
            if (ev.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SaveCurrentProject();
                ev.Handled = true;
            }
        };
    }

    public static MainWindow? Instance { get; private set; }
    public string GetActiveCategory() => _activeCat;
    public string GetActiveRoute() => _activePage;
    public void NavigateToPublic(string route) => NavigateTo(route);

    /// <summary>Global footer status line — pages report their last action here.</summary>
    public static void SetStatus(string text)
    {
        // TODO: GlobalStatusText removed from UI (footer removed) - implement alternative status display if needed
        // try { Instance?.Dispatcher.Invoke(() => Instance.GlobalStatusText.Text = text); } catch { }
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
            var retry = MessageBox.Show($"Speichern fehlgeschlagen:\n{ex.Message}\n\nTrotzdem schließen?", "Speichern fehlgeschlagen",
                MessageBoxButton.OKCancel, MessageBoxImage.Error);
            if (retry == MessageBoxResult.Cancel) e.Cancel = true;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (e.ButtonState == MouseButtonState.Pressed && WindowState != WindowState.Maximized)
            DragMove();
    }

    private void ToggleMenu_Click(object sender, RoutedEventArgs e)
        => CategoryRail.Visibility = CategoryRail.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;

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

    // A WindowStyle=None window would clip its maximized size oddly; pin it to the FULL monitor rect
    // so the app runs as a true immersive fullscreen (covering the taskbar).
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
                // Full monitor rect (incl. taskbar) => true immersive fullscreen.
                var area = mi.rcMonitor;
                mmi.ptMaxPosition.X = 0;
                mmi.ptMaxPosition.Y = 0;
                mmi.ptMaxSize.X     = area.Right  - area.Left;
                mmi.ptMaxSize.Y     = area.Bottom - area.Top;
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

    // ── Two-level navigation ────────────────────────────────────────────────
    private void TopCat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string key)
        {
            if (key == "kleidung") EnterCategory(key);
            else SelectCategory(key);
        }
    }

    /// <summary>Activate a top category: highlight it, rebuild the left sub-nav, and (optionally)
    /// open its first tab.</summary>
    private void SelectCategory(string key, bool navigate = true)
    {
        var cat = Array.Find(_cats, c => c.Key == key);
        if (cat == null) return;
        _activeCat = key;
        ShellContextText.Text = $"{cat.Title}  /  WORKBENCH";

        foreach (var (k, btn) in _topButtons)
            btn.Style = (Style)FindResource(k == key ? "TopCatActiveStyle" : "TopCatStyle");
        foreach (var (k, btn) in _railButtons)
            btn.Style = (Style)FindResource(k == key ? "RailCategoryActiveStyle" : "RailCategoryStyle");

        TopSubTabs.Children.Clear();
        _navButtons.Clear();
        foreach (var t in cat.Tabs)
        {
            var btn = MakeNavButton(t);
            TopSubTabs.Children.Add(btn);
            _navButtons[t.Route] = btn;   // routes are unique within one category
        }
        // The old left rail is gone: single-tool categories (tattoo, clothing) show no sub-nav at all;
        // multi-tool categories get a slim horizontal strip above the content.
        SubTabBar.Visibility = cat.Tabs.Length > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (navigate && cat.Tabs.Length > 0) NavigateTo(cat.Tabs[0].Route);
    }

    // ── Dashboard main-menu ↔ category flow ─────────────────────────────────────
    /// <summary>Show the full-screen dashboard main menu (hides the category bar + sub-nav).</summary>
    public void EnterDashboard()
    {
        _activeCat = "";
        ShellContextText.Text = "DASHBOARD";
        CategoryItems.Visibility = Visibility.Collapsed;
        CategoryRail.Visibility = Visibility.Collapsed;
        SubNav.Visibility = Visibility.Collapsed;
        SubNavColDef.Width = new GridLength(0);
        System.Windows.Controls.Grid.SetColumn(ContentHost, 0);
        System.Windows.Controls.Grid.SetColumnSpan(ContentHost, 2);
        NavigateTo("dashboard");
    }

    /// <summary>Enter a category from the dashboard: restore the chrome and open its first tool.</summary>
    public void EnterCategory(string key)
    {
        _activeCat = key;
        ShellContextText.Text = $"{key.ToUpperInvariant()}  /  WORKBENCH";
        foreach (var (category, button) in _topButtons)
            button.Style = (Style)FindResource(category == key ? "TopCatActiveStyle" : "TopCatStyle");
        foreach (var (category, button) in _railButtons)
            button.Style = (Style)FindResource(category == key ? "RailCategoryActiveStyle" : "RailCategoryStyle");
        CategoryItems.Visibility = Visibility.Collapsed;
        // The left sidebar is removed for EVERY category — content is always full-width and any
        // multi-tool sub-nav lives in the horizontal strip (see SelectCategory). Back to the dashboard
        // is the top-bar menu button.
        CategoryRail.Visibility = Visibility.Collapsed;
        SubNav.Visibility = Visibility.Collapsed;
        SubNavColDef.Width = new GridLength(0);
        System.Windows.Controls.Grid.SetColumn(ContentHost, 0);
        System.Windows.Controls.Grid.SetColumnSpan(ContentHost, 2);
        if (key == "kleidung")
        {
            // Clothing lands DIRECTLY on the 3D Anprobe (Preview) — 3D left, variant archive right.
            SelectCategory(key, navigate: false);
            NavigateTo("preview");
            return;
        }
        SelectCategory(key);
    }

    private void BackToDashboard_Click(object sender, RoutedEventArgs e) => EnterDashboard();

    // ── Auto-hiding top bar: reveal when the pointer touches the top edge, hide on leave ──────────
    private bool _topBarShown;

    private void Root_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.GetPosition(this).Y <= 4) RevealTopBar();
    }

    private void TopBar_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideTopBar();

    private void RevealTopBar()
    {
        if (_topBarShown) return;
        _topBarShown = true;
        AnimateTopBar(0, 0.18);
    }

    private void HideTopBar()
    {
        if (!_topBarShown) return;
        _topBarShown = false;
        AnimateTopBar(-60, 0.22);
    }

    private void AnimateTopBar(double toY, double seconds)
    {
        var anim = new System.Windows.Media.Animation.DoubleAnimation(toY, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };
        TopBarT.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, anim);
    }

    private Button MakeNavButton(SubTab t)
    {
        var btn = new Button { Style = (Style)FindResource("NavItemStyle"), Tag = t.Route };
        btn.Click += Nav_Click;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new System.Windows.Shapes.Path
        {
            Data = (System.Windows.Media.Geometry)FindResource(t.Icon),
            Width = 18,
            Height = 18,
            Stretch = System.Windows.Media.Stretch.Uniform,
            StrokeThickness = 1.6,
            StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
            StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
            StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
            Margin = new Thickness(4, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(Button) },
        });
        sp.Children.Add(icon);
        sp.Children.Add(new TextBlock { Text = t.Label, VerticalAlignment = VerticalAlignment.Center });
        btn.Content = sp;
        return btn;
    }

    private Button MakeCategoryRailButton(TopCat cat)
    {
        var button = new Button
        {
            Style = (Style)FindResource("RailCategoryStyle"),
            Tag = cat.Key,
            ToolTip = cat.Title
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"Kategorie {cat.Title} öffnen");
        button.Click += TopCat_Click;

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var iconKey = cat.Tabs.FirstOrDefault()?.Icon ?? "IcArchive";
        panel.Children.Add(new System.Windows.Shapes.Path
        {
            Data = (System.Windows.Media.Geometry)FindResource(iconKey),
            Width = 16,
            Height = 16,
            Stretch = System.Windows.Media.Stretch.Uniform,
            Stroke = (System.Windows.Media.Brush)FindResource("BrandAccentBrush"),
            StrokeThickness = 1.5,
            Margin = new Thickness(0, 0, 10, 0)
        });
        panel.Children.Add(new TextBlock { Text = cat.Title, VerticalAlignment = VerticalAlignment.Center });
        button.Content = panel;
        return button;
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
            // TODO: ProjectNameText moved to TopBar - integrate later
            // ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
            // UserBadge.Text = $"{AppState.License?.Username}  ·  GTA V bereit";
        });

        // An archive already exists → the library loads from disk instantly. Still PRE-WARM the 3D
        // renderer's game cache in the BACKGROUND now (while the user is on the dashboard), so opening
        // a 3D area later is instant instead of the first entry paying the 1–2 min RPF scan. The scan
        // is process-bound (can't persist across restarts without the native index — engine stage 2),
        // so warming it here is the best we can do; InitializeAsync is idempotent, so PreviewPage's
        // own call just awaits this same task.
        if (ArchiveService.HasUsableArchive())
        {
            _ = GameCacheService.InitializeAsync();   // fire-and-forget warm-up; no progress spam
            return;
        }

        // TODO: ProjectNameText moved to TopBar - integrate later
        // ProjectNameText.Text = "GTA-V-Dateien werden geladen …";
        var progress = new Progress<string>(msg =>
            Dispatcher.Invoke(() => { /* ProjectNameText.Text = $"GTA V: {msg}" */ }));

        await GameCacheService.InitializeAsync(progress);

        Dispatcher.Invoke(() =>
            { /* ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt" */ });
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
            try { File.Delete(AutosavePath); }
            catch (Exception ex)
            {
                Helpers.ToastService.Error("Automatische Sicherung konnte nicht entfernt werden: " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            Helpers.ToastService.Error("Automatische Wiederherstellung fehlgeschlagen: " + ex.Message);
        }
    }

    public CodeWalker.GameFiles.GameFileCache? GetCurrentCache()
    {
        if (ContentFrame.Content is Pages.PreviewPage p)
            return p.GetCache();
        return null;
    }

    public void RefreshTitleBar()
    {
        // TODO: ProjectNameText moved to TopBar - integrate later
        // ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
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

    /// <summary>Archive launchpad: open an asset directly in the right editing studio, model pre-selected.</summary>
    public void OpenAssetInStudio(string category, string? model)
    {
        switch (category)
        {
            case "clothing": NavigateTo("clothing_workbench"); break;
            case "vehicle":  Pages.SkinEditorPage.PendingModel = model; NavigateTo("cat_vehicles"); break;
            case "aircraft": Pages.SkinEditorPage.PendingModel = model; NavigateTo("cat_air"); break;
            case "boat":     Pages.SkinEditorPage.PendingModel = model; NavigateTo("cat_boats"); break;
            case "weapon":   Pages.SkinEditorPage.PendingModel = model; NavigateTo("cat_weapons"); break;
            case "mlo":      NavigateTo("cat_mlo"); break;
        }
    }

    /// <summary>Open the MLO/prop retexture editor pre-loaded with a model (from the MLO studio).</summary>
    public void OpenPropRetexture(string model)
    {
        Pages.SkinEditorPage.PendingModel = model;
        NavigateTo("mlo_retex");
    }

    private void NavigateTo(string tag)
    {
        // If the target route isn't in the CURRENT category's sub-nav, switch to its owning category
        // first (so e.g. a page's GoTo("cat_weapons") also flips the top bar). Shared routes like
        // "build" that already exist in the current sub-nav keep us where we are.
        if (!_navButtons.ContainsKey(tag))
        {
            var owner = Array.Find(_cats, c => Array.Exists(c.Tabs, t => t.Route == tag));
            if (owner != null && owner.Key != _activeCat)
                SelectCategory(owner.Key, navigate: false);
        }

        _activePage = tag;
        if (!string.IsNullOrWhiteSpace(_activeCat))
            ShellContextText.Text = $"{_activeCat.ToUpperInvariant()}  /  {tag.ToUpperInvariant()}";

        foreach (var (route, btn) in _navButtons)
        {
            btn.Style = route == tag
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
                "categories" => new Pages.CategoryHubPage(),
                "archive"          => new Pages.ArchivePage("files"),   // single archive page; category via in-page dropdown
                "archive_clothing" => new Pages.ArchivePage("clothing"),
                "archive_vehicle"  => new Pages.ArchivePage("vehicle"),
                "archive_aircraft" => new Pages.ArchivePage("aircraft"),
                "archive_boat"     => new Pages.ArchivePage("boat"),
                "archive_weapon"   => new Pages.ArchivePage("weapon"),
                "archive_mlo"      => new Pages.ArchivePage("mlo"),
                "archive_files"    => new Pages.ArchivePage("files"),
                "archive_tattoos"  => new Pages.ArchivePage("tattoos"),
                // Studio-first flow (new UI): the category lands on the 3D + image-archive studio;
                // the texture editor is reached from a card's context menu / button (its edit_* route).
                "cat_vehicles" => new Pages.AssetStudioPage(Helpers.AssetCategory.Vehicle, "edit_vehicles", "IcCar",
                    "FAHRZEUG-STUDIO", "Fahrzeug wählen · in 3D ansehen · Rechtsklick: bearbeiten", "FAHRZEUGE"),
                "cat_air" => new Pages.AssetStudioPage(Helpers.AssetCategory.Aircraft, "edit_air", "IcPlane",
                    "FLUGZEUG-STUDIO", "Flugzeug wählen · in 3D ansehen · Rechtsklick: bearbeiten", "FLUGZEUGE"),
                "cat_boats" => new Pages.AssetStudioPage(Helpers.AssetCategory.Boat, "edit_boats", "IcBoat",
                    "BOOT-STUDIO", "Boot wählen · in 3D ansehen · Rechtsklick: bearbeiten", "BOOTE"),
                "cat_weapons" => new Pages.AssetStudioPage(Helpers.AssetCategory.Weapon, "edit_weapons", "IcWeapon",
                    "WAFFEN-STUDIO", "Waffe wählen · in 3D ansehen · Rechtsklick: bearbeiten", "WAFFEN"),

                "edit_vehicles" => new Pages.SkinEditorPage(Helpers.AssetCategory.Vehicle,
                    GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcCar",
                    "FAHRZEUG-LIVERY-EDITOR", "Fahrzeug aus GTA · Textur laden · malen · Livery-Resource",
                    "1 · FAHRZEUG (GTA-ARCHIV)", "gae_vehiclelivery"),
                "edit_air" => new Pages.SkinEditorPage(Helpers.AssetCategory.Aircraft,
                    GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcPlane",
                    "FLUGZEUG-LIVERY-EDITOR", "Flugzeug aus GTA · Textur laden · malen · Livery-Resource",
                    "1 · FLUGZEUG (GTA-ARCHIV)", "gae_aircraftlivery"),
                "edit_boats" => new Pages.SkinEditorPage(Helpers.AssetCategory.Boat,
                    GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Vehicle, "IcBoat",
                    "BOOT-CAMO-EDITOR", "Boot aus GTA · Textur laden · malen · Camo-Resource",
                    "1 · BOOT (GTA-ARCHIV)", "gae_boatcamo"),
                "edit_weapons" => new Pages.SkinEditorPage(Helpers.AssetCategory.Weapon,
                    GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Weapon, "IcWeapon",
                    "WAFFENSKIN-EDITOR", "Waffe aus GTA · Textur laden · malen · Skin-Resource",
                    "1 · WAFFE (GTA-ARCHIV)", "gae_weaponskin"),
                "cat_mlo" => new Pages.MloStudioPage(),
                "mlo_retex" => new Pages.SkinEditorPage(Helpers.AssetCategory.Mlo,
                    GustavosAssetEditor.Studios.ResourceKit.ResourceKind.Generic, "IcMlo",
                    "MLO / PROP-RETEXTURE", "Objekt aus GTA · Textur laden · malen · Retexture-Resource",
                    "1 · OBJEKT (GTA-ARCHIV)", "gae_mlo_retex"),
                "dashboard" => new Pages.DashboardPage(),
                "clothing_workbench" => new Pages.ClothingWorkbenchPage(),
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

        // TODO: ProjectNameText moved to TopBar - integrate later
        // ProjectNameText.Text = AppState.CurrentProject?.Name ?? "Kein Projekt";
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
