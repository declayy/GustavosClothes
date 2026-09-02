using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Image = System.Windows.Controls.Image;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Attached property that lazily fills an <see cref="Image"/> with a cached garment thumbnail rendered
/// from a diffuse .ytd (via <see cref="ThumbnailService"/>). Set <c>AsyncThumbnail.YtdPath</c> in a
/// DataTemplate and the image loads itself — cache hits are instant, misses render on a background
/// thread. Safe under UI virtualization: a late async result is only applied if the container's path
/// hasn't since been recycled to a different item.
/// </summary>
public static class AsyncThumbnail
{
    public static readonly DependencyProperty YtdPathProperty =
        DependencyProperty.RegisterAttached(
            "YtdPath", typeof(string), typeof(AsyncThumbnail),
            new PropertyMetadata(null, OnChanged));

    public static void SetYtdPath(DependencyObject o, string? v) => o.SetValue(YtdPathProperty, v);
    public static string? GetYtdPath(DependencyObject o) => (string?)o.GetValue(YtdPathProperty);

    // The clothing item bound to this card (a ClothDrawable). When a 3D generator is registered, the card
    // prefers a real isolated 3D render over the flat diffuse texture.
    public static readonly DependencyProperty Clothing3DProperty =
        DependencyProperty.RegisterAttached("Clothing3D", typeof(object), typeof(AsyncThumbnail), new PropertyMetadata(null));
    public static void SetClothing3D(DependencyObject o, object? v) => o.SetValue(Clothing3DProperty, v);
    public static object? GetClothing3D(DependencyObject o) => o.GetValue(Clothing3DProperty);

    /// <summary>Set by PreviewPage: given the bound clothing item, render (once, cached) an isolated 3D
    /// thumbnail and return its PNG path (or null). Lets the archive show 3D cards, not flat textures.</summary>
    public static Func<object, Task<string?>>? Generator3D;

    // Live image cards, tracked weakly, so a batch pre-render can swap the 3D preview onto already-shown
    // cards the moment it is ready (no need to scroll/rebuild the list).
    private static readonly List<WeakReference<Image>> _live = new();

    /// <summary>A 3D thumbnail for this ytd path just finished caching — refresh any visible card of it.</summary>
    public static void Notify3DReady(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        var png = ThumbnailService.Cached3D(path);
        if (png == null) return;
        lock (_live)
        {
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                if (!_live[i].TryGetTarget(out var im)) { _live.RemoveAt(i); continue; }
                if (GetYtdPath(im) == path) im.Source = LoadFrozen(png);
            }
        }
    }

    private static void Track(Image img)
    {
        lock (_live)
        {
            for (int i = _live.Count - 1; i >= 0; i--)
                if (!_live[i].TryGetTarget(out var im)) _live.RemoveAt(i);
                else if (ReferenceEquals(im, img)) return;
            _live.Add(new WeakReference<Image>(img));
        }
    }

    private static async void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not Image img) return;
        Track(img);
        img.Source = null;
        var path = e.NewValue as string;
        if (string.IsNullOrEmpty(path)) return;

        // 1) Prefer an already-rendered 3D thumbnail.
        var cached3d = ThumbnailService.Cached3D(path);
        if (cached3d != null) { img.Source = LoadFrozen(cached3d); }
        else
        {
            // 2) Show the flat texture immediately (instant cache hit, else render it) as the base/fallback.
            var cached = ThumbnailService.Cached(path);
            if (cached != null) img.Source = LoadFrozen(cached);
            else
            {
                try
                {
                    var png = await ThumbnailService.ForTextureAsync(path);
                    if (png != null && GetYtdPath(img) == path) img.Source = LoadFrozen(png);
                }
                catch { }
            }
        }

        // NOTE: we intentionally do NOT auto-generate the 3D render here on scroll. Kicking async renders
        // off as cards virtualize in/out — and swapping their image source moments later — corrupts the
        // VirtualizingWrapPanel's scroll anchor (the view jumps). 3D rendering is driven only by the
        // explicit "3D-Vorschauen erzeugen" batch, which updates cards via Notify3DReady.
    }

    private static BitmapImage? LoadFrozen(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
