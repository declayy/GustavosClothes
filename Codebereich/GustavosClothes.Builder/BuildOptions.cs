namespace GustavosClothes.Builder;

public enum TargetPlatform { FiveM, AltV, RageMP }

public class BuildOptions
{
    public TargetPlatform Platform { get; set; } = TargetPlatform.FiveM;
    public string OutputDirectory { get; set; } = string.Empty;
    public bool AutoSplit { get; set; } = true;
    public bool OptimizeTextures { get; set; } = true;
    public bool GenerateManifest { get; set; } = true;

    /// <summary>
    /// Generate lower LODs (Med/Low/VLow) for drawables that ship High-only, so the game renders
    /// cheaper meshes at distance (client-FPS win on busy servers). Opt-in: it makes the build a bit
    /// slower and the files a bit larger, and is safe (drawables that can't be reduced are copied
    /// unchanged). See <see cref="LodGenerator"/>.
    /// </summary>
    public bool GenerateLods { get; set; } = false;

    /// <summary>Persistent cache dir for generated-LOD .ydd files (content-addressed). Set by the app
    /// layer; falls back to a temp folder when null. Lets repeat builds reuse generated LODs.</summary>
    public string? LodCacheDir { get; set; }

    /// <summary>
    /// Native-released licence unlock key (hex) used to open the embedded build seal. Set by the app
    /// layer from the signed token via the native core. A sealed build refuses to run without a key
    /// that decrypts the seal — see <see cref="BuildSeal"/>.
    /// </summary>
    public string? UnlockKey { get; set; }
    public int MaxDrawablesPerAddon { get; set; } = 128;

    /// <summary>
    /// Optional texture processor (set by the app layer). Given a source .ytd path it returns
    /// an optimised .ytd path (or the same path if unchanged). Keeps heavy image deps out of
    /// the Builder project.
    /// </summary>
    public Func<string, string>? TextureProcessor { get; set; }

    /// <summary>
    /// Optional drawable processor (set by the app layer). Given a source .ydd path it returns a path
    /// to a .ydd whose EMBEDDED textures (normal/spec inside the shader group) have been shrunk, or the
    /// same path when nothing changed. Separate from <see cref="TextureProcessor"/> because those
    /// textures live in the model, not in a .ytd — and they are usually the single largest part of a
    /// clothing pack. Keeps heavy image deps out of the Builder project.
    /// </summary>
    public Func<string, string>? DrawableProcessor { get; set; }

    /// <summary>
    /// Optional: export a PNG preview of each built texture (the app layer provides the .ytd→PNG
    /// decoder). Called with (builtYtdPath, pngBaseName). Used to drop PNGs into BuildedTxtrs.
    /// </summary>
    public Action<string, string>? ExportTexturePng { get; set; }
}
