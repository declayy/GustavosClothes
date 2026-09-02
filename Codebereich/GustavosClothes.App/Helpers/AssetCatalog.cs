using System.IO;
using CodeWalker.GameFiles;
using Newtonsoft.Json;

namespace GustavosClothes.App.Helpers;

/// <summary>Non-clothing asset categories the archive/catalog covers.</summary>
public enum AssetCategory { Vehicle, Aircraft, Boat, Weapon, Mlo }

public class CatalogEntry
{
    public AssetCategory Category { get; set; }
    public string ModelName { get; set; } = string.Empty;   // spawn/model name, e.g. "adder", "w_ar_carbinerifle"
    public string DisplayName { get; set; } = string.Empty;  // human label (gameName), fallback = model
    public string Make { get; set; } = string.Empty;         // manufacturer (vehicles only)
}

public sealed class FileArchiveEntry
{
    public string Name { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string Function { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
}

/// <summary>
/// Multi-asset catalog built from the loaded GTA game cache — the "archive" for cars, planes, boats
/// and weapons (the clothing archive stays in <see cref="ArchiveService"/>). Vehicles come from the
/// parsed vehicles.meta (VehiclesInitDict), split by their VEHICLE_TYPE_*; weapons come from the
/// w_* model entries. Persisted as JSON so it's instant on the next launch — no re-scan needed.
/// </summary>
public static class AssetCatalog
{
    private static readonly string CatalogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "archive", "catalog.json");
    private static readonly string FileCatalogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "archive", "files.json");

    private static List<CatalogEntry>? _entries;
    private static readonly object _gate = new();

    /// <summary>True once a catalog exists (in memory or persisted on disk).</summary>
    public static bool IsBuilt
    {
        get { lock (_gate) return (_entries is { Count: > 0 }) || File.Exists(CatalogPath); }
    }

    /// <summary>Entries for one category, sorted by display name.</summary>
    public static IReadOnlyList<CatalogEntry> Get(AssetCategory cat)
    {
        Load();
        lock (_gate)
            return _entries!.Where(e => e.Category == cat)
                            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                            .ToList();
    }

    /// <summary>Distinct model names for a category (for a picker / autocomplete).</summary>
    public static IReadOnlyList<string> ModelNames(AssetCategory cat)
        => Get(cat).Select(e => e.ModelName)
                   .Where(n => !string.IsNullOrWhiteSpace(n))
                   .Distinct(StringComparer.OrdinalIgnoreCase)
                   .ToList();

    public static int Count(AssetCategory cat) => Get(cat).Count;

