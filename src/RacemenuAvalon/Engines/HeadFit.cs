using System;
using System.Collections.Generic;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Character head geometry in the head mesh's Kandra BIND space (model space, metres, +Y up) - the exact space the
/// sculpt "Export Head .obj" writes. Custom hairs / beards are fitted, conformed and rendered in this space.
/// Pure managed code (no Unity native calls) so it is verified offline.
/// </summary>
public sealed class HeadReference
{
    public const byte KindSkin = 0, KindEye = 1, KindBrow = 2, KindLash = 3, KindTeeth = 4;

    public string MeshName = "";
    public Vector3[] Positions = Array.Empty<Vector3>();
    public Vector3[] Normals = Array.Empty<Vector3>();
    public Vector2[] Uvs = Array.Empty<Vector2>();
    public int[] Indices = Array.Empty<int>();
    public byte[] Kinds = Array.Empty<byte>();

    // Analysed landmarks (bind space)
    public float ForwardSign = 1f;      // +1: the face looks toward +Z
    public Vector3 SkinMin, SkinMax, SkinCenter;
    public float SkullTopY, EyeY, NoseTipY, MouthY, ChinY;
    public float NoseTipF, ChinF;       // forward coordinate (z * ForwardSign)
    public Vector3 CraniumCenter, JawCenter;
    public bool Analyzed;

    internal PointGrid SkinGrid;        // every skin vertex
    internal PointGrid CraniumGrid;     // skin above the eye line (hair contact)
    internal PointGrid LowerFaceGrid;   // front skin from the nose down (beard contact)

    public float F(Vector3 p) => p.z * ForwardSign;

    public void Analyze()
    {
        int n = Positions.Length;
        if (Kinds.Length != n) { Kinds = new byte[n]; }
        var skin = new List<int>(n);
        Vector3 eyeSum = Vector3.zero; int eyeN = 0;
        Vector3 skinSum = Vector3.zero;
        SkinMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        SkinMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int i = 0; i < n; i++)
        {
            if (Kinds[i] == KindEye) { eyeSum += Positions[i]; eyeN++; }
            if (Kinds[i] != KindSkin) continue;
            skin.Add(i);
            skinSum += Positions[i];
            SkinMin = Vector3.Min(SkinMin, Positions[i]);
            SkinMax = Vector3.Max(SkinMax, Positions[i]);
        }
        if (skin.Count < 16)
        {
            // Unclassified mesh: treat everything as skin
            skin.Clear(); skinSum = Vector3.zero;
            for (int i = 0; i < n; i++) { Kinds[i] = KindSkin; skin.Add(i); skinSum += Positions[i]; SkinMin = Vector3.Min(SkinMin, Positions[i]); SkinMax = Vector3.Max(SkinMax, Positions[i]); }
        }
        Vector3 centroid = skinSum / Mathf.Max(1, skin.Count);
        SkinCenter = (SkinMin + SkinMax) * 0.5f;
        SkullTopY = SkinMax.y;
        float cx = SkinCenter.x;

        // Front direction: eyeballs always sit on the front half of the head
        ForwardSign = 1f;
        if (eyeN > 8)
        {
            Vector3 eyeC = eyeSum / eyeN;
            ForwardSign = eyeC.z >= centroid.z ? 1f : -1f;
            EyeY = eyeC.y;
        }
        else
        {
            // Nose heuristic: on the mid-sagittal line the nose protrudes further than the back of the skull
            float maxPos = float.MinValue, maxNeg = float.MinValue;
            float bandLo = SkullTopY - 0.20f, bandHi = SkullTopY - 0.08f;
            foreach (int i in skin)
            {
                var p = Positions[i];
                if (Mathf.Abs(p.x - cx) > 0.015f || p.y < bandLo || p.y > bandHi) continue;
                maxPos = Mathf.Max(maxPos, p.z - centroid.z);
                maxNeg = Mathf.Max(maxNeg, centroid.z - p.z);
            }
            ForwardSign = maxPos >= maxNeg ? 1f : -1f;
            EyeY = SkullTopY - 0.115f;
        }

