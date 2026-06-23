using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Manifests;

public static class AltVManifestWriter
{
    // addonName MUST be the sanitised resource/folder name the builder created, so the resource.cfg
    // name matches the folder the server loads (a multi-addon build's first addon is "<name>_1",
    // not "<name>") and never contains spaces/special chars that break loading.
    public static void Write(string resourceDir, ClothProject project, string addonName)
    {
        var name = addonName;

        var lines = new[]
        {
            $"type: dlc",
            $"main: stream.cfg",
            $"name: {name}",
            $"author: {project.Author}",
            $"version: 1.0.0",
            $"# Built with GustavosClothes"
        };

        File.WriteAllLines(Path.Combine(resourceDir, "resource.cfg"), lines);

        var streamCfg = new System.Text.StringBuilder();
        streamCfg.AppendLine("# GustavosClothes - alt:V stream config");
        streamCfg.AppendLine("files: [");
        streamCfg.AppendLine("  stream/*");
        streamCfg.AppendLine("]");

        File.WriteAllText(Path.Combine(resourceDir, "stream.cfg"), streamCfg.ToString());
    }
}
