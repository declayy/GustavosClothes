using GustavosClothes.Engine.Tattoos;
using System.Reflection;
using System.Numerics;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Transitional adapter between the current GTA reader and the native tattoo UV engine. The
/// adapter deliberately returns only neutral UV triangles; all rasterization and selection rules
/// remain in GustavosClothes.Engine and can later be fed by the native GTA codecs without changing
/// the Tattoo Studio.
/// </summary>
internal sealed record TattooUvMeshData(
    IReadOnlyList<TattooUvTriangle> Triangles,
    bool ReliableZoneClassification,
    string Diagnostic);

internal static class TattooUvMeshExtractor
{
    private const int PositionSemantic = 0;
    private const int PrimaryUvSemantic = 6;
    private const string SharedArmGroup = "UPPR_SHARED_ARM_UV";
    private const string SharedLegGroup = "LOWR_SHARED_LEG_UV";

    private static readonly BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// Reads the current component's HD geometry, indices, primary UVs and skin-mesh bone bucket.
    /// It is intentionally fail-closed: incomplete geometry returns no triangles instead of a
    /// full-texture selection that could let a tattoo leak onto another body region.
    /// </summary>
    public static TattooUvMeshData Extract(object? ped, int component)
    {
        if (ped == null) return Empty("Kein Ped-Objekt vorhanden.");
        try
        {
            var drawables = GetProperty(ped, "Drawables") as Array;
            if (drawables == null || component < 0 || component >= drawables.Length)
                return Empty($"Ped-Komponente {component} nicht vorhanden.");

            var drawable = drawables.GetValue(component);
            if (drawable == null) return Empty($"Ped-Komponente {component} hat kein Drawable.");
            var models = GetHighModels(drawable);
            if (models == null || models.Length == 0)
                return Empty("Für die ausgewählte Komponente ist kein HD-Modell geladen.");

            var triangles = new List<TattooUvTriangle>();
            var positionDump = DumpEnabled ? new List<Vector3>() : null;
            bool reliable = true;
            int geometryCount = 0;
            for (int mi = 0; mi < models.Length; mi++)
            {
                var model = models.GetValue(mi);
                if (model == null) continue;
                var geometries = GetProperty(model, "Geometries") as Array;
                if (geometries == null) continue;

                for (int gi = 0; gi < geometries.Length; gi++)
                {
                    var geometry = geometries.GetValue(gi);
                    if (geometry == null) continue;
                    geometryCount++;
                    // Body parts are classified PER TRIANGLE from vertex position, not per model from a
                    // single skinning bone: the freemode torso+arms are one skinned UPPR model and the
                    // legs one LOWR model, so a per-model bone can never separate arm-UV from torso-UV
                    // or left leg from right. Position does (X=lateral, Z=up in ped-local space).
                    AppendGeometryTriangles(geometry, component, triangles, positionDump);
                }
            }

            if (positionDump != null) DumpPositions(component, triangles, positionDump);

            if (triangles.Count == 0)
                return Empty($"{geometryCount} Geometrien geladen, aber keine auswertbaren UV-Dreiecke gefunden.");

            return new TattooUvMeshData(triangles, reliable,
                $"{triangles.Count:N0} UV-Dreiecke · Zonen aus 3D-Position.");
        }
        catch (Exception ex)
        {
            return Empty("UV-Geometrie konnte nicht gelesen werden: " + ex.Message);
        }
    }

    private static Array? GetHighModels(object drawable)
    {
        var modelBlock = GetProperty(drawable, "DrawableModels");
        var high = GetProperty(modelBlock, "High") as Array;
        if (high is { Length: > 0 }) return high;
        return GetProperty(drawable, "AllModels") as Array;
    }

    // Calibration switch: when true, dumps per-triangle 3D position + UV centroids so the position-based
    // body-part classification can be re-tuned against a real ped mesh. Off in normal use.
    internal static bool DumpEnabled = false;

