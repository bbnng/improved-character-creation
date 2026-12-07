using System;
using System.Collections.Generic;
using Awaken.Kandra;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// The UV islands of the skin submeshes that sample one tattoo zone's <c>_TattooMaskMap</c>, baked once per mesh into a
/// draw-only <see cref="Mesh"/> laid out in UV space (vertex position = (u, v, 0), texcoord = (u, v)).
///
/// Submesh layout (I = <see cref="Islands"/>):
///   [0, I)    island cores  - the island's own triangles
///   [I, 2I)   ring 1        - a thin band (<see cref="Ring1Width"/>) extruded outward from the island's UV border
///   [2I, 3I)  ring 2        - a wider band (<see cref="Ring2Width"/>) for the texture's padding gutter (mip levels)
///
/// Islands are connected components of the triangles after welding vertices by their exact (half-precision) UV, so a
/// normal / hard-edge vertex split inside one UV chart never splits the island, while a real UV seam does.
/// The OverlayEngine draws a moved / scaled / rotated slot island by island through these meshes, stencil-clipped to the
/// island's own (unmoved) footprint, so ink can never slide across a UV gutter into an unrelated island.
/// </summary>
internal sealed class UvIslandSet
{
    public const float Ring1Width = 0.0015f; // ~3 px @ 2048, ~1.5 px @ 1024
    public const float Ring2Width = 0.004f;  // ~8 px @ 2048, ~4 px @ 1024

    public Mesh Mesh;
    public int Islands;
    public int Key;
    /// <summary>
    /// Unit direction in UV space that points "up" on the character (measured from the mesh: the area-weighted
    /// direction of increasing height across all triangles). (0, 1) = upright layout (face); the TG body texture is
    /// laid out sideways, so its "up" is along U. <see cref="UpConsistency"/> is 0..1 (1 = every island agrees).
    /// </summary>
    public Vector2 UpUv = new Vector2(0f, 1f);
    public float UpConsistency;

    public int Core(int i) => i;
    public int Ring1(int i) => Islands + i;
    public int Ring2(int i) => 2 * Islands + i;
}

internal static class UvIslands
{
    private const int MaxIslands = 96;   // the smallest islands beyond this share one group (they only isolate among themselves)
    private const int MaxCached = 6;
    private const float RetryAfterFailure = 2f;

    private static readonly Dictionary<int, UvIslandSet> Cache = new Dictionary<int, UvIslandSet>();
    private static readonly List<int> CacheOrder = new List<int>();
    private static readonly Dictionary<int, float> FailedAt = new Dictionary<int, float>();

    /// <summary>
    /// Island set of every (renderer, submesh) in <paramref name="mats"/> whose material has <paramref name="maskPropertyId"/>.
    /// Cached per mesh combination; null while mesh data isn't readable (the caller falls back to whole-texture drawing).
    /// </summary>
    public static UvIslandSet Get(List<(KandraRenderer renderer, int matIndex, Material mat)> mats, int maskPropertyId, string zoneName)
    {
        if (mats == null || mats.Count == 0) return null;
        int key = 17, parts = 0;
        foreach (var (r, idx, mat) in mats)
        {
            if (r == null || mat == null || !mat.HasProperty(maskPropertyId)) continue;
            var mesh = r.rendererData.mesh;
            if (mesh == null) continue;
            var src = MeshIsolation.GetSource(mesh) ?? mesh;
            unchecked
            {
                key = key * 31 + src.GetInstanceID();
                key = key * 31 + idx;
                key = key * 31 + mesh.vertexCount;
            }
            parts++;
        }
        if (parts == 0) return null;

        if (Cache.TryGetValue(key, out var hit))
        {
            if (hit.Mesh != null) return hit;
            Cache.Remove(key);
            CacheOrder.Remove(key);
        }
        if (FailedAt.TryGetValue(key, out float failedAt) && Time.unscaledTime - failedAt < RetryAfterFailure) return null;

        UvIslandSet set = null;
        try { set = Build(mats, maskPropertyId, key, zoneName); }
        catch (Exception ex) { Plugin.Log.LogWarning($"[Overlays] Building the {zoneName} UV islands failed: {ex.Message}"); }
        if (set == null)
        {
            FailedAt[key] = Time.unscaledTime;
            return null;
        }
        FailedAt.Remove(key);
        Cache[key] = set;
        CacheOrder.Add(key);
        while (CacheOrder.Count > MaxCached)
        {
            int old = CacheOrder[0];
            CacheOrder.RemoveAt(0);
            if (Cache.TryGetValue(old, out var o) && o.Mesh != null) UnityEngine.Object.Destroy(o.Mesh);
            Cache.Remove(old);
        }
        return set;
    }

