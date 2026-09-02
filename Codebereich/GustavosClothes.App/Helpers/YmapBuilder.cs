using System.IO;
using System.Text;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using SharpDX;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Builds a real, spawnable <c>.ymap</c> from a list of archetype placements — the "build new buildings /
/// place objects at a location" core. Each placement becomes a <see cref="CEntityDef"/> (standard prop
/// defaults, mirroring CodeWalker's own new-entity values), the archetype is resolved from the game cache
/// so extents/content-flags compute correctly, and <see cref="YmapFile.Save"/> writes the binary ymap.
/// Then it's packaged as a drop-in FiveM map resource (stream/ + a map fxmanifest).
/// </summary>
public static class YmapBuilder
{
    /// <summary>One placed object: an archetype (prop/building/MLO) at a world position + heading + scale.</summary>
    public sealed class Placement
    {
        public string Archetype { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Heading { get; set; }   // degrees around Z
        public float Scale { get; set; } = 1f;
        public override string ToString()
            => $"{Archetype}  @ {X:0.0} {Y:0.0} {Z:0.0}  · {Heading:0}°  · x{Scale:0.00}";
    }

    /// <summary>Assemble the entities and serialise a binary ymap. <paramref name="report"/> notes resolved archetypes.</summary>
    public static byte[]? BuildYmap(string ymapName, IReadOnlyList<Placement> placements, out string report)
    {
        report = "";
        if (placements == null || placements.Count == 0) { report = "Keine Objekte platziert."; return null; }

        var cache = GameCacheService.Cache;
        var ymap = new YmapFile();

        var cmap = ymap.CMapData;
        cmap.name = JenkHash.GenHash(ymapName.ToLowerInvariant());
        cmap.parent = 0;
        cmap.flags = 0;
        cmap.contentFlags = 0;
        ymap.CMapData = cmap;

        var ents = new List<YmapEntityDef>(placements.Count);
        int resolved = 0;
        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            if (string.IsNullOrWhiteSpace(p.Archetype)) continue;
            uint hash = JenkHash.GenHash(p.Archetype.Trim().ToLowerInvariant());

            var ce = new CEntityDef
            {
                archetypeName = new MetaHash(hash),
                flags = 0,
                guid = 0,
                position = new Vector3(p.X, p.Y, p.Z),
                rotation = HeadingToRotation(p.Heading),
                scaleXY = p.Scale <= 0 ? 1f : p.Scale,
                scaleZ = p.Scale <= 0 ? 1f : p.Scale,
                parentIndex = -1,
                lodDist = 500f,
                childLodDist = 0f,
                lodLevel = rage__eLodType.LODTYPES_DEPTH_ORPHANHD,
                numChildren = 0,
                priorityLevel = rage__ePriorityLevel.PRI_REQUIRED,
                ambientOcclusionMultiplier = 255,
                artificialAmbientOcclusion = 255,
                tintValue = 0,
            };

            var ent = new YmapEntityDef(ymap, i, ref ce);
            var arch = cache?.GetArchetype(hash);
            if (arch != null) { ent.SetArchetype(arch); resolved++; }
            ents.Add(ent);
        }

        if (ents.Count == 0) { report = "Keine gültigen Objekte."; return null; }

        ymap.AllEntities = ents.ToArray();
        try { ymap.CalcFlags(); } catch { }
        try { ymap.CalcExtents(); } catch { }

        byte[]? data;
        try { data = ymap.Save(); }
        catch (Exception ex) { report = "Ymap-Serialisierung fehlgeschlagen: " + ex.Message; return null; }

        report = $"{ents.Count} Objekte · {resolved} Archetypen im Cache aufgelöst";
        return data;
    }

    /// <summary>Build the ymap and package it as a drop-in FiveM map resource. Returns the resource folder.</summary>
    public static string? BuildResource(string outDir, string resourceName, string ymapName,
        IReadOnlyList<Placement> placements, out string report)
    {
        var data = BuildYmap(ymapName, placements, out report);
        if (data == null) return null;

        var safeRes = Sanitize(resourceName, "gae_map");
        var safeYmap = Sanitize(ymapName, "custom");
        var resDir = Path.Combine(outDir, safeRes);
        var streamDir = Path.Combine(resDir, "stream");
        Directory.CreateDirectory(streamDir);
        File.WriteAllBytes(Path.Combine(streamDir, safeYmap + ".ymap"), data);

        File.WriteAllText(Path.Combine(resDir, "fxmanifest.lua"),
            "fx_version 'cerulean'\n" +
            "game 'gta5'\n\n" +
            "this_is_a_map 'yes'\n\n" +
            $"-- Built with GustavosAssetEditor. Place '{safeRes}' in your resources and add:\n" +
            $"-- ensure {safeRes}\n");

        report += $"  ·  Resource: {safeRes}  ·  server.cfg: ensure {safeRes}";
        return resDir;
    }

    // Stored ymap rotation is the INVERSE of the world orientation (CodeWalker convention).
    private static Vector4 HeadingToRotation(float headingDeg)
    {
        double h = headingDeg * Math.PI / 180.0;
        // world = rotation about Z by h → inverse = about Z by -h
        double half = -h / 2.0;
        return new Vector4(0f, 0f, (float)Math.Sin(half), (float)Math.Cos(half));
    }

    private static string Sanitize(string s, string fallback)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        var sb = new StringBuilder();
        foreach (var c in s.Trim().ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        var r = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(r) ? fallback : r;
    }
}
