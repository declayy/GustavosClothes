using System.IO;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Helpers;

public enum IssueLevel { Warning, Error }

public record BuildIssue(IssueLevel Level, string Item, string Message);

/// <summary>
/// Pre-flight check run before a build: catches the mistakes that otherwise ship a broken FiveM
/// resource (invisible/pink parts, missing files, perf hogs). No other clothing tool surfaces this.
/// </summary>
public static class BuildValidator
{
    public static List<BuildIssue> Validate(IEnumerable<ClothDrawable> drawables)
    {
        var issues = new List<BuildIssue>();
        foreach (var d in drawables)
        {
            var name = string.IsNullOrEmpty(d.Name) ? d.FileName : d.Name;

            if (string.IsNullOrEmpty(d.FilePath) || !File.Exists(d.FilePath))
            {
                issues.Add(new(IssueLevel.Error, name, "Modell-Datei (.ydd) fehlt — kann nicht gebaut werden."));
                continue;
            }

            int validTex   = d.Textures.Count(t => File.Exists(t.FilePath));
            int missingTex  = d.Textures.Count - validTex;

            if (d.Type.IsComponent() && validTex == 0)
                issues.Add(new(IssueLevel.Warning, name,
                    "Keine Textur — das Teil ist im Spiel wahrscheinlich unsichtbar oder pink."));
            else if (missingTex > 0)
                issues.Add(new(IssueLevel.Warning, name, $"{missingTex} Textur-Datei(en) fehlen und werden übersprungen."));

            if (d.Textures.Count > 26)
                issues.Add(new(IssueLevel.Warning, name,
                    $"{d.Textures.Count} Varianten — GTA erlaubt nur 26 (a–z); der Rest wird verworfen."));

            if (d.VertexCount > 60000)
                issues.Add(new(IssueLevel.Warning, name,
                    $"≈{d.VertexCount:N0} Vertices — sehr hoch; kann im Spiel FPS kosten."));

            // A skin-showing part without a clear u/r model token can flip invisible if the flag is wrong.
            if (d.Type.IsComponent() && d.HasSkin && ClothDrawable.TryDetectSkinToken(d.Name) == null)
                issues.Add(new(IssueLevel.Warning, name,
                    "„Zeigt Haut” ist an, aber der Name hat kein r/u-Token — prüfe, ob die Arme im Spiel sichtbar sind."));
        }
        return issues;
    }
}