    private static UvIslandSet Build(List<(KandraRenderer renderer, int matIndex, Material mat)> mats, int maskPropertyId, int key, string zoneName)
    {
        var nodeOf = new Dictionary<uint, int>();
        var nodeUv = new List<Vector2>();
        var tris = new List<int>(); // welded node indices, 3 per triangle
        var seen = new HashSet<long>();
        var blobs = new Dictionary<int, KandraMeshBlob>();
        int submeshCount = 0;
        // Per mesh-local axis: area-weighted sum of the UV-space gradient direction of that coordinate (see UpUv)
        var gradSum = new Vector2[3];
        var gradW = new float[3];

        int Node(uint packed)
        {
            if (nodeOf.TryGetValue(packed, out int n)) return n;
            n = nodeUv.Count;
            nodeOf[packed] = n;
            Vector2 uv = new Vector2(KandraMeshBlob.HalfToFloat(packed & 0xFFFFu), KandraMeshBlob.HalfToFloat(packed >> 16));
            nodeUv.Add(uv);
            return n;
        }

        foreach (var (r, idx, mat) in mats)
        {
            if (r == null || mat == null || !mat.HasProperty(maskPropertyId)) continue;
            var mesh = r.rendererData.mesh;
            if (mesh == null) continue;
            var src = MeshIsolation.GetSource(mesh) ?? mesh;
            int sid = src.GetInstanceID();
            if (!seen.Add(((long)sid << 32) | (uint)idx)) continue;
            var subs = mesh.submeshes;
            if (subs == null || idx < 0 || idx >= subs.Length) continue;
            if (!blobs.TryGetValue(sid, out var blob))
            {
                blob = KandraMeshBlob.Load(mesh);
                if (blob == null) return null; // not streamed in yet: retry later
                blobs[sid] = blob;
            }
            uint start = subs[idx].indexStart;
            uint end = Math.Min((uint)blob.Indices.Length, start + subs[idx].indexCount);
            int vc = blob.VertexCount;
            for (uint k = start; k + 2 < end; k += 3)
            {
                int a = blob.Indices[k], b = blob.Indices[k + 1], c = blob.Indices[k + 2];
                if (a >= vc || b >= vc || c >= vc) continue;
                uint pa = blob.Additional[a].uv, pb = blob.Additional[b].uv, pc = blob.Additional[c].uv;
                if (pa == pb || pb == pc || pa == pc) continue; // degenerate in UV: covers no texel
                int na = Node(pa), nb = Node(pb), nc = Node(pc);
                Vector2 ua = nodeUv[na], ub = nodeUv[nb], uc = nodeUv[nc];
                if (!Finite(ua) || !Finite(ub) || !Finite(uc)) continue;
                tris.Add(na); tris.Add(nb); tris.Add(nc);

                // Gradient of each position coordinate over UV: h(uv) ~ h_a + g . (uv - uv_a)
                Vector2 d1 = ub - ua, d2 = uc - ua;
                float det = d1.x * d2.y - d1.y * d2.x;
                if (Mathf.Abs(det) > 1e-12f)
                {
                    Vector3 qa = blob.Vertices[a].Pos(), qb = blob.Vertices[b].Pos(), qc = blob.Vertices[c].Pos();
                    for (int ax = 0; ax < 3; ax++)
                    {
                        float h1 = qb[ax] - qa[ax], h2 = qc[ax] - qa[ax];
                        var g = new Vector2((h1 * d2.y - h2 * d1.y) / det, (d1.x * h2 - d2.x * h1) / det);
                        float gm = g.magnitude;
                        if (gm < 1e-8f || float.IsNaN(gm) || float.IsInfinity(gm)) continue;
                        float w = Mathf.Abs(det) * 0.5f;              // UV area
                        gradSum[ax] += g / gm * w;
                        gradW[ax] += w;
                    }
                }
            }
            submeshCount++;
        }
        int triCount = tris.Count / 3;
        if (triCount == 0) return null;

        // ---- connected components (union-find over welded UV nodes)
        int nodes = nodeUv.Count;
        var parent = new int[nodes];
        for (int i = 0; i < nodes; i++) parent[i] = i;
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Union(int x, int y)
        {
            x = Find(x); y = Find(y);
            if (x != y) parent[y] = x;
        }
        for (int t = 0; t < triCount; t++)
        {
            Union(tris[3 * t], tris[3 * t + 1]);
            Union(tris[3 * t], tris[3 * t + 2]);
        }
        var rootToComp = new Dictionary<int, int>();
        var compTris = new List<int>();
        var triComp = new int[triCount];
        for (int t = 0; t < triCount; t++)
        {
            int root = Find(tris[3 * t]);
            if (!rootToComp.TryGetValue(root, out int comp))
            {
                comp = compTris.Count;
                rootToComp[root] = comp;
                compTris.Add(0);
            }
            compTris[comp]++;
            triComp[t] = comp;
        }
        int comps = compTris.Count;

        // Largest islands first; the tail beyond MaxIslands is merged into the last group
        var order = new int[comps];
        for (int i = 0; i < comps; i++) order[i] = i;
        Array.Sort(order, (x, y) => compTris[y].CompareTo(compTris[x]));
        int islands = Math.Min(comps, MaxIslands);
        var compIsland = new int[comps];
        for (int rank = 0; rank < comps; rank++) compIsland[order[rank]] = Math.Min(rank, islands - 1);

        // ---- core triangles per island + boundary edges (edges used by exactly one triangle of the island)
        var core = new List<int>[islands];
        for (int i = 0; i < islands; i++) core[i] = new List<int>();
        var edgeUse = new Dictionary<long, int>(triCount * 2); // packed (min,max) -> use count
        for (int t = 0; t < triCount; t++)
        {
            int a = tris[3 * t], b = tris[3 * t + 1], c = tris[3 * t + 2];
            var list = core[compIsland[triComp[t]]];
            list.Add(a); list.Add(b); list.Add(c);
            CountEdge(edgeUse, a, b); CountEdge(edgeUse, b, c); CountEdge(edgeUse, c, a);
        }

        var positions = new List<Vector3>(nodes * 2);
        for (int i = 0; i < nodes; i++) positions.Add(new Vector3(nodeUv[i].x, nodeUv[i].y, 0f));

        // Outward border normals accumulated per node, then one extruded band per border edge (per ring width)
        var accum = new Dictionary<int, Vector2>();
        var border = new List<(int island, int a, int b, Vector2 n)>();
        for (int t = 0; t < triCount; t++)
        {
            int a = tris[3 * t], b = tris[3 * t + 1], c = tris[3 * t + 2];
            int isl = compIsland[triComp[t]];
            AddBorder(edgeUse, nodeUv, border, accum, isl, a, b, c);
            AddBorder(edgeUse, nodeUv, border, accum, isl, b, c, a);
            AddBorder(edgeUse, nodeUv, border, accum, isl, c, a, b);
        }
        var ring1 = new List<int>[islands];
        var ring2 = new List<int>[islands];
        for (int i = 0; i < islands; i++) { ring1[i] = new List<int>(); ring2[i] = new List<int>(); }
        foreach (var (isl, a, b, n) in border)
        {
            Extrude(positions, nodeUv, accum, ring1[isl], a, b, n, UvIslandSet.Ring1Width);
            Extrude(positions, nodeUv, accum, ring2[isl], a, b, n, UvIslandSet.Ring2Width);
        }

        // ---- draw mesh
        int vcount = positions.Count;
        var pos = positions.ToArray();
        var uvs = new Vector2[vcount];
        var cols = new Color32[vcount];
        var white = new Color32(255, 255, 255, 255);
        for (int i = 0; i < vcount; i++)
        {
            uvs[i] = new Vector2(pos[i].x, pos[i].y);
            cols[i] = white;
        }
        var m = new Mesh
        {
            name = "RM_TattooUvIslands_" + zoneName,
            hideFlags = HideFlags.HideAndDontSave,
            indexFormat = vcount > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
        };
        m.SetVertices(pos);
        m.SetUVs(0, uvs);
        m.colors32 = cols;
        m.subMeshCount = islands * 3;
        for (int i = 0; i < islands; i++)
        {
            m.SetTriangles(OrDegenerate(core[i]), i, false);
            m.SetTriangles(OrDegenerate(ring1[i]), islands + i, false);
            m.SetTriangles(OrDegenerate(ring2[i]), 2 * islands + i, false);
        }
        m.RecalculateBounds();
        m.UploadMeshData(true);

        // One-time layout report (island count + the biggest islands' UV boxes) for diagnosing seams on new meshes
        var sb = new System.Text.StringBuilder();
        sb.Append($"[Overlays] {zoneName} UV islands: {comps} island(s) ({islands} drawn groups) from {submeshCount} submesh(es), {triCount} tris, {nodes} UV verts, {border.Count} border edges.");
        int shown = Math.Min(comps, 8);
        for (int rank = 0; rank < shown; rank++)
        {
            int comp = order[rank];
            float minU = float.MaxValue, minV = float.MaxValue, maxU = float.MinValue, maxV = float.MinValue;
            foreach (int nIdx in core[Math.Min(rank, islands - 1)])
            {
                var uv = nodeUv[nIdx];
                if (uv.x < minU) minU = uv.x; if (uv.x > maxU) maxU = uv.x;
                if (uv.y < minV) minV = uv.y; if (uv.y > maxV) maxV = uv.y;
            }
            sb.Append($" #{rank}: {compTris[comp]} tris u[{minU:F3}..{maxU:F3}] v[{minV:F3}..{maxV:F3}];");
        }
        Plugin.Log.LogInfo(sb.ToString());

        // "Up" = the mesh-local axis whose UV gradient is most consistent across the whole layout. Height maps the
        // same way on front and back islands, while the sideways axes flip between mirrored halves and cancel out.
        int bestAx = -1;
        float bestC = 0f;
        for (int ax = 0; ax < 3; ax++)
        {
            if (gradW[ax] <= 0f) continue;
            float cns = gradSum[ax].magnitude / gradW[ax];
            if (cns > bestC) { bestC = cns; bestAx = ax; }
        }
        var setOut = new UvIslandSet { Mesh = m, Islands = islands, Key = key };
        if (bestAx >= 0 && bestC >= 0.30f)
        {
            setOut.UpUv = gradSum[bestAx].normalized;
            setOut.UpConsistency = bestC;
        }
        Plugin.Log.LogInfo($"[Overlays] {zoneName} UV up axis: mesh axis {bestAx}, uvUp=({setOut.UpUv.x:F2}, {setOut.UpUv.y:F2}), consistency={bestC:F2}.");
        return setOut;
    }

