using GustavosClothes.Core.Models;

namespace GustavosClothes.Builder.Validators;

public static class ProjectValidator
{
    public static List<string> Validate(ClothProject project)
    {
        var errors = new List<string>();

        if (project.MaleDrawables.Count == 0 && project.FemaleDrawables.Count == 0)
            errors.Add("Projekt enthält keine Teile. Füge mindestens eine .ydd-Datei hinzu.");

        // A missing MODEL file is NOT a hard failure either — the builder skips it with a loud
        // [FEHLER] line and keeps going, so one stale build-list path (common after an archive
        // reset/re-import) can't abort the whole export. It surfaces as a warning instead (see Warn).
        // Only a project with NO buildable drawable at all fails here.
        bool anyExists = project.AllDrawables.Any(d => File.Exists(d.FilePath));
        if (!anyExists && (project.MaleDrawables.Count > 0 || project.FemaleDrawables.Count > 0))
            errors.Add("Keine der Modelldateien existiert mehr (alle Pfade veraltet). Bibliothek neu laden / Build-Liste neu füllen.");

        return errors;
    }

    public static List<string> Warn(ClothProject project, bool autoSplit = true)
    {
        var warnings = new List<string>();

        // GTA's limit is per component type (max 128 of each). Warn only when a single type
        // overflows. With auto-split on, that just triggers multiple addons; with it OFF, the
        // excess silently won't load in-game — which is a much more important thing to tell the user.
        foreach (var (sexName, collection) in new[]
                 {
                     ("Herren", (IEnumerable<ClothDrawable>)project.MaleDrawables),
                     ("Damen", project.FemaleDrawables),
                 })
        {
            foreach (var group in collection.GroupBy(d => d.Type).Where(g => g.Count() > 128))
                warnings.Add(autoSplit
                    ? $"{sexName} '{group.Key}': {group.Count()} Teile (max. 128 pro Typ) — wird automatisch auf mehrere Addons aufgeteilt."
                    : $"{sexName} '{group.Key}': {group.Count()} Teile (max. 128 pro Typ), aber Auto-Split ist AUS — alles über 128 wird im Spiel NICHT geladen. Aktiviere Auto-Split.");
        }

        foreach (var d in project.AllDrawables)
        {
            if (!File.Exists(d.FilePath))
                warnings.Add($"Modelldatei fehlt — „{d.Name}\" wird übersprungen: {d.FilePath}");

            if (d.Textures.Count > 26)
                warnings.Add($"Teil „{d.Name}\" hat {d.Textures.Count} Texturen — GTA unterstützt max. 26 (a–z); überzählige werden übersprungen.");

            foreach (var t in d.Textures)
                if (!File.Exists(t.FilePath))
                    warnings.Add($"Texturdatei fehlt (wird übersprungen): {t.FilePath}");
        }

        int noTex = project.AllDrawables.Count(d => d.Textures.Count == 0);
        if (noTex > 0)
            warnings.Add($"{noTex} Teil(e) ohne Textur — werden beim Export übersprungen.");

        return warnings;
    }
}