    public static IReadOnlyList<FileArchiveEntry> GetFiles(string? function = null)
    {
        try
        {
            if (!File.Exists(FileCatalogPath)) return Array.Empty<FileArchiveEntry>();
            var entries = JsonConvert.DeserializeObject<List<FileArchiveEntry>>(File.ReadAllText(FileCatalogPath)) ?? new();
            return string.IsNullOrWhiteSpace(function)
                ? entries
                : entries.Where(e => string.Equals(e.Function, function, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch { return Array.Empty<FileArchiveEntry>(); }
    }

    public static bool HasFileIndex => File.Exists(FileCatalogPath);

    private static void Load()
    {
        lock (_gate)
        {
            if (_entries != null) return;
            try
            {
                _entries = File.Exists(CatalogPath)
                    ? JsonConvert.DeserializeObject<List<CatalogEntry>>(File.ReadAllText(CatalogPath)) ?? new()
                    : new();
            }
            catch { _entries = new(); }
        }
    }

    /// <summary>
    /// Build (or rebuild) the catalog from the loaded game cache and persist it. Returns the entry
    /// count. Safe to call off the UI thread. Needs the cache to have LoadVehicles enabled for cars/
    /// planes/boats; weapons are read from the model dicts and work regardless.
    /// </summary>
    public static int Build(GameFileCache? cache)
    {
        if (cache == null) return 0;
        var list = new List<CatalogEntry>();

        // ── Vehicles → Vehicle / Aircraft / Boat by VEHICLE_TYPE_* ─────────────────────────────
        // This fork's GameFileCache never populates VehiclesInitDict, so parse every vehicles.meta
        // across all RPFs directly (all DLCs included) and dedup by model.
        var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rpfs = cache.AllRpfs;
        if (rpfs != null)
        {
            foreach (var rpf in rpfs)
            {
                if (rpf == null) continue;
                var entries = rpf?.AllEntries;
                if (entries == null) continue;
                foreach (var ent in entries)
                {
                    if (ent is not RpfFileEntry fe) continue;
                    if (!string.Equals(fe.NameLower, "vehicles.meta", StringComparison.Ordinal)) continue;
                    try
                    {
                        var data = rpf!.ExtractFile(fe);
                        if (data == null || data.Length == 0) continue;
                        var vf = new VehiclesFile(fe);
                        vf.Load(data, fe);
                        if (vf.InitDatas == null) continue;
                        foreach (var v in vf.InitDatas)
                        {
                            if (v == null || string.IsNullOrWhiteSpace(v.modelName)) continue;
                            var model = v.modelName.Trim().ToLowerInvariant();
                            if (!seenModels.Add(model)) continue;
                            var t = (v.type ?? string.Empty).ToUpperInvariant();
                            var cat = (t.Contains("PLANE") || t.Contains("HELI")) ? AssetCategory.Aircraft
                                    : (t.Contains("BOAT") || t.Contains("SUBMARINE") || t.Contains("SUB")) ? AssetCategory.Boat
                                    : AssetCategory.Vehicle;
                            list.Add(new CatalogEntry
                            {
                                Category = cat,
                                ModelName = model,
                                DisplayName = string.IsNullOrWhiteSpace(v.gameName) ? v.modelName : v.gameName,
                                Make = v.vehicleMakeName ?? string.Empty,
                            });
                        }
                    }
                    catch { /* one bad vehicles.meta must not abort the whole catalog */ }
                }
            }
        }

        // ── Weapons → w_* model entries (yft/ydr), _hi LOD duplicates folded away ───────────────
        var seenWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dict in new[] { cache.YftDict, cache.YdrDict })
        {
            if (dict == null) continue;
            foreach (var e in dict.Values)
            {
                var n = e?.NameLower;
                if (string.IsNullOrEmpty(n) || !n.StartsWith("w_")) continue;
                var name = Path.GetFileNameWithoutExtension(n);
                if (name.EndsWith("_hi", StringComparison.Ordinal)) name = name[..^3];   // drop high-LOD twin
                if (!seenWeapons.Add(name)) continue;
                list.Add(new CatalogEntry
                {
                    Category = AssetCategory.Weapon,
                    ModelName = name,
                    DisplayName = name,
                });
            }
        }

        // ── MLOs → interior archetypes (CMloArchetypeDef) across all ytyp files ────────────────
        if (rpfs != null)
        {
            var seenMlo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                            if (a is not MloArchetype) continue;
                            var name = a.Name;
                            if (string.IsNullOrWhiteSpace(name) || !seenMlo.Add(name)) continue;
                            list.Add(new CatalogEntry { Category = AssetCategory.Mlo, ModelName = name, DisplayName = name });
                        }
                    }
                    catch { /* one bad ytyp must not abort the catalog */ }
                }
            }
        }

        // Dedup by (category, model).
        var dedup = list
            .GroupBy(e => (e.Category, e.ModelName.ToLowerInvariant()))
            .Select(g => g.First())
            .ToList();

        BuildFileIndex(rpfs);

        lock (_gate) { _entries = dedup; Persist(); }
        return dedup.Count;
    }

    private static void BuildFileIndex(IEnumerable<dynamic>? rpfs)
    {
        if (rpfs == null) return;
        var files = new Dictionary<string, FileArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var rpf in rpfs)
        {
            if (rpf == null) continue;
            IEnumerable<dynamic>? entries = rpf.AllEntries;
            if (entries == null) continue;
            foreach (var entry in entries)
            {
                string? raw = entry?.NameLower;
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var ext = Path.GetExtension(raw).ToLowerInvariant();
                var function = ext switch
                {
                    ".ydd" => "Kleidung / Drawables",
                    ".ytd" when raw.Contains("tattoo", StringComparison.OrdinalIgnoreCase)
                        => "Tattoo Studio / Texturen",
                    ".ytd" => "Textur-Editor / Dictionaries",
                    ".yft" when raw.StartsWith("w_", StringComparison.OrdinalIgnoreCase)
                        => "Waffenskins / Modelle",
                    ".yft" => "Fahrzeuge / Modelle",
                    ".ybn" => "Kollisionen / MLO & Fahrzeuge",
                    ".ymap" => "MLO / Maps",
                    ".ytyp" => "MLO / Archetypen",
                    ".ydr" => "MLO / Props & Modelle",
                    ".meta" or ".xml" => "Metadaten / Fahrzeug- und Resource-Konfiguration",
                    ".ywr" or ".ycd" => "Animationen",
                    _ => string.Empty
                };
                if (string.IsNullOrEmpty(function)) continue;
                var key = ext + "|" + raw;
                files[key] = new FileArchiveEntry
                {
                    Name = raw,
                    Extension = ext.TrimStart('.').ToUpperInvariant(),
                    Function = function,
                    Category = ext switch
                    {
                        ".ytd" when raw.Contains("tattoo", StringComparison.OrdinalIgnoreCase) => "Tattoos",
                        ".ytd" => "Texturen",
                        ".ydd" => "Kleidung",
                        ".yft" => "Fahrzeuge / Waffen",
                        ".ymap" or ".ytyp" or ".ybn" => "MLO / Maps",
                        ".ydr" => "Props",
                        _ => "Metadaten / Animationen"
                    }
                };
            }
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileCatalogPath)!);
            File.WriteAllText(FileCatalogPath, JsonConvert.SerializeObject(files.Values.OrderBy(f => f.Function).ThenBy(f => f.Name).ToList(), Formatting.None));
        }
        catch { }
    }

    private static void Persist()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
            File.WriteAllText(CatalogPath, JsonConvert.SerializeObject(_entries, Formatting.None));
        }
        catch { }
    }
}
