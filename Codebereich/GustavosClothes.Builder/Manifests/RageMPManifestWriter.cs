using GustavosClothes.Core.Models;
using Newtonsoft.Json;

namespace GustavosClothes.Builder.Manifests;

public static class RageMPManifestWriter
{
    // addonName MUST be the sanitised resource/folder name the builder created (see AltVManifestWriter),
    // so meta.json's name matches the folder the server loads and is always resource-safe.
    public static void Write(string resourceDir, ClothProject project, string addonName)
    {
        var name = addonName;

        var meta = new
        {
            name,
            author = project.Author,
            version = "1.0.0",
            description = $"{name} - Built with GustavosClothes",
            type = "client",
            main = "stream"
        };

        File.WriteAllText(
            Path.Combine(resourceDir, "meta.json"),
            JsonConvert.SerializeObject(meta, Formatting.Indented)
        );
    }
}
