using System.Runtime.CompilerServices;
using Awaken.Kandra.Data;
using Unity.Mathematics;
using RacemenuAvalon.Engines;
using UnityEngine;

namespace RacemenuAvalon;

/// <summary>
/// Managed affine 3x4 / vertex-packing helpers that only touch struct FIELDS.
/// Unity.Mathematics operators, constructors and the Kandra struct properties (PackedBonesWeights.Index0, CompressedVertex.Normal, ...)
/// are native interop calls on IL2CPP (slow per call), so every hot loop goes through these instead. Same results as the game's math.
/// </summary>
internal static unsafe class Affine
{
    public static float3x4 Identity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            float3x4 r = default;
            r.c0.x = 1f; r.c1.y = 1f; r.c2.z = 1f;
            return r;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 F3(float x, float y, float z)
    {
        float3 r = default;
        r.x = x; r.y = y; r.z = z;
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 F3(Vector3 v) => F3(v.x, v.y, v.z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 V3(in float3 v) => new Vector3(v.x, v.y, v.z);

    /// <summary>Same as Kandra's <c>new Bone(matrix).boneTransform</c> (orthonormal(): xyz of each column).</summary>
    public static float3x4 FromMatrix(in Matrix4x4 m)
    {
        float3x4 r = default;
        r.c0.x = m.m00; r.c0.y = m.m10; r.c0.z = m.m20;
        r.c1.x = m.m01; r.c1.y = m.m11; r.c1.z = m.m21;
        r.c2.x = m.m02; r.c2.y = m.m12; r.c2.z = m.m22;
        r.c3.x = m.m03; r.c3.y = m.m13; r.c3.z = m.m23;
        return r;
    }

    public static Matrix4x4 ToMatrix(in float3x4 m)
    {
        Matrix4x4 r = default;
        r.m00 = m.c0.x; r.m10 = m.c0.y; r.m20 = m.c0.z;
        r.m01 = m.c1.x; r.m11 = m.c1.y; r.m21 = m.c1.z;
        r.m02 = m.c2.x; r.m12 = m.c2.y; r.m22 = m.c2.z;
        r.m03 = m.c3.x; r.m13 = m.c3.y; r.m23 = m.c3.z;
        r.m33 = 1f;
        return r;
    }

    /// <summary>Same as mathExt.mul(float3x4, float3x4): affine product a * b.</summary>
    public static float3x4 Mul(in float3x4 a, in float3x4 b)
    {
        float3x4 r = default;
        r.c0 = LinCol(in a, in b.c0);
        r.c1 = LinCol(in a, in b.c1);
        r.c2 = LinCol(in a, in b.c2);
        r.c3 = LinCol(in a, in b.c3);
        r.c3.x += a.c3.x; r.c3.y += a.c3.y; r.c3.z += a.c3.z;
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float3 LinCol(in float3x4 a, in float3 v)
    {
        float3 r = default;
        r.x = a.c0.x * v.x + a.c1.x * v.y + a.c2.x * v.z;
        r.y = a.c0.y * v.x + a.c1.y * v.y + a.c2.y * v.z;
        r.z = a.c0.z * v.x + a.c1.z * v.y + a.c2.z * v.z;
        return r;
    }

    /// <summary>m * (p, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 MulPoint(in float3x4 m, Vector3 p)
    {
        return new Vector3(
            m.c0.x * p.x + m.c1.x * p.y + m.c2.x * p.z + m.c3.x,
            m.c0.y * p.x + m.c1.y * p.y + m.c2.y * p.z + m.c3.y,
            m.c0.z * p.x + m.c1.z * p.y + m.c2.z * p.z + m.c3.z);
    }

    /// <summary>m * (v, 0).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 MulVector(in float3x4 m, Vector3 v)
    {
        return new Vector3(
            m.c0.x * v.x + m.c1.x * v.y + m.c2.x * v.z,
            m.c0.y * v.x + m.c1.y * v.y + m.c2.y * v.z,
            m.c0.z * v.x + m.c1.z * v.y + m.c2.z * v.z);
    }

    /// <summary>Inverse of the 3x3 linear part applied to <paramref name="v"/>; returns v unchanged when singular.</summary>
    public static Vector3 InverseMulVector(in float3x4 m, Vector3 v)
    {
        float a = m.c0.x, b = m.c1.x, c = m.c2.x;
        float d = m.c0.y, e = m.c1.y, f = m.c2.y;
        float g = m.c0.z, h = m.c1.z, i = m.c2.z;
        float A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
        float det = a * A + b * B + c * C;
        if (Mathf.Abs(det) < 1e-8f) return v;
        float inv = 1f / det;
        float D = -(b * i - c * h), E = a * i - c * g, F = -(a * h - b * g);
        float G = b * f - c * e, H = -(a * f - c * d), I = a * e - b * d;
        return new Vector3(
            (A * v.x + D * v.y + G * v.z) * inv,
            (B * v.x + E * v.y + H * v.z) * inv,
            (C * v.x + F * v.y + I * v.z) * inv);
    }

    /// <summary>r = a*wa + b*wb + c*wc + d*wd (component-wise blend of the 4 skinning bones).</summary>
    public static float3x4 Blend(in float3x4 a, float wa, in float3x4 b, float wb, in float3x4 c, float wc, in float3x4 d, float wd)
    {
        float3x4 r = default;
        r.c0.x = a.c0.x * wa + b.c0.x * wb + c.c0.x * wc + d.c0.x * wd;
        r.c0.y = a.c0.y * wa + b.c0.y * wb + c.c0.y * wc + d.c0.y * wd;
        r.c0.z = a.c0.z * wa + b.c0.z * wb + c.c0.z * wc + d.c0.z * wd;
        r.c1.x = a.c1.x * wa + b.c1.x * wb + c.c1.x * wc + d.c1.x * wd;
        r.c1.y = a.c1.y * wa + b.c1.y * wb + c.c1.y * wc + d.c1.y * wd;
        r.c1.z = a.c1.z * wa + b.c1.z * wb + c.c1.z * wc + d.c1.z * wd;
        r.c2.x = a.c2.x * wa + b.c2.x * wb + c.c2.x * wc + d.c2.x * wd;
        r.c2.y = a.c2.y * wa + b.c2.y * wb + c.c2.y * wc + d.c2.y * wd;
        r.c2.z = a.c2.z * wa + b.c2.z * wb + c.c2.z * wc + d.c2.z * wd;
        r.c3.x = a.c3.x * wa + b.c3.x * wb + c.c3.x * wc + d.c3.x * wd;
        r.c3.y = a.c3.y * wa + b.c3.y * wb + c.c3.y * wc + d.c3.y * wd;
        r.c3.z = a.c3.z * wa + b.c3.z * wb + c.c3.z * wc + d.c3.z * wd;
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Scale(ref float3 c, float k) { c.x *= k; c.y *= k; c.z *= k; }

    /// <summary>Sum of squared component differences.</summary>
    public static float DiffSq(in float3x4 a, in float3x4 b)
    {
        float s = 0f, t;
        t = a.c0.x - b.c0.x; s += t * t; t = a.c0.y - b.c0.y; s += t * t; t = a.c0.z - b.c0.z; s += t * t;
        t = a.c1.x - b.c1.x; s += t * t; t = a.c1.y - b.c1.y; s += t * t; t = a.c1.z - b.c1.z; s += t * t;
        t = a.c2.x - b.c2.x; s += t * t; t = a.c2.y - b.c2.y; s += t * t; t = a.c2.z - b.c2.z; s += t * t;
        t = a.c3.x - b.c3.x; s += t * t; t = a.c3.y - b.c3.y; s += t * t; t = a.c3.z - b.c3.z; s += t * t;
        return s;
    }

    // ---- PackedBonesWeights (field decode, same as the game's properties) ----
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int I0(this in PackedBonesWeights w) => (int)(w.boneIndices.x & 0xFFFFu);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int I1(this in PackedBonesWeights w) => (int)(w.boneIndices.x >> 16);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int I2(this in PackedBonesWeights w) => (int)(w.boneIndices.y & 0xFFFFu);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int I3(this in PackedBonesWeights w) => (int)(w.boneIndices.y >> 16);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float W0(this in PackedBonesWeights w) => (w.packedWeights & 0xFFu) / 255f;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float W1(this in PackedBonesWeights w) => ((w.packedWeights >> 8) & 0xFFu) / 255f;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float W2(this in PackedBonesWeights w) => ((w.packedWeights >> 16) & 0xFFu) / 255f;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float W3(this in PackedBonesWeights w) => (w.packedWeights >> 24) / 255f;

    /// <summary>Blended skin matrix for one vertex (indices outside the bone count fall back to slot 0, as before).</summary>
    public static float3x4 Skin(float3x4[] bones, in PackedBonesWeights w, int boneCount)
    {
        int i0 = w.I0(); if (i0 >= boneCount) i0 = 0;
        int i1 = w.I1(); if (i1 >= boneCount) i1 = 0;
        int i2 = w.I2(); if (i2 >= boneCount) i2 = 0;
        int i3 = w.I3(); if (i3 >= boneCount) i3 = 0;
        return Blend(in bones[i0], w.W0(), in bones[i1], w.W1(), in bones[i2], w.W2(), in bones[i3], w.W3());
    }

    // ---- CompressedVertex (field decode/encode, same as CompressionUtils octahedron) ----
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 Pos(this in CompressedVertex v) => new Vector3(v.position.x, v.position.y, v.position.z);
    public static Vector3 Nrm(this in CompressedVertex v) => DecodeOct(v.normalAndTangent.x);
    public static Vector3 Tan(this in CompressedVertex v) => DecodeOct(v.normalAndTangent.y);

    public static Vector2 Uv(this in AdditionalVertexData a) =>
        new Vector2(KandraMeshBlob.HalfToFloat(a.uv & 0xFFFFu), KandraMeshBlob.HalfToFloat(a.uv >> 16));

    public static Vector3 DecodeOct(uint enc)
    {
        float x = KandraMeshBlob.HalfToFloat(enc & 0xFFFFu) * 2f - 1f;
        float y = KandraMeshBlob.HalfToFloat(enc >> 16) * 2f - 1f;
        float z = 1f - Mathf.Abs(x) - Mathf.Abs(y);
        float t = Mathf.Clamp01(-z);
        x += x >= 0f ? -t : t;
        y += y >= 0f ? -t : t;
        float len = Mathf.Sqrt(x * x + y * y + z * z);
        return len > 0f ? new Vector3(x / len, y / len, z / len) : new Vector3(x, y, z);
    }

    public static uint EncodeOct(Vector3 v)
    {
        float lsq = v.x * v.x + v.y * v.y + v.z * v.z;
        if (lsq > 1e-35f) { float il = 1f / Mathf.Sqrt(lsq); v.x *= il; v.y *= il; v.z *= il; }
        else v = Vector3.zero; // normalizesafe
        float l1 = Mathf.Abs(v.x) + Mathf.Abs(v.y) + Mathf.Abs(v.z);
        float x = v.x / l1, y = v.y / l1, z = v.z / l1;
        if (!(z >= 0f))
        {
            float ox = (1f - Mathf.Abs(y)) * (x >= 0f ? 1f : -1f);
            float oy = (1f - Mathf.Abs(x)) * (y >= 0f ? 1f : -1f);
            x = ox; y = oy;
        }
        return F32ToF16(x * 0.5f + 0.5f) | (F32ToF16(y * 0.5f + 0.5f) << 16);
    }

    /// <summary>Same as CompressedVertex(position, normal, tangent).</summary>
    public static CompressedVertex Pack(Vector3 p, Vector3 n, Vector3 t)
    {
        CompressedVertex cv = default;
        cv.position.x = p.x; cv.position.y = p.y; cv.position.z = p.z;
        cv.normalAndTangent.x = EncodeOct(n);
        cv.normalAndTangent.y = EncodeOct(t);
        return cv;
    }

    /// <summary>Unity.Mathematics math.f32tof16.</summary>
    public static uint F32ToF16(float x)
    {
        const int infinity32 = 255 << 23;
        const uint msk = 0x7FFFF000u;
        uint ux = *(uint*)&x;
        uint uux = ux & msk;
        float f = *(float*)&uux * 1.92592994e-34f;
        if (f > 260042752.0f) f = 260042752.0f;
        uint h = (*(uint*)&f + 0x1000u) >> 13;
        if ((int)uux >= infinity32) h = (int)uux > infinity32 ? 0x7e00u : 0x7c00u;
        return h | (ux & ~msk) >> 16;
    }
}
