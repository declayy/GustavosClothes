using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using GustavosAssetEditor.Studios.ProEditor;
using ImageMagick;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using ColorConverter = System.Windows.Media.ColorConverter;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Brushes = System.Windows.Media.Brushes;
using UserControl = System.Windows.Controls.UserControl;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Cursors = System.Windows.Input.Cursors;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;

namespace GustavosClothes.App.Views.Controls;

/// <summary>
/// A reusable professional layer editor: interactive canvas (zoom/pan), a real brush/eraser/fill/eyedropper
/// tool set, HSV colour picker, a full layer panel (add/reorder/delete, opacity + Photoshop blend modes),
/// and undo/redo — all backed by <see cref="RasterDocument"/>. Hosts embed it and call
/// <see cref="LoadBaseImage"/> / <see cref="FlattenToMagick"/> to round-trip GTA textures.
/// </summary>
public partial class ProEditorControl : UserControl
{
    private RasterDocument? _doc;
    private enum Tool { Brush, Eraser, Fill, Pick, Move, Select, Gradient, Rect, Ellipse, Line, Text, Clone, Poly }
    private Tool _tool = Tool.Brush;
    private bool _maskEdit, _strokeIsMask;
    private Point? _cloneSrc; private int _cloneOffX, _cloneOffY; private bool _cloneStroking;
    private bool _selecting; private Point _selStart;
    private bool _shaping; private Point _shapeStart;
    private readonly List<Point> _polyPts = new(); private bool _polyActive;
    private byte[]? _lockedBaseMask;   // the full zone mask, so a polygon refine intersects the zone (not a shrinking copy)

    private double _hue = 270, _sat = 0.6, _val = 1.0;
    private Color _color = Color.FromRgb(0xB1, 0x4C, 0xFF);

    private double _zoom = 1;
    private bool _painting, _panning, _svPicking;
    private Point _last, _panStart;
    private bool _suppress;
    private bool _selectionLocked;

    private static readonly string[] SwatchHex =
        { "#FFFFFF", "#111114", "#B14CFF", "#C77DFF", "#4FB861", "#E9A23B", "#F0563E", "#3AA0FF", "#8A5A2B", "#5A5C64" };

    public ProEditorControl()
    {
        InitializeComponent();
        foreach (var b in Enum.GetNames<LayerBlend>()) BlendCombo.Items.Add(b);
        BlendCombo.SelectedItem = nameof(LayerBlend.Normal);
        PopulateFonts();
        BuildSwatches();
        UpdateColorUi();
        SVCanvas.SizeChanged += (_, _) => { SizeSvRects(); PositionSvDot(); };
        Loaded += (_, _) => { SizeSvRects(); UpdateHueRect(); PositionSvDot(); };
        Focusable = true;
        PreviewKeyDown += ProEditor_KeyDown;
    }

