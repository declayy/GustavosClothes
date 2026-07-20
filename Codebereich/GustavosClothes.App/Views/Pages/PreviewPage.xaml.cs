using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CodeWalker;
using CodeWalker.GameFiles;
using GustavosClothes.App.Helpers;
using GustavosClothes.App.Settings;
using GustavosClothes.Core.Models;
using WinForms = System.Windows.Forms;

namespace GustavosClothes.App.Views.Pages;

public partial class PreviewPage : Page
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    private Window? _mainWindow;
    private IntPtr _mainHwnd;
    private System.Windows.Threading.DispatcherTimer? _syncTimer;
    // Process-wide singleton top-level preview window
    private static CustomPedsForm? s_pedsForm;
    private static bool s_creating;

    private CustomPedsForm? _pedsForm => s_pedsForm;
    private bool _initialized;
    private bool _gtaFolderSet;
    private bool _pageLoaded;

    /// <summary>
    /// Closes and disposes the singleton preview form (and its DirectX render loop) on app exit.
    /// The real form lives HERE (not in the superseded PedPreviewHost), so App.OnExit must call
    /// this to tear the CodeWalker/DX render thread down gracefully before the process exits.
    /// </summary>
    public static void ShutdownPreview()
    {
        var f = s_pedsForm;
        s_pedsForm = null;
        if (f is null || f.IsDisposed) return;
        try
        {
            if (f.InvokeRequired)
                f.Invoke(new Action(() => { try { f.Close(); f.Dispose(); } catch { } }));
            else { f.Close(); f.Dispose(); }
        }
        catch { }
    }

    public PreviewPage()
    {
        InitializeComponent();
        Loaded   += PreviewPage_Loaded;
        Unloaded += PreviewPage_Unloaded;
        ShowLoading("3D-Vorschau wird vorbereitet …");
    }

    private void PreviewPage_Loaded(object sender, RoutedEventArgs e)
    {
        _pageLoaded = true;
        // Preserve the user's place (category / search / selected part) across the reload, so leaving
        // to Build and coming back no longer resets the browser ("muss alles neu auswählen"). The list
        // is still rebuilt, so newly added items appear. The worn ped (static) persists regardless.
        var prevCat    = (CategoryFilter?.SelectedItem as CategoryItem)?.Type;
        var prevSearch = SearchBox?.Text;
        var prevSelPath = _selectedDrawable?.FilePath;
        LoadDrawables();
        RefreshOutfits();
        RestoreBrowserState(prevCat, prevSearch, prevSelPath);
        if (_initialized && s_pedsForm is { IsDisposed: false })
        {
            // Cached page shown again → the form was hidden on unload; bring it back.
            HideLoading();
            try { s_pedsForm.Show(); HookOverlay(); RepositionOverlay(); ApplyTransparentBackground(); } catch { }
            return;
        }
        if (GameCacheService.IsReady) { TryInitPreview(); return; }
        EnsureGtaThenInit();
    }

    private void PreviewPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _syncTimer?.Stop();
        EndAllSessions(bake: true);   // keep any in-progress edits when leaving the page
        try
        {
            if (s_pedsForm is { IsDisposed: false })
            {
                s_pedsForm.ClearLiveTexturePath();
                s_pedsForm.BeginInvoke(new Action(() => s_pedsForm.Hide()));
            }
        }
        catch { }
    }

    private void OnCacheReady(object? sender, EventArgs e)
    {
        GameCacheService.CacheReady -= OnCacheReady;
        Dispatcher.Invoke(() => { LoadDrawables(); TryInitPreview(); });
    }

    private void TryInitPreview()
    {
        if (_initialized || !_pageLoaded || !GameCacheService.IsReady) return;
        EnsureGtaFolder();
        InitPreview();
    }

    // Resolve the GTA V folder (saved → auto-detect) WITHOUT ever blocking the UI thread, then
    // start the cache. If no install can be found, show a clear call-to-action instead of an
    // endless spinner (the "first launch hangs on Loading…" bug on machines without auto-detect).
    private bool _resolvingGta;
    private async void EnsureGtaThenInit()
    {
        if (_resolvingGta || _initialized) return;
        _resolvingGta = true;
        try
        {
            if (string.IsNullOrEmpty(AppState.Settings.GtaVFolder))
            {
                ShowLoading("Suche GTA V-Installation …");
                var found = await Task.Run(() => GtaDetector.Detect());   // background: never freezes
                if (string.IsNullOrEmpty(found)) { ShowGtaNeeded(); return; }
            }

            GameCacheService.CacheReady -= OnCacheReady;
            GameCacheService.CacheReady += OnCacheReady;
            if (GameCacheService.IsReady) { OnCacheReady(null, EventArgs.Empty); return; }

            if (ArchiveService.HasUsableArchive())
            {
                // Archive already extracted → library is ready, 3D renderer loads silently.
                // No progress overlay spam (hundreds of Dispatcher.Invoke calls per RPF file blocked
                // the scan thread AND caused constant UI redraws). Static message; renderer appears
                // automatically via OnCacheReady once the background scan finishes.
                ShowLoading("3D-Vorschau wird im Hintergrund geladen …");
                _ = GameCacheService.InitializeAsync();
                return;
            }

            // No archive yet (first launch / cleared): show live progress so the user knows why
            // the app is busy — expected to take 1–2 min on a cold start.
            ShowLoading("Lade GTA V-Dateien …");
            _ = GameCacheService.InitializeAsync(
                new Progress<string>(msg => Dispatcher.InvokeAsync(() => UpdateLoadingStatus(msg))));
        }
        catch (Exception ex) { ShowGtaNeeded("Fehler beim Laden: " + ex.Message); }
        finally { _resolvingGta = false; }
    }

    private void ShowGtaNeeded(string? msg = null)
    {
        LoadingOverlay.Visibility = Visibility.Collapsed;
        PreviewHost.Visibility    = Visibility.Collapsed;
        PlaceholderPanel.Visibility = Visibility.Visible;
        PlaceholderText.Visibility  = Visibility.Visible;
        PlaceholderText.Text = msg ?? "GTA V wurde nicht automatisch gefunden.\n" +
            "Bitte wähle deinen GTA-V-Installationsordner (enthält GTA5.exe) — danach lädt die Vorschau.";
        GtaPickButton.Visibility = Visibility.Visible;
    }

    private async void GtaPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new WinForms.FolderBrowserDialog { Description = "GTA-V-Ordner wählen (enthält GTA5.exe)" };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
        if (!GtaDetector.IsValid(dlg.SelectedPath))
        {
            MessageBox.Show("In diesem Ordner wurde keine GTA5.exe gefunden. Bitte den richtigen GTA-V-Ordner wählen.",
                "Ungültiger Ordner", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        GTAFolder.SetGTAFolder(dlg.SelectedPath);
        AppState.Settings.GtaVFolder = dlg.SelectedPath;
        AppState.SaveSettings();
        GameCacheService.Reset();
        GtaPickButton.Visibility = Visibility.Collapsed;
        await Task.Yield();
        EnsureGtaThenInit();
    }

    // ── Loading overlay ─────────────────────────────────────────────────────────

    private void ShowLoading(string status)
    {
        LoadingOverlay.Visibility   = Visibility.Visible;
        PlaceholderPanel.Visibility = Visibility.Collapsed;
        PreviewHost.Visibility      = Visibility.Collapsed;
        LoadingStatusText.Text      = status;
        AnimateProgress(0);
    }

    private void HideLoading()
    {
        LoadingOverlay.Visibility   = Visibility.Collapsed;
        PlaceholderPanel.Visibility = Visibility.Collapsed;
        PreviewHost.Visibility      = Visibility.Visible;
        // Reposition once the render region is laid out
        Dispatcher.InvokeAsync(RepositionOverlay,
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateLoadingStatus(string msg)
    {
        LoadingStatusText.Text = msg;
        AnimateProgress(Math.Min(ProgressBar.Width + 2, 252));
    }

    private void AnimateProgress(double width)
    {
        var anim = new System.Windows.Media.Animation.DoubleAnimation(
            width, TimeSpan.FromMilliseconds(300));
        ProgressBar.BeginAnimation(WidthProperty, anim);
    }

    private void BringToFront_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (s_pedsForm is { IsDisposed: false })
                s_pedsForm.BeginInvoke(new Action(() => { s_pedsForm.Show(); s_pedsForm.BringToFront(); }));
        }
        catch { }
    }

    // ── GTA V folder ────────────────────────────────────────────────────────────

    private void EnsureGtaFolder()
    {
        // At this point the cache is ready, so a valid folder is already set. Just confirm it —
        // never pop a modal dialog here (that previously blocked the UI thread during init).
        _gtaFolderSet = !string.IsNullOrEmpty(AppState.Settings.GtaVFolder)
                        && GtaDetector.IsValid(AppState.Settings.GtaVFolder);
    }

    public CodeWalker.GameFiles.GameFileCache? GetCache()
        => GameCacheService.IsReady ? GameCacheService.Cache : null;

    // ── Renderer init: separate top-level window (reliable, no airspace issues) ──

    private void InitPreview()
    {
        if (!_gtaFolderSet) return;

        try
        {
            // Reuse the existing singleton window if alive
            if (s_pedsForm is { IsDisposed: false })
            {
                _initialized = true;
                HideLoading();
                try { s_pedsForm.Show(); HookOverlay(); RepositionOverlay(); ApplyTransparentBackground(); } catch { }
                return;
            }

            if (s_creating) return;
            s_creating = true;

            CustomPedsForm.SharedCache = GameCacheService.Cache;

            // Borderless overlay window positioned exactly over the WPF render region.
            // TopMost keeps it above the app (reliable, no crash-prone Win32 owner re-parenting).
            s_pedsForm = new CustomPedsForm
            {
                FormBorderStyle = WinForms.FormBorderStyle.None,
                StartPosition   = WinForms.FormStartPosition.Manual,
                ShowInTaskbar   = false,
                TopMost         = true,
                Width           = 800,
                Height          = 600,
            };
            s_pedsForm.Show();
            _initialized = true;
            StyleStatusStripDark(s_pedsForm);   // the embedded form's WinForms status bar was a glaring white strip

            // Make it owned by the main window (stays above, minimizes/closes together)
            HookOverlay();
            RepositionOverlay();

            ShowLoading("DirectX-Renderer wird gestartet …");

            var startTime = DateTime.Now;
            var msgs = new[]
            {
                "DirectX-Renderer wird gestartet …",
                "GTA-V-Ped-Modell wird geladen …",
                "Shader werden angewendet …",
                "Gleich fertig …"
            };

            int attempts = 0;
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            timer.Tick += (_, _) =>
            {
                attempts++;
                UpdateLoadingStatus(msgs[Math.Min(attempts / 3, msgs.Length - 1)]);
                AnimateProgress(Math.Min(attempts * 5, 252));

                var elapsed = (DateTime.Now - startTime).TotalSeconds;
                if (elapsed >= 2.0 && _pedsForm?.Renderer != null
                    && _pedsForm.formopen && !_pedsForm.isLoading)
                {
                    timer.Stop();
                    s_creating = false;
                    AnimateProgress(280);
                    HideLoading();
                    try
                    {
                        ApplyHighQualityRender();               // richer, closer-to-ingame lighting

                        // Pre-warm the FEMALE ped first (load it, then load male for display). The
                        // female skeleton .yft loads from the game cache asynchronously; doing it here
                        // — while the cache content thread is actively working at startup — caches it
                        // so the first male→female switch is instant instead of timing out to an empty
                        // ped. Best-effort; the switch still has its own retry as a fallback.
                        try
                        {
                            _pedsForm.PedModel = "mp_f_freemode_01";
                            lock (_pedsForm.Renderer.RenderSyncRoot)
                                _pedsForm.LoadPed("mp_f_freemode_01");
                        }
                        catch { }

                        _pedsForm.PedModel = "mp_m_freemode_01";
                        // Lock the render thread out during the initial ped load too (same race as the
                        // sex switch — SelectedPed.Init mutates what the renderer reads each frame).
                        lock (_pedsForm.Renderer.RenderSyncRoot)
                        {
                            _pedsForm.LoadPed("mp_m_freemode_01"); // explicit — LoadPed() ignores PedModel field
                            _pedsForm.SetComponentPublic(2, 15);   // default hair = hair_015_u
                        }
                    }
                    catch { }
                }
                else if (attempts > 150)
                {
                    timer.Stop();
                    s_creating = false;
                    HideLoading();
                }
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            PlaceholderText.Text       = $"3D Preview unavailable: {ex.Message}";
            PlaceholderText.Visibility = Visibility.Visible;
        }
    }

    // Push the CodeWalker renderer toward in-game look: HDR tonemapping, self-shadowing, crisp
    // textures, and a fixed flattering studio light (independent of the timecycle, which isn't
    // loaded in a clothing-only session). Wrapped in try/catch so an unsupported field never breaks.
    private void ApplyHighQualityRender()
    {
        try
        {
            var r = _pedsForm?.Renderer;
            if (r?.shaders == null) return;

            // SAFE settings only. HDR/shadows need render targets the lightweight ped form doesn't
            // set up and can hang the render loop, so they are intentionally NOT enabled here.
            r.shaders.AnisotropicFiltering = true;  // sharp textures at grazing angles
            r.shaders.wireframe            = false;

            // Chroma-key transparency: the ped renders on the app's background artwork (GC_BG)
            // instead of a solid box. Falls back gracefully if the OS refuses the layered style.
            ApplyTransparentBackground();
        }
        catch { }
    }

    // Default OFF: the see-through (chroma-key) mode makes the preview a LAYERED child window, which
    // the DWM drops/recomposites when the app loses focus or is partly minimized — the preview then
    // "disappears" until you click back. Solid background = a normal child window = rock-stable.
    // Still available as an opt-in toggle for the see-through look.
    private static bool s_transparentBg = true;
    private static int  s_bgMode = 0;   // 0 = transparent; 1-4 = solid studio colours
    private void ApplyTransparentBackground()
    {
        // Re-apply the user's chosen background mode (not just transparent/dark) so it survives a
        // page re-navigation instead of snapping back to the default.
        try { _pedsForm?.GcSetBackground(s_bgMode); } catch { }
    }

    // CodeWalker's CustomPedsForm ships a default light-grey WinForms StatusStrip ("Ready … Fps")
    // that sits at the bottom of the embedded 3D view and reads as an ugly white bar against our
    // dark UI. We can't overlay WPF on the airspace, so we re-skin the strip flat-dark instead —
    // keeps the live FPS/geometry stats but makes it look native to the app.
    private static void StyleStatusStripDark(System.Windows.Forms.Form form)
    {
        try
        {
            var bg   = System.Drawing.Color.FromArgb(0x10, 0x10, 0x17);
            var fg   = System.Drawing.Color.FromArgb(0x9B, 0x99, 0xC4);
            foreach (System.Windows.Forms.Control c in form.Controls)
            {
                if (c is not System.Windows.Forms.StatusStrip ss) continue;
                ss.SizingGrip = false;                       // drop the corner grip dots
                ss.BackColor  = bg;
                ss.ForeColor  = fg;
                ss.RenderMode = System.Windows.Forms.ToolStripRenderMode.Professional;
                ss.Renderer   = new System.Windows.Forms.ToolStripProfessionalRenderer(new DarkStatusColors()) { RoundedEdges = false };
                foreach (System.Windows.Forms.ToolStripItem it in ss.Items)
                {
                    it.BackColor = bg;
                    it.ForeColor = fg;
                }
            }
        }
        catch { }
    }

    // Flat dark colour table so the status strip paints as a solid dark bar (no light gradient).
    private sealed class DarkStatusColors : System.Windows.Forms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Dark = System.Drawing.Color.FromArgb(0x10, 0x10, 0x17);
        public DarkStatusColors() { UseSystemColors = false; }
        public override System.Drawing.Color StatusStripGradientBegin => Dark;
        public override System.Drawing.Color StatusStripGradientEnd   => Dark;
    }

    // ── Overlay positioning (borderless window pinned over the WPF render region) ──

    private void HookOverlay()
    {
        _mainWindow = Window.GetWindow(this) ?? Application.Current.MainWindow;
        if (_mainWindow != null)
            _mainHwnd = new WindowInteropHelper(_mainWindow).Handle;

        // One continuous sync loop handles ALL cases uniformly:
        // move, resize, minimize, alt-tab, z-order, page switch.
        if (_syncTimer == null)
        {
            _syncTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _syncTimer.Tick += (_, _) => SyncOverlay();
        }
        _syncTimer.Start();
    }

    private void SyncOverlay()
    {
        if (s_pedsForm is not { IsDisposed: false }) return;

        bool onPage =
            IsLoaded &&                                   // on the 3D Preview page
            PreviewHost.IsVisible &&
            PreviewHost.ActualWidth > 10 &&
            _mainWindow != null &&
            _mainWindow.WindowState != WindowState.Minimized;

        try
        {
            if (!onPage)
            {
                if (s_pedsForm.Visible) s_pedsForm.Hide();
                return;
            }

            var tl = PreviewHost.PointToScreen(new System.Windows.Point(0, 0));
            var br = PreviewHost.PointToScreen(new System.Windows.Point(PreviewHost.ActualWidth, PreviewHost.ActualHeight));
            int x = (int)tl.X, y = (int)tl.Y;
            int w = Math.Max(1, (int)(br.X - tl.X));
            int h = Math.Max(1, (int)(br.Y - tl.Y));

            // The ped form is a TOPMOST child HWND (WPF/WinForms "airspace"): it floats above EVERY
            // window. Hide it in two cases:
            //  1. Another APP is in front → it would bleed over that app (e.g. a game on the other
            //     monitor sitting between the desktop and our topmost overlay). The obscured window is
            //     usually NOT the foreground one, so a rect-overlap test on the foreground misses it —
            //     hence the process check below instead.
            //  2. One of OUR OWN MODAL dialogs is open (file picker, MessageBox, "Arbeitsauflösung", …).
            //     A modal disables its owner, so IsWindowEnabled(main)==false detects it precisely —
            //     unlike combo-box dropdowns / tooltips, which do NOT disable the owner (so the ped
            //     doesn't flicker when you open a dropdown). Without this, the topmost ped covers the
            //     dialog. The texture/etc. data is applied while the dialog is up and re-renders the
            //     moment the ped is shown again (the DX loop runs continuously), so nothing is lost.
            bool modalOpen = _mainHwnd != IntPtr.Zero && !IsWindowEnabled(_mainHwnd);
            if (!IsAppOrPreviewForeground() || modalOpen)
            {
                if (s_pedsForm.Visible) s_pedsForm.Hide();
                return;
            }

            if (!s_pedsForm.Visible) s_pedsForm.Show();
            if (s_pedsForm.Location.X != x || s_pedsForm.Location.Y != y)
                s_pedsForm.Location = new System.Drawing.Point(x, y);
            if (s_pedsForm.Width != w || s_pedsForm.Height != h)
                s_pedsForm.Size = new System.Drawing.Size(w, h);
        }
        catch { }
    }

    // The ped overlay must hide only when ANOTHER APP is in front (the airspace-bleed case), NOT
    // when one of OUR OWN windows is foreground — otherwise our own dialogs (the texture file
    // picker, the "Textur angewendet" confirmation, etc.) would hide the ped exactly while the user
    // is applying a change, making it look like nothing happened. So: keep visible whenever the
    // foreground window belongs to THIS process; hide only for a different process.
    private bool IsAppOrPreviewForeground()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            if (fg == _mainHwnd || (s_pedsForm != null && fg == s_pedsForm.Handle)) return true;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;   // any window of our own process counts
        }
        catch { return true; }
    }

    private void RepositionOverlay() => SyncOverlay();

    private void RenderRegion_Changed(object sender, SizeChangedEventArgs e) => SyncOverlay();

    // ── Preview settings (animation + lighting) ───────────────────────────────────
    private string SelectedClipTag()
        => (ClipCombo?.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "walk";

    private void WalkAnim_Changed(object sender, RoutedEventArgs e)
    {
        bool on = WalkAnimCheck?.IsChecked == true;
        if (ClipCombo != null) ClipCombo.IsEnabled = on;
        // GcSetAnimation drives SelectedPed.AnimClip directly (no LoadPed), so worn items stay put.
        _pedsForm?.GcSetAnimation(on, SelectedClipTag());
    }

    private void Clip_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (WalkAnimCheck?.IsChecked == true)
            _pedsForm?.GcSetAnimation(true, SelectedClipTag());
    }

    private void Background_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if ((BackgroundCombo?.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag is string tag
            && int.TryParse(tag, out var mode))
        {
            s_bgMode = mode;
            s_transparentBg = mode == 0;
            _pedsForm?.GcSetBackground(mode);
        }
    }

    private void TimeOfDay_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TimeOfDayLabel != null)
        {
            int h = (int)e.NewValue;
            int m = (int)Math.Round((e.NewValue - h) * 60);
            if (m == 60) { m = 0; h = (h + 1) % 24; }
            TimeOfDayLabel.Text = $"{h:D2}:{m:D2}";
        }
        _pedsForm?.GcSetTimeOfDay((float)e.NewValue);
    }

    // ── Drawable list ───────────────────────────────────────────────────────────

    private sealed record CategoryItem(string Label, DrawableType? Type)
    {
        public override string ToString() => Label;   // shown in the (custom-templated) ComboBox
    }

    private List<ClothDrawable> _allSexDrawables = new();
    private Dictionary<string, ClothDrawable> _filenameMap = new(StringComparer.OrdinalIgnoreCase);
    private object? _lastDrawablesProject;
    private int _lastDrawablesSex = -1;
    private int _lastDrawableCount = -1;

    // Ped-panel component indices (comp 0=head, 1=beard, 2=hair, 3=upper, 4=lower, 6=feet)
    private int _pedHairCurrent;
    private int _pedBeardCurrent;
    private int _pedHeadCurrent;
    private int _pedUpperCurrent;
    private int _pedLowerCurrent;
    private int _pedFeetCurrent;

    // Restore the browser to where the user left it after a reload (category, search, highlighted
    // item) so navigating away and back doesn't reset their place.
    private void RestoreBrowserState(DrawableType? cat, string? search, string? selPath)
    {
        if (cat == null && string.IsNullOrEmpty(search) && selPath == null) return;   // genuine first load
        try
        {
            if (!string.IsNullOrEmpty(search) && SearchBox != null && SearchBox.Text != search)
                SearchBox.Text = search;   // triggers ApplyCategoryFilter

            if (cat != null && CategoryFilter?.ItemsSource is IEnumerable<CategoryItem> cats)
            {
                var match = cats.FirstOrDefault(c => c.Type == cat);
                if (match != null) CategoryFilter.SelectedItem = match;   // re-applies the filter
            }

            if (selPath != null && DrawableList?.ItemsSource is IEnumerable<ClothDrawable> list)
            {
                var d = list.FirstOrDefault(x => x.FilePath == selPath);
                if (d != null)
                {
                    _suppressReload = true;             // just re-highlight; don't reload the renderer
                    DrawableList.SelectedItem = d;
                    DrawableList.ScrollIntoView(d);
                    _suppressReload = false;
                }
            }
        }
        catch { }
    }

    private void LoadDrawables(bool forceRebuild = false)
    {
        var project = ProjectState.Current;
        if (project == null) return;

        int sex = SexFilter.SelectedIndex;
        var col = sex == 0 ? project.MaleDrawables : project.FemaleDrawables;
        if (forceRebuild
            || !ReferenceEquals(_lastDrawablesProject, project)
            || _lastDrawablesSex != sex
            || _lastDrawableCount != col.Count)
        {
            _allSexDrawables = col.ToList();
            var fnMap = new Dictionary<string, ClothDrawable>(_allSexDrawables.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var d in _allSexDrawables)
                fnMap[Path.GetFileNameWithoutExtension(d.FilePath)] = d;   // indexer = last-wins, no throw on duplicates
            _filenameMap = fnMap;
            _lastDrawablesProject = project;
            _lastDrawablesSex = sex;
            _lastDrawableCount = col.Count;
            PopulateCategoryFilter();
        }

        ApplyCategoryFilter();
    }

    // Prevents CategoryFilter_Changed from firing ApplyCategoryFilter a second time while
    // PopulateCategoryFilter sets SelectedIndex = 0 (LoadDrawables calls it explicitly after).
    private bool _suppressCategoryChanged;

    private void PopulateCategoryFilter()
    {
        if (CategoryFilter == null) return;

        var seen = new HashSet<DrawableType>();
        foreach (var d in _allSexDrawables) seen.Add(d.Type);
        var sortedTypes = new List<DrawableType>(seen);
        sortedTypes.Sort(static (a, b) => ((int)a).CompareTo((int)b));

        var items = new List<CategoryItem>(sortedTypes.Count + 1) { new("Alle Kategorien", null) };
        foreach (var t in sortedTypes) items.Add(new CategoryItem(t.Label(), t));

        _suppressCategoryChanged = true;
        CategoryFilter.ItemsSource = items;
        CategoryFilter.SelectedIndex = 0;
        _suppressCategoryChanged = false;
    }

    private System.Windows.Threading.DispatcherTimer? _searchDebounce;
    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // Debounce so a big archive isn't re-filtered on every keystroke (smooth typing).
        // Subscribe the handler ONCE at timer creation — avoids remove+add overhead per keystroke.
        if (_searchDebounce == null)
        {
            _searchDebounce = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(220) };
            _searchDebounce.Tick += SearchDebounce_Tick;
        }
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }
    private void SearchDebounce_Tick(object? sender, EventArgs e)
    {
        _searchDebounce?.Stop();
        ApplyCategoryFilter();
    }

    private void ApplyCategoryFilter()
    {
        if (DrawableList == null) return;
        var sel  = (CategoryFilter?.SelectedItem as CategoryItem)?.Type;
        var term = SearchBox?.Text?.Trim();
        bool hasTerm = !string.IsNullOrEmpty(term);

        List<ClothDrawable> items;
        if (sel == null && !hasTerm)
        {
            items = _allSexDrawables;
        }
        else
        {
            items = new List<ClothDrawable>();
            // When a category is active every item has the same type → pre-compute the label match
            // once instead of calling d.Type.Label() (string switch) for every item in the list.
            bool? selLabelMatch = (sel != null && hasTerm)
                ? sel.Value.Label().Contains(term!, StringComparison.OrdinalIgnoreCase)
                : null;

            foreach (var d in _allSexDrawables)
            {
                if (sel != null && d.Type != sel) continue;
                if (hasTerm)
                {
                    bool nameMatch  = d.Name.Contains(term!, StringComparison.OrdinalIgnoreCase);
                    bool labelMatch = selLabelMatch ?? d.Type.Label().Contains(term!, StringComparison.OrdinalIgnoreCase);
                    if (!nameMatch && !labelMatch) continue;
                }
                items.Add(d);
            }
        }
        DrawableList.ItemsSource = items;

        // Re-highlight whatever is currently worn in this category so switching categories and
        // coming back shows you where you were. Use worn.Type == sel.Value (O(1)) instead of
        // items.Contains(worn) (O(n)) — when sel != null only items of that type are in the list.
        if (sel != null && s_loadedByType.TryGetValue(sel.Value, out var wornUnique)
            && _filenameMap.TryGetValue(wornUnique, out var worn)
            && worn.Type == sel.Value)
        {
            _suppressReload = true;
            DrawableList.SelectedItem = worn;
            DrawableList.ScrollIntoView(worn);
            _suppressReload = false;
        }
    }

    private bool _suppressReload;

    private void CategoryFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCategoryChanged) return;
        // Switching category must drop the previous selection — otherwise the texture/build
        // buttons would still act on the old part (the "I'm on Hose but still editing Oberteil" bug).
        ClearInspectorSelection();
        ApplyCategoryFilter();
    }

    // Reset the inspector so its actions are disabled until the user clicks a list item again.
    private void ClearInspectorSelection()
    {
        // Note: edit sessions are intentionally KEPT alive here (multi-part editing across
        // categories). They are only ended on sex change / page leave.
        _selectedDrawable = null;
        _selectedTexIndex = 0;
        if (DrawableList != null) DrawableList.SelectedItem = null;
        EditPsButton.IsEnabled = ApplyPsButton.IsEnabled = ImportTexButton.IsEnabled = false;
        AddToBuildButton.IsEnabled = false;
        HasSkinCheck.IsEnabled = VariantSelector.IsEnabled = VariantDupBtn.IsEnabled = VariantDelBtn.IsEnabled = false;
        _suppressVariantEvent = true; VariantSelector.Items.Clear(); _suppressVariantEvent = false;
        SelectedPartText.Text = "— nichts ausgewählt —";
        SelectedPartMeta.Text = "Wähle links ein Teil aus der Liste.";
    }

    // "Kein Teil": removes the worn item of the chosen category from the ped (vanilla default).
    private void RemoveWorn_Click(object sender, RoutedEventArgs e)
    {
        var target = (CategoryFilter?.SelectedItem as CategoryItem)?.Type
                     ?? (DrawableList.SelectedItem as ClothDrawable)?.Type;
        if (target == null)
        {
            MessageBox.Show("Wähle zuerst eine Kategorie (oder ein Teil), das entfernt werden soll.",
                "Kein Teil", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        RemoveWornCategory(target.Value);
    }

    private void RemoveWornCategory(DrawableType type)
    {
        if (_pedsForm?.Renderer == null || _pedsForm.IsDisposed) return;
        try
        {
            lock (_pedsForm.Renderer.RenderSyncRoot)
            {
                if (s_loadedByType.TryGetValue(type, out var name))
                {
                    if (_pedsForm.LoadedDrawables.TryGetValue(name, out var dr))
                    {
                        _pedsForm.LoadedTextures.Remove(dr);
                        _pedsForm.LoadedDrawables.Remove(name);
                    }
                    s_loadedByType.Remove(type);
                    s_wornDrawable.Remove(type);
                    s_wornVariant.Remove(type);
                }
            }
            // Leave the slot truly empty — no vanilla fallback.
            if (type.IsComponent())
                _pedsForm.HideComponentPublic(type.GetTypeId());
            RefreshWornPanel();
        }
        catch { }
    }

    private bool _switchingSex;
    private System.Windows.Threading.DispatcherTimer? _sexRetry;
    // A pending action to run once the (possibly deferred/async) ped sex switch has finished — e.g.
    // applying a female outfit only AFTER the female ped is loaded, never before (else it gets wiped).
    private Action? _afterSexSwitch;
    // Retry counter for the async game-cache ped load (see DoSexSwitch).
    private int _pedLoadAttempts;

    private void SexFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DrawableList == null) return;
        if (_suppressSexRevert) return;  // programmatic revert after failed switch — skip ped reload
        EndAllSessions(bake: true);   // different ped → finish & close all edit sessions
        ClearInspectorSelection();
        LoadDrawables();
        if (!_initialized || _pedsForm is not { IsDisposed: false }) return;
        ApplySexToPed();
    }

    // Apply the selected sex to the 3D ped. If the preview is mid-load, DEFER (retry) instead of
    // dropping the request — that was why the female ped "often didn't load" when switching.
    private void ApplySexToPed()
    {
        if (_pedsForm is not { IsDisposed: false }) return;

        if (_switchingSex || _pedsForm.isLoading)
        {
            SetLoadStatus("Bitte warten — Preview lädt noch...");
            _sexRetry ??= new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(150) };
            _sexRetry.Tick -= SexRetry_Tick;
            _sexRetry.Tick += SexRetry_Tick;
            _sexRetry.Start();
            return;
        }

        _sexRetry?.Stop();
        DoSexSwitch();
    }

    private void SexRetry_Tick(object? sender, EventArgs e)
    {
        if (_pedsForm is not { IsDisposed: false }) { _sexRetry?.Stop(); return; }
        if (_switchingSex || _pedsForm.isLoading) return; // keep waiting
        _sexRetry?.Stop();
        DoSexSwitch();
    }

    private bool _suppressSexRevert;

    private void DoSexSwitch()
    {
        bool male = SexFilter.SelectedIndex == 0;
        var model = male ? "mp_m_freemode_01" : "mp_f_freemode_01";
        _pedsForm.PedModel = model;
        _switchingSex = true;
        try
        {
            // Clear static worn state FIRST — before the lock — so that even if LoadPed
            // throws, the stale items don't linger and get drawn on the wrong-sex ped.
            s_loadedByType.Clear();
            s_wornDrawable.Clear();
            s_wornVariant.Clear();

            // Hold the render lock across the WHOLE swap. LoadPed → SelectedPed.Init mutates the ped
            // that the render thread reads every frame; doing it unlocked raced the renderer, which
            // then threw and set pauserendering=true PERMANENTLY → the female ped "wouldn't load" and
            // stayed stuck even after toggling male↔female. The render loop TryEnters this lock with a
            // 50ms timeout, so holding it here just makes it skip a few frames during the swap — no
            // deadlock, even though LoadPed also touches UI controls on this (UI) thread.
            lock (_pedsForm.Renderer.RenderSyncRoot)
            {
                // Switching sex → clear worn items (male/female drawables differ)
                _pedsForm.LoadedDrawables.Clear();
                _pedsForm.LoadedTextures.Clear();
                _pedsForm.LoadPed(model);                       // explicit ped name
                if (male) _pedsForm.SetComponentPublic(2, 15);  // default hair for male
            }
            Dispatcher.BeginInvoke(new Action(RefreshWornPanel));
        }
        catch (Exception ex)
        {
            SetLoadStatus($"✖ Ped-Wechsel fehlgeschlagen: {ex.Message}");
            // Switch failed → 3D ped is still whatever it was before. Revert SexFilter so the
            // drawable list matches the actual ped — prevents female items from being pushed onto
            // a male ped (or vice versa) because the filter and 3D ped disagree.
            if (!male && !_suppressSexRevert)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _suppressSexRevert = true;
                    SexFilter.SelectedIndex = 0;  // back to male (what the 3D ped still is)
                    _suppressSexRevert = false;
                });
            }
        }
        finally { _switchingSex = false; }

        // The ped's files load from the game cache ASYNCHRONOUSLY — on the first attempt they are
        // often not ready yet (especially the female ped) → Ped.Init returns early → empty "0 dr" ped.
        // Retry the load briefly until GcPedLoaded flips true, so the user no longer has to toggle
        // sex 2-3 times by hand. Keep any pending post-switch action (outfit) until the ped is real.
        if (_pedsForm.GcPedLoaded || _pedLoadAttempts >= 25)
        {
            _pedLoadAttempts = 0;
            if (!_pedsForm.GcPedLoaded)
            {
                // Ped switch timed out — don't apply outfit to the wrong (still-male) ped.
                _afterSexSwitch = null;
                SetLoadStatus($"✖ {(male ? "Male" : "Female")}-Ped konnte nicht geladen werden — Outfit nicht angezogen.");
                return;
            }
            SetLoadStatus($"Ped gewechselt: {(male ? "Male" : "Female")}");
            var pending = _afterSexSwitch;
            _afterSexSwitch = null;
            if (pending != null) Dispatcher.BeginInvoke(pending);
            // Reset ped-panel indices for the new ped and refresh labels if panel is open
            _pedHairCurrent = _pedBeardCurrent = _pedHeadCurrent = 0;
            _pedUpperCurrent = _pedLowerCurrent = _pedFeetCurrent = 0;
            if (PedPanel.Visibility == Visibility.Visible)
                Dispatcher.BeginInvoke(new Action(UpdatePedComponentLabels),
                    System.Windows.Threading.DispatcherPriority.Background);
        }
        else
        {
            _pedLoadAttempts++;
            SetLoadStatus($"{(male ? "Male" : "Female")}-Ped lädt… (Versuch {_pedLoadAttempts})");
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            t.Tick += (s, e2) => { t.Stop(); DoSexSwitch(); };
            t.Start();
        }
    }

    private ClothDrawable? _selectedDrawable;
    private int _selectedTexIndex;

    // Concurrent Photoshop sessions — one per part (keyed by the part's render name). Lets you
    // edit a top, switch to pants, edit those too: BOTH stay in the live folder and update live.
    private sealed class EditSession
    {
        public PhotoshopBridge Bridge = null!;
        public ClothDrawable Drawable = null!;
        public string LiveKey = "";
        public int TexIndex;
    }
    private readonly Dictionary<string, EditSession> _sessions = new();
    private static string LiveKeyOf(ClothDrawable d) => Path.GetFileNameWithoutExtension(d.FilePath);
    // True while ANY part is being edited — used by the old single-bridge call sites.
    private bool _bridgeActive => _sessions.Count > 0;

    private void UpdateApplyButton()
    {
        var key = _selectedDrawable != null ? LiveKeyOf(_selectedDrawable) : null;
        ApplyPsButton.IsEnabled = key != null && _sessions.ContainsKey(key);
    }

    // Bake one session's edit into a persistent working copy, then end that session only.
    private void BakeSession(EditSession s, bool reload)
    {
        var d = s.Drawable;
        var tex = (s.TexIndex >= 0 && s.TexIndex < d.Textures.Count) ? d.Textures[s.TexIndex]
                  : (d.Textures.Count > 0 ? d.Textures[0] : null);
        if (tex != null)
        {
            var workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "workingcopies");
            Directory.CreateDirectory(workDir);
            var texName  = GetExpectedDiffuseName(d) ?? PhotoshopBridge.GetPrimaryTextureName(tex.FilePath)
                           ?? Path.GetFileNameWithoutExtension(tex.FilePath);
            var workPath = Path.Combine(workDir, $"{Path.GetFileNameWithoutExtension(tex.FilePath)}_{DateTime.Now:HHmmssfff}.ytd");
            if (File.Exists(tex.FilePath)) { try { File.Copy(tex.FilePath, workPath, true); } catch { } }
            // The new variant was already created up-front in EditInPhotoshop_Click (custom items), so
            // here we just bake the edit INTO the variant being edited (s.TexIndex). The original
            // variant is a different slot and stays untouched → no data loss.
            if (s.Bridge.SaveBackToYtd(workPath, texName)) { tex.FilePath = workPath; PersistTexturesIfCustom(d); }
        }
        _pedsForm?.RemoveLiveTexture(s.LiveKey);
        try { s.Bridge.Dispose(); } catch { }
        _sessions.Remove(s.LiveKey);
        if (reload) PushDrawable(d);
        if (_sessions.Count == 0) _pedsForm?.ClearLiveTexturePath();
    }

    private void EndAllSessions(bool bake)
    {
        foreach (var s in _sessions.Values.ToList())
        {
            if (bake) BakeSession(s, reload: false);
            else { _pedsForm?.RemoveLiveTexture(s.LiveKey); try { s.Bridge.Dispose(); } catch { } }
        }
        _sessions.Clear();
        _pedsForm?.ClearLiveTexturePath();
    }

    // One worn item per component type (Top + Legs + Shoes + ... simultaneously)
    private static readonly Dictionary<DrawableType, string> s_loadedByType = new();

    private void DrawableList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressReload) return;   // category re-highlight, not a user pick → don't reload
        if (DrawableList.SelectedItem is ClothDrawable drawable)
        {
            // Sessions stay alive across selection changes (multi-part editing). Just re-target.
            _selectedDrawable = drawable;
            _selectedTexIndex = 0;
            EditPsButton.IsEnabled    = drawable.Textures.Count > 0;
            ImportTexButton.IsEnabled = true;
            AddToBuildButton.IsEnabled = true;
            SelectedPartText.Text = drawable.Name;
            SelectedPartMeta.Text =
                $"{drawable.Type.Label()} · {(drawable.Sex == ClothSex.Male ? "Männer" : "Frauen")} · " +
                $"{drawable.Textures.Count} Variante(n) · " +
                (IsCustomItem(drawable) ? "Eigenes Item ✓ (Änderungen werden gespeichert)" : "Vanilla (Original bleibt unberührt)");
            // If the name carries an explicit GTA u/r token the skin behaviour is fixed by the
            // model — reflect it and lock the checkbox so it can't be mis-set (the invisible-top bug).
            var skinTok = ClothDrawable.TryDetectSkinToken(drawable.Name);
            bool tokenR = skinTok == true, tokenU = skinTok == false;
            _suppressHasSkin = true;
            HasSkinCheck.IsChecked = tokenR || (!tokenU && drawable.HasSkin);
            HasSkinCheck.IsEnabled = !(tokenR || tokenU);
            HasSkinCheck.Content = (tokenR || tokenU)
                ? $"Zeigt Haut / Arme  (vom Modell vorgegeben: {(tokenR ? "ja" : "nein")})"
                : "Zeigt Haut / Arme (z. B. T-Shirt)";
            _suppressHasSkin = false;

            // High-heel toggle: only meaningful for shoes (drives the creature-metadata Z-offset).
            bool isShoes = drawable.Type == DrawableType.Shoes;
            HighHeelCheck.Visibility = isShoes ? Visibility.Visible : Visibility.Collapsed;
            _suppressHighHeel = true;
            HighHeelCheck.IsChecked = drawable.IsHighHeel;
            _suppressHighHeel = false;

            // FiveM performance hint based on the high-LOD vertex count.
            ShowPolyHint(drawable.VertexCount);

            PopulateVariants(drawable);
            UpdateApplyButton();   // "übernehmen" only active if THIS part has an open session

            // Defer the HEAVY part (YDD+YTD load/parse + renderer push, all synchronous) behind a short
            // debounce. Scrubbing / clicking quickly through the list used to load+decompress a model for
            // EVERY item you passed over, freezing the UI per item ("things load extremely long when
            // clicking through"). Now only the item you settle on is loaded. The cheap metadata above
            // still updates instantly so the panel stays responsive.
            QueuePush(drawable);
        }
    }

    private System.Windows.Threading.DispatcherTimer? _selectionDebounce;
    private ClothDrawable? _pendingPush;

    private void QueuePush(ClothDrawable drawable)
    {
        _pendingPush = drawable;
        if (_selectionDebounce == null)
        {
            _selectionDebounce = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(120) };
            _selectionDebounce.Tick += SelectionDebounce_Tick;
        }
        _selectionDebounce.Stop();
        _selectionDebounce.Start();
    }

    private void SelectionDebounce_Tick(object? sender, EventArgs e)
    {
        _selectionDebounce?.Stop();
        var d = _pendingPush;
        // Only load the item that's STILL selected (the user may have moved on again).
        if (d != null && ReferenceEquals(d, _selectedDrawable)) PushDrawable(d);
    }

    private bool _suppressHighHeel;
    private void HighHeel_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressHighHeel || _selectedDrawable == null) return;
        bool v = HighHeelCheck.IsChecked == true;
        _selectedDrawable.IsHighHeel = v;
        ArchiveService.UpdateHighHeel(_selectedDrawable.FilePath, v);
        SetLoadStatus(v ? "High Heels: AN — beim Build wird der Höhen-Offset erzeugt."
                        : "High Heels: AUS.");
    }

    // Colour-coded vertex/performance hint (rough FiveM guidance for clothing items).
    private void ShowPolyHint(int verts)
    {
        if (verts <= 0) { PolyHint.Visibility = Visibility.Collapsed; return; }
        PolyHint.Visibility = Visibility.Visible;
        string note; System.Windows.Media.Brush col;
        if (verts > 60000) { note = "sehr hoch — kann FPS kosten"; col = (System.Windows.Media.Brush)FindResource("ErrorBrush"); }
        else if (verts > 30000) { note = "hoch"; col = (System.Windows.Media.Brush)FindResource("WarningBrush"); }
        else { note = "ok"; col = (System.Windows.Media.Brush)FindResource("SuccessBrush"); }
        PolyHint.Text = $"≈ {verts:N0} Vertices · {note}";
        PolyHint.Foreground = col;
    }

    private bool _suppressHasSkin;
    private void HasSkin_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressHasSkin || _selectedDrawable == null) return;
        bool v = HasSkinCheck.IsChecked == true;
        _selectedDrawable.HasSkin = v;
        GustavosClothes.App.Helpers.ArchiveService.UpdateHasSkin(_selectedDrawable.FilePath, v);
        SetLoadStatus(v
            ? "Zeigt Haut: AN — beim Build wird _r/_whi verwendet (Arme sichtbar)."
            : "Zeigt Haut: AUS — Build nutzt _u/_uni.");
    }

    private static bool IsCustomItem(ClothDrawable d)
        => ArchiveService.IsUserItemPath(d.FilePath);

    // Persist the current texture set of a CUSTOM item so edits survive restarts.
    private static void PersistTexturesIfCustom(ClothDrawable d)
    {
        if (IsCustomItem(d))
            ArchiveService.UpdateTextures(d.FilePath, d.Textures.Select(t => t.FilePath));
    }

    // "Als neues Item übernehmen": a STANDARD part (vanilla) becomes a NEW named item in the
    // user's library (own folder — the archive stays pristine), is added to the build list and
    // survives restarts. Custom items are just refreshed + put on the build list.
    private void AddToBuild_Click(object sender, RoutedEventArgs e)
    {
        var d = _selectedDrawable;
        if (d == null || string.IsNullOrEmpty(d.FilePath))
        {
            SetLoadStatus("Kein Teil ausgewählt.");
            return;
        }

        // Bake a still-open Photoshop edit for THIS part FIRST — otherwise the saved item would
        // use the original (unedited) texture because the edit is only committed on "übernehmen".
        if (_sessions.TryGetValue(LiveKeyOf(d), out var openSess)) BakeSession(openSess, reload: false);

        if (IsCustomItem(d))
        {
            PersistTexturesIfCustom(d);

            // ALWAYS add the currently selected part. HashSet.Add APPENDS — parts already on the list
            // are never overwritten; re-adding the same part is a harmless no-op. (Previously a
            // "Cancel" on the variant prompt below returned early and silently skipped the add.)
            AppState.BuildSelection.Add(d.FilePath);

            // Remember the CURRENTLY SHOWN variant — the build ships exactly this one. No per-item
            // prompt anymore: "build ALL colourways" is now the single global checkbox in the Build
            // tab ('Alle Farbvarianten pro Teil bauen'), so a per-item dialog would just contradict it.
            if (d.Textures.Count > 1)
            {
                int sel = Math.Clamp(_selectedTexIndex, 0, d.Textures.Count - 1);
                AppState.BuildVariant[d.FilePath] = sel;
                AppState.BuildVariantTex[d.FilePath] = d.Textures[sel].FilePath;   // pin the exact texture
            }
            else { AppState.BuildVariant.Remove(d.FilePath); AppState.BuildVariantTex.Remove(d.FilePath); }

            AppState.SaveBuildList();
            SetLoadStatus($"„{d.Name}\" zur Build-Liste hinzugefügt ({AppState.BuildSelection.Count} Teil(e){(AppState.BuildVariant.ContainsKey(d.FilePath) ? ", nur gewählte Variante" : "")}).");
            return;
        }

        // Standard part → ask for a name, save an edited COPY as a new item (basename_X).
        var name = PromptText("Neues Item erstellen",
            $"Name für dein neues Kleidungsstück (Basis: {d.Name}):", $"{d.Name}_custom");
        if (string.IsNullOrWhiteSpace(name)) { SetLoadStatus("Nicht hinzugefügt — kein Name angegeben (Vanilla-Teil braucht einen Namen)."); return; }

        // A vanilla part carries ALL its colorways. The user usually edits ONE — default to saving
        // just that one so the build doesn't ship 13 untouched Rockstar colorways alongside it.
        int? onlyVar = null;
        if (d.Textures.Count > 1)
        {
            int sel = Math.Clamp(_selectedTexIndex, 0, d.Textures.Count - 1);
            var r = MessageBox.Show(
                $"Dieses Teil hat {d.Textures.Count} Farbvarianten.\n\n" +
                $"Nur die aktuell gewählte Variante ({(char)('A' + sel)}) speichern?\n\n" +
                "Ja = nur diese eine   ·   Nein = alle Varianten",
                "Varianten", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) { SetLoadStatus("Abgebrochen — nichts hinzugefügt."); return; }
            if (r == MessageBoxResult.Yes) onlyVar = sel;
        }

        try
        {
            var item = ArchiveService.AddEdited(d, name.Trim(), onlyVar);
            var project = ProjectState.Current;
            if (project != null)
            {
                var col = item.Sex == ClothSex.Male ? project.MaleDrawables : project.FemaleDrawables;
                if (col.All(x => x.FilePath != item.FilePath)) col.Add(item);
            }
            AppState.BuildSelection.Add(item.FilePath);
            AppState.SaveBuildList();
            LoadDrawables(forceRebuild: true);   // show the new item in the list
            SetLoadStatus($"✓ Neues Item „{item.Name}\" erstellt (eigener Ordner) und auf der Build-Liste.");
        }
        catch (Exception ex) { SetLoadStatus("Übernehmen fehlgeschlagen: " + ex.Message); }
    }

    private bool _suppressVariantEvent;

    private void PopulateVariants(ClothDrawable drawable)
    {
        _suppressVariantEvent = true;
        VariantSelector.Items.Clear();
        for (int i = 0; i < drawable.Textures.Count; i++)
            VariantSelector.Items.Add($"Variant {(char)('A' + i)}");
        VariantSelector.SelectedIndex = drawable.Textures.Count > 0 ? 0 : -1;
        VariantSelector.IsEnabled = drawable.Textures.Count > 1;
        VariantDupBtn.IsEnabled = drawable.Textures.Count > 0;
        VariantDelBtn.IsEnabled = drawable.Textures.Count > 1;
        _suppressVariantEvent = false;
    }

    private void VariantSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressVariantEvent || _selectedDrawable == null) return;
        if (VariantSelector.SelectedIndex < 0) return;
        _selectedTexIndex = VariantSelector.SelectedIndex;
        PushDrawable(_selectedDrawable);
    }

    // Duplicate the current texture variant as a NEW variant (working copy) — quick recolors.
    private void VariantDup_Click(object sender, RoutedEventArgs e)
    {
        var d = _selectedDrawable; var tex = SelectedTex();
        if (d == null || tex == null || !File.Exists(tex.FilePath)) return;
        if (d.Textures.Count >= 26) { SetLoadStatus("Maximal 26 Varianten (a–z)."); return; }
        try
        {
            var workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "workingcopies");
            Directory.CreateDirectory(workDir);
            var copy = Path.Combine(workDir,
                $"{Path.GetFileNameWithoutExtension(tex.FilePath)}_var{DateTime.Now:HHmmssfff}.ytd");
            File.Copy(tex.FilePath, copy);
            d.Textures.Add(new ClothTexture { FilePath = copy, Index = d.Textures.Count });
            PopulateVariants(d);
            _suppressVariantEvent = true;
            VariantSelector.SelectedIndex = d.Textures.Count - 1;
            _suppressVariantEvent = false;
            _selectedTexIndex = d.Textures.Count - 1;
            PersistTexturesIfCustom(d);
            SetLoadStatus($"Variante {(char)('A' + d.Textures.Count - 1)} angelegt — jetzt Textur bearbeiten/importieren.");
        }
        catch (Exception ex) { SetLoadStatus("Variante anlegen fehlgeschlagen: " + ex.Message); }
    }

    private void VariantDel_Click(object sender, RoutedEventArgs e)
    {
        var d = _selectedDrawable;
        if (d == null || d.Textures.Count <= 1) return;
        int idx = Math.Clamp(_selectedTexIndex, 0, d.Textures.Count - 1);
        d.Textures.RemoveAt(idx);
        for (int i = 0; i < d.Textures.Count; i++) d.Textures[i].Index = i;   // re-letter
        _selectedTexIndex = Math.Min(idx, d.Textures.Count - 1);
        PopulateVariants(d);
        _suppressVariantEvent = true;
        VariantSelector.SelectedIndex = _selectedTexIndex;
        _suppressVariantEvent = false;
        PersistTexturesIfCustom(d);
        PushDrawable(d);
        SetLoadStatus("Variante entfernt.");
    }

    // ── Outfits ────────────────────────────────────────────────────────────────

    // The actual ClothDrawable worn per category (s_loadedByType only stores render keys).
    private static readonly Dictionary<DrawableType, ClothDrawable> s_wornDrawable = new();
    // The texture variant (a/b/c…) actually worn per type — captured so an outfit remembers and
    // builds ONLY the chosen colour, not every variant of the item.
    private static readonly Dictionary<DrawableType, int> s_wornVariant = new();

    /// <summary>
    /// The texture file the user is CURRENTLY wearing for the given drawable path, or null if that
    /// drawable isn't on the ped right now. The build consults this so "what's on the ped is what
    /// builds" — it wins over any older per-item pin (a build-list entry added while a different
    /// colour was selected, or added before texture-pins existed, would otherwise ship the stale/first
    /// variant → the "I wore variant T but variant A was built" bug).
    /// </summary>
    internal static string? WornTexturePathFor(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return null;
        foreach (var kv in s_wornDrawable)
        {
            if (!string.Equals(kv.Value.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) continue;
            int vi = s_wornVariant.TryGetValue(kv.Key, out var v) ? v : 0;
            if (vi >= 0 && vi < kv.Value.Textures.Count)
            {
                var p = kv.Value.Textures[vi].FilePath;
                return string.IsNullOrEmpty(p) ? null : p;
            }
        }
        return null;
    }

    public class WornRow { public string Text { get; set; } = ""; public DrawableType Type { get; set; } }

    private void RefreshWornPanel()
    {
        try
        {
            var rows = s_wornDrawable
                .OrderBy(kv => (int)kv.Key)
                .Select(kv => new WornRow { Text = $"{kv.Key.Label()}: {kv.Value.Name}", Type = kv.Key })
                .ToList();
            WornList.ItemsSource = rows;
            WornEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private void WornRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is DrawableType t)
        {
            ClearWornType(t);
            RefreshWornPanel();
            SetLoadStatus($"{t.Label()} ausgezogen.");
        }
    }
    private List<Outfit> _outfits = new();
    private bool _outfitsLoaded;

    private void RefreshOutfits(string? select = null)
    {
        if (!_outfitsLoaded) { _outfits = OutfitService.Load(); _outfitsLoaded = true; }
        OutfitCombo.ItemsSource = null;
        OutfitCombo.ItemsSource = _outfits;
        if (select != null)
            OutfitCombo.SelectedItem = _outfits.FirstOrDefault(o => o.Name == select);
        else if (_outfits.Count > 0 && OutfitCombo.SelectedIndex < 0)
            OutfitCombo.SelectedIndex = 0;
    }

    private void OutfitSave_Click(object sender, RoutedEventArgs e)
    {
        if (s_wornDrawable.Count == 0) { SetLoadStatus("Es ist nichts angezogen."); return; }
        var name = PromptText("Outfit speichern", "Name für dieses Outfit:", $"Outfit {_outfits.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;

        _outfits.RemoveAll(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var worn = s_wornDrawable.ToList();   // keep Items + Variants in the SAME order
        _outfits.Add(new Outfit
        {
            Name     = name.Trim(),
            Sex      = SexFilter.SelectedIndex,
            Items    = worn.Select(kv => kv.Value.FilePath).ToList(),
            Variants = worn.Select(kv => s_wornVariant.TryGetValue(kv.Key, out var v) ? v : 0).ToList(),
        });
        OutfitService.Save(_outfits);
        RefreshOutfits(name.Trim());
        SetLoadStatus($"Outfit „{name.Trim()}\" gespeichert ({s_wornDrawable.Count} Teile).");
    }

    private void OutfitApply_Click(object sender, RoutedEventArgs e)
    {
        if (OutfitCombo.SelectedItem is not Outfit o) { SetLoadStatus("Kein Outfit gewählt."); return; }
        // If the outfit is for the OTHER sex, switch the ped FIRST and apply the clothes only AFTER
        // the (possibly deferred/async) ped load finishes. Applying immediately would push the clothes
        // onto the old/half-loaded ped, which then gets wiped when the new ped loads → the outfit
        // "showed nothing" until you toggled sex a few times. (Female-outfit-loads-blank bug.)
        if (SexFilter.SelectedIndex != o.Sex)
        {
            _afterSexSwitch = () => ApplyOutfitDrawables(o);
            SexFilter.SelectedIndex = o.Sex;   // → SexFilter_Changed → ApplySexToPed (may defer)
        }
        else
        {
            ApplyOutfitDrawables(o);
        }
    }

    private void ApplyOutfitDrawables(Outfit o)
    {
        if (SexFilter.SelectedIndex != o.Sex)
        {
            // Re-queue — the ped hasn't finished switching to the outfit's sex yet.
            _afterSexSwitch = () => ApplyOutfitDrawables(o);
            return;
        }
        var project = ProjectState.Current;
        Dictionary<string, ClothDrawable>? projectFallback = null;
        int worn = 0, missing = 0;
        for (int i = 0; i < o.Items.Count; i++)
        {
            // Archive gives O(1) per item for the common case; project scan is deferred until needed.
            var d = ArchiveService.GetDrawableByPath(o.Items[i]);
            if (d == null && project != null)
            {
                projectFallback ??= project.AllDrawables.ToDictionary(x => x.FilePath, StringComparer.OrdinalIgnoreCase);
                projectFallback.TryGetValue(o.Items[i], out d);
            }
            if (d != null)
            {
                int v = (o.Variants != null && i < o.Variants.Count) ? o.Variants[i] : 0;   // restore the saved colour
                PushDrawable(d, v); worn++;
            }
            else missing++;
        }
        SetLoadStatus($"Outfit „{o.Name}\" angezogen: {worn} Teil(e)"
                      + (missing > 0 ? $", {missing} nicht gefunden (Projekt/Archiv geändert?)" : "") + ".");
    }

    private void OutfitToBuild_Click(object sender, RoutedEventArgs e)
    {
        // Build whatever is CURRENTLY WORN on the ped ("Aktuell getragen") — that's what the user sees
        // and dressed. Deliberately IGNORES the outfit dropdown: a saved outfit selected there is NOT
        // necessarily what's on the ped (the user may have swapped a part), which caused the worn part
        // to be skipped. To build a saved outfit, apply it first (then it IS the worn set).
        if (s_wornDrawable.Count == 0) { SetLoadStatus("Nichts angezogen — nichts hinzuzufügen."); return; }

        int added = 0;
        foreach (var kv in s_wornDrawable)
        {
            var path = kv.Value.FilePath;
            if (string.IsNullOrEmpty(path)) continue;
            if (AppState.BuildSelection.Add(path)) added++;
            int vi = s_wornVariant.TryGetValue(kv.Key, out var v) ? v : 0;   // worn colour index
            AppState.BuildVariant[path] = vi;
            // ALSO remember the worn texture by PATH — the build picks exactly this colour even if the
            // manifest re-resolve shifts indices or (vanilla) doesn't carry the in-memory import.
            if (vi >= 0 && vi < kv.Value.Textures.Count)
                AppState.BuildVariantTex[path] = kv.Value.Textures[vi].FilePath;
        }
        AppState.SaveBuildList();
        SetLoadStatus($"Getragenes: {added} neu hinzugefügt ({s_wornDrawable.Count} angezogen). Build-Liste: {AppState.BuildSelection.Count} Teil(e).");
    }

    // Minimal dark text-input dialog (no extra dependencies).
    private string? PromptText(string title, string label, string preset)
    {
        string? result = null;
        var win = new Window
        {
            Title = title, Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.ToolWindow,
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#0A0A0F")!,
        };
        var sp = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        sp.Children.Add(new System.Windows.Controls.TextBlock
        { Text = label, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0, 0, 0, 8) });
        var tb = new System.Windows.Controls.TextBox
        {
            Text = preset, FontSize = 14, Padding = new Thickness(8),
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#12121A")!,
            Foreground = System.Windows.Media.Brushes.White,
            BorderBrush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#2A2A40")!,
            CaretBrush = System.Windows.Media.Brushes.White,
        };
        sp.Children.Add(tb);
        var ok = new System.Windows.Controls.Button
        {
            Content = "OK", Height = 36, Margin = new Thickness(0, 14, 0, 0),
            Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0),
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#7C3AED")!,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        ok.Click += (_, _) => { result = tb.Text; win.DialogResult = true; };
        tb.KeyDown += (_, ev) => { if (ev.Key == System.Windows.Input.Key.Enter) { result = tb.Text; win.DialogResult = true; } };
        sp.Children.Add(ok);
        win.Content = sp;
        tb.Focus(); tb.SelectAll();
        win.ShowDialog();
        return result;
    }

    private void OutfitDelete_Click(object sender, RoutedEventArgs e)
    {
        if (OutfitCombo.SelectedItem is not Outfit o) return;
        if (MessageBox.Show($"Outfit „{o.Name}\" löschen?", "Outfit löschen",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _outfits.Remove(o);
        OutfitService.Save(_outfits);
        RefreshOutfits();
        SetLoadStatus($"Outfit „{o.Name}\" gelöscht.");
    }

    // If the dict has no texture under the shader's expected DIFFUSE name, rename the dict's
    // primary texture to that name so it binds. Variant .ytd files (b/c/…) and user-imported
    // dicts ship their own names; an unbound diffuse made the renderer resolve the hash via the
    // global game cache → wrong (vanilla) texture appeared on the item.
    private static void EnsureDiffuseBinds(CodeWalker.GameFiles.Drawable d, TextureDictionary td)
    {
        try
        {
            var items = td?.Textures?.data_items;
            if (items == null || items.Length == 0) return;

            // The first TextureBase parameter of the first shader is the diffuse slot.
            string? expected = null;
            var shaders = d?.ShaderGroup?.Shaders?.data_items;
            if (shaders != null)
                foreach (var sh in shaders)
                {
                    var ps = sh?.ParametersList?.Parameters;
                    if (ps == null) continue;
                    foreach (var p in ps)
                        if (p?.Data is CodeWalker.GameFiles.TextureBase tb && !string.IsNullOrEmpty(tb.Name))
                        { expected = tb.Name; break; }
                    if (expected != null) break;
                }
            if (string.IsNullOrEmpty(expected)) return;

            var expectedHash = JenkHash.GenHash(expected.ToLowerInvariant());
            foreach (var t in items)
                if (t != null && t.NameHash == expectedHash) return;   // already binds

            // Prefer a texture that looks like a diffuse map; else take the first.
            var primary = items.FirstOrDefault(t => t?.Name != null &&
                              t.Name.Contains("diff", StringComparison.OrdinalIgnoreCase))
                          ?? items[0];
            if (primary == null) return;
            primary.Name = expected;
            primary.NameHash = expectedHash;
            td.BuildFromTextureList(items.ToList());
        }
        catch { }
    }

    // Renames every texture in a FRESHLY-loaded dict to a per-item unique name and repoints the
    // drawable's shader texture params to match. This stops CodeWalker's global (by-name) texture
    // cache from serving one worn item's texture to another. Idempotent via the "prefix~" marker.
    private static void MakeTexturesUnique(CodeWalker.GameFiles.Drawable d, TextureDictionary td, string prefix)
    {
        try
        {
            var items = td?.Textures?.data_items;
            if (items == null || items.Length == 0) return;

            var map = new Dictionary<uint, uint>();
            bool changed = false;
            foreach (var t in items)
            {
                if (t == null || string.IsNullOrEmpty(t.Name)) continue;
                if (t.Name.StartsWith(prefix + "~", StringComparison.Ordinal)) continue; // already unique
                uint oldHash = t.NameHash;
                var newName = prefix + "~" + t.Name;
                t.Name = newName;
                t.NameHash = JenkHash.GenHash(newName.ToLowerInvariant());
                if (!map.ContainsKey(oldHash)) map[oldHash] = t.NameHash;
                changed = true;
            }
            if (!changed) return;

            td.BuildFromTextureList(items.ToList());   // rebuild the name→texture lookup

            var shaders = d?.ShaderGroup?.Shaders?.data_items;
            if (shaders != null)
                foreach (var sh in shaders)
                {
                    var ps = sh?.ParametersList?.Parameters;
                    if (ps == null) continue;
                    foreach (var p in ps)
                        if (p?.Data is CodeWalker.GameFiles.TextureBase tb && map.TryGetValue(tb.NameHash, out var nh))
                            tb.NameHash = nh;
                }
        }
        catch { }
    }

    // Reads the diffuse texture NAME the model's shader expects, so an imported/edited texture is
    // named correctly and actually binds (fixes "texture doesn't apply"). Null if not determinable.
    private string? GetExpectedDiffuseName(ClothDrawable? drawable)
    {
        if (drawable == null) return null;
        try
        {
            var cache = GameCacheService.Cache;
            YddFile? ydd =
                (cache != null && GtaDrawableLoader.PreviewEntries.TryGetValue(drawable.FilePath, out var en))
                    ? cache.RpfMan.GetFile<YddFile>((RpfEntry)en.Ydd)
                    : LoadYdd(drawable.FilePath);

            if (ydd?.Drawables == null || ydd.Drawables.Length == 0) return null;
            var d = PickBestDrawable(ydd.Drawables);
            var shaders = d?.ShaderGroup?.Shaders?.data_items;
            if (shaders == null) return null;

            foreach (var sh in shaders)
            {
                var ps = sh?.ParametersList?.Parameters;
                if (ps == null) continue;
                foreach (var p in ps)
                    if (p?.Data is CodeWalker.GameFiles.TextureBase tb && !string.IsNullOrEmpty(tb.Name))
                        return tb.Name;   // first texture param = diffuse
            }
        }
        catch { }
        return null;
    }

    // The currently selected texture variant of the selected drawable
    private ClothTexture? SelectedTex()
    {
        var list = _selectedDrawable?.Textures;
        if (list == null || list.Count == 0) return null;
        return list[Math.Clamp(_selectedTexIndex, 0, list.Count - 1)];
    }

    // Small modal: pick the working resolution for the Photoshop export. Returns null if cancelled.
    private int? PickEditResolution()
    {
        int? choice = null;
        var win = new Window
        {
            Title = "Arbeitsauflösung",
            Width = 360, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#0A0A0F")!,
            WindowStyle = WindowStyle.ToolWindow,
        };
        var sp = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        sp.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "In welcher Auflösung möchtest du arbeiten?",
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = 14, Margin = new Thickness(0, 0, 0, 16), TextWrapping = TextWrapping.Wrap
        });
        foreach (var (label, value) in new[] { ("1024 × 1024", 1024), ("2048 × 2048  (empfohlen)", 2048), ("4096 × 4096  (Hero)", 4096) })
        {
            var b = new System.Windows.Controls.Button
            {
                Content = label, Height = 40, Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand, FontSize = 14,
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0),
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#1A1A26")!,
            };
            int v = value;
            b.Click += (_, _) => { choice = v; win.DialogResult = true; };
            sp.Children.Add(b);
        }
        win.Content = sp;
        win.ShowDialog();
        return choice;
    }

    private void EditInPhotoshop_Click(object sender, RoutedEventArgs e)
    {
        var tex = SelectedTex();
        if (tex == null || !File.Exists(tex.FilePath))
        {
            MessageBox.Show("Dieses Teil hat keine Textur zum Bearbeiten.", "Keine Textur",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var d = _selectedDrawable;
        if (d == null) return;

        // Let the user choose the working resolution before exporting to Photoshop.
        var res = PickEditResolution();
        if (res == null) return;                  // cancelled
        PhotoshopBridge.EditResolution = res.Value;

        var key = LiveKeyOf(d);
        if (_sessions.TryGetValue(key, out var old))   // restart this part's session
        {
            _pedsForm?.RemoveLiveTexture(key);
            try { old.Bridge.Dispose(); } catch { }
            _sessions.Remove(key);
        }

        // New-variant workflow (custom items): duplicate the selected variant NOW and edit the COPY,
        // so clicking "In Photoshop bearbeiten" immediately yields a new variant and the chosen
        // texture is never altered. (Vanilla parts edit directly and are saved via "Als neues Item".)
        int createdVariantIndex = -1;
        if (IsCustomItem(d) && d.Textures.Count < 26)
        {
            try
            {
                var workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GustavosClothes", "workingcopies");
                Directory.CreateDirectory(workDir);
                var dup = Path.Combine(workDir, $"{Path.GetFileNameWithoutExtension(tex.FilePath)}_var{DateTime.Now:HHmmssfff}.ytd");
                File.Copy(tex.FilePath, dup, true);
                d.Textures.Add(new ClothTexture { FilePath = dup, Index = d.Textures.Count });
                createdVariantIndex = d.Textures.Count - 1;
                _selectedTexIndex = createdVariantIndex;
                PopulateVariants(d);
                _suppressVariantEvent = true;
                VariantSelector.SelectedIndex = _selectedTexIndex;
                _suppressVariantEvent = false;
                PersistTexturesIfCustom(d);
                tex = d.Textures[createdVariantIndex];   // from here on we edit the NEW variant
            }
            catch { createdVariantIndex = -1; }
        }

        var bridge = new PhotoshopBridge();
        var png = bridge.StartEditing(tex.FilePath, key);   // writes "<key>.dds" → per-part live
        if (png == null)
        {
            // Roll back the variant we just created so a failed export doesn't leave an orphan.
            if (createdVariantIndex >= 0 && createdVariantIndex < d.Textures.Count)
            {
                d.Textures.RemoveAt(createdVariantIndex);
                for (int i = 0; i < d.Textures.Count; i++) d.Textures[i].Index = i;
                _selectedTexIndex = Math.Max(0, d.Textures.Count - 1);
                PopulateVariants(d);
                PersistTexturesIfCustom(d);
            }
            try { bridge.Dispose(); } catch { }
            MessageBox.Show("Die Textur konnte nicht zum Bearbeiten exportiert werden.", "Fehler",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Folder mode: the renderer picks up "<partName>.dds" per worn part → several parts can
        // be edited at the same time without bleeding onto each other.
        _pedsForm?.SetLiveTexturePath(bridge.LiveFolder);
        _sessions[key] = new EditSession { Bridge = bridge, Drawable = d, LiveKey = key, TexIndex = _selectedTexIndex };
        ApplyPsButton.IsEnabled = true;
        SetLoadStatus($"Bearbeite „{d.Name}\" in Photoshop — du kannst Kategorie wechseln und weitere Teile parallel bearbeiten.");

        MessageBox.Show(
            "Die Textur ist in Photoshop geöffnet.\n\n" +
            "Bearbeite sie und SPEICHERE (Strg+S) — die 3D-Vorschau aktualisiert sich live.\n" +
            "Du kannst jetzt die Kategorie wechseln, ein weiteres Teil wählen und ebenfalls\n" +
            "„In Photoshop bearbeiten\" — beide laufen parallel.\n\n" +
            "Fertig? Wähle das jeweilige Teil und klicke „Bearbeitung übernehmen\".\n" +
            "Du bearbeitest eine NEUE Variante — die vorher gewählte Textur bleibt unverändert erhalten.",
            "In Photoshop bearbeiten", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportTexture_Click(object sender, RoutedEventArgs e)
    {
        var drawable = _selectedDrawable;
        if (drawable == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Textur (*.png;*.jpg;*.dds;*.ytd)|*.png;*.jpg;*.jpeg;*.dds;*.ytd",
            Title  = "Textur für dieses Teil wählen"
        };
        if (dlg.ShowDialog() != true) return;

        var workDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GustavosClothes", "workingcopies");
        Directory.CreateDirectory(workDir);

        var workPath = Path.Combine(workDir, $"{Path.GetFileNameWithoutExtension(drawable.Name)}_{DateTime.Now:HHmmss}.ytd");

        // Replace the texture using the ORIGINAL diffuse name so it binds to the model's shader,
        // and start from the original .ytd so any normal/specular maps are preserved.
        var current = drawable.Textures.Count > 0
            ? drawable.Textures[Math.Clamp(_selectedTexIndex, 0, drawable.Textures.Count - 1)]
            : null;
        // Bind to the EXACT name the model's shader expects (most reliable), else the existing
        // texture's name, else the drawable name.
        string texName = GetExpectedDiffuseName(drawable)
            ?? (current != null && File.Exists(current.FilePath) ? PhotoshopBridge.GetPrimaryTextureName(current.FilePath) : null)
            ?? Path.GetFileNameWithoutExtension(drawable.Name);
        if (current != null && File.Exists(current.FilePath))
        {
            try { File.Copy(current.FilePath, workPath, overwrite: true); } catch { }
        }

        if (PhotoshopBridge.ImportTextureToYtd(dlg.FileName, workPath, texName))
        {
            // Point the SELECTED variant to the imported copy + refresh preview
            if (drawable.Textures.Count == 0)
                drawable.Textures.Add(new ClothTexture { FilePath = workPath, Index = 0 });
            else
                drawable.Textures[Math.Clamp(_selectedTexIndex, 0, drawable.Textures.Count - 1)].FilePath = workPath;

            // If this part is ALREADY on the build list, its texture pin still points at the OLD
            // (standard) texture — re-point it to the freshly imported copy so the build ships THIS
            // colour, not the original. This is the exact bug: "create variant + import own texture
            // -> build takes the standard texture instead of the imported one".
            if (!string.IsNullOrEmpty(drawable.FilePath) && AppState.BuildSelection.Contains(drawable.FilePath))
            {
                AppState.BuildVariantTex[drawable.FilePath] = workPath;
                if (drawable.Textures.Count > 1)
                    AppState.BuildVariant[drawable.FilePath] = Math.Clamp(_selectedTexIndex, 0, drawable.Textures.Count - 1);
                AppState.SaveBuildList();
            }

            // If a Photoshop session is still active for this part, dispose the bridge now.
            // Bridge.Dispose() deletes the live .dds from disk — otherwise RenderSelectedItem
            // finds the file on the next frame, re-loads it, and overwrites our import.
            var importEvictKey = Path.GetFileNameWithoutExtension(drawable.FilePath);
            if (_sessions.TryGetValue(importEvictKey, out var activeSession))
            {
                try { activeSession.Bridge.Dispose(); } catch { }
                _sessions.Remove(importEvictKey);
                UpdateApplyButton();
            }

            // Evict the old drawable + texture from CodeWalker's render dicts before re-pushing.
            // Without this, the renderer may keep using a cached GPU texture under the same name
            // and the newly-imported texture never appears (preview stays on old texture).
            if (_pedsForm is { IsDisposed: false })
            {
                var evictKey = importEvictKey;
                _pedsForm.RemoveLiveTexture(evictKey);
                lock (_pedsForm.Renderer.RenderSyncRoot)
                {
                    if (_pedsForm.LoadedDrawables.TryGetValue(evictKey, out var stale))
                    {
                        _pedsForm.LoadedTextures.Remove(stale);
                        _pedsForm.LoadedDrawables.Remove(evictKey);
                    }
                }
            }

            PersistTexturesIfCustom(drawable);
            PushDrawable(drawable);
            MessageBox.Show("Eigene Textur auf das Teil angewendet.",
                "Textur importiert", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show("Diese Textur-Datei konnte nicht importiert werden.",
                "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyEditedTexture_Click(object sender, RoutedEventArgs e)
    {
        var d = _selectedDrawable;
        if (d == null) return;
        if (!_sessions.TryGetValue(LiveKeyOf(d), out var s))
        {
            SetLoadStatus("Für dieses Teil läuft keine Photoshop-Bearbeitung.");
            return;
        }
        int baked = Math.Clamp(s.TexIndex, 0, Math.Max(0, d.Textures.Count - 1));
        BakeSession(s, reload: true);
        UpdateApplyButton();
        SetLoadStatus($"Bearbeitung von „{d.Name}\" in Variante {(char)('A' + baked)} gespeichert (Original-Variante bleibt erhalten).");
    }

    // ── Push drawable to renderer ───────────────────────────────────────────────

    // texIndex: which texture variant to render. null = the globally selected one (_selectedTexIndex)
    // — used when configuring the on-screen part; an explicit index is passed when applying an outfit
    // so each worn part keeps its own colour.
    private void PushDrawable(ClothDrawable drawable, int? texIndex = null)
    {
        if (_pedsForm?.Renderer == null || _pedsForm.IsDisposed) return;
        if (!File.Exists(drawable.FilePath)) return;

        try
        {
            TextureDictionary? texDict = null;
            var cache = GameCacheService.Cache;

            // Single dict lookup — reused for both YDD and the texture fallback below.
            GtaDrawableLoader.PreviewEntries.TryGetValue(drawable.FilePath, out var previewEntry);

            // YDD: load the LIVE drawable from the game cache when available (clean LODs),
            // else from the cached file (custom imports).
            YddFile? ydd = (cache != null && previewEntry.Ydd != null)
                ? cache.RpfMan.GetFile<YddFile>((RpfEntry)previewEntry.Ydd)
                : LoadYdd(drawable.FilePath);

            // Texture: use the SELECTED variant (a/b/c…) loaded from its own file.
            bool texFromFile = false;   // true = a freshly-loaded dict we may safely rename
            int idx = 0;
            if (drawable.Textures.Count > 0)
            {
                idx         = Math.Clamp(texIndex ?? _selectedTexIndex, 0, drawable.Textures.Count - 1);
                var texPath = drawable.Textures[idx].FilePath;
                if (File.Exists(texPath))
                {
                    texDict = LoadYtd(texPath)?.TextureDict;
                    texFromFile = texDict != null;
                }
            }
            // Last resort: the library's first texture entry from the cache (reuse previewEntry lookup)
            if (texDict == null && cache != null && previewEntry.Ytd != null)
                texDict = cache.RpfMan.GetFile<YtdFile>((RpfEntry)previewEntry.Ytd)?.TextureDict;

            if (ydd?.Drawables == null || ydd.Drawables.Length == 0)
            { ClearWornType(drawable.Type); SetLoadStatus($"⚠ Leeres Modell: {drawable.Name}"); return; }
            // Prefer a skinned model (deforms with the body); fall back to the best available so we
            // never show "nothing". Only truly empty YDDs are skipped.
            var cwDrawable = PickBestDrawable(ydd.Drawables);
            if (cwDrawable == null)
            { ClearWornType(drawable.Type); SetLoadStatus($"⚠ Keine Geometrie: {drawable.Name}"); return; }

            // Use a UNIQUE key per item. The short name (jbib_019_u) repeats across DLCs, so keying
            // the renderer by it made different items overwrite each other (the "all become like #723"
            // / duplicate bug). The cache file name carries a per-source hash and is unique.
            var uniqueName = Path.GetFileNameWithoutExtension(drawable.FilePath);
            cwDrawable.Name = uniqueName;

            // Force the PED's skeleton to be bound (avoids exploded/distorted geometry)
            cwDrawable.Skeleton = null;

            // Give this worn item's textures globally-unique names so the renderer's shared
            // texture cache can't serve one item's texture to another (fixes cross-contamination
            // between e.g. top and arms). Only on FRESH dicts — never mutate the shared game cache.
            if (texFromFile && texDict != null)
            {
                // FIRST make sure the dict actually contains a texture under the diffuse name the
                // shader expects. Variant files (b/c/…) and imported .ytd files carry their OWN
                // texture names; without this the shader hash missed our dict and the renderer
                // fell back to the GLOBAL game cache → a same-named vanilla texture from a
                // DIFFERENT item appeared ("texture lands on the wrong object").
                EnsureDiffuseBinds(cwDrawable, texDict);
                MakeTexturesUnique(cwDrawable, texDict, uniqueName);
            }

            lock (_pedsForm.Renderer.RenderSyncRoot)
            {
                // Replace only the item of THIS component type — keep all other categories on the ped
                if (s_loadedByType.TryGetValue(drawable.Type, out var prevName) && prevName != uniqueName)
                {
                    if (_pedsForm.LoadedDrawables.TryGetValue(prevName, out var prevDr))
                    {
                        _pedsForm.LoadedTextures.Remove(prevDr);
                        _pedsForm.LoadedDrawables.Remove(prevName);
                    }
                }

                // Re-pushing the same item creates a NEW Drawable instance — drop the old
                // instance's texture entry or LoadedTextures grows with every variant change.
                if (_pedsForm.LoadedDrawables.TryGetValue(uniqueName, out var oldInst)
                    && !ReferenceEquals(oldInst, cwDrawable))
                    _pedsForm.LoadedTextures.Remove(oldInst);

                _pedsForm.LoadedDrawables[uniqueName] = cwDrawable;
                if (texDict != null)
                    _pedsForm.LoadedTextures[cwDrawable] = texDict;
                s_loadedByType[drawable.Type] = uniqueName;
                s_wornDrawable[drawable.Type] = drawable;   // for outfit save
                s_wornVariant[drawable.Type] = idx;         // remember the worn colour variant
                Dispatcher.BeginInvoke(new Action(RefreshWornPanel));

                _pedsForm.UpdateSelectedDrawable(cwDrawable, texDict, new Dictionary<string, string>());
            }

            // Hide the ped's DEFAULT component that this custom drawable replaces, so the
            // custom item doesn't overlap/z-fight the vanilla body part (e.g. custom torso over
            // default torso, or custom hair over default hair). The component index equals the
            // GTA ped component id (Torso=3, Leg=4, Hair=2, …). This also yields the desired
            // behaviour that the underwear (lowr/4) only disappears once a Legs item is worn.
            if (drawable.Type.IsComponent())
                _pedsForm.HideComponentPublic(drawable.Type.GetTypeId());

            SetLoadStatus($"✓ {drawable.Type.Label()} — {drawable.Name}"
                          + (texDict == null ? "  (keine Textur)" : ""));
        }
        catch (Exception ex)
        {
            SetLoadStatus($"✖ Fehler: {drawable.Name} — {ex.Message}");
        }
    }

    private void SetLoadStatus(string msg)
    {
        if (LoadStatus != null) LoadStatus.Text = msg;
        MainWindow.SetStatus(msg);
    }

    // Choose the drawable to preview: the one with the most geometry, preferring SKINNED models
    // (they deform with the body). Falls back to the best available so valid items always show;
    // returns null only when there is genuinely no geometry at all.
    private static CodeWalker.GameFiles.Drawable? PickBestDrawable(CodeWalker.GameFiles.Drawable[] drawables)
    {
        CodeWalker.GameFiles.Drawable? bestSkinned = null;  long bestSkinnedV = 0;
        CodeWalker.GameFiles.Drawable? bestAny     = null;  long bestAnyV     = 0;

        foreach (var d in drawables)
        {
            if (d == null) continue;
            var models = d.DrawableModels?.High;
            if (models == null) continue;

            long verts = 0, skinnedVerts = 0;
            foreach (var m in models)
            {
                if (m?.Geometries == null) continue;
                long mv = 0;
                foreach (var g in m.Geometries) mv += g?.VertexData?.VertexCount ?? 0;
                verts += mv;
                if (m.HasSkin == 1) skinnedVerts += mv;
            }
            if (verts > bestAnyV) { bestAnyV = verts; bestAny = d; }
            if (skinnedVerts > bestSkinnedV) { bestSkinnedV = skinnedVerts; bestSkinned = d; }
        }

        if (bestSkinned != null && bestSkinnedV > 0) return bestSkinned; // prefer skinned garment
        if (bestAny != null && bestAnyV > 0) return bestAny;            // else best available
        return null;                                                     // truly empty
    }

    // Remove whatever is currently worn for this category (so a failed load doesn't leave the
    // previously-selected item stuck on the ped).
    private void ClearWornType(DrawableType type)
    {
        if (_pedsForm?.Renderer == null || _pedsForm.IsDisposed) return;
        try
        {
            lock (_pedsForm.Renderer.RenderSyncRoot)
            {
                if (s_loadedByType.TryGetValue(type, out var name))
                {
                    if (_pedsForm.LoadedDrawables.TryGetValue(name, out var dr))
                    {
                        _pedsForm.LoadedTextures.Remove(dr);
                        _pedsForm.LoadedDrawables.Remove(name);
                    }
                    s_loadedByType.Remove(type);
                    s_wornDrawable.Remove(type);
                    s_wornVariant.Remove(type);
                }
            }
            if (type.IsComponent()) _pedsForm.HideComponentPublic(type.GetTypeId());
        }
        catch { }
    }

    private static YddFile? LoadYdd(string path)
    {
        var data = File.ReadAllBytes(path);
        try { var f = new YddFile(); f.Load(data); return f; }
        catch
        {
            try
            {
                var e = RpfFile.CreateResourceFileEntry(ref data, 0);
                return RpfFile.GetFile<YddFile>(e, ResourceBuilder.Decompress(data));
            }
            catch { return null; }
        }
    }

    private static YtdFile? LoadYtd(string path)
    {
        var data = File.ReadAllBytes(path);
        try { var f = new YtdFile(); f.Load(data); return f; }
        catch
        {
            try
            {
                var e = RpfFile.CreateResourceFileEntry(ref data, 0);
                return RpfFile.GetFile<YtdFile>(e, ResourceBuilder.Decompress(data));
            }
            catch { return null; }
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // Mode toggle: Kleidung ↔ Ped
    // ─────────────────────────────────────────────────────────────────

    private void OutfitMode_Click(object sender, RoutedEventArgs e) => SetPreviewMode(pedMode: false);
    private void PedMode_Click(object sender, RoutedEventArgs e)    => SetPreviewMode(pedMode: true);

    private void SetPreviewMode(bool pedMode)
    {
        OutfitPanel.Visibility = pedMode ? Visibility.Collapsed : Visibility.Visible;
        PedPanel.Visibility    = pedMode ? Visibility.Visible   : Visibility.Collapsed;

        OutfitModeBtn.Style = (Style)FindResource(pedMode ? "GhostButtonStyle"   : "PrimaryButtonStyle");
        PedModeBtn.Style    = (Style)FindResource(pedMode ? "PrimaryButtonStyle" : "GhostButtonStyle");

        if (pedMode)
        {
            if (PedModelBox.Text.Length == 0 && _pedsForm != null)
                PedModelBox.Text = _pedsForm.PedModel;
            UpdatePedComponentLabels();
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // Ped panel helpers
    // ─────────────────────────────────────────────────────────────────

    private void UpdatePedComponentLabels()
    {
        var form = _pedsForm;
        bool ready = form != null && !form.IsDisposed && form.GcPedLoaded;

        (TextBlock label, int cur, int compIdx)[] entries =
        [
            (HairLabel,  _pedHairCurrent,  2),
            (BeardLabel, _pedBeardCurrent, 1),
            (HeadLabel,  _pedHeadCurrent,  0),
            (UpperLabel, _pedUpperCurrent, 3),
            (LowerLabel, _pedLowerCurrent, 4),
            (FeetLabel,  _pedFeetCurrent,  6),
        ];

        foreach (var (label, cur, idx) in entries)
        {
            if (!ready) { label.Text = "— Ped nicht geladen —"; continue; }
            int max = form!.GcGetComponentCount(idx) - 1;
            label.Text = max < 0 ? "— keine Varianten —" : $"{cur:D3} / {max:D3}";
        }
    }

    private void StepPedComponent(int compIdx, ref int current, TextBlock label, int delta)
    {
        var form = _pedsForm;
        if (form == null || form.IsDisposed || !form.GcPedLoaded) return;
        int max = form.GcGetComponentCount(compIdx) - 1;
        if (max < 0) return;
        current = Math.Clamp(current + delta, 0, max);
        form.SetComponentPublic(compIdx, current);
        label.Text = $"{current:D3} / {max:D3}";
    }

    private void HairPrev_Click(object s, RoutedEventArgs e)  => StepPedComponent(2, ref _pedHairCurrent,  HairLabel,  -1);
    private void HairNext_Click(object s, RoutedEventArgs e)  => StepPedComponent(2, ref _pedHairCurrent,  HairLabel,  +1);
    private void BeardPrev_Click(object s, RoutedEventArgs e) => StepPedComponent(1, ref _pedBeardCurrent, BeardLabel, -1);
    private void BeardNext_Click(object s, RoutedEventArgs e) => StepPedComponent(1, ref _pedBeardCurrent, BeardLabel, +1);
    private void HeadPrev_Click(object s, RoutedEventArgs e)  => StepPedComponent(0, ref _pedHeadCurrent,  HeadLabel,  -1);
    private void HeadNext_Click(object s, RoutedEventArgs e)  => StepPedComponent(0, ref _pedHeadCurrent,  HeadLabel,  +1);
    private void UpperPrev_Click(object s, RoutedEventArgs e) => StepPedComponent(3, ref _pedUpperCurrent, UpperLabel, -1);
    private void UpperNext_Click(object s, RoutedEventArgs e) => StepPedComponent(3, ref _pedUpperCurrent, UpperLabel, +1);
    private void LowerPrev_Click(object s, RoutedEventArgs e) => StepPedComponent(4, ref _pedLowerCurrent, LowerLabel, -1);
    private void LowerNext_Click(object s, RoutedEventArgs e) => StepPedComponent(4, ref _pedLowerCurrent, LowerLabel, +1);
    private void FeetPrev_Click(object s, RoutedEventArgs e)  => StepPedComponent(6, ref _pedFeetCurrent,  FeetLabel,  -1);
    private void FeetNext_Click(object s, RoutedEventArgs e)  => StepPedComponent(6, ref _pedFeetCurrent,  FeetLabel,  +1);

    private void PedModelLoad_Click(object sender, RoutedEventArgs e) => LoadCustomPedModel();
    private void PedModelBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) LoadCustomPedModel();
    }

    private void LoadCustomPedModel()
    {
        var model = PedModelBox.Text.Trim();
        if (string.IsNullOrEmpty(model)) return;
        var form = _pedsForm;
        if (form == null || form.IsDisposed) { SetLoadStatus("3D-Vorschau nicht bereit."); return; }
        _pedHairCurrent = _pedBeardCurrent = _pedHeadCurrent = 0;
        _pedUpperCurrent = _pedLowerCurrent = _pedFeetCurrent = 0;
        SetLoadStatus($"Lade Ped: {model} …");
        form.LoadPed(model);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SetLoadStatus($"Ped geladen: {model}");
            UpdatePedComponentLabels();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }
}
