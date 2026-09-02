using System.Windows;
using System.Windows.Controls;
using GustavosClothes.Core.Models;
using GustavosClothes.App.Helpers;
using Button = System.Windows.Controls.Button;

namespace GustavosClothes.App.Views.Pages;

public partial class ClothingWorkbenchPage : Page, IRefreshablePage
{
    private readonly Dictionary<string, Page> _tools = new();
    private string _activeTool = "preview";

    public ClothingWorkbenchPage()
    {
        InitializeComponent();
        ClothingWorkbenchState.Clear();
        ShowTool("preview");
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += Workbench_Loaded;
        Unloaded += Workbench_Unloaded;
    }

    private void Workbench_Loaded(object sender, RoutedEventArgs e)
        => ClothingWorkbenchState.ContextChanged += WorkbenchContextChanged;

    private void Workbench_Unloaded(object sender, RoutedEventArgs e)
        => ClothingWorkbenchState.ContextChanged -= WorkbenchContextChanged;

    public void OnShown()
    {
        ShowTool(_activeTool);
    }

    private void WorkbenchContextChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            var drawable = ClothingWorkbenchState.CurrentDrawable;
            WorkbenchStatusText.Text = drawable == null
                ? "ANPROBE · BEREIT"
                : $"AKTIV · {drawable.Type.Label()} {drawable.Index:000}";
            WorkbenchAssetText.Text = drawable == null
                ? "Kein Asset ausgewählt"
                                : $"{drawable.Name} · {drawable.Textures.Count} Variante(n) · " +
                                    (ClothingWorkbenchState.CurrentTexture == null
                                            ? "keine Textur gewählt"
                      : $"aktiv: {GetVariantLabel(drawable, ClothingWorkbenchState.CurrentTexture)}") +
                  (ClothingWorkbenchState.WornCount > 1
                      ? $" · {ClothingWorkbenchState.WornCount} Teile getragen"
                      : string.Empty);
                        WorkbenchSourceText.Text = drawable == null
                                ? string.Empty
                                : ArchiveService.IsUserItemPath(drawable.FilePath)
                                        ? "Quelle: eigenes Arbeits-Asset"
                                        : "Quelle: GTA-V-Archiv / Vanilla";
        });
    }

    private static string GetVariantLabel(ClothDrawable drawable, GustavosClothes.Core.Models.ClothTexture texture)
    {
        var index = drawable.Textures.IndexOf(texture);
        return index >= 0 ? $"Variante {(char)('A' + index)}" : "externe Textur";
    }

    private void ToolTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string route)
            ShowTool(route);
    }

    private void ShowTool(string route)
    {
        _activeTool = route;
        // The archive lives INSIDE the integrated Anprobe now (3D ped + image-card archive on one screen),
        // so the old separate context browser stays hidden — no more split archive/model.
        ContextInspector.Visibility = Visibility.Collapsed;
        ContextColumn.Width = new GridLength(0);
        if (route is "texeditor" or "embroidery" && ClothingWorkbenchState.CurrentTexture == null)
            WorkbenchStatusText.Text = "ANPROBE ZUERST · KEINE VARIANTE AKTIV";
        else if (route == "build" && ClothingWorkbenchState.CurrentDrawable == null)
            WorkbenchStatusText.Text = "BUILD BEREIT · ASSET AUSWÄHLEN ODER BUILD-LISTE ÖFFNEN";
        var page = GetTool(route);
        if (page == null) return;
        if (page is PreviewPage preview)
            preview.SetWorkbenchCompact(false);   // show the page's own integrated 3D + archive panel
        if (page is IRefreshablePage refreshable) refreshable.OnShown();
        if (!ReferenceEquals(ToolFrame.Content, page))
            ToolFrame.Navigate(page);

        var toolStatus = (route switch
        {
            "preview" => "ANPROBE · PED & OUTFIT",
            "drawables" => "ASSETS · ARCHIV & IMPORT",
            "texeditor" => "TEXTUR · LAYER WORKSPACE",
            "embroidery" => "STICKEREI · GENERATOR",
            "build" => "BUILD · RESOURCE EXPORT",
            _ => "WERKSTATT · BEREIT"
        });
        if (route is "texeditor" or "embroidery" && ClothingWorkbenchState.CurrentTexture == null)
            toolStatus = "ANPROBE ZUERST · KEINE VARIANTE AKTIV";
        else if (route == "build" && ClothingWorkbenchState.CurrentDrawable == null)
            toolStatus = "BUILD BEREIT · ASSET AUSWÄHLEN ODER BUILD-LISTE ÖFFNEN";
        WorkbenchStatusText.Text = toolStatus;
        if (route == "build" && BuildPageHasResult(page))
            WorkbenchStatusText.Text = "BUILD · RESOURCE BEREIT";

        foreach (var button in new[] { TryOnTab, AssetsTab, TextureTab, EmbroideryTab, BuildTab })
            button.Style = (Style)FindResource(button.Tag as string == route
                ? "WorkbenchTabActiveStyle" : "WorkbenchTabStyle");

        TryOnTab.ToolTip = route is "texeditor" or "embroidery" && ClothingWorkbenchState.CurrentTexture == null
            ? "Empfohlen: zuerst in der Anprobe ein Kleidungsstück und eine Variante auswählen"
            : "Kleidungsstück und Variante am Ped auswählen";
    }

    private static bool BuildPageHasResult(Page page)
        => page is BuildPage buildPage && buildPage.HasSuccessfulBuild;

    private Page? GetTool(string route)
    {
        if (_tools.TryGetValue(route, out var cached)) return cached;
        Page? page = route switch
        {
            "preview" => new PreviewPage(),
            "drawables" => new DrawablesPage(),
            "texeditor" => new TextureEditorPage(),
            "embroidery" => new EmbroideryPage(),
            "build" => new BuildPage(),
            _ => null
        };
        if (page is PreviewPage preview)
        {
            // "Teil auswählen → in den Editor wechseln": the integrated Anprobe drives the mode switch.
            preview.EditRequested += (_, _) => ShowTool("texeditor");
            preview.EmbroideryRequested += (_, _) => ShowTool("embroidery");
            preview.BuildRequested += (_, _) => ShowTool("build");
        }
        if (page != null) _tools[route] = page;
        return page;
    }
}