        // Nose tip: front-most mid-line point within 8 cm below the eyes
        NoseTipY = EyeY - 0.045f; NoseTipF = float.MinValue;
        foreach (int i in skin)
        {
            var p = Positions[i];
            if (Mathf.Abs(p.x - cx) > 0.015f || p.y > EyeY || p.y < EyeY - 0.08f) continue;
            float f = F(p);
            if (f > NoseTipF) { NoseTipF = f; NoseTipY = p.y; }
        }
        if (NoseTipF == float.MinValue) NoseTipF = F(SkinCenter) + 0.09f;
        MouthY = NoseTipY - 0.035f;

        // Chin: front-most mid-line point 6..12 cm below the nose tip
        ChinY = NoseTipY - 0.085f; ChinF = float.MinValue;
        foreach (int i in skin)
        {
            var p = Positions[i];
            if (Mathf.Abs(p.x - cx) > 0.015f || p.y > NoseTipY - 0.06f || p.y < NoseTipY - 0.12f) continue;
            float f = F(p);
            if (f > ChinF) { ChinF = f; ChinY = p.y; }
        }
        if (ChinF == float.MinValue) ChinF = NoseTipF - 0.03f;

        // Region bounds + spatial grids
        var cranium = new List<int>(skin.Count);
        var lower = new List<int>(skin.Count);
        Vector3 cMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), cMax = -cMin;
        Vector3 jMin = cMin, jMax = -cMin;
        float centerF = F(SkinCenter);
        foreach (int i in skin)
        {
            var p = Positions[i];
            if (p.y >= EyeY + 0.005f)
            {
                cranium.Add(i);
                cMin = Vector3.Min(cMin, p); cMax = Vector3.Max(cMax, p);
            }
            if (p.y <= NoseTipY + 0.005f && p.y >= ChinY - 0.06f && F(p) >= centerF - 0.04f)
            {
                lower.Add(i);
                if (p.y >= ChinY - 0.01f)
                {
                    jMin = Vector3.Min(jMin, p); jMax = Vector3.Max(jMax, p);
                }
            }
        }
        CraniumCenter = cranium.Count > 0 ? (cMin + cMax) * 0.5f : SkinCenter;
        JawCenter = jMin.x <= jMax.x ? (jMin + jMax) * 0.5f : new Vector3(cx, (ChinY + NoseTipY) * 0.5f, SkinCenter.z);

        SkinGrid = new PointGrid(Positions, skin, 0.015f);
        CraniumGrid = new PointGrid(Positions, cranium.Count > 32 ? cranium : skin, 0.015f);
        LowerFaceGrid = new PointGrid(Positions, lower.Count > 32 ? lower : skin, 0.015f);
        Analyzed = true;
    }

    /// <summary>X / Z extents and centre of the skin between two heights (front-filtered when <paramref name="frontOnly"/>).</summary>
    public bool BandExtents(float yLo, float yHi, bool frontOnly, out float width, out float depth, out Vector3 center)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        float centerF = F(SkinCenter);
        int c = 0;
        for (int i = 0; i < Positions.Length; i++)
        {
            if (Kinds[i] != KindSkin) continue;
            var p = Positions[i];
            if (p.y < yLo || p.y > yHi) continue;
            if (frontOnly && F(p) < centerF - 0.03f) continue;
            minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
            minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            c++;
        }
        if (c < 8) { width = depth = 0f; center = SkinCenter; return false; }
        width = maxX - minX; depth = maxZ - minZ;
        center = new Vector3((minX + maxX) * 0.5f, (yLo + yHi) * 0.5f, (minZ + maxZ) * 0.5f);
        return true;
    }
}

/// <summary>Uniform hash grid for nearest-vertex queries (pure managed).</summary>
internal sealed class PointGrid
{
    private readonly Vector3[] _pts;
    private readonly float _cell;
    private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
    public readonly int Count;

    public PointGrid(Vector3[] pts, List<int> subset, float cell)
    {
        _pts = pts;
        _cell = cell;
        foreach (int i in subset)
        {
            long k = Key(Cell(pts[i].x), Cell(pts[i].y), Cell(pts[i].z));
            if (!_cells.TryGetValue(k, out var l)) { l = new List<int>(8); _cells[k] = l; }
            l.Add(i);
        }
        Count = subset.Count;
    }

    private int Cell(float v) => Mathf.FloorToInt(v / _cell);
    private static long Key(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);

