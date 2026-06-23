namespace GustavosClothes.App.Updater;

// ─────────────────────────────────────────────────────────────────────────────
//  Der Update-Token wird beim Build aus  Updater\release.token  in die generierte
//  Datei  ReleaseTokenValue.g.cs  geschrieben (als Code-Literal). Code-Literale
//  verschlüsselt GustavosCrypt im Release-Build → der Token ist NICHT mehr aus der
//  Exe extrahierbar (anders als eine eingebettete Ressource).
//
//  → Du pastest weiterhin nur den ROHEN Token in  Updater\release.token  (eine Zeile,
//    keine Anführungszeichen). Den Rest macht das Build-Script (build_gc.ps1 /
//    build_release.ps1) automatisch.
//
//  Platzhalter/leer  →  Updater arbeitet gegen ein PUBLIC-Repo (ohne Auth).
// ─────────────────────────────────────────────────────────────────────────────
internal static partial class ReleaseToken
{
    public const string Placeholder = "PASTE_FINE_GRAINED_READONLY_PAT_HERE";
    // public const string Value = ...  →  kommt aus ReleaseTokenValue.g.cs (generiert)
}
