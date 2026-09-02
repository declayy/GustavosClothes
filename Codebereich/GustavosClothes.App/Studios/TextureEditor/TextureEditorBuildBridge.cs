using GustavosClothes.App.Helpers;   // Interne Textur-Brücke — image→.ytd (DXT5/pow2/mipmaps) ohne externes Photoshop
using ImageMagick;

namespace GustavosAssetEditor.Studios.TextureEditor;

/// <summary>
/// Writes a flattened <see cref="LayerCanvas"/> into a GTA <c>.ytd</c> via interne
/// Textur-Brücke (ehemals PhotoshopBridge, jetzt vollständig intern über ProEditor + ImageMagick/CodeWalker).
/// Kein externes Photoshop nötig — eigener Editor wie Photoshop.
/// </summary>
public static class TextureEditorBuildBridge
{
    /// <summary>Flatten the canvas and write it to <paramref name="ytdPath"/> under <paramref name="textureName"/>.</summary>
    public static bool ExportToYtd(LayerCanvas canvas, string ytdPath, string textureName)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var tmp = Path.Combine(Path.GetTempPath(), $"gae_tex_{Guid.NewGuid():N}.png");
        try
        {
            using var flat = canvas.Flatten();
            flat.Write(tmp);
            return PhotoshopBridge.ImportTextureToYtd(tmp, ytdPath, textureName);
        }
        catch { return false; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>Write an already-flattened image to a <c>.ytd</c> under <paramref name="textureName"/>.
    /// Pure in-app conversion (image → DDS → .ytd); no external editor is involved.</summary>
    public static bool ExportImageToYtd(MagickImage flat, string ytdPath, string textureName)
    {
        ArgumentNullException.ThrowIfNull(flat);
        var tmp = Path.Combine(Path.GetTempPath(), $"gae_tex_{Guid.NewGuid():N}.png");
        try { flat.Write(tmp); return PhotoshopBridge.ImportTextureToYtd(tmp, ytdPath, textureName); }
        catch { return false; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>Flatten to a PNG on disk (for preview / export-as-image).</summary>
    public static bool ExportToPng(LayerCanvas canvas, string pngPath)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        try { using var flat = canvas.Flatten(); flat.Write(pngPath); return true; }
        catch { return false; }
    }
}
