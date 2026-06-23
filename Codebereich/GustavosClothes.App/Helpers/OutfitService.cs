using System.IO;
using Newtonsoft.Json;

namespace GustavosClothes.App.Helpers;

public class Outfit
{
    public string Name { get; set; } = "";
    public int Sex { get; set; }                       // 0 = male, 1 = female
    public List<string> Items { get; set; } = new();   // drawable FilePaths
    public List<int> Variants { get; set; } = new();   // worn texture variant per item (parallel to Items)
    public override string ToString() => Name;
}

/// <summary>Persistent outfits (sets of worn parts) — saved to %AppData%\GustavosClothes\outfits.json.</summary>
public static class OutfitService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "outfits.json");

    public static List<Outfit> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonConvert.DeserializeObject<List<Outfit>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    public static void Save(List<Outfit> outfits)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(outfits, Formatting.Indented));
        }
        catch { }
    }
}
