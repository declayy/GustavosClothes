using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WSize = System.Windows.Size;
using WPoint = System.Windows.Point;
using WRect = System.Windows.Rect;

namespace GustavosClothes.App.Views.Controls;

/// <summary>Virtualisierende WrapPanel — rendert nur sichtbare Items, löst PreviewPage 5.7k Cards Freeze.</summary>
public class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    private WSize _extent = new(0, 0);
    private WSize _viewport = new(0, 0);
    private WPoint _offset;
    private const double ItemWidth = 156; // 150 + margin 6
    private const double ItemHeight = 170;

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    protected override WSize MeasureOverride(WSize availableSize)
    {
        UpdateScrollInfo(availableSize);
        if (ItemsControl.GetItemsOwner(this) is not ItemsControl owner) return availableSize;
        int count = owner.Items.Count;
        if (count == 0) return availableSize;

        int cols = Math.Max(1, (int)(availableSize.Width / ItemWidth));
        int firstRow = (int)(_offset.Y / ItemHeight);
        int visibleRows = (int)Math.Ceiling(_viewport.Height / ItemHeight) + 1;
        int start = firstRow * cols;
        int end = Math.Min(count, start + visibleRows * cols);

        var generator = ItemContainerGenerator;
        var pos = generator.GeneratorPositionFromIndex(start);
        // The InternalChildren list MUST stay in generator (item) order, otherwise ArrangeOverride maps
        // each child to the wrong item index and cards land at wrong positions when scrolling up (where
        // earlier items get realized). So insert new containers at their correct child index, not append.
        int childIndex = pos.Offset == 0 ? pos.Index : pos.Index + 1;
        using (generator.StartAt(pos, GeneratorDirection.Forward, true))
        {
            for (int i = start; i < end; i++, childIndex++)
            {
                bool isNew = false;
                var child = generator.GenerateNext(out isNew) as UIElement;
                if (child == null) continue;
                if (isNew)
                {
                    if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                    else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(new WSize(ItemWidth, ItemHeight));
            }
        }
        CleanUpItems(start, end);
        return availableSize;
    }

    protected override WSize ArrangeOverride(WSize finalSize)
    {
        if (ItemsControl.GetItemsOwner(this) is not ItemsControl owner) return finalSize;
        int count = owner.Items.Count;
        if (count == 0) return finalSize;
        int cols = Math.Max(1, (int)(finalSize.Width / ItemWidth));
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            int idx = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (idx < 0) idx = i;
            int row = idx / cols;
            int col = idx % cols;
            double x = col * ItemWidth;
            double y = row * ItemHeight - _offset.Y;
            child.Arrange(new WRect(x, y, ItemWidth - 6, ItemHeight - 6));
        }
        return finalSize;
    }

    private void UpdateScrollInfo(WSize availableSize)
    {
        if (ItemsControl.GetItemsOwner(this) is not ItemsControl owner) return;
        int count = owner.Items.Count;
        int cols = Math.Max(1, (int)(availableSize.Width / ItemWidth));
        int rows = (int)Math.Ceiling(count / (double)cols);
        _extent = new WSize(cols * ItemWidth, rows * ItemHeight);
        _viewport = availableSize;
        ScrollOwner?.InvalidateScrollInfo();
    }

    private void CleanUpItems(int start, int end)
    {
        var gen = ItemContainerGenerator;
        for (int i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int idx = gen.IndexFromGeneratorPosition(pos);
            if (idx < start || idx >= end)
            {
                gen.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    public void LineUp() => SetVerticalOffset(VerticalOffset - 16);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 16);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 48);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 48);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public WRect MakeVisible(Visual v, WRect r) => r;
    public void SetHorizontalOffset(double offset) { }
    public void SetVerticalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, ExtentHeight - ViewportHeight));
        if (Math.Abs(offset - _offset.Y) < 0.1) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }
}
