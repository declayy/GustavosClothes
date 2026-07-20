using ImageMagick;

namespace GustavosAssetEditor.Studios.Common;

// ─────────────────────────────────────────────────────────────────────────────
//  Text → transparent decal image. Feeds the Texture Editor (as a text layer) and
//  the Embroidery Studio (text → embroidered patch: player names, jersey numbers,
//  gang tags). Outline/shadow are intentionally NOT done here — the compositor's
//  LayerStyle already provides stroke/shadow/glow, so a text decal stays a clean
//  transparent glyph image. Dependency-free (Magick.NET) → harness-testable.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class TextDecalOptions
{
    public string? FontFile { get; set; }        // .ttf/.otf path; wins over FontName if it exists
    public string FontName { get; set; } = "Arial";
    public double FontSize { get; set; } = 220;
    public MagickColor Color { get; set; } = MagickColors.White;
    public int Padding { get; set; } = 24;       // transparent margin so effects have room
}

public static class TextDecal
{
    /// <summary>Render <paramref name="text"/> to a transparent, auto-sized RGBA image.</summary>
    public static MagickImage Render(string text, TextDecalOptions? options = null)
    {
        var opt = options ?? new TextDecalOptions();

        // Whitespace-only text has no glyphs; "label:" throws on it in some ImageMagick
        // builds. Return a transparent canvas (padding-sized) instead of crashing.
        if (string.IsNullOrWhiteSpace(text))
        {
            uint side = (uint)Math.Max(1, 2 * Math.Max(0, opt.Padding));
            var blank = new MagickImage(MagickColors.Transparent, side, side);
            blank.Alpha(AlphaOption.Set);
            return blank;
        }

        var rs = new MagickReadSettings
        {
            BackgroundColor = MagickColors.Transparent,
            FillColor = opt.Color,
            FontPointsize = opt.FontSize,
            Font = (!string.IsNullOrEmpty(opt.FontFile) && File.Exists(opt.FontFile)) ? opt.FontFile : opt.FontName,
        };

        // "label:" lays the string out and auto-sizes the canvas to the glyphs.
        // It also expands ImageMagick percent escapes (%w, %c, …), so a literal '%'
        // in the user text (jersey "100%", tag "W%N") must be doubled or it renders
        // wrong/empty. Escaping '%' -> '%%' makes the whole string literal.
        string literal = text.Replace("%", "%%");
        var img = new MagickImage("label:" + literal, rs);
        img.Alpha(AlphaOption.Set);

        if (opt.Padding > 0)
        {
            img.BackgroundColor = MagickColors.Transparent;
            img.Extent(img.Width + (uint)(2 * opt.Padding), img.Height + (uint)(2 * opt.Padding),
                       Gravity.Center, MagickColors.Transparent);
        }
        return img;
    }
}