    private static bool Finite(Vector2 v) => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsInfinity(v.x) && !float.IsInfinity(v.y);

    private static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    private static void CountEdge(Dictionary<long, int> use, int a, int b)
    {
        long k = EdgeKey(a, b);
        use.TryGetValue(k, out int n);
        use[k] = n + 1;
    }

    private static void AddBorder(Dictionary<long, int> use, List<Vector2> uv, List<(int, int, int, Vector2)> border,
                                  Dictionary<int, Vector2> accum, int island, int a, int b, int c)
    {
        if (!use.TryGetValue(EdgeKey(a, b), out int n) || n != 1) return;
        Vector2 e = uv[b] - uv[a];
        Vector2 nrm = new Vector2(-e.y, e.x);
        float len = nrm.magnitude;
        if (len < 1e-9f) return;
        nrm /= len;
        if (Vector2.Dot(nrm, uv[c] - uv[a]) > 0f) nrm = -nrm; // point away from the triangle's third vertex
        border.Add((island, a, b, nrm));
        accum.TryGetValue(a, out var sa); accum[a] = sa + nrm;
        accum.TryGetValue(b, out var sb); accum[b] = sb + nrm;
    }

    /// <summary>Quad from border edge a-b out to its extruded copy (mitred along each end vertex's averaged normal).</summary>
    private static void Extrude(List<Vector3> positions, List<Vector2> uv, Dictionary<int, Vector2> accum, List<int> into,
                                int a, int b, Vector2 n, float width)
    {
        Vector2 Out(int v)
        {
            Vector2 dir = accum.TryGetValue(v, out var s) ? s : n;
            float len = dir.magnitude;
            dir = len > 1e-6f ? dir / len : n;
            float miter = 1f / Mathf.Max(0.5f, Vector2.Dot(dir, n));
            return uv[v] + dir * (width * miter);
        }
        Vector2 oa = Out(a), ob = Out(b);
        int ia = positions.Count;
        positions.Add(new Vector3(oa.x, oa.y, 0f));
        positions.Add(new Vector3(ob.x, ob.y, 0f));
        int ib = ia + 1;
        into.Add(a); into.Add(b); into.Add(ib);
        into.Add(a); into.Add(ib); into.Add(ia);
    }

    private static int[] OrDegenerate(List<int> idx) => idx.Count > 0 ? idx.ToArray() : new[] { 0, 0, 0 };
}