    /// <summary>Nearest indexed point within <paramref name="maxDist"/> (-1 if none).</summary>
    public int Nearest(Vector3 p, float maxDist, out float dist)
    {
        int bx = Cell(p.x), by = Cell(p.y), bz = Cell(p.z);
        int best = -1; float bestD2 = maxDist * maxDist;
        int maxRing = Mathf.CeilToInt(maxDist / _cell);
        for (int r = 0; r <= maxRing; r++)
        {
            // Every point in ring r is at least (r-1)*cell away
            float ringMin = (r - 1) * _cell;
            if (best >= 0 && ringMin > 0f && ringMin * ringMin > bestD2) break;
            for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            for (int dz = -r; dz <= r; dz++)
            {
                if (Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) != r) continue;
                if (!_cells.TryGetValue(Key(bx + dx, by + dy, bz + dz), out var l)) continue;
                foreach (int i in l)
                {
                    float d2 = (_pts[i] - p).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; best = i; }
                }
            }
        }
        dist = best >= 0 ? Mathf.Sqrt(bestD2) : float.MaxValue;
        return best;
    }

    /// <summary>Up to <paramref name="k"/> nearest points (sorted, closest first) within <paramref name="maxDist"/>.</summary>
    public int KNearest(Vector3 p, int k, float maxDist, int[] outIdx, float[] outDist)
    {
        int found = 0;
        int bx = Cell(p.x), by = Cell(p.y), bz = Cell(p.z);
        int maxRing = Mathf.CeilToInt(maxDist / _cell);
        float maxD2 = maxDist * maxDist;
        for (int r = 0; r <= maxRing; r++)
        {
            float ringMin = (r - 1) * _cell;
            if (found == k && ringMin > 0f && ringMin > outDist[k - 1]) break;
            for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            for (int dz = -r; dz <= r; dz++)
            {
                if (Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) != r) continue;
                if (!_cells.TryGetValue(Key(bx + dx, by + dy, bz + dz), out var l)) continue;
                foreach (int i in l)
                {
                    float d2 = (_pts[i] - p).sqrMagnitude;
                    if (d2 > maxD2) continue;
                    float d = Mathf.Sqrt(d2);
                    if (found == k && d >= outDist[k - 1]) continue;
                    int pos = found < k ? found++ : k - 1;
                    while (pos > 0 && outDist[pos - 1] > d) { outDist[pos] = outDist[pos - 1]; outIdx[pos] = outIdx[pos - 1]; pos--; }
                    outDist[pos] = d; outIdx[pos] = i;
                }
            }
        }
        return found;
    }
}

public sealed class MeshFitOptions
{
    public bool AutoFit = true;
    public bool IsBeard;
    public string Units = "auto";    // auto | m | cm | mm
    public string UpAxis = "auto";   // auto | y | z
    public string Forward = "auto";  // auto | +z | -z
    public Vector3 Offset;           // metres, character space (+X right, +Y up, +Z toward the face)
    public Vector3 RotationEuler;    // degrees, character space, Unity ZXY order
    public Vector3 Scale = Vector3.one;
}

public sealed class MeshFitResult
{
    public Vector3[] Positions;
    public Vector3[] Normals;
    public float UnitScale = 1f;
    public bool ZUpConverted;
    public bool Flipped180;
    public bool AuthoredInHeadSpace;
    public float FitScale = 1f;
    public Vector3 FitTranslation;
    public int PushedOut;
    public string Report = "";
}

/// <summary>
/// Auto-detects units / up axis / facing of an incoming hair or beard mesh and fits it onto the character's skull or
/// jaw with a trimmed, axis-locked (scale + translation) ICP against the real head surface, then pushes any vertex that
/// would clip inside the skin back out. Pure managed math - verified offline.
/// </summary>
public static class HeadFit
{
    private const float HairGap = 0.006f;   // hair shell rests ~6 mm above the scalp
    private const float BeardGap = 0.003f;  // beard roots ~3 mm above the skin
    private const float ClipGap = 0.0015f;

