using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GustavosClothes.Engine.Tattoos;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;

namespace GustavosAssetEditor.Studios.ProEditor;

public enum LayerBlend { Normal, Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, SoftLight, HardLight, Difference, Add, Subtract }

/// <summary>One raster layer: a BGRA (straight-alpha) pixel buffer plus its blend state and optional mask.
/// Buffers are kept as plain byte[] so painting, history snapshots and compositing are all cheap.</summary>
public sealed class RasterLayer
{
    public string Name;
    public readonly int Width, Height;
    public byte[] Px;                 // BGRA, straight alpha
    public byte[]? Mask;              // optional 8-bit alpha multiplier (one byte per pixel), null = none
    public bool Visible = true;
    public double Opacity = 1.0;      // 0..1
    public LayerBlend Blend = LayerBlend.Normal;
    public bool Locked;               // base layer can't be deleted/moved

    public RasterLayer(int w, int h, string name)
    {
        Width = w; Height = h; Name = name;
        Px = new byte[w * h * 4];
    }

    public void Clear() => Array.Clear(Px);

    public RasterLayer CloneShallowMeta() => new(Width, Height, Name)
    { Visible = Visible, Opacity = Opacity, Blend = Blend, Locked = Locked, Mask = Mask == null ? null : (byte[])Mask.Clone() };

    /// <summary>Load BGRA pixels (straight alpha) sized to this layer.</summary>
    public void LoadBgra(byte[] bgra)
    {
        if (bgra.Length == Px.Length) Array.Copy(bgra, Px, Px.Length);
    }
}

/// <summary>
/// A layered raster document with real Photoshop-style blend modes, region compositing (only the dirty
/// rectangle is recomposited during a brush stroke, so painting stays smooth) and an undo/redo history
/// of per-layer pixel snapshots + structural operations. WPF only for the output <see cref="Composite"/>.
/// </summary>
public sealed class RasterDocument
{
    public int Width { get; }
    public int Height { get; }
    public List<RasterLayer> Layers { get; } = new();   // index 0 = bottom
    public int Active { get; set; }
    public WriteableBitmap Composite { get; }
    private readonly byte[] _comp;                        // BGRA straight-alpha composite buffer
    private byte[]? _referenceBgra;                       // optional visual reference, never an editable layer
    private byte[]? _referenceDisplayBgra;                // masked display copy; source remains intact

    public RasterLayer? ActiveLayer => (Active >= 0 && Active < Layers.Count) ? Layers[Active] : null;
    public event EventHandler? LayersChanged;

    /// <summary>Optional rectangular selection — brush, fill and adjustments are confined to it.</summary>
    public Int32Rect? Selection { get; set; }
    /// <summary>Optional pixel-accurate selection mask in document order (one byte per pixel).</summary>
    public byte[]? SelectionMask { get; set; }
    private bool InSel(int x, int y)
    {
        if (Selection is { } s && (x < s.X || y < s.Y || x >= s.X + s.Width || y >= s.Y + s.Height)) return false;
        return SelectionMask == null || (uint)(y * Width + x) < (uint)SelectionMask.Length && SelectionMask[y * Width + x] != 0;
    }

    /// <summary>Returns whether a document pixel belongs to the current rectangular/mask selection.</summary>
    public bool IsInsideSelection(int x, int y)
        => (uint)x < (uint)Width && (uint)y < (uint)Height && InSel(x, y);

    // ── history ──────────────────────────────────────────────────────────────
    private abstract class Op { public abstract void Undo(RasterDocument d); public abstract void Redo(RasterDocument d); }
    private readonly Stack<Op> _undo = new();
    private readonly Stack<Op> _redo = new();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public event EventHandler? HistoryChanged;

    /// <summary>Whether this document has a non-editable visual reference beneath its layers.</summary>
    public bool HasReference => _referenceBgra != null;

