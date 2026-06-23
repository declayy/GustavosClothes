using CodeWalker.GameFiles;

namespace GustavosClothes.Builder;

/// <summary>
/// Generates lower level-of-detail models (Med / Low / VLow) for a GTA drawable that ships High-only,
/// so the game renders cheaper meshes at distance — a real client-FPS win on busy FiveM servers, and
/// something most clothing tools do NOT do.
///
/// SAFE BY CONSTRUCTION — the simplifier only ever DELETES vertices and remaps indices onto surviving
/// ORIGINAL vertices (grid-cluster merge). It never synthesises or interpolates vertex data, so the
/// skinning weights, bone indices, normals, tangents and UVs of every surviving vertex stay
/// byte-for-byte valid. The worst that can happen is a level collapses too far → that level is simply
/// skipped and the drawable keeps whatever LODs it already had (never a broken model, never worse than
/// the original). Geometry that can't be reduced is cloned as-is so the LOD still renders it.
///
/// What it CAN'T verify here: in-game visual quality and the exact LOD switch distances — those need a
/// look in-game and live in <see cref="EnsureLodDistances"/> as tunable defaults.
/// </summary>
public static class LodGenerator
{
    // Grid resolution (cells along the bounding-box diagonal) per generated level. Finer grid = more
    // cells = more vertices kept = higher detail. Med stays fairly fine (seen at mid distance), VLow is
    // coarse (only seen far away). Tune for the quality/size trade-off.
    private const int GridMed  = 44;
    private const int GridLow  = 22;
    private const int GridVlow = 11;

    /// <summary>
    /// Loads a .ydd, adds any missing Med/Low/VLow LODs to each drawable, and writes the result to
    /// <paramref name="destPath"/>. If nothing could be reduced the original bytes are written through
    /// unchanged. Returns (ok, levelsAdded); ok=false means the caller should fall back to a plain copy.
    /// </summary>
    public static (bool ok, int added) ProcessFile(string srcPath, string destPath)
    {
        try
        {
            var ydd = new YddFile();
            ydd.Load(File.ReadAllBytes(srcPath));
            if (ydd.Drawables == null || ydd.Drawables.Length == 0) return (false, 0);

            int added = 0;
            foreach (var d in ydd.Drawables)
                if (d != null) added += AddMissingLods(d);

            // Only re-serialise when we actually changed something; otherwise pass the source bytes
            // through verbatim (cheaper and byte-identical to the proven original).
            var outBytes = added > 0 ? ydd.Save() : File.ReadAllBytes(srcPath);
            if (outBytes == null || outBytes.Length == 0) return (false, 0);

            File.WriteAllBytes(destPath, outBytes);
            return (true, added);
        }
        catch
        {
            return (false, 0); // caller falls back to copying the original .ydd
        }
    }

    /// <summary>
    /// Content-addressed wrapper around <see cref="ProcessFile"/>: generates LODs for a source .ydd ONCE
    /// into <paramref name="cacheDir"/> (keyed by source path + mtime) and returns the path to use — the
    /// cached LOD'd file, or the ORIGINAL source path when nothing was added / on failure. Pure and
    /// side-effect-isolated, so it's safe to call from many threads in parallel (the build pre-warms it).
    /// </summary>
    public static string ProcessToCache(string srcPath, string cacheDir)
    {
        try
        {
            var fi = new FileInfo(srcPath);
            if (!fi.Exists) return srcPath;
            var key = $"lodv1|{srcPath.ToLowerInvariant()}|{fi.LastWriteTimeUtc.Ticks}";
            var tag = Convert.ToHexString(
                System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)), 0, 4)
                .ToLowerInvariant();
            Directory.CreateDirectory(cacheDir);
            var cached = Path.Combine(cacheDir, $"{tag}_{Path.GetFileName(srcPath)}");
            if (File.Exists(cached)) return cached;