    public static MeshFitResult Fit(Vector3[] raw, Vector3[] rawNormals, HeadReference head, MeshFitOptions o)
    {
        var r = new MeshFitResult();
        int n = raw?.Length ?? 0;
        var P = new Vector3[n];
        Array.Copy(raw ?? Array.Empty<Vector3>(), P, n);
        Vector3[] N = null;
        if (rawNormals != null && rawNormals.Length == n)
        {
            N = new Vector3[n];
            Array.Copy(rawNormals, N, n);
        }
        r.Positions = P;
        r.Normals = N;
        if (n == 0 || head == null || !head.Analyzed) return r;

        // 1. Units
        Bounds(P, out var mn, out var mx);
        float ext = Mathf.Max(mx.x - mn.x, Mathf.Max(mx.y - mn.y, mx.z - mn.z));
        float maxAbs = Mathf.Max(Mathf.Max(Mathf.Abs(mn.x), Mathf.Abs(mx.x)), Mathf.Max(Mathf.Max(Mathf.Abs(mn.y), Mathf.Abs(mx.y)), Mathf.Max(Mathf.Abs(mn.z), Mathf.Abs(mx.z))));
        float unit = 1f;
        switch ((o.Units ?? "auto").ToLowerInvariant())
        {
            case "m": unit = 1f; break;
            case "cm": unit = 0.01f; break;
            case "mm": unit = 0.001f; break;
            default:
                if (ext > 250f) unit = 0.001f;
                else if (ext > 5f || maxAbs > 50f) unit = 0.01f;
                break;
        }
        if (!Mathf.Approximately(unit, 1f))
            for (int i = 0; i < n; i++) P[i] *= unit;
        r.UnitScale = unit;

        // 2. Up axis (Z-up exports are rotated to Y-up exactly like Blender's own OBJ exporter: (x, z, -y))
        string up = (o.UpAxis ?? "auto").ToLowerInvariant();
        bool zUp = up == "z";
        if (up == "auto")
        {
            Bounds(P, out mn, out mx);
            Vector3 c = (mn + mx) * 0.5f;
            // World-origin export with Z up: the asset floats at head height on Z while Y stays near 0
            zUp = c.z > 1.1f && c.z < 2.2f && Mathf.Abs(c.y) < 0.6f && Mathf.Abs(c.y) < c.z * 0.4f;
        }
        if (zUp)
        {
            for (int i = 0; i < n; i++) P[i] = new Vector3(P[i].x, P[i].z, -P[i].y);
            if (N != null) for (int i = 0; i < n; i++) N[i] = new Vector3(N[i].x, N[i].z, -N[i].y);
            r.ZUpConverted = true;
        }

        // 3. Already authored against the exported head .obj (bind space)?
        Bounds(P, out mn, out mx);
        r.AuthoredInHeadSpace = LooksAuthoredInHeadSpace(mn, mx, head, o.IsBeard);

        // 4. Facing
        if (!r.AuthoredInHeadSpace)
        {
            string fwd = (o.Forward ?? "auto").ToLowerInvariant();
            int meshFront = fwd == "+z" ? 1 : fwd == "-z" ? -1 : DetectFront(P, o.IsBeard);
            if (meshFront == 0) meshFront = 1; // Blender default OBJ export (-Z forward / Y up) faces +Z
            if (meshFront != (int)head.ForwardSign)
            {
                for (int i = 0; i < n; i++) P[i] = new Vector3(-P[i].x, P[i].y, -P[i].z);
                if (N != null) for (int i = 0; i < n; i++) N[i] = new Vector3(-N[i].x, N[i].y, -N[i].z);
                r.Flipped180 = true;
            }
        }

        // 5. Auto-fit (scale + translation, axis locked)
        if (o.AutoFit)
        {
            float s = 1f; Vector3 t = Vector3.zero;
            if (!r.AuthoredInHeadSpace)
                InitialGuess(P, head, o.IsBeard, out s, out t);
            Icp(P, head, o.IsBeard, r.AuthoredInHeadSpace, ref s, ref t);
            Vector3 pivot = o.IsBeard ? head.JawCenter : head.CraniumCenter;
            Vector3 tRel = t + pivot * (s - 1f); // translation of the pivot itself
            if (r.AuthoredInHeadSpace && Mathf.Abs(s - 1f) < 0.03f && tRel.magnitude < 0.006f)
            {
                s = 1f; t = Vector3.zero; // respect exact authored placement
            }
            for (int i = 0; i < n; i++) P[i] = P[i] * s + t;
            r.FitScale = s;
            r.FitTranslation = t;
            r.PushedOut = PushOutOfSkin(P, head, o.IsBeard);
        }

        // 6. Modder fine-tuning (character space, about the cranium / jaw pivot)
        ApplyUserTransform(P, N, head, o);

        r.Report = $"unit={r.UnitScale:G3} zUp={r.ZUpConverted} flip={r.Flipped180} headSpace={r.AuthoredInHeadSpace} s={r.FitScale:F3} t=({r.FitTranslation.x:F3},{r.FitTranslation.y:F3},{r.FitTranslation.z:F3}) pushed={r.PushedOut}";
        return r;
    }

