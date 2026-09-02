using System.IO;
using CodeWalker.GameFiles;
using Newtonsoft.Json;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// The object/asset archive for the MLO studio: every placeable prop/object in the GTA files — the
/// non-MLO archetypes across all <c>.ytyp</c> dictionaries. Built once from the game cache and persisted
/// (there are tens of thousands), so browsing is instant. Each prop's model (.ydr) carries its own
/// embedded textures, so the same <see cref="GtaTextureExtractor"/> gives a preview and a retexture base.
/// </summary>
public static class PropCatalog
{
    private static readonly string CatalogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "archive", "props.json");

    private static List<string>? _props;
    private static readonly object _gate = new();

    public static bool IsBuilt
    {
        get { lock (_gate) return (_props is { Count: > 0 }) || File.Exists(CatalogPath); }
    }

    public static IReadOnlyList<string> Names()
    {
        Load();
        lock (_gate) return _props!;
    }

    public static int Count { get { Load(); lock (_gate) return _props!.Count; } }

    private static void Load()
    {
        lock (_gate)
        {
            if (_props != null) return;
            try
            {
                _props = File.Exists(CatalogPath)
                    ? JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(CatalogPath)) ?? new()
                    : new();
            }
            catch { _props = new(); }
        }
    }

    /// <summary>Scan every ytyp for base (non-MLO) archetypes and collect their model names. Off-UI-thread safe.</summary>
    public static int Build(GameFileCache? cache)
    {
        var rpfs = cache?.AllRpfs;
        if (rpfs == null) return 0;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rpf in rpfs)
        {
            if (rpf == null) continue;
            var entries = rpf?.AllEntries;
            if (entries == null) continue;
            foreach (var ent in entries)
            {
                if (ent is not RpfFileEntry fe) continue;
                if (!fe.NameLower.EndsWith(".ytyp", StringComparison.Ordinal)) continue;
                try
                {
                    var data = rpf!.ExtractFile(fe);
                    if (data == null || data.Length == 0) continue;
                    var y = new YtypFile(fe);
                    y.Load(data, fe);
                    if (y.AllArchetypes == null) continue;
                    foreach (var a in y.AllArchetypes)
                    {
                        if (a is MloArchetype) continue;                 // interiors live in the MLO list
                        var n = a?.Name;
                        if (string.IsNullOrWhiteSpace(n)) continue;
                        names.Add(n);
                    }
                }
                catch { /* one bad ytyp must not abort the scan */ }
            }
        }

        var sorted = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate) { _props = sorted; Persist(); }
        return sorted.Count;
    }

    private static void Persist()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
            File.WriteAllText(CatalogPath, JsonConvert.SerializeObject(_props, Formatting.None));
        }
        catch { }
    }
}
