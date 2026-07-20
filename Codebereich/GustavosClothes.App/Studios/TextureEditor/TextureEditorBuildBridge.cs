using GustavosClothes.App.Helpers;   // PhotoshopBridge — proven image→.ytd (DXT5/pow2/mipmaps)
using ImageMagick;

namespace GustavosAssetEditor.Studios.TextureEditor;

/// <summary>
/// Writes a flattened <see cref="LayerCanvas"/> into a GTA <c>.ytd</c> (via the battle-tested
/// PhotoshopBridge path). Kept separate from the compositor so that engine stays dependency-free and
/// harness-testable — this file is the only Texture-Editor piece that touches CodeWalker/PhotoshopBridge.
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

    /// <summary>Flatten to a PNG on disk (for preview / export-as-image).</summary>
    public static bool ExportToPng(LayerCanvas canvas, string pngPath)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        try { using var flat = canvas.Flatten(); flat.Write(pngPath); return true; }
        catch { return false; }
    }
}
