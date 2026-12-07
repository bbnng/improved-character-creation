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
#if IL2CPP
using VertArray = Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Awaken.Kandra.Data.CompressedVertex>;
#else
using VertArray = Awaken.Kandra.Data.CompressedVertex[];
#endif

namespace RacemenuAvalon.Engines;

/// <summary>
/// Single shared writer for Kandra's MeshManager._originalVerticesBuffer (v1.16.0).
/// Every customized vertex upload (SculptEngine head/body + BodyMorphEngine body/clothing) goes through here and is
/// cached per KandraMesh. When Kandra (re-)registers a mesh (hero spawn after a load, inventory / character preview
/// HeroRenderer, LOD or gear swaps) it re-uploads the vanilla vertices from disk; the MeshManager.RegisterMesh
/// postfix immediately re-uploads our cached vertices in the SAME call, so customizations never pop in late.
/// Every entry is tagged with the character (<see cref="CharacterSession.Key"/>) whose engines uploaded it: replacing one
/// character's profile (preset / co-save / reset) drops only that character's entries (<see cref="ForgetOwner"/>), so editing
/// an NPC never invalidates the hero's (or another NPC's) cached vertices. Save load / New Game clear everything.
/// Only private per-renderer copies made by <see cref="MeshIsolation"/> are ever written: a KandraMesh asset is one GPU
/// vertex region shared by every renderer (NPCs included) that uses it, so writes to shared meshes are dropped.
/// </summary>
public static class KandraGpu
{
    private sealed class CachedVerts
    {
        public KandraMesh Mesh;
        public string Owner;
        public string MeshName;
        public int VertCount;
        public VertArray Data;
        public bool UploadedToGpu;
        public uint LastUploadedStart;
        public bool WasResidentLastTick;
    }

    private static VertArray _scratch; // pristine uploads (not cached)

    private static VertArray NewVerts(int count)
    {
#if IL2CPP
        return new VertArray(count);
#else
        return new CompressedVertex[count];
#endif
    }

    /// <summary>Copies the first <paramref name="count"/> packed vertices into Kandra's vertex buffer at <paramref name="start"/>.</summary>
    private static void SendToGpu(GraphicsBuffer buffer, VertArray data, int start, int count)
    {
#if IL2CPP
        buffer.SetData(new Il2CppSystem.Array(data.Pointer), 0, start, count); // IL2CPP array: uploaded straight from its native memory
#else
        var native = new NativeArray<CompressedVertex>(count, Allocator.Temp);
        try
        {
            NativeArray<CompressedVertex>.Copy(data, native, count);
            buffer.SetData(native, 0, start, count);
        }
        finally
        {
            native.Dispose();
        }
#endif
    }

    // Keyed by Unity InstanceID (int) instead of KandraMesh object reference so IL2CPP interop wrapper identity
    // never misses a lookup and per-frame Tick() does zero managed-to-native Equals calls.
    private static readonly Dictionary<int, CachedVerts> Cache = new Dictionary<int, CachedVerts>();
    private static readonly List<int> _staleIds = new List<int>(4);
    private static FieldInfo _origVertsBufferField;

    public static int CachedMeshCount => Cache.Count;

    public static bool IsCached(KandraMesh mesh)
    {
        if (mesh == null) return false;
        return Cache.ContainsKey(mesh.GetInstanceID());
    }

    /// <summary>Drops every cached entry (save load / New Game: no character of the previous world may survive).</summary>
    public static void ClearCache()
    {
        Cache.Clear();
    }

    /// <summary>Drops the cached vertices uploaded for one character (its profile was replaced or it was reset to vanilla).</summary>
    public static void ForgetOwner(string owner)
    {
        if (string.IsNullOrEmpty(owner) || Cache.Count == 0) return;
        var drop = new List<int>();
        foreach (var kv in Cache)
            if (string.Equals(kv.Value.Owner, owner, StringComparison.Ordinal))
                drop.Add(kv.Key);
        for (int i = 0; i < drop.Count; i++)
            Cache.Remove(drop[i]);
    }

    /// <summary>Number of cached meshes uploaded for <paramref name="owner"/>.</summary>
    public static int CountFor(string owner)
    {
        int n = 0;
        foreach (var kv in Cache)
            if (string.Equals(kv.Value.Owner, owner, StringComparison.Ordinal)) n++;
        return n;
    }

    public static void Forget(KandraMesh mesh)
    {
        if (mesh != null) Cache.Remove(mesh.GetInstanceID());
    }

    /// <summary>Drops the cached vertices of a mesh by instance id (works after the mesh was destroyed).</summary>
    public static void Forget(int meshInstanceId)
    {
        Cache.Remove(meshInstanceId);
    }

    private static readonly HashSet<int> _sharedWriteWarned = new HashSet<int>();

    private static GraphicsBuffer GetBuffer(KandraRendererManager mgr)
    {
#if IL2CPP
        return mgr.MeshManager._originalVerticesBuffer; // interop exposes the private field as a property
#else
        _origVertsBufferField ??= RuntimeCompat.Field(typeof(MeshManager), "_originalVerticesBuffer");
        return _origVertsBufferField?.GetValue(mgr.MeshManager) as GraphicsBuffer;
#endif
    }

