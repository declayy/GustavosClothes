using System.Text;

namespace GustavosAssetEditor.Studios.ResourceKit;

// ─────────────────────────────────────────────────────────────────────────────
//  FiveM stream-resource packager for weapons & vehicles (and generic assets).
//
//  The creative work — a weapon skin, a vehicle livery/paint — is a TEXTURE, made
//  in the Texture Editor. This turns that texture (+ any model/meta files) into a
//  drop-in FiveM resource: <name>/fxmanifest.lua + stream/<files> + data/<metas>,
//  with the right data_file declarations. Pure file/text generation → harness-testable.
//
//  Scope note: this packages SKINS/LIVERIES/TEXTURES and existing model+meta files.
//  Authoring 3D models is out of scope for any 2D asset editor (that's Blender/ZModeler).
// ─────────────────────────────────────────────────────────────────────────────

public enum ResourceKind { Weapon, Vehicle, Generic }

public sealed class StreamResourceResult
{
    public required string ResourcePath { get; init; }
    public int StreamedFiles { get; init; }
    public int MetaFiles { get; init; }
    public int SkippedDuplicates { get; init; }
    public string EnsureLine => $"ensure {System.IO.Path.GetFileName(ResourcePath)}";
}

public static class StreamResourceBuilder
{
    // .meta filename → FiveM data_file type. Covers the common vehicle & weapon metas.
    private static readonly Dictionary<string, string> DataFileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vehicles.meta"]          = "VEHICLE_METADATA_FILE",
        ["carvariations.meta"]     = "VEHICLE_VARIATION_FILE",
        ["carcols.meta"]           = "CARCOLS_FILE",
        ["handling.meta"]          = "HANDLING_FILE",
        ["vehiclelayouts.meta"]    = "VEHICLE_LAYOUTS_FILE",
        ["weapons.meta"]           = "WEAPONINFO_FILE",
        ["weaponcomponents.meta"]  = "WEAPONCOMPONENTSINFO_FILE",
        ["weaponarchetypes.meta"]  = "WEAPON_METADATA_FILE",
        ["weaponanimations.meta"]  = "WEAPON_ANIMATIONS_FILE",
    };

    /// <summary>
    /// Package <paramref name="streamFiles"/> (.ytd/.yft/.ydr…) and optional <paramref name="metaFiles"/>
    /// into a FiveM resource under <paramref name="outDir"/>.
    /// </summary>
    public static StreamResourceResult Build(string outDir, string resourceName, ResourceKind kind,
                                             IEnumerable<string> streamFiles, IEnumerable<string>? metaFiles = null,
                                             string author = "GustavosAssetEditor")
    {
        var resName = Sanitize(resourceName);
        var resPath = Path.Combine(outDir, resName);
        var streamDir = Path.Combine(resPath, "stream");
        var dataDir = Path.Combine(resPath, "data");

        // Clean the folders we own so a rebuild never leaves stale files behind (but keep anything
        // else the user may have put in the resource root).
        SafeClear(streamDir);
        SafeClear(dataDir);
        Directory.CreateDirectory(streamDir);

        // Dedupe by filename — two same-named files would silently overwrite in stream/ and be
        // double-counted; the second is a genuine collision, so skip and report it.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var streamed = new List<string>();
        int skipped = 0;
        foreach (var f in streamFiles)
        {
            if (string.IsNullOrEmpty(f) || !File.Exists(f)) continue;
            var fn = Path.GetFileName(f);
            if (!seen.Add(fn)) { skipped++; continue; }
            File.Copy(f, Path.Combine(streamDir, fn), overwrite: true);
            streamed.Add(fn);
        }

        var metas = new List<string>();
        var seenMeta = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (metaFiles != null)
        {
            foreach (var m in metaFiles)
            {
                if (string.IsNullOrEmpty(m) || !File.Exists(m)) continue;
                var fn = Path.GetFileName(m);
                if (!seenMeta.Add(fn)) { skipped++; continue; }
                Directory.CreateDirectory(dataDir);
                File.Copy(m, Path.Combine(dataDir, fn), overwrite: true);
                metas.Add(fn);
            }
        }

        File.WriteAllText(Path.Combine(resPath, "fxmanifest.lua"), Fxmanifest(resName, kind, author, metas));
        return new StreamResourceResult
        {
            ResourcePath = resPath, StreamedFiles = streamed.Count, MetaFiles = metas.Count, SkippedDuplicates = skipped,
        };
    }

    private static string Fxmanifest(string resName, ResourceKind kind, string author, List<string> metas)
    {
        var sb = new StringBuilder();
        sb.AppendLine("fx_version 'cerulean'");
        sb.AppendLine("game 'gta5'");
        sb.AppendLine();
        sb.AppendLine($"author '{Escape(author)}'");
        sb.AppendLine($"description '{kind} resource — built with GustavosAssetEditor'");
        sb.AppendLine("version '1.0.0'");
        sb.AppendLine();
        sb.AppendLine("-- Files in stream/ are streamed automatically by FiveM.");

        if (metas.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("files {");
            foreach (var m in metas) sb.AppendLine($"    'data/{Escape(m)}',");
            sb.AppendLine("}");
            sb.AppendLine();
            foreach (var m in metas)
                if (DataFileTypes.TryGetValue(m, out var type))
                    sb.AppendLine($"data_file '{type}' 'data/{Escape(m)}'");
        }
        return sb.ToString();
    }

    private static void SafeClear(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    // Single-quoted Lua string body for the fxmanifest. Backslash first (so we don't
    // double-escape our own escapes), then the apostrophe, then fold any newline to a
    // space — a raw newline would break the single-line author/files/data_file entry
    // and stop the whole resource from starting.
    private static string Escape(string s)
        => s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", " ").Replace("\n", " ");

    private static string Sanitize(string name)
    {
        // FiveM resource names must be [a-z0-9_-]. Anything else — spaces, punctuation
        // (e.g. '!', which is a VALID OS filename char but breaks FiveM), or OS-invalid
        // chars — becomes '_'. Lowercased for cross-platform consistency.
        static bool Ok(char c) => (c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z')
                                  || (c is >= '0' and <= '9') || c == '_' || c == '-';
        var cleaned = new string(name.Select(c => Ok(c) ? c : '_').ToArray()).Trim('_', '-');
        return cleaned.Length == 0 ? "gae_resource" : cleaned.ToLowerInvariant();
    }
}
