using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using HarmonyLib;
using RacemenuAvalon.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Single shared writer for Kandra's MeshManager._originalVerticesBuffer.
/// Every customized vertex upload (SculptEngine head/body + BodyMorphEngine body/clothing) goes through here and is
/// cached per KandraMesh. When Kandra (re-)registers a mesh (hero spawn after a load, inventory / character preview
/// HeroRenderer, LOD or gear swaps) it re-uploads the vanilla vertices from disk; the MeshManager.RegisterMesh
/// postfix immediately re-uploads our cached vertices in the SAME call, so customizations never pop in late.
/// The cache is bound to the RaceMenuState instance it was built from and is dropped as soon as the active state
/// object is replaced (game load / new game), so a stale character can never leak onto another save.
/// </summary>
public static class KandraGpu
{
    private sealed class CachedVerts
    {
        public int VertCount;
        public CompressedVertex[] Data;
    }

    private static readonly Dictionary<KandraMesh, CachedVerts> Cache = new Dictionary<KandraMesh, CachedVerts>();
    private static RaceMenuState _cacheOwner;
    private static FieldInfo _origVertsBufferField;

    public static int CachedMeshCount => Cache.Count;

    public static bool IsCached(KandraMesh mesh)
    {
        if (mesh == null) return false;
        ValidateOwner();
        return Cache.ContainsKey(mesh);
    }

    private static void ValidateOwner()
    {
        var cur = Plugin.ActiveState;
        if (!ReferenceEquals(_cacheOwner, cur))
        {
            Cache.Clear();
            _cacheOwner = cur;
        }
    }

    public static void ClearCache()
    {
        Cache.Clear();
        _cacheOwner = Plugin.ActiveState;
    }

    public static void Forget(KandraMesh mesh)
    {
        if (mesh != null) Cache.Remove(mesh);
    }

    private static GraphicsBuffer GetBuffer(KandraRendererManager mgr)
    {
        _origVertsBufferField ??= AccessTools.Field(typeof(MeshManager), "_originalVerticesBuffer");
        return _origVertsBufferField?.GetValue(mgr.MeshManager) as GraphicsBuffer;
    }

    /// <summary>
    /// Uploads positions/normals/tangents for <paramref name="mesh"/> and remembers them so the next Kandra
    /// re-registration of the mesh shows them instantly. <paramref name="pristine"/> = data equals vanilla
    /// (the cache entry is dropped instead of stored).
    /// </summary>
    public static void Upload(KandraMesh mesh, Vector3[] positions, Vector3[] normals, Vector3[] tangents, int vertCount, bool pristine, string logTag)
    {
        if (mesh == null || positions == null || normals == null || tangents == null || vertCount <= 0) return;
        ValidateOwner();

        CompressedVertex[] packed = null;
        if (!pristine)
        {
            if (!Cache.TryGetValue(mesh, out var entry) || entry.Data == null || entry.Data.Length != vertCount)
            {
                entry = new CachedVerts { VertCount = vertCount, Data = new CompressedVertex[vertCount] };
                Cache[mesh] = entry;
            }
            packed = entry.Data;
            for (int i = 0; i < vertCount; i++)
            {
                Vector3 p = positions[i];
                Vector3 n = normals[i];
                Vector3 t = tangents[i];
                packed[i] = new CompressedVertex(new float3(p.x, p.y, p.z), new float3(n.x, n.y, n.z), new float3(t.x, t.y, t.z));
            }
        }
        else
        {
            Cache.Remove(mesh);
        }

        try
        {
            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.MeshManager == null) return;
            if (!mgr.MeshManager.TryGetMeshMemory(mesh, out var mem)) return;
            var buffer = GetBuffer(mgr);
            if (buffer == null) return;

            var native = new NativeArray<CompressedVertex>(vertCount, Allocator.Temp);
            try
            {
                if (packed != null)
                {
                    NativeArray<CompressedVertex>.Copy(packed, native, vertCount);
                }
                else
                {
                    for (int i = 0; i < vertCount; i++)
                    {
                        Vector3 p = positions[i];
                        Vector3 n = normals[i];
                        Vector3 t = tangents[i];
                        native[i] = new CompressedVertex(new float3(p.x, p.y, p.z), new float3(n.x, n.y, n.z), new float3(t.x, t.y, t.z));
                    }
                }
                buffer.SetData(native, 0, (int)mem.verticesMemory.start, vertCount);
            }
            finally
            {
                native.Dispose();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[{logTag}] GPU upload error: {ex.Message}");
        }
    }

    /// <summary>Harmony prefix state: was the mesh already resident before this RegisterMesh call?</summary>
    internal static bool IsResident(KandraMesh mesh)
    {
        try
        {
            var mgr = KandraRendererManager.Instance;
            return mesh != null && mgr != null && mgr.MeshManager != null && mgr.MeshManager.TryGetMeshMemory(mesh, out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Called right after Kandra uploaded vanilla vertices for a freshly registered mesh.</summary>
    internal static void OnMeshRegistered(KandraMesh mesh, bool wasResident)
    {
        if (wasResident || mesh == null || Cache.Count == 0) return;
        ValidateOwner();
        if (!Cache.TryGetValue(mesh, out var entry) || entry.Data == null) return;
        if (entry.VertCount != mesh.vertexCount)
        {
            Cache.Remove(mesh);
            return;
        }

        try
        {
            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.MeshManager == null || !mgr.MeshManager.TryGetMeshMemory(mesh, out var mem)) return;
            var buffer = GetBuffer(mgr);
            if (buffer == null) return;
            var native = new NativeArray<CompressedVertex>(entry.VertCount, Allocator.Temp);
            try
            {
                NativeArray<CompressedVertex>.Copy(entry.Data, native, entry.VertCount);
                buffer.SetData(native, 0, (int)mem.verticesMemory.start, entry.VertCount);
            }
            finally
            {
                native.Dispose();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[KandraGpu] Re-register upload failed for '{mesh.Name}': {ex.Message}");
        }
    }
}