    /// <summary>
    /// Uploads positions/normals/tangents for <paramref name="mesh"/> and remembers them so the next Kandra
    /// re-registration of the mesh shows them instantly. <paramref name="pristine"/> = data equals vanilla
    /// (the cache entry is dropped instead of stored).
    /// </summary>
    public static void Upload(KandraMesh mesh, Vector3[] positions, Vector3[] normals, Vector3[] tangents, int vertCount, bool pristine, string logTag)
    {
        if (mesh == null || positions == null || normals == null || tangents == null || vertCount <= 0) return;
        if (!MeshIsolation.IsPrivate(mesh))
        {
            // Shared with NPCs (engines only bind isolated renderers, so this is a stale binding): never write it.
            if (_sharedWriteWarned.Add(mesh.GetInstanceID()))
                Plugin.Log.LogInfo($"[{logTag}] Skipped GPU write to shared mesh '{mesh.Name}' (not isolated).");
            return;
        }
        string owner = CharacterScope.Current?.Key ?? CharacterSession.HeroKey;
        int id = mesh.GetInstanceID();
        CachedVerts entry = null;
        VertArray packed;
        if (!pristine)
        {
            if (!Cache.TryGetValue(id, out entry) || entry.Data == null || entry.Data.Length != vertCount)
            {
                entry = new CachedVerts
                {
                    Mesh = mesh,
                    Owner = owner,
                    MeshName = mesh.Name ?? mesh.name ?? "",
                    VertCount = vertCount,
                    Data = NewVerts(vertCount)
                };
                Cache[id] = entry;
            }
            else
            {
                entry.Mesh = mesh;
                entry.Owner = owner;
            }
            entry.UploadedToGpu = false;
            packed = entry.Data;
        }
        else
        {
            Cache.Remove(id);
            if (_scratch == null || _scratch.Length < vertCount) _scratch = NewVerts(vertCount);
            packed = _scratch;
        }
        // One span over the whole buffer: per-element access of an IL2CPP array costs several native calls
#if IL2CPP
        Span<CompressedVertex> dst = packed.AsSpan();
#else
        Span<CompressedVertex> dst = packed;
#endif
        for (int i = 0; i < vertCount; i++)
            dst[i] = Affine.Pack(positions[i], normals[i], tangents[i]);

        try
        {
            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.MeshManager == null) return;
            if (!mgr.MeshManager.TryGetMeshMemory(mesh, out var mem)) return;
            var buffer = GetBuffer(mgr);
            if (buffer == null) return;

            SendToGpu(buffer, packed, (int)mem.verticesMemory.start, vertCount);
            if (entry != null)
            {
                entry.UploadedToGpu = true;
                entry.WasResidentLastTick = true;
                entry.LastUploadedStart = mem.verticesMemory.start;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[{logTag}] GPU upload error: {ex.Message}");
        }
    }

    /// <summary>
    /// Per-frame GPU residency check (zero cost when Cache is empty; 1-3 TryGetMeshMemory calls when active).
    /// Guarantees cached customized meshes are pushed to Kandra's _originalVerticesBuffer the very frame they
    /// register or relocate — even when Upload() ran before Kandra registered the mesh or when IL2CPP inlines
    /// MeshManager.RegisterMesh so the Harmony postfix doesn't fire.
    /// </summary>
    public static void Tick()
    {
        if (Cache.Count == 0) return;

        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.MeshManager == null) return;
        GraphicsBuffer buffer = null;

        _staleIds.Clear();
        foreach (var kv in Cache)
        {
            var entry = kv.Value;
            if (entry.Mesh == null || entry.Data == null)
            {
                _staleIds.Add(kv.Key);
                continue;
            }

            if (!mgr.MeshManager.TryGetMeshMemory(entry.Mesh, out var mem))
            {
                entry.UploadedToGpu = false;
                entry.WasResidentLastTick = false;
                continue;
            }

            if (!entry.UploadedToGpu || !entry.WasResidentLastTick || mem.verticesMemory.start != entry.LastUploadedStart)
            {
                if (entry.VertCount != entry.Mesh.vertexCount)
                {
                    _staleIds.Add(kv.Key);
                    continue;
                }

                try
                {
                    buffer ??= GetBuffer(mgr);
                    if (buffer == null) return;
                    SendToGpu(buffer, entry.Data, (int)mem.verticesMemory.start, entry.VertCount);
                    entry.UploadedToGpu = true;
                    entry.WasResidentLastTick = true;
                    entry.LastUploadedStart = mem.verticesMemory.start;
                    Plugin.Log.LogInfo($"[KandraGpu] Synced '{entry.MeshName}' to GPU (start={mem.verticesMemory.start}, verts={entry.VertCount}).");
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[KandraGpu] Tick sync failed for '{entry.MeshName}': {ex.Message}");
                }
            }
        }

        for (int i = 0; i < _staleIds.Count; i++)
            Cache.Remove(_staleIds[i]);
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
        int id = mesh.GetInstanceID();
        if (!Cache.TryGetValue(id, out var entry) || entry.Data == null) return;
        if (entry.VertCount != mesh.vertexCount)
        {
            Cache.Remove(id);
            return;
        }

        try
        {
            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.MeshManager == null || !mgr.MeshManager.TryGetMeshMemory(mesh, out var mem)) return;
            var buffer = GetBuffer(mgr);
            if (buffer == null) return;
            SendToGpu(buffer, entry.Data, (int)mem.verticesMemory.start, entry.VertCount);
            entry.UploadedToGpu = true;
            entry.WasResidentLastTick = true;
            entry.LastUploadedStart = mem.verticesMemory.start;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[KandraGpu] Re-register upload failed for '{mesh.Name}': {ex.Message}");
        }
    }
}