    /// <summary>
    /// Sets the visual reference used by the canvas. It participates in the on-screen composite but
    /// is intentionally outside <see cref="Layers"/> and therefore never appears in the layer list
    /// or in <see cref="FlattenEditableBgra"/>.
    /// </summary>
    public void SetReferenceBgra(byte[] bgra)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (bgra.Length != Width * Height * 4)
            throw new ArgumentException("Reference buffer size does not match the document.", nameof(bgra));
        _referenceBgra = (byte[])bgra.Clone();
        _referenceDisplayBgra = (byte[])bgra.Clone();
        CompositeAll();
    }

    /// <summary>
    /// Restricts the visual reference to a pixel-accurate UV footprint. This never changes the
    /// editable layers or the transparent export; it only controls which part of the GTA skin
    /// remains visible underneath the tattoo artwork.
    /// </summary>
    public void SetReferenceMask(byte[] mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.Length != Width * Height)
            throw new ArgumentException("Reference mask size does not match the document.", nameof(mask));
        if (_referenceBgra == null)
        {
            _referenceDisplayBgra = null;
            CompositeAll();
            return;
        }
        _referenceDisplayBgra = TattooReferenceComposer.ApplyMask(_referenceBgra, Width, Height, mask);
        CompositeAll();
    }

    public void ClearReferenceMask()
    {
        _referenceDisplayBgra = _referenceBgra == null ? null : (byte[])_referenceBgra.Clone();
        CompositeAll();
    }

    public void ClearReference()
    {
        _referenceBgra = null;
        _referenceDisplayBgra = null;
        CompositeAll();
    }

    public RasterDocument(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _comp = new byte[Width * Height * 4];
        Composite = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgra32, null);
    }

    // ── layer management ───────────────────────────────────────────────────────
    public RasterLayer AddLayer(string name, bool locked = false)
    {
        var l = new RasterLayer(Width, Height, UniqueName(name)) { Locked = locked };
        Layers.Add(l);
        Active = Layers.Count - 1;
        return l;
    }

    private string UniqueName(string baseName)
    {
        var taken = new HashSet<string>(Layers.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(baseName)) return baseName;
        for (int i = 2; ; i++) { var c = $"{baseName} {i}"; if (!taken.Contains(c)) return c; }
    }

    public void RemoveActiveLayer()
    {
        var l = ActiveLayer;
        if (l == null || l.Locked || Layers.Count <= 1) return;
        int idx = Active;
        PushOp(new StructOp(idx, l, remove: true));
        Layers.RemoveAt(idx);
        Active = Math.Clamp(idx - 1, 0, Layers.Count - 1);
        CompositeAll(); RaiseLayers();
    }

    public void MoveActive(int dir)
    {
        int j = Active + dir;
        if (Active < 0 || j < 0 || j >= Layers.Count) return;
        if (Layers[Active].Locked || Layers[j].Locked) return;
        (Layers[Active], Layers[j]) = (Layers[j], Layers[Active]);
        Active = j;
        PushOp(new ReorderOp(Active - dir, Active));
        CompositeAll(); RaiseLayers();
    }

    public RasterLayer AddPaintLayerWithHistory(string name)
    {
        var l = AddLayer(name);
        PushOp(new StructOp(Layers.Count - 1, l, remove: false));
        RaiseLayers();
        return l;
    }

    /// <summary>Duplicates the active layer (pixels + mask + blend/opacity) directly above it.</summary>
    public RasterLayer? DuplicateActive()
    {
        var src = ActiveLayer; if (src == null) return null;
        var dup = new RasterLayer(Width, Height, UniqueName(src.Name + " Kopie"))
        { Visible = src.Visible, Opacity = src.Opacity, Blend = src.Blend, Mask = src.Mask == null ? null : (byte[])src.Mask.Clone() };
        Array.Copy(src.Px, dup.Px, src.Px.Length);
        int idx = Active + 1;
        Layers.Insert(idx, dup);
        Active = idx;
        PushOp(new StructOp(idx, dup, remove: false));
        CompositeAll(); RaiseLayers();
        return dup;
    }

    /// <summary>Merges the active layer down into the one below (alpha-over, honouring opacity + mask).</summary>
    public void MergeActiveDown()
    {
        if (Active <= 0 || Active >= Layers.Count) return;
        var top = Layers[Active]; var below = Layers[Active - 1];
        if (top.Locked || below.Locked) return;
        var belowBefore = (byte[])below.Px.Clone();
        MergeInto(below, top);
        int topIdx = Active;
        Layers.RemoveAt(topIdx);
        Active = topIdx - 1;
        PushOp(new MergeOp(Active, top, belowBefore, (byte[])below.Px.Clone(), topIdx));
        CompositeAll(); RaiseLayers();
    }

    private static void MergeInto(RasterLayer below, RasterLayer top)
    {
        int n = below.Width * below.Height;
        for (int i = 0, p = 0; i < n; i++, p += 4)
        {
            int ta = top.Px[p + 3];
            if (ta == 0) continue;
            double op = top.Opacity;
            if (top.Mask != null) op *= top.Mask[i] / 255.0;
            double a = (ta / 255.0) * op;
            if (a <= 0) continue;
            double ba = below.Px[p + 3] / 255.0;
            double outA = a + ba * (1 - a);
            if (outA <= 0) continue;
            for (int c = 0; c < 3; c++)
            {
                double outC = (top.Px[p + c] * a + below.Px[p + c] * ba * (1 - a)) / outA;
                below.Px[p + c] = (byte)Math.Clamp(outC, 0, 255);
            }
            below.Px[p + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
        }
    }

    /// <summary>Renames the active layer (deduped).</summary>
    public void RenameActive(string name)
    {
        var l = ActiveLayer;
        if (l == null || string.IsNullOrWhiteSpace(name)) return;
        l.Name = UniqueName(name.Trim());
        RaiseLayers();
    }

    // ── history entry points ───────────────────────────────────────────────────
    /// <summary>Call BEFORE modifying the active layer's pixels (brush down, fill, adjust) to capture undo.</summary>
    public void BeginPixelEdit()
    {
        var l = ActiveLayer; if (l == null) return;
        _pendingSnapshot = (byte[])l.Px.Clone();
        _pendingLayer = l;
    }
    private byte[]? _pendingSnapshot; private RasterLayer? _pendingLayer;

    /// <summary>Call AFTER a pixel edit completes (brush up, fill done) to commit the undo step.</summary>
    public void CommitPixelEdit()
    {
        if (_pendingSnapshot == null || _pendingLayer == null) return;
        PushOp(new PixelOp(_pendingLayer, _pendingSnapshot, (byte[])_pendingLayer.Px.Clone()));
        _pendingSnapshot = null; _pendingLayer = null;
    }

    private byte[]? _pendingMaskSnapshot; private RasterLayer? _pendingMaskLayer;
    /// <summary>Call BEFORE modifying the active layer's mask (mask-mode brush down) to capture undo.</summary>
    public void BeginMaskEdit()
    {
        var l = ActiveLayer; if (l?.Mask == null) return;
        _pendingMaskSnapshot = (byte[])l.Mask.Clone(); _pendingMaskLayer = l;
    }
    /// <summary>Call AFTER a mask edit completes to commit the undo step.</summary>
    public void CommitMaskEdit()
    {
        if (_pendingMaskSnapshot == null || _pendingMaskLayer?.Mask == null) return;
        PushOp(new MaskOp(_pendingMaskLayer, _pendingMaskSnapshot, (byte[])_pendingMaskLayer.Mask.Clone()));
        _pendingMaskSnapshot = null; _pendingMaskLayer = null;
    }

    public void Undo() { if (_undo.Count == 0) return; var op = _undo.Pop(); op.Undo(this); _redo.Push(op); CompositeAll(); RaiseLayers(); RaiseHistory(); }
    public void Redo() { if (_redo.Count == 0) return; var op = _redo.Pop(); op.Redo(this); _undo.Push(op); CompositeAll(); RaiseLayers(); RaiseHistory(); }

    private void PushOp(Op op) { _undo.Push(op); _redo.Clear(); if (_undo.Count > 40) TrimHistory(); RaiseHistory(); }
    private void TrimHistory() { var keep = _undo.ToArray(); _undo.Clear(); for (int i = Math.Min(keep.Length, 40) - 1; i >= 0; i--) _undo.Push(keep[i]); }

    private sealed class PixelOp : Op
    {
        private readonly RasterLayer _l; private readonly byte[] _before, _after;
        public PixelOp(RasterLayer l, byte[] before, byte[] after) { _l = l; _before = before; _after = after; }
        public override void Undo(RasterDocument d) { Array.Copy(_before, _l.Px, _l.Px.Length); }
        public override void Redo(RasterDocument d) { Array.Copy(_after, _l.Px, _l.Px.Length); }
    }
    private sealed class MaskOp : Op
    {
        private readonly RasterLayer _l; private readonly byte[] _before, _after;
        public MaskOp(RasterLayer l, byte[] before, byte[] after) { _l = l; _before = before; _after = after; }
        public override void Undo(RasterDocument d) { if (_l.Mask != null) Array.Copy(_before, _l.Mask, _l.Mask.Length); }
        public override void Redo(RasterDocument d) { if (_l.Mask != null) Array.Copy(_after, _l.Mask, _l.Mask.Length); }
    }
    private sealed class StructOp : Op
    {
        private readonly int _idx; private readonly RasterLayer _l; private readonly bool _remove;
        public StructOp(int idx, RasterLayer l, bool remove) { _idx = idx; _l = l; _remove = remove; }
        public override void Undo(RasterDocument d) { if (_remove) d.Layers.Insert(_idx, _l); else d.Layers.Remove(_l); d.Active = Math.Clamp(_idx, 0, d.Layers.Count - 1); }
        public override void Redo(RasterDocument d) { if (_remove) d.Layers.Remove(_l); else d.Layers.Insert(_idx, _l); d.Active = Math.Clamp(_idx, 0, d.Layers.Count - 1); }
    }
    private sealed class ReorderOp : Op
    {
        private readonly int _a, _b;
        public ReorderOp(int a, int b) { _a = a; _b = b; }
        private void Swap(RasterDocument d) { if (_a >= 0 && _b >= 0 && _a < d.Layers.Count && _b < d.Layers.Count) (d.Layers[_a], d.Layers[_b]) = (d.Layers[_b], d.Layers[_a]); }
        public override void Undo(RasterDocument d) => Swap(d);
        public override void Redo(RasterDocument d) => Swap(d);
    }
    private sealed class MergeOp : Op
    {
        private readonly int _belowIdx, _topIdx; private readonly RasterLayer _top; private readonly byte[] _belowBefore, _belowAfter;
        public MergeOp(int belowIdx, RasterLayer top, byte[] belowBefore, byte[] belowAfter, int topIdx)
        { _belowIdx = belowIdx; _top = top; _belowBefore = belowBefore; _belowAfter = belowAfter; _topIdx = topIdx; }
        public override void Undo(RasterDocument d)
        {
            if (_belowIdx < d.Layers.Count) Array.Copy(_belowBefore, d.Layers[_belowIdx].Px, _belowBefore.Length);
            d.Layers.Insert(Math.Clamp(_topIdx, 0, d.Layers.Count), _top);
            d.Active = Math.Clamp(_topIdx, 0, d.Layers.Count - 1);
        }
        public override void Redo(RasterDocument d)
        {
            if (_belowIdx < d.Layers.Count) Array.Copy(_belowAfter, d.Layers[_belowIdx].Px, _belowAfter.Length);
            if (_topIdx < d.Layers.Count && d.Layers[_topIdx] == _top) d.Layers.RemoveAt(_topIdx);
            else d.Layers.Remove(_top);
            d.Active = Math.Clamp(_belowIdx, 0, d.Layers.Count - 1);
        }
    }

    private void RaiseLayers() => LayersChanged?.Invoke(this, EventArgs.Empty);
    private void RaiseHistory() => HistoryChanged?.Invoke(this, EventArgs.Empty);

    // ── compositing ────────────────────────────────────────────────────────────
    public void CompositeAll() => CompositeRegion(0, 0, Width, Height);

    /// <summary>Recomposite only a rectangle (bottom-up over all visible layers) and push it to the bitmap.</summary>
    public void CompositeRegion(int rx, int ry, int rw, int rh)
    {
        rx = Math.Clamp(rx, 0, Width); ry = Math.Clamp(ry, 0, Height);
        rw = Math.Clamp(rw, 0, Width - rx); rh = Math.Clamp(rh, 0, Height - ry);
        if (rw <= 0 || rh <= 0) return;

        for (int y = ry; y < ry + rh; y++)
        {
            int row = y * Width;
            for (int x = rx; x < rx + rw; x++)
            {
                int o = (row + x) * 4;
                double db = 0, dg = 0, dr = 0, da = 0;   // dst accumulator (straight alpha, 0..1)
                if (_referenceDisplayBgra != null)
                {
                    da = _referenceDisplayBgra[o + 3] / 255.0;
                    if (da > 0)
                    {
                        db = _referenceDisplayBgra[o] / 255.0;
                        dg = _referenceDisplayBgra[o + 1] / 255.0;
                        dr = _referenceDisplayBgra[o + 2] / 255.0;
                    }
                }
                foreach (var l in Layers)
                {
                    if (!l.Visible || l.Opacity <= 0) continue;
                    int lo = o;
                    double sa = l.Px[lo + 3] / 255.0 * l.Opacity;
                    if (l.Mask != null) sa *= l.Mask[row + x] / 255.0;
                    if (sa <= 0) continue;
                    double sb = l.Px[lo] / 255.0, sg = l.Px[lo + 1] / 255.0, sr = l.Px[lo + 2] / 255.0;

                    // Photoshop blend: where dst has content, blend fn is mixed in by dst alpha.
                    double bb = da > 0 ? PixelBlend.Apply(l.Blend, db, sb) : sb;
                    double bg = da > 0 ? PixelBlend.Apply(l.Blend, dg, sg) : sg;
                    double br = da > 0 ? PixelBlend.Apply(l.Blend, dr, sr) : sr;
                    double srb = (1 - da) * sb + da * bb;
                    double srg = (1 - da) * sg + da * bg;
                    double srr = (1 - da) * sr + da * br;

                    double outA = sa + da * (1 - sa);
                    if (outA <= 0) { db = dg = dr = da = 0; continue; }
                    db = (srb * sa + db * da * (1 - sa)) / outA;
                    dg = (srg * sa + dg * da * (1 - sa)) / outA;
                    dr = (srr * sa + dr * da * (1 - sa)) / outA;
                    da = outA;
                }
                _comp[o]     = (byte)(Math.Clamp(db, 0, 1) * 255);
                _comp[o + 1] = (byte)(Math.Clamp(dg, 0, 1) * 255);
                _comp[o + 2] = (byte)(Math.Clamp(dr, 0, 1) * 255);
                _comp[o + 3] = (byte)(Math.Clamp(da, 0, 1) * 255);
            }
        }
        Composite.WritePixels(new Int32Rect(rx, ry, rw, rh), _comp, Width * 4, (ry * Width + rx) * 4);
    }

    // ── painting tools (act on the active layer, return the dirty rect to recomposite) ────────────
    public Int32Rect StampLine(Point a, Point b, double radius, Color color, double hardness, double flow, bool erase)
    {
        var l = ActiveLayer; if (l == null) return default;
        double dist = (b - a).Length, step = Math.Max(1.0, radius * 0.25);
        int n = (int)Math.Ceiling(dist / step);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        if (n <= 0) Dab(l, b, radius, color, hardness, flow, erase, ref minX, ref minY, ref maxX, ref maxY);
        else for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            Dab(l, new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), radius, color, hardness, flow, erase, ref minX, ref minY, ref maxX, ref maxY);
        }
        if (maxX < minX) return default;
        return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private void Dab(RasterLayer l, Point c, double radius, Color color, double hardness, double flow, bool erase,
        ref int minX, ref int minY, ref int maxX, ref int maxY)
    {
        int r = Math.Max(1, (int)Math.Ceiling(radius));
        int x0 = Math.Max(0, (int)c.X - r), x1 = Math.Min(Width - 1, (int)c.X + r);
        int y0 = Math.Max(0, (int)c.Y - r), y1 = Math.Min(Height - 1, (int)c.Y + r);
        double h = Math.Clamp(hardness, 0, 0.98);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double d = Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) / radius;
                if (d > 1.0) continue;
                double cov = d <= h ? 1.0 : 1.0 - (d - h) / (1.0 - h);
                double aStr = Math.Clamp(cov, 0, 1) * Math.Clamp(flow, 0, 1);
                if (aStr <= 0 || !InSel(x, y)) continue;
                int o = (y * Width + x) * 4;
                if (erase) { l.Px[o + 3] = (byte)Math.Clamp(l.Px[o + 3] * (1 - aStr), 0, 255); }
                else
                {
                    double sa = aStr, da = l.Px[o + 3] / 255.0;
                    double outA = sa + da * (1 - sa); if (outA <= 0) continue;
                    l.Px[o]     = (byte)Math.Clamp((color.B / 255.0 * sa + l.Px[o]     / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 1] = (byte)Math.Clamp((color.G / 255.0 * sa + l.Px[o + 1] / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 2] = (byte)Math.Clamp((color.R / 255.0 * sa + l.Px[o + 2] / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
                }
                if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y;
            }
    }

    // ── clone stamp ───────────────────────────────────────────────────────────────
    private byte[]? _cloneSnapshot;
    /// <summary>Freeze the composite at stroke start so the clone source doesn't chase the brush.</summary>
    public void BeginCloneStroke() => _cloneSnapshot = (byte[])_comp.Clone();
    public void EndCloneStroke() => _cloneSnapshot = null;

    /// <summary>Clone-stamp along a stroke: paint the active layer with colour sampled from the frozen
    /// composite at a fixed (offX,offY) offset. Returns the affected rectangle.</summary>
    public Int32Rect StampClone(Point a, Point b, double radius, int offX, int offY, double hardness, double flow)
    {
        var l = ActiveLayer; if (l == null) return default;
        var src = _cloneSnapshot ?? _comp;
        double dist = (b - a).Length, step = Math.Max(1.0, radius * 0.25); int n = (int)Math.Ceiling(dist / step);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        void Dab(Point c)
        {
            int r = Math.Max(1, (int)Math.Ceiling(radius));
            int x0 = Math.Max(0, (int)c.X - r), x1 = Math.Min(Width - 1, (int)c.X + r), y0 = Math.Max(0, (int)c.Y - r), y1 = Math.Min(Height - 1, (int)c.Y + r);
            double h = Math.Clamp(hardness, 0, 0.98);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double d = Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) / radius; if (d > 1) continue;
                    double cov = d <= h ? 1 : 1 - (d - h) / (1 - h);
                    double aStr = Math.Clamp(cov, 0, 1) * Math.Clamp(flow, 0, 1); if (aStr <= 0 || !InSel(x, y)) continue;
                    int sxp = x + offX, syp = y + offY; if (sxp < 0 || syp < 0 || sxp >= Width || syp >= Height) continue;
                    int so = (syp * Width + sxp) * 4, o = (y * Width + x) * 4;
                    double sa = aStr * (src[so + 3] / 255.0); if (sa <= 0) continue;
                    double da = l.Px[o + 3] / 255.0, outA = sa + da * (1 - sa); if (outA <= 0) continue;
                    l.Px[o]     = (byte)Math.Clamp((src[so]     / 255.0 * sa + l.Px[o]     / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 1] = (byte)Math.Clamp((src[so + 1] / 255.0 * sa + l.Px[o + 1] / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 2] = (byte)Math.Clamp((src[so + 2] / 255.0 * sa + l.Px[o + 2] / 255.0 * da * (1 - sa)) / outA * 255, 0, 255);
                    l.Px[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
                    if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y;
                }
        }
        if (n <= 0) Dab(b); else for (int i = 0; i <= n; i++) { double t = (double)i / n; Dab(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)); }
        if (maxX < minX) return default; return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>Contiguous bucket fill: flood the region whose COMPOSITE colour matches the seed, painting
    /// the chosen colour into the active layer. Returns the affected rectangle.</summary>
    public Int32Rect FloodFill(int sx, int sy, Color color, int tolerance)
    {
        var l = ActiveLayer; if (l == null || sx < 0 || sy < 0 || sx >= Width || sy >= Height) return default;
        int so = (sy * Width + sx) * 4;
        byte tb = _comp[so], tg = _comp[so + 1], tr = _comp[so + 2], ta = _comp[so + 3];
        var visited = new bool[Width * Height];
        var stack = new Stack<int>(); stack.Push(sy * Width + sx);
        int minX = sx, minY = sy, maxX = sx, maxY = sy;
        bool Match(int i) { int o = i * 4; return Math.Abs(_comp[o] - tb) <= tolerance && Math.Abs(_comp[o + 1] - tg) <= tolerance && Math.Abs(_comp[o + 2] - tr) <= tolerance && Math.Abs(_comp[o + 3] - ta) <= tolerance; }
        while (stack.Count > 0)
        {
            int i = stack.Pop(); if (visited[i] || !Match(i)) continue; visited[i] = true;
            int x = i % Width, y = i / Width, o = i * 4;
            if (!InSel(x, y)) continue;   // confine the fill to the active selection
            l.Px[o] = color.B; l.Px[o + 1] = color.G; l.Px[o + 2] = color.R; l.Px[o + 3] = color.A;
            if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y;
            if (x > 0) stack.Push(i - 1); if (x < Width - 1) stack.Push(i + 1);
            if (y > 0) stack.Push(i - Width); if (y < Height - 1) stack.Push(i + Width);
        }
        return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public Color SampleComposite(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return Colors.Transparent;
        int o = (y * Width + x) * 4;
        return Color.FromArgb(_comp[o + 3], _comp[o + 2], _comp[o + 1], _comp[o]);
    }

    /// <summary>Translate the active layer's pixels by (dx, dy) — the Move tool.</summary>
    public void MoveActivePixels(int dx, int dy)
    {
        var l = ActiveLayer; if (l == null || (dx == 0 && dy == 0)) return;
        var src = l.Px;
        if (Selection == null && SelectionMask == null)
        {
            var dst = new byte[src.Length];
            for (int y = 0; y < Height; y++)
            {
                int sy = y - dy; if (sy < 0 || sy >= Height) continue;
                for (int x = 0; x < Width; x++)
                {
                    int sx = x - dx; if (sx < 0 || sx >= Width) continue;
                    int o = (y * Width + x) * 4, so = (sy * Width + sx) * 4;
                    dst[o] = src[so]; dst[o + 1] = src[so + 1]; dst[o + 2] = src[so + 2]; dst[o + 3] = src[so + 3];
                }
            }
            l.Px = dst;
            return;
        }

        // A tattoo UV lock is a real, potentially non-rectangular selection. Move only selected
        // pixels and preserve every pixel outside it, including pixels in the rectangle's holes.
        var selected = (byte[])src.Clone();
        var masked = (byte[])src.Clone();
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            if (!InSel(x, y)) continue;
            int o = (y * Width + x) * 4;
            masked[o] = masked[o + 1] = masked[o + 2] = masked[o + 3] = 0;
        }

        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            if (!InSel(x, y)) continue;
            int tx = x + dx, ty = y + dy;
            if ((uint)tx >= (uint)Width || (uint)ty >= (uint)Height || !InSel(tx, ty)) continue;
            int so = (y * Width + x) * 4, o = (ty * Width + tx) * 4;
            masked[o] = selected[so]; masked[o + 1] = selected[so + 1];
            masked[o + 2] = selected[so + 2]; masked[o + 3] = selected[so + 3];
        }
        l.Px = masked;
    }

    /// <summary>Scale / rotate / flip the whole active layer about its content centre (bilinear,
    /// premultiplied to avoid edge halos). Used to fit a placed PNG layer.</summary>
    public void TransformActive(double scale, double angleDeg, bool flipH = false, bool flipV = false)
    {
        var l = ActiveLayer; if (l == null) return;
        if (Math.Abs(scale - 1) < 1e-3 && Math.Abs(angleDeg) < 1e-3 && !flipH && !flipV) return;
        BeginPixelEdit();
        var src = l.Px;
        int minX = Width, minY = Height, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (src[(y * Width + x) * 4 + 3] != 0)
                { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        double cx = maxX < 0 ? Width / 2.0 : (minX + maxX + 1) / 2.0;
        double cy = maxX < 0 ? Height / 2.0 : (minY + maxY + 1) / 2.0;
        double rad = angleDeg * Math.PI / 180.0, cos = Math.Cos(rad), sin = Math.Sin(rad);
        double inv = scale <= 1e-3 ? 1e3 : 1.0 / scale;
        var dst = new byte[src.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double ux = (dx * cos + dy * sin) * inv;   // inverse (transpose) rotation + unscale
                double uy = (-dx * sin + dy * cos) * inv;
                double sxf = ux + cx - 0.5, syf = uy + cy - 0.5;
                if (flipH) sxf = (2 * cx - 1) - sxf;
                if (flipV) syf = (2 * cy - 1) - syf;
                SampleBilinearPremul(src, sxf, syf, out byte b, out byte g, out byte r, out byte a);
                int o = (y * Width + x) * 4;
                dst[o] = b; dst[o + 1] = g; dst[o + 2] = r; dst[o + 3] = a;
            }
        l.Px = dst;
        CommitPixelEdit(); CompositeAll();
    }

    private void SampleBilinearPremul(byte[] src, double fx, double fy, out byte b, out byte g, out byte r, out byte a)
    {
        b = g = r = a = 0;
        int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
        double tx = fx - x0, ty = fy - y0;
        double ab = 0, ag = 0, ar = 0, aa = 0;
        for (int j = 0; j < 2; j++)
            for (int i = 0; i < 2; i++)
            {
                int sx = x0 + i, sy = y0 + j;
                if ((uint)sx >= (uint)Width || (uint)sy >= (uint)Height) continue;
                double w = (i == 0 ? 1 - tx : tx) * (j == 0 ? 1 - ty : ty);
                if (w <= 0) continue;
                int o = (sy * Width + sx) * 4;
                double sa = src[o + 3];
                ab += src[o] * sa * w; ag += src[o + 1] * sa * w; ar += src[o + 2] * sa * w; aa += sa * w;
            }
        if (aa <= 0) return;
        b = (byte)Math.Clamp(ab / aa, 0, 255); g = (byte)Math.Clamp(ag / aa, 0, 255);
        r = (byte)Math.Clamp(ar / aa, 0, 255); a = (byte)Math.Clamp(aa, 0, 255);
    }

    // ── layer masks ──────────────────────────────────────────────────────────────
    public void EnsureActiveMask()
    {
        var l = ActiveLayer; if (l == null || l.Mask != null) return;
        l.Mask = new byte[Width * Height]; Array.Fill(l.Mask, (byte)255); RaiseLayers();
    }
    public void RemoveActiveMask()
    {
        var l = ActiveLayer; if (l?.Mask == null) return; l.Mask = null; CompositeAll(); RaiseLayers();
    }

    /// <summary>Paint a value (0 = hide, 255 = reveal) into the active layer's mask along a stroke.</summary>
    public Int32Rect StampMask(Point a, Point b, double radius, byte value, double hardness, double flow)
    {
        var l = ActiveLayer; if (l?.Mask == null) return default;
        double dist = (b - a).Length, step = Math.Max(1.0, radius * 0.25); int n = (int)Math.Ceiling(dist / step);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        void Dab(Point c)
        {
            int r = Math.Max(1, (int)Math.Ceiling(radius));
            int x0 = Math.Max(0, (int)c.X - r), x1 = Math.Min(Width - 1, (int)c.X + r), y0 = Math.Max(0, (int)c.Y - r), y1 = Math.Min(Height - 1, (int)c.Y + r);
            double h = Math.Clamp(hardness, 0, 0.98);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double d = Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) / radius; if (d > 1) continue;
                    double cov = d <= h ? 1 : 1 - (d - h) / (1 - h);
                    double aStr = Math.Clamp(cov, 0, 1) * Math.Clamp(flow, 0, 1); if (aStr <= 0 || !InSel(x, y)) continue;
                    int i = y * Width + x; l.Mask[i] = (byte)Math.Clamp(l.Mask[i] * (1 - aStr) + value * aStr, 0, 255);
                    if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y;
                }
        }
        if (n <= 0) Dab(b); else for (int i = 0; i <= n; i++) { double t = (double)i / n; Dab(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)); }
        if (maxX < minX) return default; return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>Composite an external BGRA (straight-alpha) image onto the active layer at (px,py) — the text tool.</summary>
    public void StampImage(byte[] img, int iw, int ih, int px, int py)
    {
        var l = ActiveLayer; if (l == null) return;
        BeginPixelEdit();
        for (int y = 0; y < ih; y++)
        {
            int dy = py + y; if (dy < 0 || dy >= Height) continue;
            for (int x = 0; x < iw; x++)
            {
                int dx = px + x; if (dx < 0 || dx >= Width || !InSel(dx, dy)) continue;
                int so = (y * iw + x) * 4; double sa = img[so + 3] / 255.0; if (sa <= 0) continue;
                int o = (dy * Width + dx) * 4; double da = l.Px[o + 3] / 255.0, outA = sa + da * (1 - sa); if (outA <= 0) continue;
                l.Px[o]     = (byte)Math.Clamp((img[so]     * sa + l.Px[o]     * da * (1 - sa)) / outA, 0, 255);
                l.Px[o + 1] = (byte)Math.Clamp((img[so + 1] * sa + l.Px[o + 1] * da * (1 - sa)) / outA, 0, 255);
                l.Px[o + 2] = (byte)Math.Clamp((img[so + 2] * sa + l.Px[o + 2] * da * (1 - sa)) / outA, 0, 255);
                l.Px[o + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
            }
        }
        CommitPixelEdit(); CompositeAll();
    }

    /// <summary>Run a pixel operation (adjustment/filter) on the active layer, wrapped in one undo step.</summary>
    public void RunOnActive(Action<byte[]> op)
    {
        var l = ActiveLayer; if (l == null) return;
        BeginPixelEdit();
        if (Selection != null || SelectionMask != null)
        {
            var snap = (byte[])l.Px.Clone();
            op(l.Px);
            for (int y = 0; y < Height; y++)      // restore everything outside the actual UV mask
                for (int x = 0; x < Width; x++)
                {
                    if (InSel(x, y)) continue;
                    int o = (y * Width + x) * 4;
                    l.Px[o] = snap[o]; l.Px[o + 1] = snap[o + 1]; l.Px[o + 2] = snap[o + 2]; l.Px[o + 3] = snap[o + 3];
                }
        }
        else op(l.Px);
        CommitPixelEdit();
        CompositeAll();
    }

    /// <summary>Flatten the whole document to a fresh BGRA buffer (straight alpha) — for export.</summary>
    public byte[] FlattenBgra()
    {
        CompositeAll();
        return (byte[])_comp.Clone();
    }

    /// <summary>Flatten visible editable layers only, leaving the locked UV reference transparent.</summary>
    public byte[] FlattenEditableBgra()
    {
        var output = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int o = (y * Width + x) * 4;
            double db = 0, dg = 0, dr = 0, da = 0;
            foreach (var l in Layers)
            {
                if (l.Locked || !l.Visible || l.Opacity <= 0) continue;
                double sa = l.Px[o + 3] / 255.0 * l.Opacity;
                if (l.Mask != null) sa *= l.Mask[y * Width + x] / 255.0;
                if (sa <= 0) continue;
                double sb = l.Px[o] / 255.0, sg = l.Px[o + 1] / 255.0, sr = l.Px[o + 2] / 255.0;
                double bb = da > 0 ? PixelBlend.Apply(l.Blend, db, sb) : sb;
                double bg = da > 0 ? PixelBlend.Apply(l.Blend, dg, sg) : sg;
                double br = da > 0 ? PixelBlend.Apply(l.Blend, dr, sr) : sr;
                double outA = sa + da * (1 - sa);
                db = ((1 - da) * sb + da * bb) * sa / outA + db * da * (1 - sa) / outA;
                dg = ((1 - da) * sg + da * bg) * sa / outA + dg * da * (1 - sa) / outA;
                dr = ((1 - da) * sr + da * br) * sa / outA + dr * da * (1 - sa) / outA;
                da = outA;
            }
            output[o] = (byte)(Math.Clamp(db, 0, 1) * 255);
            output[o + 1] = (byte)(Math.Clamp(dg, 0, 1) * 255);
            output[o + 2] = (byte)(Math.Clamp(dr, 0, 1) * 255);
            output[o + 3] = (byte)(Math.Clamp(da, 0, 1) * 255);
        }
        return output;
    }
}