    private static void DumpPositions(int component, List<TattooUvTriangle> triangles, List<Vector3> positions)
    {
        try
        {
            int n = Math.Min(triangles.Count, positions.Count);
            var sb = new System.Text.StringBuilder("posX,posY,posZ,uvX,uvY\n");
            for (int i = 0; i < n; i++)
            {
                var t = triangles[i];
                var uv = (t.A + t.B + t.C) / 3f;
                var p = positions[i];
                sb.Append($"{p.X:0.####},{p.Y:0.####},{p.Z:0.####},{uv.X:0.####},{uv.Y:0.####}\n");
            }
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gc_tattoo_dump_c{component}.csv"),
                sb.ToString());
        }
        catch { }
    }

    private static void AppendGeometryTriangles(object geometry, int component, List<TattooUvTriangle> output,
        List<Vector3>? positionSink = null)
    {
        var data = GetProperty(geometry, "VertexData");
        var info = GetProperty(data, "Info");
        var bytes = GetProperty(data, "VertexBytes") as byte[];
        var vertexCount = GetInt(data, "VertexCount");
        var stride = GetInt(data, "VertexStride");
        var indices = GetProperty(GetProperty(geometry, "IndexBuffer"), "Indices") as Array;
        if (data == null || info == null || bytes == null || vertexCount <= 0 || stride <= 0 || indices == null)
            return;
        if (!HasSemantic(info, PrimaryUvSemantic) || !HasSemantic(info, PositionSemantic)) return;

        var uvType = GetComponentTypeName(info, PrimaryUvSemantic);
        var positionType = GetComponentTypeName(info, PositionSemantic);
        int uvOffset = InvokeInt(info, "GetComponentOffset", PrimaryUvSemantic);
        int positionOffset = InvokeInt(info, "GetComponentOffset", PositionSemantic);
        if (uvOffset < 0 || positionOffset < 0) return;

        var uv = new Vector2[vertexCount];
        var valid = new bool[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            if (TryReadVector2(bytes, i, stride, uvOffset, uvType, out var value) && IsFinite(value))
            {
                uv[i] = value;
                valid[i] = true;
            }
        }

        int usable = indices.Length - indices.Length % 3;
        for (int i = 0; i < usable; i += 3)
        {
            int ia = Convert.ToInt32(indices.GetValue(i));
            int ib = Convert.ToInt32(indices.GetValue(i + 1));
            int ic = Convert.ToInt32(indices.GetValue(i + 2));
            if ((uint)ia >= (uint)vertexCount || (uint)ib >= (uint)vertexCount || (uint)ic >= (uint)vertexCount ||
                !valid[ia] || !valid[ib] || !valid[ic]) continue;

            if (!TryReadVector3(bytes, ia, stride, positionOffset, positionType, out var pa) ||
                !TryReadVector3(bytes, ib, stride, positionOffset, positionType, out var pb) ||
                !TryReadVector3(bytes, ic, stride, positionOffset, positionType, out var pc)) continue;

            var centroid = (pa + pb + pc) / 3f;
            var zone = ClassifyByPosition(component, centroid);
            string? sharedGroup =
                zone is TattooBodyZone.LeftArm or TattooBodyZone.RightArm ? SharedArmGroup :
                zone is TattooBodyZone.LeftLeg or TattooBodyZone.RightLeg ? SharedLegGroup : null;
            output.Add(new TattooUvTriangle(uv[ia], uv[ib], uv[ic], zone, sharedGroup));
            positionSink?.Add(centroid);
        }
    }

    // Assigns a body zone from a triangle's centroid in ped-local space, calibrated from the freemode
    // ped mesh dump: X = lateral (arms reach to |X|≈0.59), Y = front/back, Z = up (legs run down to
    // Z≈-0.96). NOTE the left/right convention (X&lt;0 ⇒ the ped's right) is a mesh-space guess; it only
    // affects the exported GTA zone label (both arms share UV, so the skin preview is identical) and is
    // trivial to flip if a real in-game check shows it reversed.
    private static TattooBodyZone ClassifyByPosition(int component, Vector3 c)
    {
        if (component == 0) return TattooBodyZone.Head;
        if (component == 4)
        {
            // Only the bare leg skin (below the shorts hem, Z < ~-0.15) is a tattoo zone; the shorts /
            // hip above it are not. The skin and the pants overlap in the UV atlas, so a flat UV band
            // cannot separate them — but position can. Both calves share the same UV, so a shared group
            // (below) lets either leg selection show the full leg skin.
            if (c.Z >= -0.15f) return TattooBodyZone.Head;   // pants / hip → not a leg tattoo zone
            return c.X < 0f ? TattooBodyZone.RightLeg : TattooBodyZone.LeftLeg;
        }
        // UPPR (component 3): the lateral extremities are the arms, the centre is the torso.
        if (MathF.Abs(c.X) > 0.22f)
            return c.X < 0f ? TattooBodyZone.RightArm : TattooBodyZone.LeftArm;
        return TattooBodyZone.Torso;
    }

    private static TattooBodyZone ClassifyModelZone(int component, object model, Array? bones, out bool reliable)
    {
        if (component == 0)
        {
            reliable = true;
            return TattooBodyZone.Head;
        }

        int binding = GetInt(model, "SkeletonBinding");
        int boneIndex = (binding >> 24) & 0xFF;
        string? name = null;
        if (bones != null && boneIndex >= 0 && boneIndex < bones.Length)
            name = GetProperty(bones.GetValue(boneIndex), "Name") as string;

        if (TryClassifyBone(name, out var zone))
        {
            reliable = true;
            return zone;
        }

        // If no bone exists, do not invent an arm/leg/torso region. The caller can keep the normal
        // overlay workflow active and the status message explains why direct UV lock is unavailable.
        reliable = false;
        return component switch
        {
            4 => TattooBodyZone.LeftLeg,
            3 => TattooBodyZone.Torso,
            _ => TattooBodyZone.Torso,
        };
    }

    private static bool TryClassifyBone(string? raw, out TattooBodyZone zone)
    {
        string name = (raw ?? string.Empty).ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty);
        if (string.IsNullOrWhiteSpace(name)) { zone = default; return false; }

        if (name.Contains("head") || name.Contains("neck")) { zone = TattooBodyZone.Head; return true; }
        if (ContainsAny(name, "thighl", "calfl", "footl", "toel", "legl")) { zone = TattooBodyZone.LeftLeg; return true; }
        if (ContainsAny(name, "thighr", "calfr", "footr", "toer", "legr")) { zone = TattooBodyZone.RightLeg; return true; }
        if (ContainsAny(name, "upperarml", "forearml", "handl", "arml", "shoulderl", "claviclel")) { zone = TattooBodyZone.LeftArm; return true; }
        if (ContainsAny(name, "upperarmr", "forearmr", "handr", "armr", "shoulderr", "clavicler")) { zone = TattooBodyZone.RightArm; return true; }
        if (ContainsAny(name, "spine", "pelvis", "root", "hip", "chest", "abdomen", "torso")) { zone = TattooBodyZone.Torso; return true; }

        zone = default;
        return false;
    }

    private static bool ContainsAny(string value, params string[] terms)
        => terms.Any(value.Contains);

    private static bool HasSemantic(object info, int index)
        => (GetInt(info, "Flags") & (1 << index)) != 0;

    private static string GetComponentTypeName(object info, int index)
    {
        try { return Invoke(info, "GetComponentType", index)?.ToString() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static bool TryReadVector2(byte[] bytes, int vertex, int stride, int offset, string type, out Vector2 value)
    {
        value = default;
        int at = vertex * stride + offset;
        if (at < 0 || at >= bytes.Length) return false;
        if (type.Contains("Half2", StringComparison.OrdinalIgnoreCase))
        {
            if (at + 4 > bytes.Length) return false;
            value = new Vector2((float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(bytes, at)),
                (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(bytes, at + 2)));
            return true;
        }
        if (!type.Contains("Float2", StringComparison.OrdinalIgnoreCase) || at + 8 > bytes.Length) return false;
        value = new Vector2(BitConverter.ToSingle(bytes, at), BitConverter.ToSingle(bytes, at + 4));
        return true;
    }

    private static bool TryReadVector3(byte[] bytes, int vertex, int stride, int offset, string type, out Vector3 value)
    {
        value = default;
        int at = vertex * stride + offset;
        if (!type.Contains("Float3", StringComparison.OrdinalIgnoreCase) || at < 0 || at + 12 > bytes.Length) return false;
        value = new Vector3(BitConverter.ToSingle(bytes, at), BitConverter.ToSingle(bytes, at + 4), BitConverter.ToSingle(bytes, at + 8));
        return IsFinite(value);
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static TattooUvMeshData Empty(string message) => new(Array.Empty<TattooUvTriangle>(), false, message);
    private static object? GetProperty(object? instance, string name) => instance?.GetType().GetProperty(name, PublicInstance)?.GetValue(instance);
    private static int GetInt(object? instance, string name) => instance == null ? 0 : Convert.ToInt32(GetProperty(instance, name) ?? 0);
    private static int InvokeInt(object instance, string name, params object[] args) => Convert.ToInt32(Invoke(instance, name, args) ?? -1);
    private static object? Invoke(object instance, string name, params object[] args)
        => instance.GetType().GetMethod(name, PublicInstance)?.Invoke(instance, args);
}
