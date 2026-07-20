using GustavosClothes.App.Helpers;   // PhotoshopBridge — the proven image→.ytd (DXT5/DDS) path
using ImageMagick;

namespace GustavosAssetEditor.Studios.Embroidery;

/// <summary>
/// Bridges an embroidery result into the existing GTA texture pipeline: writes the generated diffuse
/// into a <c>.ytd</c> via <see cref="PhotoshopBridge.ImportTextureToYtd"/> (pow2 + mipmaps + DXT5,
/// already battle-tested by the Photoshop edit flow). Kept SEPARATE from the generator so the
/// generator stays dependency-free and harness-testable — this is the only embroidery file that
/// touches CodeWalker/PhotoshopBridge.
/// </summary>
public static class EmbroideryBuildBridge
{
    /// <summary>Write the embroidery diffuse into <paramref name="targetYtdPath"/> under <paramref name="textureName"/>.</summary>
    public static bool ExportDiffuseToYtd(EmbroideryResult res, string targetYtdPath, string textureName)
    {
        ArgumentNullException.ThrowIfNull(res);
        var tmp = Path.Combine(Path.GetTempPath(), $"gae_emb_{Guid.NewGuid():N}.png");
        try
        {
            res.Diffuse.Write(tmp);
            return PhotoshopBridge.ImportTextureToYtd(tmp, targetYtdPath, textureName);
        }
        catch { return false; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>One call: run a preset over an image and write its diffuse straight to a <c>.ytd</c>.</summary>
    public static bool GenerateToYtd(string imagePath, EmbroideryPreset preset, string targetYtdPath,
                                     string textureName, List<ThreadSpec>? threads = null)
    {
        using var src = new MagickImage(imagePath);
        var opt = preset.Options.Clone();
        if (preset.BorderColor != null) opt.BorderColor = preset.BorderColor;
        using var res = EmbroideryGenerator.Generate(src, opt, threads);
        return ExportDiffuseToYtd(res, targetYtdPath, textureName);
    }
}