/// <summary>Per-channel Photoshop blend functions on straight [0,1] values.</summary>
public static class PixelBlend
{
    public static double Apply(LayerBlend m, double d, double s) => m switch
    {
        LayerBlend.Normal     => s,
        LayerBlend.Multiply   => d * s,
        LayerBlend.Screen     => 1 - (1 - d) * (1 - s),
        LayerBlend.Overlay    => d < 0.5 ? 2 * d * s : 1 - 2 * (1 - d) * (1 - s),
        LayerBlend.Darken     => Math.Min(d, s),
        LayerBlend.Lighten    => Math.Max(d, s),
        LayerBlend.ColorDodge => s >= 1 ? 1 : Math.Min(1, d / (1 - s)),
        LayerBlend.ColorBurn  => s <= 0 ? 0 : 1 - Math.Min(1, (1 - d) / s),
        LayerBlend.SoftLight  => s < 0.5 ? d - (1 - 2 * s) * d * (1 - d) : d + (2 * s - 1) * (((d < 0.25) ? ((16 * d - 12) * d + 4) * d : Math.Sqrt(d)) - d),
        LayerBlend.HardLight  => s < 0.5 ? 2 * d * s : 1 - 2 * (1 - d) * (1 - s),
        LayerBlend.Difference => Math.Abs(d - s),
        LayerBlend.Add        => Math.Min(1, d + s),
        LayerBlend.Subtract   => Math.Max(0, d - s),
        _ => s,
    };
}
