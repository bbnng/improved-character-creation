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
        public bool SharedSnapshot; // true while Data is also referenced by SourceSnapshots (copy-on-write on next Upload)
        public bool UploadedToGpu;
        public uint LastUploadedStart;
        public bool WasResidentLastTick;
    }

    private struct SourceKey : IEquatable<SourceKey>
    {
        public string Owner;
        public int SourceMeshId;

        public bool Equals(SourceKey other) =>
            SourceMeshId == other.SourceMeshId && string.Equals(Owner, other.Owner, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is SourceKey other && Equals(other);

        public override int GetHashCode() => unchecked(((Owner?.GetHashCode() ?? 0) * 397) ^ SourceMeshId);
    }

    private sealed class SourceSnapshot
    {
        public int GpuStateSig;
        public int VertCount;
        public VertArray Data; // null when IsPristine == true
        public bool IsPristine;
        public string MeshName;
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
    // Final composed vertex buffers keyed by (owner, original shared KandraMesh InstanceID) and tagged with gpuStateSig.
    // Lets Inventory / Character Sheet previews and 1st <-> 3rd person reloads reuse the already-packed GPU vertices in
    // <0.5 ms with zero disk reads, zero K-NN hair anchoring, and without clobbering the Hero's bound engine caches.
    private static readonly Dictionary<SourceKey, SourceSnapshot> SourceSnapshots = new Dictionary<SourceKey, SourceSnapshot>();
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
        SourceSnapshots.Clear();
    }

    /// <summary>Drops the cached vertices uploaded for one character (its profile was replaced or it was reset to vanilla).</summary>
    public static void ForgetOwner(string owner)
    {
        if (string.IsNullOrEmpty(owner)) return;
        if (Cache.Count > 0)
        {
            var drop = new List<int>();
            foreach (var kv in Cache)
                if (string.Equals(kv.Value.Owner, owner, StringComparison.Ordinal))
                    drop.Add(kv.Key);
            for (int i = 0; i < drop.Count; i++)
                Cache.Remove(drop[i]);
        }
        if (SourceSnapshots.Count > 0)
        {
            var dropSnap = new List<SourceKey>();
            foreach (var kv in SourceSnapshots)
                if (string.Equals(kv.Key.Owner, owner, StringComparison.Ordinal))
                    dropSnap.Add(kv.Key);
            for (int i = 0; i < dropSnap.Count; i++)
                SourceSnapshots.Remove(dropSnap[i]);
        }
    }

    /// <summary>
    /// Records the FINAL composed vertex buffer (or pristine state) for every isolated renderer in <paramref name="renderers"/>
    /// after Sculpt, BodyMorphs, and FaceMorphs have all finished running for <paramref name="gpuStateSig"/>.
    /// </summary>
    public static void CommitSourceSnapshots(string owner, int gpuStateSig, IList<KandraRenderer> renderers)
    {
        if (string.IsNullOrEmpty(owner) || gpuStateSig == 0 || renderers == null || renderers.Count == 0) return;
        for (int i = 0; i < renderers.Count; i++)
        {
            var r = renderers[i];
            if (r == null) continue;
            var clone = r.rendererData.mesh;
            if (clone == null || !MeshIsolation.IsPrivate(clone)) continue;
            var src = MeshIsolation.GetSource(clone);
            if (src == null) continue;

            int cloneId = clone.GetInstanceID();
            var sk = new SourceKey { Owner = owner, SourceMeshId = src.GetInstanceID() };
            if (Cache.TryGetValue(cloneId, out var cached) && cached.Data != null && cached.VertCount == clone.vertexCount)
            {
                cached.SharedSnapshot = true;
                SourceSnapshots[sk] = new SourceSnapshot
                {
                    GpuStateSig = gpuStateSig,
                    VertCount = cached.VertCount,
                    Data = cached.Data,
                    IsPristine = false,
                    MeshName = cached.MeshName
                };
            }
            else
            {
                SourceSnapshots[sk] = new SourceSnapshot
                {
                    GpuStateSig = gpuStateSig,
                    VertCount = clone.vertexCount,
                    Data = null,
                    IsPristine = true,
                    MeshName = clone.Name ?? clone.name ?? ""
                };
            }
        }
    }

    /// <summary>
    /// Fast path for Inventory previews and 1st &lt;-&gt; 3rd person body reloads: if EVERY isolated renderer in
    /// <paramref name="renderers"/> has an up-to-date composed snapshot for (<paramref name="owner"/>,
    /// <paramref name="gpuStateSig"/>), uploads them straight to Kandra's GPU buffer and returns true so Sculpt /
    /// BodyMorph / FaceMorph can be skipped completely.
    /// </summary>
    public static bool TryApplyFromSourceCache(string owner, int gpuStateSig, IList<KandraRenderer> renderers, out int uploadedCount)
    {
        uploadedCount = 0;
        if (string.IsNullOrEmpty(owner) || gpuStateSig == 0 || renderers == null || renderers.Count == 0)
            return false;

        // Pass 1: verify EVERY isolated renderer has a valid snapshot for this exact gpuStateSig before touching Cache/GPU.
        int eligible = 0;
        for (int i = 0; i < renderers.Count; i++)
        {
            var r = renderers[i];
            if (r == null) continue;
            var clone = r.rendererData.mesh;
            if (clone == null || MeshIsolation.IsRefused(r)) continue;
            if (!MeshIsolation.IsPrivate(clone)) return false;
            var src = MeshIsolation.GetSource(clone);
            if (src == null) return false;
            var sk = new SourceKey { Owner = owner, SourceMeshId = src.GetInstanceID() };
            if (!SourceSnapshots.TryGetValue(sk, out var snap) || snap.GpuStateSig != gpuStateSig || snap.VertCount != clone.vertexCount)
                return false;
            eligible++;
        }
        if (eligible == 0) return false;

        // Pass 2: every needed mesh hit the snapshot cache -> register in Cache and upload resident ones straight to GPU.
        var mgr = KandraRendererManager.Instance;
        GraphicsBuffer buffer = null;
        for (int i = 0; i < renderers.Count; i++)
        {
            var r = renderers[i];
            if (r == null) continue;
            var clone = r.rendererData.mesh;
            if (clone == null || !MeshIsolation.IsPrivate(clone) || MeshIsolation.IsRefused(r)) continue;
            var src = MeshIsolation.GetSource(clone);
            if (src == null) continue;

            var sk = new SourceKey { Owner = owner, SourceMeshId = src.GetInstanceID() };
            var snap = SourceSnapshots[sk];
            int cloneId = clone.GetInstanceID();

            if (snap.IsPristine || snap.Data == null)
            {
                Cache.Remove(cloneId);
                continue;
            }

            if (Cache.TryGetValue(cloneId, out var existing) && ReferenceEquals(existing.Data, snap.Data) &&
                existing.UploadedToGpu && existing.WasResidentLastTick)
            {
                continue;
            }

            var entry = new CachedVerts
            {
                Mesh = clone,
                Owner = owner,
                MeshName = snap.MeshName,
                VertCount = snap.VertCount,
                Data = snap.Data,
                SharedSnapshot = true,
                UploadedToGpu = false
            };
            Cache[cloneId] = entry;

            try
            {
                if (mgr != null && mgr.MeshManager != null && mgr.MeshManager.TryGetMeshMemory(clone, out var mem))
                {
                    buffer ??= GetBuffer(mgr);
                    if (buffer != null)
                    {
                        SendToGpu(buffer, entry.Data, (int)mem.verticesMemory.start, entry.VertCount);
                        entry.UploadedToGpu = true;
                        entry.WasResidentLastTick = true;
                        entry.LastUploadedStart = mem.verticesMemory.start;
                    }
                }
                uploadedCount++;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[KandraGpu] Source-cache upload failed for '{entry.MeshName}': {ex.Message}");
            }
        }
        return true;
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
            if (!Cache.TryGetValue(id, out entry) || entry.Data == null || entry.Data.Length != vertCount || entry.SharedSnapshot)
            {
                entry = new CachedVerts
                {
                    Mesh = mesh,
                    Owner = owner,
                    MeshName = mesh.Name ?? mesh.name ?? "",
                    VertCount = vertCount,
                    Data = NewVerts(vertCount),
                    SharedSnapshot = false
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
