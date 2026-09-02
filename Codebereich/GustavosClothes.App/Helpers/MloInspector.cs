using CodeWalker.GameFiles;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Reads the real structure of an MLO interior straight out of its <c>.ytyp</c>
/// (<see cref="MloArchetype"/>): rooms (with their timecycle + flags), portals (which rooms they link,
/// opacity/occlusion), entity sets (toggleable prop groups) and placed entities. This is the deep
/// domain data an MLO tool must surface — nobody edits an interior without seeing its rooms and portals.
/// </summary>
public static class MloInspector
{
    public sealed record RoomInfo(int Index, string Name, string Timecycle, uint Flags, uint PortalCount, int FloorId, int ExteriorDepth);
    public sealed record PortalInfo(int Index, uint RoomFrom, uint RoomTo, uint Flags, uint Opacity, uint MirrorPriority, uint AudioOcclusion);
    public sealed record EntitySetInfo(int Index, string Name, int EntityCount);
    public sealed record EntityInfo(int Index, string Archetype, uint Flags, float LodDist);

    public sealed class MloData
    {
        public string Name { get; init; } = "";
        public IReadOnlyList<RoomInfo> Rooms { get; init; } = Array.Empty<RoomInfo>();
        public IReadOnlyList<PortalInfo> Portals { get; init; } = Array.Empty<PortalInfo>();
        public IReadOnlyList<EntitySetInfo> EntitySets { get; init; } = Array.Empty<EntitySetInfo>();
        public IReadOnlyList<EntityInfo> Entities { get; init; } = Array.Empty<EntityInfo>();
        public IReadOnlyList<string> UsedArchetypes { get; init; } = Array.Empty<string>();
    }

    /// <summary>Locate an MLO archetype by model name and read its full structure. Off-UI-thread safe.</summary>
    public static MloData? Load(string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        var cache = GameCacheService.Cache;
        var rpfs = cache?.AllRpfs;
        if (rpfs == null) return null;

        var target = modelName.Trim();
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
                        if (a is not MloArchetype mlo) continue;
                        if (!string.Equals(mlo.Name, target, StringComparison.OrdinalIgnoreCase)) continue;
                        return Build(mlo);
                    }
                }
                catch { /* one bad ytyp must not abort the search */ }
            }
        }
        return null;
    }

    private static MloData Build(MloArchetype mlo)
    {
        var rooms = (mlo.rooms ?? Array.Empty<MCMloRoomDef>()).Select(r => new RoomInfo(
            r.Index, string.IsNullOrEmpty(r.RoomName) ? $"room {r.Index}" : r.RoomName,
            SafeHash(r._Data.timecycleName), r._Data.flags, r._Data.portalCount, r._Data.floorId, r._Data.exteriorVisibiltyDepth)).ToList();

        var portals = (mlo.portals ?? Array.Empty<MCMloPortalDef>()).Select(p => new PortalInfo(
            p.Index, p._Data.roomFrom, p._Data.roomTo, p._Data.flags, p._Data.opacity,
            p._Data.mirrorPriority, p._Data.audioOcclusion)).ToList();

        var sets = (mlo.entitySets ?? Array.Empty<MCMloEntitySet>()).Select(s => new EntitySetInfo(
            s.Index, string.IsNullOrEmpty(s.Name) ? $"set {s.Index}" : s.Name, s.Entities?.Length ?? 0)).ToList();

        var ents = (mlo.entities ?? Array.Empty<MCEntityDef>()).Select(e => new EntityInfo(
            e.Index, SafeHash(e._Data.archetypeName), e._Data.flags, e._Data.lodDist)).ToList();

        var used = ents.Select(e => e.Archetype)
                       .Where(n => !string.IsNullOrWhiteSpace(n))
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                       .ToList();

        return new MloData
        {
            Name = mlo.Name ?? "",
            Rooms = rooms, Portals = portals, EntitySets = sets, Entities = ents, UsedArchetypes = used,
        };
    }

    private static string SafeHash(MetaHash h)
    {
        try { var s = h.ToString(); return string.IsNullOrEmpty(s) || s == "0" ? "" : s; }
        catch { return ""; }
    }
}
