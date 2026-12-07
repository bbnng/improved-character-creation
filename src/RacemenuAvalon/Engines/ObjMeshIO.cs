using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Wavefront .OBJ exporter and importer for sculpted head meshes and custom hair/beard meshes.
/// </summary>
public static class ObjMeshIO
{
    public static void ExportObj(string path, string meshName, Vector3[] positions, Vector3[] normals, Vector2[] uvs, ushort[] indices)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        var sb = new StringBuilder(positions.Length * 48);
        sb.AppendLine("# Exported by RaceMenu Avalon");
        sb.AppendLine($"o {meshName}");

        var inv = CultureInfo.InvariantCulture;
        for (int i = 0; i < positions.Length; i++)
        {
            var p = positions[i];
            sb.Append("v ")
              .Append(p.x.ToString("G7", inv)).Append(' ')
              .Append(p.y.ToString("G7", inv)).Append(' ')
              .Append(p.z.ToString("G7", inv)).AppendLine();
        }

        if (uvs != null && uvs.Length == positions.Length)
        {
            for (int i = 0; i < uvs.Length; i++)
            {
                var uv = uvs[i];
                sb.Append("vt ")
                  .Append(uv.x.ToString("G6", inv)).Append(' ')
                  .Append(uv.y.ToString("G6", inv)).AppendLine();
            }
        }

        if (normals != null && normals.Length == positions.Length)
        {
            for (int i = 0; i < normals.Length; i++)
            {
                var n = normals[i];
                sb.Append("vn ")
                  .Append(n.x.ToString("G6", inv)).Append(' ')
                  .Append(n.y.ToString("G6", inv)).Append(' ')
                  .Append(n.z.ToString("G6", inv)).AppendLine();
            }
        }

