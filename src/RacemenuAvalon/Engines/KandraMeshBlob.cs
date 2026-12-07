using System;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// A Kandra mesh's serialized data copied into plain managed arrays, read straight from the streamed byte block in the
/// exact layout of KandraMesh.ReadSerializedData / ReadBlendshapesData:
///   vertices[V] | additionalData[V] | boneWeights[V] | bindposes[B] | blendshape datums[S][V]
/// Works identically on Mono and IL2CPP (on IL2CPP the game's UnsafeArray / Blendshape containers can't be indexed through
/// the interop: elements of non-blittable generic structs come back as invalid wrappers), and it is much faster than
/// per-element container access because every array is one block copy.
/// </summary>
public sealed unsafe class KandraMeshBlob
{
    public int VertexCount;
    public int BindposeCount;
    public CompressedVertex[] Vertices;
    public AdditionalVertexData[] Additional;
    public PackedBonesWeights[] BoneWeights;
    public float3x4[] BindPoses;
    public ushort[] Indices;
    /// <summary>[blendshape][vertex]; null unless requested.</summary>
    public PackedBlendshapeDatum[][] Blendshapes;

    /// <summary>Returns null when the mesh data isn't streamed in / readable.</summary>
    public static KandraMeshBlob Load(KandraMesh mesh, bool withBlendshapes = false)
    {
        if (mesh == null) return null;
        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.StreamingManager == null) return null;

        // Read disk data via the original shared asset (same .mdkandra/.ixkandra file as any MeshIsolation clone)
        // so we never collide with a freshly queued clone's in-flight StreamingManager async read.
        var diskMesh = MeshIsolation.GetSource(mesh);
        var raw = mgr.StreamingManager.LoadMeshData(diskMesh);
        byte* p = raw.Ptr;
        if (p == null) return null;
        var rawIdx = mgr.StreamingManager.LoadIndicesData(diskMesh);
        ushort* ip = rawIdx.Ptr;
        int idxLen = (int)rawIdx.Length;

        int vc = mesh.vertexCount;
        int bc = mesh.bindposesCount;
        int sc = withBlendshapes && mesh.blendshapesNames != null ? mesh.blendshapesNames.Length : 0;
        if (vc < 0 || bc < 0 || sc < 0) return null;

        long expectedBytes = (long)vc * (sizeof(CompressedVertex) + sizeof(AdditionalVertexData) + sizeof(PackedBonesWeights))
                           + (long)bc * sizeof(float3x4)
                           + (long)sc * vc * sizeof(PackedBlendshapeDatum);
        if ((long)raw.Length < expectedBytes)
        {
            Plugin.Log.LogWarning($"[KandraMeshBlob] Truncated mesh data for '{mesh.Name}': got {raw.Length} bytes, expected >= {expectedBytes}.");
            return null;
        }
        if (ip != null && idxLen < 0)
            return null;

        var blob = new KandraMeshBlob { VertexCount = vc, BindposeCount = bc };

        blob.Vertices = Copy<CompressedVertex>(p, vc);
        p += vc * sizeof(CompressedVertex);
        blob.Additional = Copy<AdditionalVertexData>(p, vc);
        p += vc * sizeof(AdditionalVertexData);
        blob.BoneWeights = Copy<PackedBonesWeights>(p, vc);
        p += vc * sizeof(PackedBonesWeights);
        blob.BindPoses = Copy<float3x4>(p, bc);
        p += bc * sizeof(float3x4);

        if (withBlendshapes)
        {
            blob.Blendshapes = new PackedBlendshapeDatum[sc][];
            for (int s = 0; s < sc; s++)
            {
                blob.Blendshapes[s] = Copy<PackedBlendshapeDatum>(p, vc);
                p += vc * sizeof(PackedBlendshapeDatum);
            }
        }

        blob.Indices = ip != null && idxLen > 0 ? Copy<ushort>((byte*)ip, idxLen) : Array.Empty<ushort>();
        return blob;
    }

    /// <summary>Blendshape position delta (three IEEE half floats packed into a uint2), same result as math.f16tof32.</summary>
    public static Vector3 DecodeDelta(PackedBlendshapeDatum d)
    {
        uint2 pp = d.packedPositionDelta;
        return new Vector3(HalfToFloat(pp.x & 0xFFFFu), HalfToFloat(pp.x >> 16), HalfToFloat(pp.y & 0xFFFFu));
    }

    public static float HalfToFloat(uint h)
    {
        uint sign = (h & 0x8000u) << 16;
        uint exp = (h >> 10) & 0x1Fu;
        uint mant = h & 0x3FFu;
        uint bits;
        if (exp == 0)
        {
            if (mant == 0) bits = sign; // +-0
            else
            {
                // subnormal half -> normal float
                int e = -1;
                do { e++; mant <<= 1; } while ((mant & 0x400u) == 0);
                bits = sign | (uint)(112 - e) << 23 | ((mant & 0x3FFu) << 13);
            }
        }
        else if (exp == 31) bits = sign | 0x7F800000u | (mant << 13); // inf / nan
        else bits = sign | ((exp + 112) << 23) | (mant << 13);
        return *(float*)&bits;
    }

    private static T[] Copy<T>(byte* src, int count) where T : unmanaged
    {
        if (count <= 0) return Array.Empty<T>();
        return new ReadOnlySpan<T>(src, count).ToArray();
    }

    /// <summary>
    /// Raw pointer and length for a renderer's live blendshape weights.
    /// On IL2CPP, <c>UnsafeArray&lt;float&gt;.this[uint]</c> returns <c>ref float</c> via <c>il2cpp_runtime_invoke</c>
    /// without unboxing the returned <c>Il2CppObject*</c>, reading the object header as garbage floats and shifting CPU-skinned
    /// vertices off the rendered mesh. Reading the backing <c>_array</c>/<c>_length</c> fields directly avoids both the bug
    /// and per-element interop overhead.
    /// </summary>
    public static bool TryGetBlendshapeWeights(KandraRenderer renderer, out float* ptr, out int length)
    {
        ptr = null;
        length = 0;
        if (renderer == null) return false;
        var weights = renderer.rendererData.blendshapeWeights;
#if IL2CPP
        if (weights == null) return false;
        ptr = weights._array;
        length = (int)weights._length;
        return ptr != null && length > 0;
#else
        if (!weights.IsCreated) return false;
        ptr = weights.Ptr;
        length = (int)weights.Length;
        return ptr != null && length > 0;
#endif
    }
}