            var (ok, added) = ProcessFile(srcPath, cached);
            if (ok && added > 0) return cached;
            // Nothing to add (or failed) → use the original; drop the pass-through copy ProcessFile wrote.
            try { if (File.Exists(cached)) File.Delete(cached); } catch { }
            return srcPath;
        }
        catch { return srcPath; }
    }

    /// <summary>Adds the missing lower LODs to one drawable. Returns how many levels were added.</summary>
    public static int AddMissingLods(DrawableBase d)
    {
        var block = d.DrawableModels;
        if (block?.High == null || block.High.Length == 0) return 0;

        bool needMed  = block.Med  == null || block.Med.Length  == 0;
        bool needLow  = block.Low  == null || block.Low.Length  == 0;
        bool needVlow = block.VLow == null || block.VLow.Length == 0;
        if (!needMed && !needLow && !needVlow) return 0;

        int added = 0;
        if (needMed)  { var lvl = BuildLevel(block.High, GridMed);  if (lvl != null) { block.Med  = lvl; added++; } }
        if (needLow)  { var lvl = BuildLevel(block.High, GridLow);  if (lvl != null) { block.Low  = lvl; added++; } }
        if (needVlow) { var lvl = BuildLevel(block.High, GridVlow); if (lvl != null) { block.VLow = lvl; added++; } }
        if (added == 0) return 0;

        EnsureLodDistances(d);
        d.BuildAllModels();   // rebuild the flat AllModels list CodeWalker/the game iterate
        d.BuildRenderMasks();
        return added;
    }

    // Build one LOD level (array of models) from the High models at the given grid resolution.
    // Returns null if NO geometry anywhere could be reduced (a level that saves nothing is pointless).
    private static DrawableModel[]? BuildLevel(DrawableModel[] high, int gridN)
    {
        var models = new List<DrawableModel>(high.Length);
        bool anyReduced = false;

        foreach (var hm in high)
        {
            if (hm == null) continue;
            var (model, reduced) = BuildLodModel(hm, gridN);
            if (model == null) return null;       // something went wrong → skip this whole level
            models.Add(model);
            anyReduced |= reduced;
        }

        return anyReduced && models.Count > 0 ? models.ToArray() : null;
    }

    // Clone a High model at reduced detail. Geometry that can't be reduced is cloned as-is so the model
    // stays complete. Returns (model, true) if at least one geometry shrank.
    private static (DrawableModel? model, bool reduced) BuildLodModel(DrawableModel src, int gridN)
    {
        if (src.Geometries == null || src.Geometries.Length == 0) return (null, false);

        var geoms = new List<DrawableGeometry>(src.Geometries.Length);
        bool anyReduced = false;

        foreach (var g in src.Geometries)
        {
            if (g?.VertexData?.VertexBytes == null || g.IndexBuffer?.Indices == null)
                return (null, false);

            var simplified = Simplify(g, gridN);
            if (simplified is { } s)
            {
                geoms.Add(BuildGeometry(g, s.bytes, s.indices));
                anyReduced = true;
            }
            else
            {
                // Couldn't reduce this one (tiny / degenerate grid) → carry it at full detail.
                geoms.Add(BuildGeometry(g,
                    (byte[])g.VertexData.VertexBytes.Clone(),
                    (ushort[])g.IndexBuffer.Indices.Clone()));
            }
        }

        var m = new DrawableModel
        {
            Geometries      = geoms.ToArray(),
            GeometriesCount1 = (ushort)geoms.Count,
            GeometriesCount2 = (ushort)geoms.Count,
            GeometriesCount3 = (ushort)geoms.Count,
            ShaderMapping   = src.ShaderMapping != null ? (ushort[])src.ShaderMapping.Clone() : null,
            SkeletonBinding = src.SkeletonBinding,   // preserves HasSkin + bone index → stays skinned
            RenderMaskFlags = src.RenderMaskFlags,
        };
        m.RebuildBounds();   // recompute AABBs from the reduced vertex positions
        return (m, anyReduced);
    }

    // Build a new geometry that reuses the source's shader binding, vertex declaration and bone list,
    // but with fresh (reduced or cloned) vertex/index buffers. Mirrors how CodeWalker's XML import
    // constructs these (Data1 == Data2, shared declaration) so the resource writer lays it out correctly.
    private static DrawableGeometry BuildGeometry(DrawableGeometry src, byte[] vertexBytes, ushort[] indices)
    {
        var info   = src.VertexBuffer?.Info ?? src.VertexData.Info;
        int stride = src.VertexData.VertexStride;

        var vd = new VertexData
        {
            Info         = info,
            VertexType   = src.VertexData.VertexType,
            VertexStride = stride,
            VertexCount  = vertexBytes.Length / Math.Max(1, stride),
            VertexBytes  = vertexBytes,
        };

        var vb = new VertexBuffer
        {
            Flags        = src.VertexBuffer?.Flags ?? 0,
            Info         = info,
            VertexStride = (ushort)stride,
            VertexCount  = (uint)vd.VertexCount,
            Data1        = vd,
            Data2        = vd,
        };

        var ib = new IndexBuffer { Indices = indices, IndicesCount = (uint)indices.Length };

        return new DrawableGeometry
        {
            ShaderID     = src.ShaderID,
            BoneIds      = src.BoneIds,     // skinned bone-index list — reused read-only
            VertexBuffer = vb,
            VertexData   = vd,
            IndexBuffer  = ib,
            AABB         = src.AABB,        // refined by the owning model's RebuildBounds()
        };
    }

    // Grid-cluster simplification. Returns the reduced (vertexBytes, indices) or null if it would not
    // actually shrink / would collapse to nothing. Only deletes vertices + remaps indices → never
    // touches the per-vertex bytes of a survivor, so skinning/normals/UVs stay valid by construction.
    private static (byte[] bytes, ushort[] indices)? Simplify(DrawableGeometry g, int gridN)
    {
        int stride  = g.VertexData.VertexStride;
        var vbytes  = g.VertexData.VertexBytes;
        int vcount  = g.VertexData.VertexCount;
        var indices = g.IndexBuffer.Indices;
        if (stride <= 0 || vbytes == null || vcount <= 0 || indices == null || indices.Length < 3)
            return null;

        int posOff = (g.VertexBuffer?.Info ?? g.VertexData.Info)?.GetComponentOffset(0) ?? 0;
        if (posOff < 0 || posOff + 12 > stride) return null; // need a Float3 position to cluster on

        // Bounding box of the positions.
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (int v = 0; v < vcount; v++)
        {
            int o = v * stride + posOff;
            float x = BitConverter.ToSingle(vbytes, o);
            float y = BitConverter.ToSingle(vbytes, o + 4);
            float z = BitConverter.ToSingle(vbytes, o + 8);
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }

        float dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
        float diag = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (diag <= 1e-4f) return null;            // degenerate / zero-size mesh
        float cell = diag / gridN;
        if (cell <= 0f) return null;

        // First vertex seen in a cell becomes that cell's representative; everything else in the cell
        // remaps to it. remap[v] == v marks a survivor.
        var cellRep = new Dictionary<int, int>(vcount);
        var remap   = new int[vcount];
        for (int v = 0; v < vcount; v++)
        {
            int o = v * stride + posOff;
            int cx = (int)((BitConverter.ToSingle(vbytes, o)     - minX) / cell);
            int cy = (int)((BitConverter.ToSingle(vbytes, o + 4) - minY) / cell);
            int cz = (int)((BitConverter.ToSingle(vbytes, o + 8) - minZ) / cell);
            if (cx < 0) cx = 0; if (cy < 0) cy = 0; if (cz < 0) cz = 0;
            if (cx > 255) cx = 255; if (cy > 255) cy = 255; if (cz > 255) cz = 255;
            int key = cx | (cy << 8) | (cz << 16);
            if (cellRep.TryGetValue(key, out int rep)) remap[v] = rep;
            else { cellRep[key] = v; remap[v] = v; }
        }

        // Compact surviving vertices (stable order) and assign new indices.
        var newIndexOf = new int[vcount];
        var survivors  = new List<int>(cellRep.Count);
        for (int v = 0; v < vcount; v++)
            if (remap[v] == v) { newIndexOf[v] = survivors.Count; survivors.Add(v); }

        if (survivors.Count >= vcount || survivors.Count == 0) return null; // no real reduction
        if (survivors.Count > 65535) return null;                            // ushort index limit

        // Rebuild the index list, dropping triangles that collapsed (two corners merged).
        var newIdx = new List<ushort>(indices.Length);
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = remap[indices[i]], b = remap[indices[i + 1]], c = remap[indices[i + 2]];
            if (a == b || b == c || a == c) continue;
            newIdx.Add((ushort)newIndexOf[a]);
            newIdx.Add((ushort)newIndexOf[b]);
            newIdx.Add((ushort)newIndexOf[c]);
        }
        if (newIdx.Count < 3) return null; // collapsed to nothing → skip this level

        // Copy each survivor's ORIGINAL vertex bytes verbatim (no interpolation).
        var newBytes = new byte[survivors.Count * stride];
        for (int k = 0; k < survivors.Count; k++)
            Buffer.BlockCopy(vbytes, survivors[k] * stride, newBytes, k * stride, stride);

        return (newBytes, newIdx.ToArray());
    }

    // Ensure the generated levels actually engage at distance. Conservative defaults — the exact metres
    // are the one thing to tune in-game. A finite High distance is required, or the game never switches
    // away from High and the LODs (and the FPS win) never kick in.
    private static void EnsureLodDistances(DrawableBase d)
    {
        float h = d.LodDistHigh;
        if (h <= 0f || h > 9000f) { h = 60f; d.LodDistHigh = h; }   // cap "always-high" so LODs can show
        if (d.LodDistMed  < h)            d.LodDistMed  = h * 2f;
        if (d.LodDistLow  < d.LodDistMed) d.LodDistLow  = h * 4f;
        if (d.LodDistVlow < d.LodDistLow) d.LodDistVlow = h * 8f;
    }
}