        bool hasUv = uvs != null && uvs.Length == positions.Length;
        bool hasNorm = normals != null && normals.Length == positions.Length;

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i] + 1;
            int b = indices[i + 1] + 1;
            int c = indices[i + 2] + 1;
            if (hasUv && hasNorm)
                sb.AppendLine($"f {a}/{a}/{a} {b}/{b}/{b} {c}/{c}/{c}");
            else if (hasNorm)
                sb.AppendLine($"f {a}//{a} {b}//{b} {c}//{c}");
            else
                sb.AppendLine($"f {a} {b} {c}");
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    public static Vector3[] ReadObjPositions(string path)
    {
        var verts = new List<Vector3>(4096);
        var inv = CultureInfo.InvariantCulture;
        foreach (string rawLine in File.ReadLines(path))
        {
            if (rawLine.Length < 4 || rawLine[0] != 'v' || rawLine[1] != ' ') continue;
            string[] parts = rawLine.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4 &&
                float.TryParse(parts[1], NumberStyles.Float, inv, out float x) &&
                float.TryParse(parts[2], NumberStyles.Float, inv, out float y) &&
                float.TryParse(parts[3], NumberStyles.Float, inv, out float z))
            {
                if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z))
                    throw new InvalidDataException("OBJ contains NaN or Infinity vertex coordinates.");
                verts.Add(new Vector3(x, y, z));
            }
        }
        return verts.ToArray();
    }

    public sealed class ObjData
    {
        public Vector3[] Positions;
        public Vector3[] Normals;   // null when the file has no usable normals
        public Vector2[] Uvs;       // null when the file has no texture coordinates
        public int[] Triangles;
    }

    /// <summary>
    /// Parses an .obj into welded, render-ready arrays (positions kept exactly as written - the same convention
    /// <see cref="ExportObj"/> writes, so files round-trip through Blender's default OBJ import/export).
    /// Handles negative indices, v/vt/vn, v//vn, n-gons (fan triangulation), multiple objects/groups.
    /// </summary>
    public static ObjData LoadObjRaw(string path)
    {
        var rawPos = new List<Vector3>(4096);
        var rawUv = new List<Vector2>(4096);
        var rawNorm = new List<Vector3>(4096);
        var outPos = new List<Vector3>(4096);
        var outUv = new List<Vector2>(4096);
        var outNorm = new List<Vector3>(4096);
        var outTris = new List<int>(8192);
        var cache = new Dictionary<(int, int, int), int>();
        var inv = CultureInfo.InvariantCulture;
        var faceVerts = new List<int>(8);
        bool anyUv = false, anyNorm = false;
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length < 2 || line[0] == '#') continue;
            if (line[0] == 'v' && char.IsWhiteSpace(line[1]))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 && float.TryParse(p[1], NumberStyles.Float, inv, out float x) &&
                    float.TryParse(p[2], NumberStyles.Float, inv, out float y) && float.TryParse(p[3], NumberStyles.Float, inv, out float z) &&
                    IsFinite(x) && IsFinite(y) && IsFinite(z))
                    rawPos.Add(new Vector3(x, y, z));
            }
            else if (line.StartsWith("vt", StringComparison.Ordinal) && line.Length > 2 && char.IsWhiteSpace(line[2]))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3 && float.TryParse(p[1], NumberStyles.Float, inv, out float u) && float.TryParse(p[2], NumberStyles.Float, inv, out float v) &&
                    IsFinite(u) && IsFinite(v))
                    rawUv.Add(new Vector2(u, v));
            }
            else if (line.StartsWith("vn", StringComparison.Ordinal) && line.Length > 2 && char.IsWhiteSpace(line[2]))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 && float.TryParse(p[1], NumberStyles.Float, inv, out float x) &&
                    float.TryParse(p[2], NumberStyles.Float, inv, out float y) && float.TryParse(p[3], NumberStyles.Float, inv, out float z) &&
                    IsFinite(x) && IsFinite(y) && IsFinite(z))
                    rawNorm.Add(new Vector3(x, y, z));
            }
            else if (line[0] == 'f' && char.IsWhiteSpace(line[1]))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 4) continue;
                faceVerts.Clear();
                bool bad = false;
                for (int i = 1; i < p.Length && !bad; i++)
                {
                    int vi0 = ParseIdx(p[i].Split('/'), 0, rawPos.Count);
                    bad = vi0 < 0 || vi0 >= rawPos.Count;
                }
                if (bad) continue; // validate first so a broken face leaves no orphan vertices
                for (int i = 1; i < p.Length; i++)
                {
                    string[] parts = p[i].Split('/');
                    int vi = ParseIdx(parts, 0, rawPos.Count);
                    int ti = ParseIdx(parts, 1, rawUv.Count);
                    int ni = ParseIdx(parts, 2, rawNorm.Count);
                    if (ti >= rawUv.Count) ti = -1;
                    if (ni >= rawNorm.Count) ni = -1;
                    var key = (vi, ti, ni);
                    if (!cache.TryGetValue(key, out int idx))
                    {
                        idx = outPos.Count;
                        outPos.Add(rawPos[vi]);
                        outUv.Add(ti >= 0 ? rawUv[ti] : Vector2.zero);
                        outNorm.Add(ni >= 0 ? rawNorm[ni] : Vector3.zero);
                        if (ti >= 0) anyUv = true;
                        if (ni >= 0) anyNorm = true;
                        cache[key] = idx;
                    }
                    faceVerts.Add(idx);
                }
                if (bad) continue;
                for (int i = 1; i + 1 < faceVerts.Count; i++)
                {
                    outTris.Add(faceVerts[0]);
                    outTris.Add(faceVerts[i]);
                    outTris.Add(faceVerts[i + 1]);
                }
            }
        }
        var d = new ObjData
        {
            Positions = outPos.ToArray(),
            Uvs = anyUv ? outUv.ToArray() : null,
            Triangles = outTris.ToArray()
        };
        if (anyNorm)
        {
            var n = outNorm.ToArray();
            int zero = 0;
            for (int i = 0; i < n.Length; i++) if (n[i].sqrMagnitude < 1e-12f) zero++;
            d.Normals = zero == 0 ? n : null;
        }
        return d;
    }

    /// <summary>
    /// Loads a standalone Wavefront .obj file into a Unity Mesh (for custom user hairs, beards, accessories).
    /// </summary>
    public static Mesh LoadObjAsUnityMesh(string path)
    {
        var rawPos = new List<Vector3>(2048);
        var rawUv = new List<Vector2>(2048);
        var rawNorm = new List<Vector3>(2048);

        var outPos = new List<Vector3>(2048);
        var outUv = new List<Vector2>(2048);
        var outNorm = new List<Vector3>(2048);
        var outTris = new List<int>(4096);
        var cache = new Dictionary<(int, int, int), int>();

        var inv = CultureInfo.InvariantCulture;
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length < 2 || line[0] == '#') continue;

            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 &&
                    float.TryParse(p[1], NumberStyles.Float, inv, out float x) &&
                    float.TryParse(p[2], NumberStyles.Float, inv, out float y) &&
                    float.TryParse(p[3], NumberStyles.Float, inv, out float z) &&
                    IsFinite(x) && IsFinite(y) && IsFinite(z))
                {
                    rawPos.Add(new Vector3(x, y, z));
                }
            }
            else if (line.StartsWith("vt ", StringComparison.Ordinal))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3 &&
                    float.TryParse(p[1], NumberStyles.Float, inv, out float u) &&
                    float.TryParse(p[2], NumberStyles.Float, inv, out float v) &&
                    IsFinite(u) && IsFinite(v))
                {
                    rawUv.Add(new Vector2(u, v));
                }
            }
            else if (line.StartsWith("vn ", StringComparison.Ordinal))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 &&
                    float.TryParse(p[1], NumberStyles.Float, inv, out float x) &&
                    float.TryParse(p[2], NumberStyles.Float, inv, out float y) &&
                    float.TryParse(p[3], NumberStyles.Float, inv, out float z) &&
                    IsFinite(x) && IsFinite(y) && IsFinite(z))
                {
                    rawNorm.Add(new Vector3(x, y, z));
                }
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                string[] p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 4) continue;
                int[] faceVerts = new int[p.Length - 1];
                for (int i = 1; i < p.Length; i++)
                {
                    faceVerts[i - 1] = GetOrAddVertex(p[i], rawPos, rawUv, rawNorm, outPos, outUv, outNorm, cache);
                }
                for (int i = 1; i + 1 < faceVerts.Length; i++)
                {
                    outTris.Add(faceVerts[0]);
                    outTris.Add(faceVerts[i]);
                    outTris.Add(faceVerts[i + 1]);
                }
            }
        }

        var mesh = new Mesh
        {
            name = Path.GetFileNameWithoutExtension(path),
            indexFormat = outPos.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16
        };
        mesh.SetVertices(outPos);
        if (outUv.Count == outPos.Count) mesh.SetUVs(0, outUv);
        mesh.SetTriangles(outTris, 0);
        if (rawNorm.Count > 0 && outNorm.Count == outPos.Count)
            mesh.SetNormals(outNorm);
        else
            mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static int GetOrAddVertex(
        string token,
        List<Vector3> rawPos, List<Vector2> rawUv, List<Vector3> rawNorm,
        List<Vector3> outPos, List<Vector2> outUv, List<Vector3> outNorm,
        Dictionary<(int, int, int), int> cache)
    {
        string[] parts = token.Split('/');
        int vi = ParseIdx(parts, 0, rawPos.Count);
        int ti = ParseIdx(parts, 1, rawUv.Count);
        int ni = ParseIdx(parts, 2, rawNorm.Count);
        var key = (vi, ti, ni);
        if (cache.TryGetValue(key, out int existing)) return existing;

        int idx = outPos.Count;
        outPos.Add(vi >= 0 && vi < rawPos.Count ? rawPos[vi] : Vector3.zero);
        outUv.Add(ti >= 0 && ti < rawUv.Count ? rawUv[ti] : Vector2.zero);
        outNorm.Add(ni >= 0 && ni < rawNorm.Count ? rawNorm[ni] : Vector3.up);
        cache[key] = idx;
        return idx;
    }

    private static int ParseIdx(string[] parts, int slot, int count)
    {
        if (slot >= parts.Length || string.IsNullOrEmpty(parts[slot])) return -1;
        if (!int.TryParse(parts[slot], out int raw)) return -1;
        return raw > 0 ? raw - 1 : count + raw;
    }
}
