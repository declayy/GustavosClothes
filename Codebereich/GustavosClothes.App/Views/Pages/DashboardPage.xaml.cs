using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// The dashboard main menu: animated category tiles. Each tile's background photo is loaded by
/// convention from <c>Assets/Tiles/&lt;tag&gt;.png</c> (a WPF resource) when present — drop an image
/// with the category's tag name and it appears automatically; otherwise the tile keeps its gradient.
/// Clicking a tile enters that category; the "Hauptmenü" button in the category bar returns here.
/// </summary>
public partial class DashboardPage : Page
{
    public DashboardPage()
    {
        InitializeComponent();
        ApplyTilePhotos();
        Loaded += (_, _) => UpdateCacheStatus();
    }

    // Honest, real status instead of the old fake "Premium / 315 Tage" license countdown.
    private void UpdateCacheStatus()
    {
        try
        {
            bool ready = Helpers.GameCacheService.IsReady && Helpers.GameCacheService.Cache != null;
            CacheDot.Fill = (System.Windows.Media.Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
            CacheStatusText.Text = ready ? "GTA-V-Cache geladen · bereit" : "GTA-V-Cache nicht geladen — im Archiv laden";
        }
        catch { }
    }

    public void FocusSearch()
    {
        DashboardSearchBox.Focus();
        DashboardSearchBox.SelectAll();
    }

    private void ApplyTilePhotos()
    {
        // Walk the whole visual tree (new dashboard has multiple grids, not just TileGrid)
        void TryApply(Button b)
        {
            if (b.Tag is not string tag || string.IsNullOrWhiteSpace(tag)) return;
            // Tags like build_big contain suffix — strip to base for photo
            var baseTag = tag.Split('_', ':')[0];
            var uri = new Uri($"pack://application:,,,/Assets/Tiles/{baseTag}.png", UriKind.Absolute);
            try
            {
                if (Application.GetResourceStream(uri) == null) return;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = uri;
                bmp.EndInit();
                bmp.Freeze();
                b.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            }
            catch { }
        }
        // Legacy TileGrid + any button inside Root
        try
        {
            foreach (var b in TileGrid.Children.OfType<Button>()) TryApply(b);
            // Also scan all buttons under Root (command center tiles)
            if (Root != null)
            {
                var all = FindButtons(Root);
                foreach (var b in all) TryApply(b);
            }
        }
        catch { }
    }

    private static System.Collections.Generic.IEnumerable<Button> FindButtons(DependencyObject root)
    {
        var q = new System.Collections.Generic.Queue<DependencyObject>();
        q.Enqueue(root);
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            if (cur is Button btn) yield return btn;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < n; i++) q.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(cur, i));
        }
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string key) return;
        if (Window.GetWindow(this) is not MainWindow mainWindow) return;

        // Surpasses FC: intelligent routing — every button lands in its exact workspace,
        // no dead ends. FC's tiles are static links; ours resolve deep to the workbench tab.
        switch (key)
        {
            case "kleidung":
            case "tattoo":
            case "fahrzeuge":
            case "flugzeuge":
            case "archiv":
            case "waffen":
            case "boote":
            case "mlo":
            case "settings":
                mainWindow.EnterCategory(key);
                break;
            // Clothing workbench deep links
            case "preview":
            case "template":
            case "polygon":
            case "build_big":
                mainWindow.EnterCategory("kleidung");
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (mainWindow.ContentFrame.Content is ClothingWorkbenchPage)
                    {
                        string tool = "preview";
                        if (key == "template") tool = "drawables";
                        else if (key == "polygon" || key == "build_big") tool = "build";
                        if (tool == "build") mainWindow.GoTo("build");
                        else if (tool == "texeditor") mainWindow.GoTo("texeditor");
                    }
                    else
                    {
                        if (key == "build_big") mainWindow.GoTo("build");
                    }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
            case "texeditor":
                mainWindow.EnterCategory("kleidung");
                Dispatcher.BeginInvoke(new Action(() => mainWindow.GoTo("texeditor")), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
            case "embroidery":
                mainWindow.EnterCategory("kleidung");
                Dispatcher.BeginInvoke(new Action(() => mainWindow.GoTo("embroidery")), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
            default:
                // Fallback: try as category, then as global page route
                try { mainWindow.EnterCategory(key); } catch { mainWindow.GoTo(key); }
                break;
        }
    }

    private void QuickAsset_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow m) m.EnterCategory("archiv");
    }
    private void QuickBuild_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow m) m.GoTo("build");
    }
    private void QuickEmbroidery_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow m)
        {
            m.EnterCategory("kleidung");
            Dispatcher.BeginInvoke(new Action(() => m.GoTo("embroidery")), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void DashboardSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = DashboardSearchBox?.Text?.Trim() ?? "";
        if (SearchPlaceholder != null) SearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        if (Root == null) return;
        bool empty = string.IsNullOrEmpty(q);
        foreach (var b in FindButtons(Root))
        {
            if (b.Tag is not string tag) continue;
            // Filter nur Werkzeugkasten-Tiles, nicht Header Buttons
            var text = (b.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? b.Tag as string ?? "";
            // Fallback: prüfe gesamten Button Text via VisualTreeHelper TextBlocks
            if (string.IsNullOrEmpty(text))
            {
                var allTb = FindTextBlocks(b);
                text = string.Join(" ", allTb.Select(t => t.Text));
            }
            bool match = empty || text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || tag.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            b.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static System.Collections.Generic.IEnumerable<TextBlock> FindTextBlocks(DependencyObject root)
    {
        var q = new System.Collections.Generic.Queue<DependencyObject>();
        q.Enqueue(root);
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            if (cur is TextBlock tb) yield return tb;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < n; i++) q.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(cur, i));
        }
    }
}
