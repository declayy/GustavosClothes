using ImageMagick;

namespace GustavosAssetEditor.Studios.Embroidery;

// ─────────────────────────────────────────────────────────────────────────────
//  High-level facade for the Embroidery Studio: named presets + a one-call
//  "art in → full map set out" pipeline. This is what the UI and the resource
//  build call — they never touch the generator's knobs directly.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>A named starting point (the "Patch" dropdown in the studio).</summary>
public sealed class EmbroideryPreset
{
    public required string Name { get; init; }
    public required EmbroideryOptions Options { get; init; }
    public MagickColor? BorderColor { get; init; }
    public double ThreadRoughness { get; init; } = 1.0;
    public double ThreadMetallic  { get; init; } = 0.0;
}

public sealed class EmbroideryRunResult
{
    public required string Preset { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int ThreadCount { get; init; }
    public long StitchedPixels { get; init; }
    public IReadOnlyList<string> WrittenFiles { get; init; } = Array.Empty<string>();
}

public static class EmbroideryStudio
{
    /// <summary>Built-in presets. Each is a distinct stitch character the user can pick and then tweak.</summary>
    public static IReadOnlyList<EmbroideryPreset> Presets { get; } = new List<EmbroideryPreset>
    {
        new() { Name = "Patch",    Options = new() { Style = StitchStyle.Satin, BorderEnabled = true,  Scale = 3.5, OutputSize = 1024 } },
        new() { Name = "Flach",    Options = new() { Style = StitchStyle.Fill,  BorderEnabled = false, Scale = 4.0, OutputSize = 1024 } },
        new() { Name = "Strick",   Options = new() { Style = StitchStyle.Knit,  BorderEnabled = true,  Scale = 3.0, OutputSize = 1024 } },
        new() { Name = "Kette",    Options = new() { Style = StitchStyle.Chain, BorderEnabled = true,  Scale = 2.6, OutputSize = 1024 } },
        new() { Name = "Metallic", Options = new() { Style = StitchStyle.Satin, BorderEnabled = true,  Scale = 3.5, OutputSize = 1024 },
                ThreadRoughness = 0.25, ThreadMetallic = 0.8 },
    };

    public static EmbroideryPreset GetPreset(string name) =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Presets[0];

    /// <summary>
    /// One call: artwork → Diffuse/Normal/Spec/Height + an on-fabric preview, written to
    /// <paramref name="outDir"/>. Explicit <paramref name="threads"/> (from the UI colour pickers)
    /// win; otherwise they're auto-detected and given the preset's material.
    /// </summary>
    public static EmbroideryRunResult Process(string imagePath, EmbroideryPreset preset, string outDir,
                                              MagickColor? fabric = null, List<ThreadSpec>? threads = null)
    {
        Directory.CreateDirectory(outDir);
        using var src = new MagickImage(imagePath);

        var opt = preset.Options.Clone();                 // never mutate the shared preset
        if (preset.BorderColor != null) opt.BorderColor = preset.BorderColor;

        var th = threads;
        if (th == null && (preset.ThreadMetallic > 0 || preset.ThreadRoughness != 1.0))
        {
            th = EmbroideryGenerator.DetectThreads(src, opt.ThreadCount);
            foreach (var t in th) { t.Roughness = preset.ThreadRoughness; t.Metallic = preset.ThreadMetallic; }
        }

        using var res = EmbroideryGenerator.Generate(src, opt, th);

        var files = new List<string>();
        void Write(MagickImage im, string name)
        {
            var p = Path.Combine(outDir, name);
            im.Write(p);
            files.Add(p);
        }
        Write(res.Diffuse, "diffuse.png");
        Write(res.Normal,  "normal.png");
        Write(res.Spec,    "spec.png");
        Write(res.Height,  "height.png");
        using (var fab = EmbroideryGenerator.CompositeOnFabric(res, fabric ?? new MagickColor(28, 32, 44)))
            Write(fab, "onfabric.png");

        return new EmbroideryRunResult
        {
            Preset = preset.Name,
            Width = res.Width, Height = res.OutputHeight,
            ThreadCount = res.Threads.Count,
            StitchedPixels = res.StitchedPixels,
            WrittenFiles = files,
        };
    }
}