    public static void Bounds(Vector3[] p, out Vector3 mn, out Vector3 mx)
    {
        mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int i = 0; i < p.Length; i++) { mn = Vector3.Min(mn, p[i]); mx = Vector3.Max(mx, p[i]); }
    }

    private static bool LooksAuthoredInHeadSpace(Vector3 mn, Vector3 mx, HeadReference h, bool isBeard)
    {
        Vector3 c = (mn + mx) * 0.5f;
        float skullW = h.SkinMax.x - h.SkinMin.x;
        if (Mathf.Abs(c.x - h.SkinCenter.x) > 0.05f) return false;
        if (Mathf.Abs(c.z - h.CraniumCenter.z) > 0.16f) return false;
        if (!isBeard)
        {
            if (Mathf.Abs(mx.y - h.SkullTopY) > 0.06f) return false;
            float w = mx.x - mn.x;
            return w > skullW * 0.75f && w < skullW * 3.2f;
        }
        // Beard: must straddle the chin / mouth region
        if (mx.y < h.ChinY || mn.y > h.MouthY) return false;
        if (mx.y > h.EyeY + 0.06f) return false;
        float bw = mx.x - mn.x;
        return bw > 0.03f && bw < skullW * 2.2f;
    }

    /// <summary>+1 / -1 = side the mesh's face opening (hair) or chin (beard) points to along Z; 0 = undecided.</summary>
    public static int DetectFront(Vector3[] P, bool isBeard)
    {
        Bounds(P, out var mn, out var mx);
        float h = mx.y - mn.y, cx = (mn.x + mx.x) * 0.5f, cz = (mn.z + mx.z) * 0.5f, halfW = (mx.x - mn.x) * 0.5f;
        if (h <= 1e-5f || halfW <= 1e-5f) return 0;
        // Central sector cue: hair covers the BACK of the head behind the face opening; a beard covers the FRONT (chin)
        float yHi = isBeard ? mx.y : mx.y - h * 0.30f;
        float yLo = isBeard ? mn.y + h * 0.25f : mx.y - h * 0.75f;
        int front = 0, back = 0;
        for (int i = 0; i < P.Length; i++)
        {
            var p = P[i];
            if (p.y < yLo || p.y > yHi || Mathf.Abs(p.x - cx) > halfW * 0.45f) continue;
            if (p.z > cz) front++; else back++;
        }
        int tot = front + back;
        if (tot >= 12)
        {
            float score = (front - back) / (float)tot; // > 0: more verts at +Z
            if (Mathf.Abs(score) > 0.12f)
                return isBeard ? (score > 0 ? 1 : -1) : (score > 0 ? -1 : 1);
        }
        // Centroid cue
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < P.Length; i++) sum += P[i];
        float diff = sum.z / P.Length - cz;
        float depth = mx.z - mn.z;
        if (Mathf.Abs(diff) < depth * 0.03f) return 0;
        return isBeard ? (diff > 0 ? 1 : -1) : (diff > 0 ? -1 : 1);
    }

    private static void InitialGuess(Vector3[] P, HeadReference h, bool isBeard, out float s, out Vector3 t)
    {
        Bounds(P, out var mn, out var mx);
        float hH = Mathf.Max(1e-4f, mx.y - mn.y);
        if (!isBeard)
        {
            h.BandExtents(h.SkullTopY - 0.10f, h.SkullTopY + 0.01f, false, out float wS, out float dS, out var cS);
            if (wS <= 0f) { wS = 0.15f; dS = 0.19f; cS = h.CraniumCenter; }
            // Rough scale from the whole width, then refine on the matching top band
            float s0 = (wS + 0.05f) / Mathf.Max(1e-4f, mx.x - mn.x);
            s = s0;
            Vector3 cB = Vector3.zero;
            for (int pass = 0; pass < 2; pass++)
            {
                float band = Mathf.Min(hH, 0.11f / Mathf.Max(1e-4f, s));
                if (!BandOf(P, mx.y - band, mx.y, out float wB, out float dB, out cB)) break;
                float sw = (wS + 0.03f) / Mathf.Max(1e-4f, wB);
                float sd = (dS + 0.03f) / Mathf.Max(1e-4f, dB);
                s = Mathf.Clamp(0.5f * (sw + sd), s0 * 0.5f, s0 * 2f);
            }
            if (!BandOf(P, mx.y - Mathf.Min(hH, 0.11f / s), mx.y, out _, out _, out cB)) cB = (mn + mx) * 0.5f;
            t = new Vector3(cS.x - s * cB.x, h.SkullTopY + HairGap - s * mx.y, cS.z - s * cB.z);
        }
        else
        {
            bool okJ = h.BandExtents(h.ChinY, h.NoseTipY - 0.02f, true, out float wJ, out _, out var cJ);
            if (!okJ || wJ <= 0f) { wJ = 0.12f; cJ = h.JawCenter; }
            float topBand = mx.y - hH * 0.40f;
            if (!BandOf(P, topBand, mx.y, out float wB, out _, out var cB)) { wB = mx.x - mn.x; cB = (mn + mx) * 0.5f; }
            s = (wJ + 0.015f) / Mathf.Max(1e-4f, wB);
            // Band centres line up in X/Z; the beard's vertical centre sits between chin and mouth
            float ty = ((h.ChinY + h.MouthY) * 0.5f - 0.01f) - s * (mn.y + mx.y) * 0.5f;
            t = new Vector3(cJ.x - s * cB.x, ty, cJ.z - s * cB.z);
        }
    }

    private static bool BandOf(Vector3[] P, float yLo, float yHi, out float width, out float depth, out Vector3 center)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        int c = 0;
        for (int i = 0; i < P.Length; i++)
        {
            var p = P[i];
            if (p.y < yLo || p.y > yHi) continue;
            minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
            minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            c++;
        }
        if (c < 4) { width = depth = 0f; center = Vector3.zero; return false; }
        width = maxX - minX; depth = maxZ - minZ;
        center = new Vector3((minX + maxX) * 0.5f, (yLo + yHi) * 0.5f, (minZ + maxZ) * 0.5f);
        return true;
    }

    /// <summary>Trimmed ICP solving only uniform scale + translation (orientation stays locked to the detected axes).</summary>
    private static void Icp(Vector3[] P, HeadReference h, bool isBeard, bool authored, ref float s, ref Vector3 t)
    {
        var grid = isBeard ? h.LowerFaceGrid : h.CraniumGrid;
        if (grid == null || grid.Count < 16) return;
        float gap = isBeard ? BeardGap : HairGap;
        int stride = Mathf.Max(1, P.Length / 1800);
        var sample = new List<Vector3>(P.Length / stride + 1);
        for (int i = 0; i < P.Length; i += stride) sample.Add(P[i]);
        int m = sample.Count;
        var dist = new float[m];
        var tgt = new Vector3[m];
        var order = new int[m];
        float s0 = s;
        if (authored)
        {
            // Asset authored against an exported head: keep ITS own contact gap so the authored head is a fixed point
            // (and another head shape / gender re-fits with the same look).
            int valid0 = 0;
            for (int i = 0; i < m; i++)
            {
                Vector3 q = sample[i] * s + t;
                int ni = grid.Nearest(q, 0.30f, out float d);
                if (ni < 0) continue;
                dist[valid0] = Vector3.Dot(q - h.Positions[ni], h.Normals[ni]);
                order[valid0] = valid0;
                valid0++;
            }
            if (valid0 >= 12)
            {
                var sd = new float[valid0];
                Array.Copy(dist, sd, valid0);
                var abs = new float[valid0];
                for (int i = 0; i < valid0; i++) abs[i] = Mathf.Abs(sd[i]);
                Array.Sort(abs, sd);
                int keep0 = Mathf.Max(12, Mathf.RoundToInt(valid0 * 0.35f));
                float acc = 0f;
                for (int k = 0; k < keep0; k++) acc += sd[k];
                gap = Mathf.Clamp(acc / keep0, 0.001f, 0.02f);
            }
        }
        for (int it = 0; it < 32; it++)
        {
            // Warm-up aligns first, then solves scale. Beards are thin partial shells whose scale the jaw contact cannot
            // constrain, so they keep the width-matched scale and only translate.
            bool translationOnly = isBeard || it < 8;
            int valid = 0;
            for (int i = 0; i < m; i++)
            {
                Vector3 q = sample[i] * s + t;
                int ni = grid.Nearest(q, 0.30f, out float d);
                if (ni < 0) { dist[i] = float.MaxValue; continue; }
                dist[i] = d;
                tgt[i] = h.Positions[ni] + h.Normals[ni] * gap;
                order[valid++] = i;
            }
            if (valid < 12) return;
            Array.Sort(order, 0, valid, Comparer<int>.Create((a, b) => dist[a].CompareTo(dist[b])));
            int keep = Mathf.Max(12, Mathf.RoundToInt(valid * 0.35f));
            Vector3 pBar = Vector3.zero, qBar = Vector3.zero;
            for (int k = 0; k < keep; k++) { int i = order[k]; pBar += sample[i]; qBar += tgt[i]; }
            pBar /= keep; qBar /= keep;
            float num = 0f, den = 0f;
            for (int k = 0; k < keep; k++)
            {
                int i = order[k];
                Vector3 pp = sample[i] - pBar, qq = tgt[i] - qBar;
                num += Vector3.Dot(pp, qq);
                den += pp.sqrMagnitude;
            }
            float sNew = translationOnly ? s : (den > 1e-9f ? num / den : s);
            sNew = Mathf.Clamp(sNew, s0 * 0.6f, s0 * 1.6f);
            if (sNew <= 1e-4f) sNew = s;
            Vector3 tNew = qBar - pBar * sNew;
            bool done = (isBeard || it >= 8) && Mathf.Abs(sNew - s) < 1e-4f && (tNew - t).sqrMagnitude < 1e-10f;
            s = sNew; t = tNew;
            if (done) break;
        }
    }

    /// <summary>Moves every vertex that ended up inside the skin back above the surface. Returns how many moved.</summary>
    public static int PushOutOfSkin(Vector3[] P, HeadReference h, bool isBeard)
    {
        var grid = h.SkinGrid;
        if (grid == null) return 0;
        float gap = isBeard ? BeardGap * 0.5f : ClipGap;
        int moved = 0;
        for (int i = 0; i < P.Length; i++)
        {
            int ni = grid.Nearest(P[i], 0.04f, out float d);
            if (ni < 0) continue;
            Vector3 nrm = h.Normals[ni];
            float sd = Vector3.Dot(P[i] - h.Positions[ni], nrm);
            if (sd < gap && d < 0.04f && sd > -0.04f)
            {
                P[i] += nrm * (gap - sd);
                moved++;
            }
        }
        return moved;
    }

    /// <summary>Only the pack.json offset / rotation / scale (for meshes already placed in head bind space).</summary>
    public static void ApplyUserTransformOnly(Vector3[] P, HeadReference h, MeshFitOptions o)
    {
        if (P == null || h == null || !h.Analyzed) return;
        ApplyUserTransform(P, null, h, o);
    }

    private static void ApplyUserTransform(Vector3[] P, Vector3[] N, HeadReference h, MeshFitOptions o)
    {
        bool hasRot = o.RotationEuler.sqrMagnitude > 1e-8f;
        bool hasScale = (o.Scale - Vector3.one).sqrMagnitude > 1e-10f;
        bool hasOff = o.Offset.sqrMagnitude > 1e-12f;
        if (!hasRot && !hasScale && !hasOff) return;
        float fs = h.ForwardSign;
        Vector3 pivot = o.IsBeard ? h.JawCenter : h.CraniumCenter;
        Vector3 off = new Vector3(o.Offset.x * fs, o.Offset.y, o.Offset.z * fs);
        Vector3 sc = new Vector3(Mathf.Approximately(o.Scale.x, 0f) ? 1f : o.Scale.x, Mathf.Approximately(o.Scale.y, 0f) ? 1f : o.Scale.y, Mathf.Approximately(o.Scale.z, 0f) ? 1f : o.Scale.z);
        for (int i = 0; i < P.Length; i++)
        {
            Vector3 v = P[i] - pivot;
            v = ToChar(v, fs);
            v = new Vector3(v.x * sc.x, v.y * sc.y, v.z * sc.z);
            if (hasRot) v = RotateEuler(v, o.RotationEuler);
            P[i] = pivot + ToChar(v, fs) + off;
        }
        if (N != null && (hasRot || hasScale))
        {
            Vector3 inv = new Vector3(1f / sc.x, 1f / sc.y, 1f / sc.z);
            for (int i = 0; i < N.Length; i++)
            {
                Vector3 v = ToChar(N[i], fs);
                v = new Vector3(v.x * inv.x, v.y * inv.y, v.z * inv.z);
                if (hasRot) v = RotateEuler(v, o.RotationEuler);
                N[i] = ToChar(v, fs).normalized;
            }
        }
    }

    // Character space <-> bind space (an involution: rotates 180 deg about Y when the head faces -Z)
    private static Vector3 ToChar(Vector3 v, float fs) => fs > 0f ? v : new Vector3(-v.x, v.y, -v.z);

    /// <summary>Unity Euler semantics (Quaternion.Euler): rotate about Z, then X, then Y (left-handed, degrees).</summary>
    public static Vector3 RotateEuler(Vector3 v, Vector3 deg)
    {
        float z = deg.z * Mathf.Deg2Rad, x = deg.x * Mathf.Deg2Rad, y = deg.y * Mathf.Deg2Rad;
        float c = Mathf.Cos(z), s = Mathf.Sin(z);
        v = new Vector3(v.x * c - v.y * s, v.x * s + v.y * c, v.z);
        c = Mathf.Cos(x); s = Mathf.Sin(x);
        v = new Vector3(v.x, v.y * c - v.z * s, v.y * s + v.z * c);
        c = Mathf.Cos(y); s = Mathf.Sin(y);
        v = new Vector3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
        return v;
    }

    /// <summary>
    /// Skin anchors used to make a fitted mesh follow head-shape blendshapes, face sliders and sculpts: up to 3 nearest
    /// skin vertices per mesh vertex, inverse-square weighted. Also returns each vertex's distance to the skin (root map).
    /// </summary>
    public static void BuildAnchors(Vector3[] P, HeadReference h, out int[] anchorHeadIdx, out int[] vAnchor, out float[] vWeight, out float[] vSkinDist)
    {
        const int K = 3;
        int n = P.Length;
        vAnchor = new int[n * K];
        vWeight = new float[n * K];
        vSkinDist = new float[n];
        var map = new Dictionary<int, int>();
        var list = new List<int>();
        var idx = new int[K];
        var dst = new float[K];
        for (int i = 0; i < n; i++)
        {
            int f = h.SkinGrid != null ? h.SkinGrid.KNearest(P[i], K, 0.35f, idx, dst) : 0;
            vSkinDist[i] = f > 0 ? dst[0] : 0.35f;
            float wSum = 0f;
            for (int k = 0; k < K; k++)
            {
                if (k >= f) { vAnchor[i * K + k] = -1; vWeight[i * K + k] = 0f; continue; }
                if (!map.TryGetValue(idx[k], out int a)) { a = list.Count; list.Add(idx[k]); map[idx[k]] = a; }
                float w = 1f / ((dst[k] + 0.004f) * (dst[k] + 0.004f));
                vAnchor[i * K + k] = a;
                vWeight[i * K + k] = w;
                wSum += w;
            }
            if (wSum > 0f)
                for (int k = 0; k < K; k++) vWeight[i * K + k] /= wSum;
        }
        anchorHeadIdx = list.ToArray();
    }

    /// <summary>Root-to-tip value per vertex (0 = at the scalp, 1 = strand tip) from the skin distance.</summary>
    public static float[] RootValues(float[] skinDist)
    {
        int n = skinDist.Length;
        var r = new float[n];
        if (n == 0) return r;
        var sorted = (float[])skinDist.Clone();
        Array.Sort(sorted);
        float p90 = Mathf.Max(0.03f, sorted[Mathf.Clamp((int)(n * 0.9f), 0, n - 1)]);
        for (int i = 0; i < n; i++)
            r[i] = Mathf.Clamp01((skinDist[i] - 0.004f) / p90);
        return r;
    }
}