    private void ProEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (_doc == null || Keyboard.FocusedElement is TextBox) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.Z) { _doc.Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { _doc.Redo(); e.Handled = true; return; }
        if (_polyActive && e.Key == Key.Enter) { ClosePolygon(); e.Handled = true; return; }
        if (_polyActive && e.Key == Key.Escape) { CancelPolygon(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.D)
        {
            if (!_selectionLocked)
            {
                ClearSelection();
            }
            e.Handled = true;
            return;
        }
        // Single-letter tool hotkeys must NOT fire with a modifier held (e.g. Ctrl+S = save at window level).
        if (ctrl || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
        switch (e.Key)
        {
            case Key.B: _tool = Tool.Brush; break;
            case Key.E: _tool = Tool.Eraser; break;
            case Key.G: _tool = Tool.Fill; break;
            case Key.I: _tool = Tool.Pick; break;
            case Key.V: _tool = Tool.Move; break;
            case Key.M: if (_selectionLocked) return; _tool = Tool.Select; break;
            case Key.T: _tool = Tool.Text; break;
            case Key.S: _tool = Tool.Clone; break;
            case Key.P: _tool = Tool.Poly; break;
            case Key.OemOpenBrackets: SizeSlider.Value = Math.Max(SizeSlider.Minimum, SizeSlider.Value - 4); return;
            case Key.OemCloseBrackets: SizeSlider.Value = Math.Min(SizeSlider.Maximum, SizeSlider.Value + 4); return;
            default: return;
        }
        SyncToolButtons(); e.Handled = true;
    }

    // ── public API ────────────────────────────────────────────────────────────
    public new bool HasContent => _doc != null;
    /// <summary>True after a pixel/layer operation that can be undone.</summary>
    public bool HasEdits => _doc?.CanUndo == true;
    /// <summary>The currently attached document, exposed for hosts that cache workspaces.</summary>
    public RasterDocument? Document => _doc;

    private void SetDocument(RasterDocument document)
    {
        if (_doc != null)
        {
            _doc.LayersChanged -= Document_LayersChanged;
            _doc.HistoryChanged -= Document_HistoryChanged;
        }

        _doc = document;
        _doc.LayersChanged += Document_LayersChanged;
        _doc.HistoryChanged += Document_HistoryChanged;
    }

    private void Document_LayersChanged(object? sender, EventArgs e) => RefreshLayerList();

    private void Document_HistoryChanged(object? sender, EventArgs e)
    {
        if (_doc == null) return;
        UndoBtn.IsEnabled = _doc.CanUndo;
        RedoBtn.IsEnabled = _doc.CanRedo;
    }

    private void ShowDocumentSurface(int width, int height)
    {
        CanvasImage.Source = _doc?.Composite;
        CanvasHost.Width = width;
        CanvasHost.Height = height;
        Checker.Fill = BuildChecker();
        Checker.Width = width;
        Checker.Height = height;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        FitToView();
        RefreshLayerList();
        if (ToolSelect != null) ToolSelect.IsEnabled = !_selectionLocked;
        if (SelectionClearBtn != null) SelectionClearBtn.IsEnabled = !_selectionLocked;
    }

    /// <summary>
    /// Keeps a host-provided selection mask authoritative. This is used by the tattoo studio's
    /// mesh-locked UV workflow: the host keeps painting, transforms and filters inside the
    /// selected mesh UVs, so a non-rectangular body zone cannot be replaced with a freehand rectangle.
    /// </summary>
    public bool SelectionLocked
    {
        get => _selectionLocked;
        set
        {
            _selectionLocked = value;
            if (value && _tool == Tool.Select) _tool = Tool.Brush;
            if (ToolSelect != null) ToolSelect.IsEnabled = !value;
            if (SelectionClearBtn != null) SelectionClearBtn.IsEnabled = !value;
            SyncToolButtons();
        }
    }

    /// <summary>Restrict editing to a normalized UV rectangle; null restores the full texture.</summary>
    public void SetSelectionNormalized(double x, double y, double width, double height)
    {
        if (_doc == null || _selectionLocked) return;
        int px = Math.Clamp((int)Math.Round(x * _doc.Width), 0, _doc.Width - 1);
        int py = Math.Clamp((int)Math.Round(y * _doc.Height), 0, _doc.Height - 1);
        int pw = Math.Clamp((int)Math.Round(width * _doc.Width), 1, _doc.Width - px);
        int ph = Math.Clamp((int)Math.Round(height * _doc.Height), 1, _doc.Height - py);
        _doc.SelectionMask = null;
        _doc.Selection = new Int32Rect(px, py, pw, ph);
        SelectionOverlay.Visibility = Visibility.Collapsed;
        UpdateMarquee(px, py, pw, ph);
    }

    /// <summary>Apply a pixel-accurate mask produced from a GTA mesh UV projection.</summary>
    public void SetSelectionMask(byte[] mask, int width, int height) => SetSelectionMask(mask, width, height, true);

    private void SetSelectionMask(byte[] mask, int width, int height, bool storeBase)
    {
        if (_doc == null || width != _doc.Width || height != _doc.Height || mask.Length != width * height) return;
        // Remember the untouched zone footprint so a polygon refine (below) can intersect the zone,
        // and so switching back restores the full zone rather than the last refined sub-region.
        if (storeBase && _selectionLocked) _lockedBaseMask = (byte[])mask.Clone();
        _doc.SelectionMask = mask;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            if (mask[y * width + x] == 0) continue;
            minX = Math.Min(minX, x); minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
        }
        if (maxX < 0) { ClearSelection(); return; }
        _doc.Selection = new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        UpdateSelectionOverlay(mask, width, height);
        // The UV footprint is non-rectangular. Showing only its bounding rectangle would imply
        // that the corners are editable, so the overlay is the sole visual selection indicator.
        Marquee.Visibility = Visibility.Collapsed;
    }

    public void ClearSelection()
    {
        if (_doc == null) return;
        _doc.Selection = null;
        _doc.SelectionMask = null;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
    }

    /// <summary>Paints a lightweight visual veil over the UV atlas so the locked mesh footprint is
    /// obvious. The pixel mask itself remains authoritative for editing; this is only feedback.</summary>
    private void UpdateSelectionOverlay(byte[] mask, int width, int height)
    {
        var pixels = new byte[checked(width * height * 4)];
        for (int i = 0, p = 0; i < mask.Length; i++, p += 4)
        {
            if (mask[i] == 0)
            {
                pixels[p] = 0; pixels[p + 1] = 0; pixels[p + 2] = 0; pixels[p + 3] = 92;
            }
            else
            {
                pixels[p] = 150; pixels[p + 1] = 90; pixels[p + 2] = 255; pixels[p + 3] = 42;
            }
        }

        var overlay = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        overlay.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        overlay.Freeze();
        SelectionOverlay.Source = overlay;
        SelectionOverlay.Width = width;
        SelectionOverlay.Height = height;
        SelectionOverlay.Visibility = Visibility.Visible;
    }

    public void LoadBaseImage(BitmapSource img)
    {
        var conv = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var bytes = new byte[w * h * 4];
        conv.CopyPixels(bytes, w * 4, 0);

        var doc = new RasterDocument(w, h);
        SetDocument(doc);
        var baseL = doc.AddLayer("Basis", locked: true);
        baseL.LoadBgra(bytes);
        doc.AddLayer("Malschicht");
        doc.CompositeAll();

        CanvasImage.Source = doc.Composite;
        CanvasHost.Width = w; CanvasHost.Height = h;
        Checker.Fill = BuildChecker();
        Checker.Width = w; Checker.Height = h;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        FitToView();
        RefreshLayerList();
        if (ToolSelect != null) ToolSelect.IsEnabled = !_selectionLocked;
        if (SelectionClearBtn != null) SelectionClearBtn.IsEnabled = !_selectionLocked;
    }

    /// <summary>Start a fresh document of the given size, optionally with a solid background base layer.</summary>
    public void NewDocument(int w, int h, Color? bg = null)
    {
        var doc = new RasterDocument(w, h);
        SetDocument(doc);
        var baseL = doc.AddLayer("Basis", locked: true);
        if (bg is { } c)
            for (int i = 0; i < baseL.Px.Length; i += 4) { baseL.Px[i] = c.B; baseL.Px[i + 1] = c.G; baseL.Px[i + 2] = c.R; baseL.Px[i + 3] = c.A; }
        doc.AddLayer("Malschicht");
        doc.CompositeAll();

        CanvasImage.Source = doc.Composite;
        CanvasHost.Width = w; CanvasHost.Height = h;
        Checker.Fill = BuildChecker(); Checker.Width = w; Checker.Height = h;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        FitToView();
        RefreshLayerList();
        if (ToolSelect != null) ToolSelect.IsEnabled = !_selectionLocked;
        if (SelectionClearBtn != null) SelectionClearBtn.IsEnabled = !_selectionLocked;
    }

    /// <summary>Creates the transparent square canvas used for a GTA ped-decoration artwork.</summary>
    public void NewArtworkDocument(int size = 512) => NewDocument(size, size);

    /// <summary>
    /// Creates a tattoo document whose GTA diffuse is only a visual reference beneath the editable
    /// layers. The reference is not shown as a layer and is excluded from transparent exports.
    /// </summary>
    public void LoadReferenceImage(BitmapSource img)
    {
        var conv = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var bytes = new byte[checked(w * h * 4)];
        conv.CopyPixels(bytes, w * 4, 0);

        SetDocument(new RasterDocument(w, h));
        _doc!.SetReferenceBgra(bytes);
        _doc.AddLayer("Tattoo-Artwork");
        ShowDocumentSurface(w, h);
    }

    /// <summary>Attaches a cached workspace document without flattening or losing its layers.</summary>
    public void AttachDocument(RasterDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        SetDocument(document);
        document.Selection = null;
        document.SelectionMask = null;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
        ShowDocumentSurface(document.Width, document.Height);
    }

    /// <summary>Returns only editable BGRA artwork; visual skin/reference pixels are excluded.</summary>
    public byte[] ExportArtworkBgra() => _doc?.FlattenEditableBgra() ?? Array.Empty<byte>();

    /// <summary>
    /// Loads an image as editable tattoo artwork. Unlike <see cref="LoadBaseImage"/>, the image is
    /// not treated as the locked skin reference, so transparent pixels remain transparent in the
    /// exported YTD and the live preview can project it onto the actual ped texture.
    /// </summary>
    public void LoadArtworkImage(BitmapSource img)
    {
        var conv = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var bytes = new byte[w * h * 4];
        conv.CopyPixels(bytes, w * 4, 0);

        var doc = new RasterDocument(w, h);
        SetDocument(doc);
        doc.AddLayer("Basis", locked: true); // transparent reference/background
        var artwork = doc.AddLayer("Artwork");
        artwork.LoadBgra(bytes);
        doc.CompositeAll();

        CanvasImage.Source = doc.Composite;
        CanvasHost.Width = w; CanvasHost.Height = h;
        Checker.Fill = BuildChecker(); Checker.Width = w; Checker.Height = h;
        SelectionOverlay.Source = null;
        SelectionOverlay.Visibility = Visibility.Collapsed;
        Marquee.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        FitToView();
        RefreshLayerList();
        if (ToolSelect != null) ToolSelect.IsEnabled = !_selectionLocked;
        if (SelectionClearBtn != null) SelectionClearBtn.IsEnabled = !_selectionLocked;
    }

    /// <summary>
    /// Imports an artwork file as a new editable layer without replacing the ped diffuse. The
    /// artwork is fitted to the UV atlas, centered, and clipped immediately to the host-provided
    /// selection mask so imported pixels cannot bypass a locked tattoo zone.
    /// </summary>
    public bool ImportArtworkImage(BitmapSource img)
    {
        if (_doc == null) return false;
        ArgumentNullException.ThrowIfNull(img);

        double fit = Math.Min(1.0, Math.Min(_doc.Width / (double)Math.Max(1, img.PixelWidth),
                                            _doc.Height / (double)Math.Max(1, img.PixelHeight)) * 0.65);
        if (!double.IsFinite(fit) || fit <= 0) return false;

        BitmapSource source = img;
        if (Math.Abs(fit - 1.0) > 0.0001)
        {
            var scaled = new TransformedBitmap(img, new ScaleTransform(fit, fit));
            scaled.Freeze();
            source = scaled;
        }

        var conv = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var pixels = new byte[checked(w * h * 4)];
        conv.CopyPixels(pixels, w * 4, 0);
        var layer = _doc.AddPaintLayerWithHistory("Tattoo-Artwork");
        int left = (_doc.Width - w) / 2, top = (_doc.Height - h) / 2;
        bool wrote = false;

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int tx = left + x, ty = top + y;
            int so = (y * w + x) * 4;
            if (pixels[so + 3] == 0 || !_doc.IsInsideSelection(tx, ty)) continue;
            int o = (ty * _doc.Width + tx) * 4;
            layer.Px[o] = pixels[so]; layer.Px[o + 1] = pixels[so + 1];
            layer.Px[o + 2] = pixels[so + 2]; layer.Px[o + 3] = pixels[so + 3];
            wrote = true;
        }

        if (!wrote)
        {
            _doc.RemoveActiveLayer();
            return false;
        }

        _doc.CompositeAll();
        CanvasImage.Source = _doc.Composite;
        RefreshLayerList();
        EditCommitted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Flatten the whole document to a Magick RGBA image (for .ytd export by the host).</summary>
    public MagickImage FlattenToMagick()
    {
        if (_doc == null) return new MagickImage(MagickColors.Transparent, 16, 16);
        var bgra = _doc.FlattenBgra();
        var rgba = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        { rgba[i] = bgra[i + 2]; rgba[i + 1] = bgra[i + 1]; rgba[i + 2] = bgra[i]; rgba[i + 3] = bgra[i + 3]; }
        return new MagickImage(rgba, new PixelReadSettings((uint)_doc.Width, (uint)_doc.Height, StorageType.Char, PixelMapping.RGBA));
    }

    /// <summary>Export artwork layers with transparency, excluding the locked GTA UV reference.</summary>
    public MagickImage FlattenArtworkToMagick()
    {
        if (_doc == null) return new MagickImage(MagickColors.Transparent, 16, 16);
        var bgra = _doc.FlattenEditableBgra();
        var rgba = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        { rgba[i] = bgra[i + 2]; rgba[i + 1] = bgra[i + 1]; rgba[i + 2] = bgra[i]; rgba[i + 3] = bgra[i + 3]; }
        return new MagickImage(rgba, new PixelReadSettings((uint)_doc.Width, (uint)_doc.Height, StorageType.Char, PixelMapping.RGBA));
    }

    // ── tools ───────────────────────────────────────────────────────────────────
    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (_selectionLocked && ReferenceEquals(sender, ToolSelect))
        {
            _tool = Tool.Brush;
            SyncToolButtons();
            return;
        }
        foreach (var (tb, t) in new[] { (ToolBrush, Tool.Brush), (ToolEraser, Tool.Eraser), (ToolFill, Tool.Fill), (ToolGradient, Tool.Gradient),
            (ToolPick, Tool.Pick), (ToolMove, Tool.Move), (ToolSelect, Tool.Select), (ToolRect, Tool.Rect), (ToolEllipse, Tool.Ellipse), (ToolLine, Tool.Line), (ToolText, Tool.Text), (ToolClone, Tool.Clone), (ToolPoly, Tool.Poly) })
            if (ReferenceEquals(sender, tb)) _tool = t;
        SyncToolButtons();
    }

    private void SyncToolButtons()
    {
        ToolBrush.IsChecked = _tool == Tool.Brush; ToolEraser.IsChecked = _tool == Tool.Eraser;
        ToolFill.IsChecked = _tool == Tool.Fill; ToolGradient.IsChecked = _tool == Tool.Gradient;
        ToolPick.IsChecked = _tool == Tool.Pick; ToolMove.IsChecked = _tool == Tool.Move; ToolSelect.IsChecked = _tool == Tool.Select;
        ToolRect.IsChecked = _tool == Tool.Rect; ToolEllipse.IsChecked = _tool == Tool.Ellipse;
        ToolLine.IsChecked = _tool == Tool.Line; ToolText.IsChecked = _tool == Tool.Text; ToolClone.IsChecked = _tool == Tool.Clone;
        if (ToolPoly != null) ToolPoly.IsChecked = _tool == Tool.Poly;
        if (_tool != Tool.Poly && _polyActive) CancelPolygon();
        if (_tool == Tool.Clone && _cloneSrc is { } s) ShowCloneSrc(s);
        else CloneSrcDot.Visibility = Visibility.Collapsed;
    }

    private void ShowCloneSrc(Point p)
    {
        CloneSrcDot.Margin = new Thickness(p.X - 7, p.Y - 7, 0, 0);
        CloneSrcDot.Visibility = Visibility.Visible;
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        if (_selectionLocked) return;
        ClearSelection();
    }

    private void UpdateMarquee(int x, int y, int w, int h)
    {
        Marquee.Margin = new Thickness(x, y, 0, 0); Marquee.Width = Math.Max(0, w); Marquee.Height = Math.Max(0, h);
        Marquee.Visibility = (w > 0 && h > 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── shape / gradient / text tools ─────────────────────────────────────────────
    private void UpdateShapePreview(Point cur)
    {
        HideShapePreviews();
        int x = (int)Math.Min(_shapeStart.X, cur.X), y = (int)Math.Min(_shapeStart.Y, cur.Y);
        int w = (int)Math.Abs(cur.X - _shapeStart.X), h = (int)Math.Abs(cur.Y - _shapeStart.Y);
        switch (_tool)
        {
            case Tool.Rect: PreviewRect.Margin = new Thickness(x, y, 0, 0); PreviewRect.Width = w; PreviewRect.Height = h; PreviewRect.Visibility = Visibility.Visible; break;
            case Tool.Ellipse: PreviewEllipse.Margin = new Thickness(x, y, 0, 0); PreviewEllipse.Width = w; PreviewEllipse.Height = h; PreviewEllipse.Visibility = Visibility.Visible; break;
            case Tool.Gradient:
            case Tool.Line: PreviewLine.X1 = _shapeStart.X; PreviewLine.Y1 = _shapeStart.Y; PreviewLine.X2 = cur.X; PreviewLine.Y2 = cur.Y; PreviewLine.Visibility = Visibility.Visible; break;
        }
    }
    private void HideShapePreviews() { PreviewRect.Visibility = PreviewEllipse.Visibility = PreviewLine.Visibility = Visibility.Collapsed; }

    private void RasterizeShape(Point end)
    {
        if (_doc == null) return;
        int x0 = (int)_shapeStart.X, y0 = (int)_shapeStart.Y, x1 = (int)end.X, y1 = (int)end.Y;
        var c = _color; double th = SizeSlider.Value;
        switch (_tool)
        {
            case Tool.Rect: _doc.RunOnActive(px => Adjustments.FillRect(px, _doc.Width, _doc.Height, x0, y0, x1, y1, c.B, c.G, c.R, 255)); break;
            case Tool.Ellipse: _doc.RunOnActive(px => Adjustments.FillEllipse(px, _doc.Width, _doc.Height, x0, y0, x1, y1, c.B, c.G, c.R, 255)); break;
            case Tool.Line: _doc.RunOnActive(px => Adjustments.DrawLine(px, _doc.Width, _doc.Height, x0, y0, x1, y1, th, c.B, c.G, c.R, 255)); break;
            case Tool.Gradient: _doc.RunOnActive(px => Adjustments.LinearGradient(px, _doc.Width, _doc.Height, x0, y0, x1, y1, c.B, c.G, c.R)); break;
        }
    }

    // ── polygon mask (custom selection via connection points) ─────────────────────
    private void UpdatePolyPreview(Point? cursor)
    {
        if (PolyPreview == null) return;
        var pc = new PointCollection(_polyPts);
        if (cursor is { } c) pc.Add(c);
        if (_polyPts.Count >= 2) pc.Add(_polyPts[0]);   // hint the closing edge
        PolyPreview.Points = pc;
        PolyPreview.Visibility = _polyPts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_polyPts.Count > 0)
        {
            var f = _polyPts[0];
            PolyStartDot.Margin = new Thickness(f.X - 5, f.Y - 5, 0, 0);
            PolyStartDot.Visibility = Visibility.Visible;
        }
        else PolyStartDot.Visibility = Visibility.Collapsed;
    }

    private void CancelPolygon()
    {
        _polyActive = false; _polyPts.Clear();
        if (PolyPreview != null) PolyPreview.Visibility = Visibility.Collapsed;
        if (PolyStartDot != null) PolyStartDot.Visibility = Visibility.Collapsed;
        ViewCanvas?.ReleaseMouseCapture();
    }

    private void ClosePolygon()
    {
        if (_doc == null || _polyPts.Count < 3) { CancelPolygon(); return; }
        var mask = RasterizePolygonMask(_polyPts);
        if (_selectionLocked && _lockedBaseMask != null)
            for (int i = 0; i < mask.Length; i++)
                mask[i] = (mask[i] != 0 && _lockedBaseMask[i] != 0) ? (byte)255 : (byte)0;
        CancelPolygon();
        SetSelectionMask(mask, _doc.Width, _doc.Height, storeBase: false);
    }

    private byte[] RasterizePolygonMask(IReadOnlyList<Point> pts)
    {
        int w = _doc!.Width, h = _doc.Height;
        var geo = new StreamGeometry { FillRule = System.Windows.Media.FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], false, false);
        }
        geo.Freeze();
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawGeometry(System.Windows.Media.Brushes.White, null, geo);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
        var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[w * h * 4]; conv.CopyPixels(bytes, w * 4, 0);
        var mask = new byte[w * h];
        for (int i = 0, p = 3; i < mask.Length; i++, p += 4) mask[i] = bytes[p];
        return mask;
    }

    private void StampText(int px, int py)
    {
        if (_doc == null || string.IsNullOrEmpty(txtInput.Text)) return;
        try
        {
            string fam = FontCombo.SelectedItem as string ?? "Bahnschrift, Segoe UI";
            var style = (TextItalic.IsChecked == true) ? FontStyles.Italic : FontStyles.Normal;
            var weight = (TextBold.IsChecked == true) ? FontWeights.Bold : FontWeights.Normal;
            var ft = new FormattedText(txtInput.Text, System.Globalization.CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight, new Typeface(new FontFamily(fam), style, weight, FontStretches.Normal),
                TextSize.Value, new SolidColorBrush(_color), 1.0);
            int w = (int)Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 2, h = (int)Math.Ceiling(ft.Height) + 2;
            if (w <= 0 || h <= 0) return;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(1, 1));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
            var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[w * h * 4]; conv.CopyPixels(bytes, w * 4, 0);
            _doc.StampImage(bytes, w, h, px - w / 2, py - h / 2);
        }
        catch { }
    }

    private Point ToPixel(MouseEventArgs e) => e.GetPosition(CanvasImage);

    private void Canvas_Down(object sender, MouseButtonEventArgs e)
    {
        if (_doc == null) return;
        Focus();   // enable keyboard shortcuts once the canvas is used
        var p = ToPixel(e);
        int px = (int)p.X, py = (int)p.Y;
        switch (_tool)
        {
            case Tool.Pick:
                SetColor(_doc.SampleComposite(px, py)); break;
            case Tool.Fill:
                _doc.BeginPixelEdit();
                var r = _doc.FloodFill(px, py, _color, 32);
                _doc.CommitPixelEdit();
                _doc.CompositeRegion(r.X, r.Y, r.Width, r.Height);
                break;
            case Tool.Brush:
            case Tool.Eraser:
                _painting = true; _last = p;
                ViewCanvas.CaptureMouse();
                _strokeIsMask = _maskEdit && _doc.ActiveLayer?.Mask != null;
                if (_strokeIsMask)
                {
                    _doc.BeginMaskEdit();
                    var dm = _doc.StampMask(p, p, SizeSlider.Value / 2.0, (byte)(_tool == Tool.Eraser ? 0 : 255), HardSlider.Value, FlowSlider.Value);
                    _doc.CompositeRegion(dm.X, dm.Y, dm.Width, dm.Height);
                }
                else
                {
                    _doc.BeginPixelEdit();
                    var d = _doc.StampLine(p, p, SizeSlider.Value / 2.0, _color, HardSlider.Value, FlowSlider.Value, _tool == Tool.Eraser);
                    _doc.CompositeRegion(d.X, d.Y, d.Width, d.Height);
                }
                break;
            case Tool.Move:
                _painting = true; _last = p; ViewCanvas.CaptureMouse(); _doc.BeginPixelEdit();
                break;
            case Tool.Clone:
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) { _cloneSrc = p; ShowCloneSrc(p); break; }
                if (_cloneSrc == null) break;   // Alt+Klick zum Setzen der Quelle nötig
                _cloneOffX = (int)(_cloneSrc.Value.X - p.X); _cloneOffY = (int)(_cloneSrc.Value.Y - p.Y);
                _painting = true; _cloneStroking = true; _last = p; ViewCanvas.CaptureMouse();
                _doc.BeginPixelEdit(); _doc.BeginCloneStroke();
                var dcl = _doc.StampClone(p, p, SizeSlider.Value / 2.0, _cloneOffX, _cloneOffY, HardSlider.Value, FlowSlider.Value);
                _doc.CompositeRegion(dcl.X, dcl.Y, dcl.Width, dcl.Height);
                break;
            case Tool.Select:
                if (_selectionLocked) return;
                _selecting = true; _selStart = p; ViewCanvas.CaptureMouse();
                UpdateMarquee((int)p.X, (int)p.Y, 0, 0);
                break;
            case Tool.Gradient:
            case Tool.Rect:
            case Tool.Ellipse:
            case Tool.Line:
                _shaping = true; _shapeStart = p; ViewCanvas.CaptureMouse();
                break;
            case Tool.Poly:
                if (e.ClickCount == 2) { ClosePolygon(); break; }
                if (_polyActive && _polyPts.Count >= 3 &&
                    (p - _polyPts[0]).Length <= Math.Max(6.0, 10.0 / _zoom)) { ClosePolygon(); break; }
                _polyActive = true; _polyPts.Add(p); ViewCanvas.CaptureMouse();
                UpdatePolyPreview(null);
                break;
            case Tool.Text:
                StampText(px, py);
                break;
        }
    }

    private void Canvas_Move(object sender, MouseEventArgs e)
    {
        UpdateBrushCursor(e);
        if (_panning)
        {
            var cur = e.GetPosition(ViewCanvas);
            PanT.X += cur.X - _panStart.X; PanT.Y += cur.Y - _panStart.Y; _panStart = cur; return;
        }
        if (_selecting && _doc != null)
        {
            var cur = ToPixel(e);
            int x = (int)Math.Min(_selStart.X, cur.X), y = (int)Math.Min(_selStart.Y, cur.Y);
            UpdateMarquee(x, y, (int)Math.Abs(cur.X - _selStart.X), (int)Math.Abs(cur.Y - _selStart.Y));
            return;
        }
        if (_polyActive && _doc != null) { UpdatePolyPreview(ToPixel(e)); return; }
        if (_shaping && _doc != null) { UpdateShapePreview(ToPixel(e)); return; }
        if (!_painting || _doc == null) return;
        var p = ToPixel(e);
        if (_tool is Tool.Brush or Tool.Eraser)
        {
            if (_strokeIsMask)
            {
                var dm = _doc.StampMask(_last, p, SizeSlider.Value / 2.0, (byte)(_tool == Tool.Eraser ? 0 : 255), HardSlider.Value, FlowSlider.Value);
                _doc.CompositeRegion(dm.X, dm.Y, dm.Width, dm.Height);
            }
            else
            {
                var d = _doc.StampLine(_last, p, SizeSlider.Value / 2.0, _color, HardSlider.Value, FlowSlider.Value, _tool == Tool.Eraser);
                _doc.CompositeRegion(d.X, d.Y, d.Width, d.Height);
            }
        }
        else if (_tool == Tool.Move)
        {
            _doc.MoveActivePixels((int)(p.X - _last.X), (int)(p.Y - _last.Y));
            _doc.CompositeAll();
        }
        else if (_tool == Tool.Clone && _cloneStroking)
        {
            var dcl = _doc.StampClone(_last, p, SizeSlider.Value / 2.0, _cloneOffX, _cloneOffY, HardSlider.Value, FlowSlider.Value);
            _doc.CompositeRegion(dcl.X, dcl.Y, dcl.Width, dcl.Height);
            ShowCloneSrc(new Point(p.X + _cloneOffX, p.Y + _cloneOffY));
        }
        _last = p;
    }

    /// <summary>Raised after any edit that changes the document commits (stroke/shape end) — hosts use
    /// it to live-preview the flattened result (e.g. a tattoo on the 3D ped).</summary>
    public event EventHandler? EditCommitted;

    private void Canvas_Up(object sender, MouseButtonEventArgs e)
    {
        if (_shaping && _doc != null)
        {
            RasterizeShape(ToPixel(e)); _shaping = false; HideShapePreviews(); ViewCanvas.ReleaseMouseCapture();
            EditCommitted?.Invoke(this, EventArgs.Empty); return;
        }
        if (_selecting && _doc != null)
        {
            if (_selectionLocked) { _selecting = false; ViewCanvas.ReleaseMouseCapture(); return; }
            int x = Math.Clamp((int)Marquee.Margin.Left, 0, _doc.Width);
            int y = Math.Clamp((int)Marquee.Margin.Top, 0, _doc.Height);
            int w = Math.Min((int)Marquee.Width, _doc.Width - x);
            int h = Math.Min((int)Marquee.Height, _doc.Height - y);
            _doc.SelectionMask = null;
            _doc.Selection = (w > 2 && h > 2) ? new System.Windows.Int32Rect(x, y, w, h) : null;
            if (_doc.Selection == null) Marquee.Visibility = Visibility.Collapsed;
            _selecting = false; ViewCanvas.ReleaseMouseCapture(); return;
        }
        bool didEdit = _painting && _doc != null;
        if (didEdit) { if (_strokeIsMask) _doc!.CommitMaskEdit(); else _doc!.CommitPixelEdit(); }
        if (_cloneStroking) { _doc?.EndCloneStroke(); _cloneStroking = false; if (_cloneSrc is { } s) ShowCloneSrc(s); }
        _painting = false; _strokeIsMask = false; ViewCanvas.ReleaseMouseCapture();
        if (didEdit) EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void Canvas_PanStart(object sender, MouseButtonEventArgs e) { _panning = true; _panStart = e.GetPosition(ViewCanvas); ViewCanvas.CaptureMouse(); }
    private void Canvas_PanEnd(object sender, MouseButtonEventArgs e) { _panning = false; ViewCanvas.ReleaseMouseCapture(); }

    private void Canvas_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_doc == null) return;
        var cp = e.GetPosition(ViewCanvas);
        double old = _zoom;
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.1, 24);
        PanT.X = cp.X - (cp.X - PanT.X) / old * _zoom;
        PanT.Y = cp.Y - (cp.Y - PanT.Y) / old * _zoom;
        ZoomT.ScaleX = ZoomT.ScaleY = _zoom;
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void FitToView()
    {
        if (_doc == null || ViewCanvas.ActualWidth <= 0) { _zoom = 1; ZoomT.ScaleX = ZoomT.ScaleY = 1; PanT.X = PanT.Y = 0; return; }
        _zoom = Math.Min((ViewCanvas.ActualWidth - 40) / _doc.Width, (ViewCanvas.ActualHeight - 40) / _doc.Height);
        _zoom = Math.Clamp(_zoom, 0.1, 8);
        ZoomT.ScaleX = ZoomT.ScaleY = _zoom;
        PanT.X = (ViewCanvas.ActualWidth - _doc.Width * _zoom) / 2;
        PanT.Y = (ViewCanvas.ActualHeight - _doc.Height * _zoom) / 2;
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void UpdateBrushCursor(MouseEventArgs e)
    {
        if (_doc == null || (_tool != Tool.Brush && _tool != Tool.Eraser && _tool != Tool.Clone)) { BrushCursor.Visibility = Visibility.Collapsed; return; }
        double d = SizeSlider.Value * _zoom;
        var vp = e.GetPosition(ViewCanvas);
        BrushCursor.Width = d; BrushCursor.Height = d;
        Canvas.SetLeft(BrushCursor, vp.X - d / 2); Canvas.SetTop(BrushCursor, vp.Y - d / 2);
        BrushCursor.Visibility = Visibility.Visible;
    }

    // ── colour ───────────────────────────────────────────────────────────────────
    private void BuildSwatches()
    {
        foreach (var hex in SwatchHex)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 5, 5), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(c), BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("StrokeBrush"),
                Template = MiniSwatchTemplate(),
            };
            b.Click += (_, _) => SetColor(c);
            Swatches.Children.Add(b);
        }
    }
    private ControlTemplate MiniSwatchTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var f = new FrameworkElementFactory(typeof(Border));
        f.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        f.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        f.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        f.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
        t.VisualTree = f; return t;
    }

    private void SetColor(Color c)
    {
        _color = Color.FromRgb(c.R, c.G, c.B);
        RgbToHsv(c, out _hue, out _sat, out _val);
        _suppress = true; HueSlider.Value = _hue; _suppress = false;
        UpdateHueRect(); PositionSvDot(); UpdateColorUi();
    }
    private void UpdateColorUi()
    {
        if (ColorPreview == null || HexBox == null) return;   // still building the control
        ColorPreview.Background = new SolidColorBrush(_color);
        HexBox.Text = $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}";
    }
    private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The HueSlider's initial value fires ValueChanged DURING InitializeComponent, before the
        // colour-preview / SV controls exist → guard against a null-ref while still constructing.
        if (_suppress || SVHue == null || ColorPreview == null) return;
        _hue = HueSlider.Value; UpdateHueRect(); RecomputeColorFromHsv();
    }
    private void UpdateHueRect() { if (SVHue != null) SVHue.Fill = new SolidColorBrush(HsvToRgb(_hue, 1, 1)); }
    private void RecomputeColorFromHsv() { _color = HsvToRgb(_hue, _sat, _val); UpdateColorUi(); }

    private void SizeSvRects()
    {
        double w = SVCanvas.ActualWidth, h = SVCanvas.ActualHeight;
        foreach (var r in new[] { SVHue, SVWhite, SVBlack }) { r.Width = w; r.Height = h; }
    }
    private void PositionSvDot()
    {
        double w = SVCanvas.ActualWidth, h = SVCanvas.ActualHeight;
        Canvas.SetLeft(SVDot, _sat * w - 5); Canvas.SetTop(SVDot, (1 - _val) * h - 5);
    }
    private void SV_Down(object sender, MouseButtonEventArgs e) { _svPicking = true; SVCanvas.CaptureMouse(); SvPick(e); }
    private void SV_Move(object sender, MouseEventArgs e) { if (_svPicking) SvPick(e); }
    private void SV_Up(object sender, MouseButtonEventArgs e) { _svPicking = false; SVCanvas.ReleaseMouseCapture(); }
    private void SvPick(MouseEventArgs e)
    {
        var p = e.GetPosition(SVCanvas);
        _sat = Math.Clamp(p.X / Math.Max(1, SVCanvas.ActualWidth), 0, 1);
        _val = Math.Clamp(1 - p.Y / Math.Max(1, SVCanvas.ActualHeight), 0, 1);
        PositionSvDot(); RecomputeColorFromHsv();
    }
    private void Hex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        try { SetColor((Color)ColorConverter.ConvertFromString(HexBox.Text.Trim())); } catch { }
    }

    private void Brush_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { }

    // ── layers ───────────────────────────────────────────────────────────────────
    private void RefreshLayerList()
    {
        if (_doc == null) return;
        _suppress = true;
        LayerList.ItemsSource = Enumerable.Reverse(_doc.Layers).Select(l => (l.Visible ? "● " : "○ ") + l.Name + (l.Mask != null ? "  ⬚" : "")).ToList();
        LayerList.SelectedIndex = _doc.Layers.Count - 1 - _doc.Active;
        var l = _doc.ActiveLayer;
        if (l != null) { LayerOpacity.Value = l.Opacity; BlendCombo.SelectedItem = l.Blend.ToString(); }
        _suppress = false;
    }
    private void Layer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _doc == null || LayerList.SelectedIndex < 0) return;
        _doc.Active = _doc.Layers.Count - 1 - LayerList.SelectedIndex;
        var l = _doc.ActiveLayer;
        if (l != null) { _suppress = true; LayerOpacity.Value = l.Opacity; BlendCombo.SelectedItem = l.Blend.ToString(); _suppress = false; }
    }
    private void AddLayer_Click(object sender, RoutedEventArgs e) { _doc?.AddPaintLayerWithHistory("Malschicht"); }
    private void DelLayer_Click(object sender, RoutedEventArgs e) { _doc?.RemoveActiveLayer(); }
    private void DupLayer_Click(object sender, RoutedEventArgs e) { _doc?.DuplicateActive(); }
    private void MergeLayer_Click(object sender, RoutedEventArgs e) { _doc?.MergeActiveDown(); }
    private void Layer_Rename(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_doc?.ActiveLayer is not { } l) return;
        var name = PromptText("Ebene umbenennen", l.Name);
        if (!string.IsNullOrWhiteSpace(name)) _doc.RenameActive(name!);
    }

    // Minimal modal text prompt (fully-qualified WPF types to avoid WinForms ambiguity).
    private string? PromptText(string title, string initial)
    {
        var win = new System.Windows.Window
        {
            Title = title, Width = 320, SizeToContent = System.Windows.SizeToContent.Height,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            ResizeMode = System.Windows.ResizeMode.NoResize, WindowStyle = System.Windows.WindowStyle.ToolWindow,
            Owner = System.Windows.Window.GetWindow(this),
        };
        var tb = new System.Windows.Controls.TextBox { Text = initial, Margin = new System.Windows.Thickness(0, 0, 0, 10) };
        var ok = new System.Windows.Controls.Button { Content = "OK", Width = 72, IsDefault = true, Margin = new System.Windows.Thickness(0, 0, 6, 0) };
        var cancel = new System.Windows.Controls.Button { Content = "Abbrechen", Width = 84, IsCancel = true };
        string? result = null;
        ok.Click += (_, _) => { result = tb.Text; win.DialogResult = true; };
        var buttons = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(14) };
        panel.Children.Add(tb); panel.Children.Add(buttons);
        win.Content = panel;
        win.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return win.ShowDialog() == true ? result : null;
    }

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Bilder|*.png;*.webp;*.jpg;*.jpeg;*.bmp|Alle Dateien|*.*",
            Title = "Bild(er) als Ebene einfügen",
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;
        int added = 0;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var bmp = new BitmapImage();
                using (var s = System.IO.File.OpenRead(file))
                { bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = s; bmp.EndInit(); }
                bmp.Freeze();
                if (PlaceImageAsLayer(bmp, System.IO.Path.GetFileNameWithoutExtension(file))) added++;
            }
            catch { }
        }
        if (added > 0)
        {
            _tool = Tool.Move; SyncToolButtons();   // ready to reposition the placed image(s)
            EditCommitted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Inserts an image as a NEW layer (fitted to the canvas, centred, unclipped). Reposition it with the
    /// Move tool (V); a locked tattoo zone still clips the final output. Returns false if nothing visible
    /// landed. Call repeatedly to stack several images as separate layers.
    /// </summary>
    public bool PlaceImageAsLayer(BitmapSource img, string name = "Bild")
    {
        if (_doc == null || img == null) return false;
        double fit = Math.Min(1.0, Math.Min(_doc.Width / (double)Math.Max(1, img.PixelWidth),
                                            _doc.Height / (double)Math.Max(1, img.PixelHeight)));
        BitmapSource src = img;
        if (fit < 0.9999)
        {
            var sc = new TransformedBitmap(img, new ScaleTransform(fit, fit));
            sc.Freeze();
            src = sc;
        }
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[checked(w * h * 4)];
        conv.CopyPixels(px, w * 4, 0);
        var layer = _doc.AddPaintLayerWithHistory(string.IsNullOrWhiteSpace(name) ? "Bild" : name);
        int left = (_doc.Width - w) / 2, top = (_doc.Height - h) / 2;
        bool wrote = false;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int tx = left + x, ty = top + y;
            if (tx < 0 || ty < 0 || tx >= _doc.Width || ty >= _doc.Height) continue;
            int so = (y * w + x) * 4;
            if (px[so + 3] == 0) continue;
            int o = (ty * _doc.Width + tx) * 4;
            layer.Px[o] = px[so]; layer.Px[o + 1] = px[so + 1]; layer.Px[o + 2] = px[so + 2]; layer.Px[o + 3] = px[so + 3];
            wrote = true;
        }
        if (!wrote) { _doc.RemoveActiveLayer(); return false; }
        _doc.CompositeAll();
        CanvasImage.Source = _doc.Composite;
        RefreshLayerList();
        return true;
    }
    private void LayerUp_Click(object sender, RoutedEventArgs e) { _doc?.MoveActive(+1); }
    private void LayerDown_Click(object sender, RoutedEventArgs e) { _doc?.MoveActive(-1); }
    private void LayerOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress || _doc?.ActiveLayer == null) return;
        _doc.ActiveLayer.Opacity = LayerOpacity.Value; _doc.CompositeAll();
    }
    private void Blend_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _doc?.ActiveLayer == null) return;
        if (Enum.TryParse<LayerBlend>(BlendCombo.SelectedItem as string, out var b)) { _doc.ActiveLayer.Blend = b; _doc.CompositeAll(); }
    }

    private void AddMask_Click(object sender, RoutedEventArgs e)
    {
        if (_doc?.ActiveLayer == null) return;
        _doc.EnsureActiveMask();
        MaskEditCheck.IsChecked = true;   // fires MaskEdit_Changed → _maskEdit = true
    }
    private void DelMask_Click(object sender, RoutedEventArgs e)
    {
        _doc?.RemoveActiveMask(); MaskEditCheck.IsChecked = false;
    }
    private void MaskEdit_Changed(object sender, RoutedEventArgs e)
    {
        _maskEdit = MaskEditCheck.IsChecked == true;
        if (_maskEdit) _doc?.EnsureActiveMask();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => _doc?.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => _doc?.Redo();

    // ── adjustments & filters ────────────────────────────────────────────────────
    private void Adj_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (AdjLabelA == null) return;   // during init
        bool showA = true, showB = true;
        switch (AdjCombo.SelectedIndex)
        {
            case 0: AdjLabelA.Text = "Helligkeit"; AdjA.Minimum = -100; AdjA.Maximum = 100; AdjA.Value = 0; AdjLabelB.Text = "Kontrast"; AdjB.Minimum = -100; AdjB.Maximum = 100; AdjB.Value = 0; break;
            case 1: AdjLabelA.Text = "Farbton"; AdjA.Minimum = -180; AdjA.Maximum = 180; AdjA.Value = 0; AdjLabelB.Text = "Sättigung"; AdjB.Minimum = -100; AdjB.Maximum = 100; AdjB.Value = 0; break;
            case 2: AdjLabelA.Text = "Gamma (%)"; AdjA.Minimum = 10; AdjA.Maximum = 300; AdjA.Value = 100; showB = false; break;
            default: showA = false; showB = false; break;   // Invertieren / Entsättigen
        }
        AdjLabelA.Visibility = AdjA.Visibility = showA ? Visibility.Visible : Visibility.Collapsed;
        AdjLabelB.Visibility = AdjB.Visibility = showB ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyAdj_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        switch (AdjCombo.SelectedIndex)
        {
            case 0: _doc.RunOnActive(px => Adjustments.BrightnessContrast(px, AdjA.Value / 100.0, AdjB.Value / 100.0)); break;
            case 1: _doc.RunOnActive(px => Adjustments.HueSatLight(px, AdjA.Value, AdjB.Value / 100.0, 0)); break;
            case 2: _doc.RunOnActive(px => Adjustments.Levels(px, 0, 255, AdjA.Value / 100.0)); break;
            case 3: _doc.RunOnActive(Adjustments.Invert); break;
            case 4: _doc.RunOnActive(Adjustments.Desaturate); break;
        }
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (FilterLabel == null) return;
        switch (FilterCombo.SelectedIndex)
        {
            case 0: FilterLabel.Text = "Radius"; FilterAmount.Minimum = 1; FilterAmount.Maximum = 20; FilterAmount.Value = 4; break;
            case 1: FilterLabel.Text = "Stärke"; FilterAmount.Minimum = 0; FilterAmount.Maximum = 300; FilterAmount.Value = 100; break;
            case 2: FilterLabel.Text = "Stärke"; FilterAmount.Minimum = 0; FilterAmount.Maximum = 100; FilterAmount.Value = 20; break;
        }
    }

    private void ApplyFilter_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        switch (FilterCombo.SelectedIndex)
        {
            case 0: _doc.RunOnActive(px => Adjustments.GaussianBlur(px, _doc.Width, _doc.Height, FilterAmount.Value)); break;
            case 1: _doc.RunOnActive(px => Adjustments.Sharpen(px, _doc.Width, _doc.Height, FilterAmount.Value / 100.0)); break;
            case 2: _doc.RunOnActive(px => Adjustments.AddNoise(px, FilterAmount.Value / 100.0)); break;
            case 3: { var c = _color; _doc.RunOnActive(px => Adjustments.Outline(px, _doc.Width, _doc.Height, (int)FilterAmount.Value, c.B, c.G, c.R)); break; }
        }
        EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    // ── transform (scale / rotate / flip the active layer) ────────────────────────
    private void TransformSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // A slider's ValueChanged fires while the XAML is still loading (Minimum coercion), before the
        // sibling controls exist — guard every reference until the control is fully built.
        if (ScaleLabel == null || RotateLabel == null || ScaleSlider == null || RotateSlider == null) return;
        ScaleLabel.Text = $"Skalierung {Math.Round(ScaleSlider.Value)} %";
        RotateLabel.Text = $"Drehung {Math.Round(RotateSlider.Value)}°";
    }

    private void ApplyTransform_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        _doc.TransformActive(ScaleSlider.Value / 100.0, RotateSlider.Value);
        ScaleSlider.Value = 100; RotateSlider.Value = 0;   // the transform is now baked into the layer
        EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void FlipH_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        _doc.TransformActive(1.0, 0.0, flipH: true);
        EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void FlipV_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        _doc.TransformActive(1.0, 0.0, flipV: true);
        EditCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void PopulateFonts()
    {
        string[] preferred = { "Bahnschrift", "Segoe UI", "Arial", "Impact", "Times New Roman",
            "Consolas", "Comic Sans MS", "Georgia", "Verdana", "Tahoma", "Trebuchet MS" };
        var installed = new HashSet<string>(System.Windows.Media.Fonts.SystemFontFamilies
            .Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        foreach (var f in preferred) if (installed.Contains(f)) FontCombo.Items.Add(f);
        foreach (var f in installed.OrderBy(s => s)) if (!FontCombo.Items.Contains(f)) FontCombo.Items.Add(f);
        FontCombo.SelectedItem = FontCombo.Items.Contains("Bahnschrift") ? "Bahnschrift"
            : (FontCombo.Items.Count > 0 ? FontCombo.Items[0] : null);
    }

    // ── helpers: HSV + checker ───────────────────────────────────────────────────
    private static Color HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360; double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
        double r, g, b;
        if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; } else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
    private static void RgbToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max; s = max <= 0 ? 0 : d / max;
        if (d <= 0) { h = 0; return; }
        if (max == r) h = 60 * (((g - b) / d) % 6);
        else if (max == g) h = 60 * ((b - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }
    private static DrawingBrush BuildChecker()
    {
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        var dark = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x28));
        dg.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        dg.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(8, 8, 8, 8))));
        return new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
    }
}
