using System.IO;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>Bridges Magick.NET images to WPF. Shared by the studio pages (was triplicated).</summary>
public static class MagickWpf
{
    /// <summary>Encode a MagickImage to a frozen WPF BitmapImage (safe to hand across threads).</summary>
    public static BitmapImage ToBitmap(MagickImage img)
    {
        using var ms = new MemoryStream();
        img.Write(ms, MagickFormat.Png32);
        ms.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
