using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Managers;
using Awaken.Utility.LowLevel;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Gives a customized character's KandraRenderers their own private copy of their KandraMesh, so GPU vertex edits
/// (SculptEngine, BodyMorphEngine, FaceMorphEngine via <see cref="KandraGpu"/>) can never show up on NPCs.
///
/// Why: Kandra keys its vertex / bind-pose / blend-shape / index memory by <c>KandraMesh.GetHashCode()</c> (the Unity
/// instance id), so every renderer that references the same mesh asset draws from ONE shared GPU vertex region. The
/// Character Creator / Inventory previews use the same body asset as male NPCs, and equipped gear / hair are shared with
/// NPCs too. A clone made with <c>Object.Instantiate</c> gets its own instance id (own GPU region) while
/// <c>StreamingManager</c> still finds the same disk data, because it locates it by <c>mesh.Name</c> (+ modDirectory).
///
/// Swapping <c>rendererData.mesh</c> is only safe while Kandra holds nothing for the renderer:
/// - not registered (never enabled / disabled and finalized): swap at once;
/// - registration queued (waiting for its disk reads): Unregister (synchronous, cancels the reads), swap, Register again;
/// - fully registered: Unregister, which Kandra finalizes at the next EarlyUpdate (the renderer is hidden for a frame or
///   two), then swap and Register again. Until then the renderer reports <see cref="State.Pending"/> and engines must not
///   bind it; <see cref="IsolationCompleted"/> fires when it is done so the caller can re-apply.
/// Everything else on the renderer (blend-shape weights, instanced materials, merged rig bones, cull state, markers) is
/// untouched: the clone has the same vertex layout and blend-shape list, and Kandra re-reads it all on registration.
///
/// Lifetime: a clone lives as long as its renderer shows it. Once the renderer is destroyed (preview closed, gear
/// unequipped, body reloaded) and Kandra no longer has the clone resident, it is destroyed and dropped from every cache.
/// Per-renderer by design, so any character (the hero, previews, NPCs in the NPC Editor) can use it.
///
/// NPCs (<see cref="EnsureIsolated(TargetContext)"/>): only the renderer groups that will really receive GPU vertex writes
/// are copied, with a much larger pool reserve (<see cref="NpcReserveFraction"/>), and <see cref="Release"/> swaps a renderer
/// back to the shared asset when an NPC is reset or no longer needs that copy.
/// </summary>
public static class MeshIsolation
{
    public enum State
    {
        /// <summary>Nothing to isolate (no renderer / no mesh / renderer being destroyed).</summary>
        None,
        /// <summary>Waiting for Kandra to release the renderer; do not bind or write it yet.</summary>
        Pending,
        /// <summary>The renderer shows its own private clone; safe to write.</summary>
        Isolated,
        /// <summary>Isolation was refused (e.g. Kandra memory nearly full); the renderer keeps the shared mesh and is never written.</summary>
        Refused
    }

    private sealed class Entry
    {
        public KandraRenderer Renderer;
        public int RendererId;
        public KandraMesh Template;   // the mesh the renderer showed when isolation started (asset, or another renderer's clone)
        public int TemplateId;
        public KandraMesh Source;     // original shared asset
        public string MeshName;
        public KandraMesh Clone;
        public int CloneId;
        public bool Pending;
        public bool Reverting;     // swapping the renderer BACK to its shared Source mesh (Release)
        public bool DisabledByUs;
        public bool Refused;
        public bool CapacityRefused;  // refused only because a Kandra pool was too full: may be retried later
        public float RefusedTime;
        public int RefusedEpoch;      // ReleaseEpoch at refusal time
        public int PendingSinceFrame;
        public bool LoggedSlow;
    }

    private sealed class Orphan
    {
        public KandraMesh Clone;
        public int CloneId;
        public string MeshName;
        public int SinceFrame;
        public bool LoggedStuck;
    }

    private static readonly Dictionary<int, Entry> ByRenderer = new Dictionary<int, Entry>();
    private static readonly Dictionary<int, KandraMesh> SourceByClone = new Dictionary<int, KandraMesh>(); // every live clone (owned or orphaned)
    private static readonly List<Entry> PendingList = new List<Entry>();
    private static readonly List<Orphan> Orphans = new List<Orphan>();
    private static readonly List<int> _scratchIds = new List<int>(8);
    private static readonly HashSet<string> _refusedLogged = new HashSet<string>(StringComparer.Ordinal);
    private static int _nextSweepFrame;
#if !IL2CPP
    private static FieldInfo _fCachedName;
#endif

    private const int SweepIntervalFrames = 30;
    private const float ReserveFraction = 0.10f; // always leave this much of each Kandra pool to the rest of the world
    // NPC copies (NPC Editor) are a luxury: they must never compete with the hero or starve the world, so they keep a larger
    // free margin than the hero. The tiny bind-pose pool (2500 entries) keeps 30%; the big vertex / index / blend-shape
    // pools keep 15%. (30% everywhere refused a single in-world female head - 38 shapes x 8447 verts = 320,986 deltas - with
    // 880k of 2.75M blend-shape deltas still free, and would still refuse it after the studio's own copies were released.)
    public const float NpcReserveFraction = 0.15f;
    public const float NpcBindPoseReserveFraction = 0.30f;
    // A capacity refusal is re-checked once a private copy was released (ReleaseEpoch changed) or after this many seconds
    private const float RefusalRetrySeconds = 10f;
    private static int _releaseEpoch;
    private static bool _sweepRequested;

    /// <summary>Fired when a deferred isolation finishes (never for one that completed inside the Ensure call).</summary>
    public static event Action<KandraRenderer> IsolationCompleted;

    public static int LiveCloneCount => SourceByClone.Count;
    public static int PendingCount => PendingList.Count;

    /// <summary>Incremented every time a private copy is destroyed (its Kandra memory is free again): refused isolations may now fit.</summary>
    public static int ReleaseEpoch => _releaseEpoch;

    /// <summary>
    /// Private copies whose renderer is gone or shows another mesh but that are not destroyed yet (their Kandra memory is
    /// still in use), e.g. right after a Character Creator / NPC studio closed.
    /// </summary>
    public static int PendingReleaseCount
    {
        get
        {
            int n = Orphans.Count;
            foreach (var kv in ByRenderer)
            {
                var e = kv.Value;
                if (e.Pending || e.CloneId == 0) continue;
                var r = e.Renderer;
                if (r == null || r.Destroyed) n++;
            }
            return n;
        }
    }

    /// <summary>Makes the next <see cref="Tick"/> sweep at once (pick up copies of renderers that were just destroyed).</summary>
    public static void RequestSweep() => _sweepRequested = true;

    /// <summary>True for a mesh created by this class (never shared with NPCs).</summary>
    public static bool IsPrivate(KandraMesh mesh)
    {
        return mesh != null && SourceByClone.ContainsKey(mesh.GetInstanceID());
    }

    /// <summary>
    /// True when isolation of the renderer's current mesh was refused: it stays shared and is never written, so callers
    /// must not keep waiting for its GPU cache (watchers would re-apply forever).
    /// </summary>
    public static bool IsRefused(KandraRenderer renderer)
    {
        if (renderer == null || ByRenderer.Count == 0) return false;
        if (!ByRenderer.TryGetValue(renderer.GetInstanceID(), out var e) || !e.Refused) return false;
        var mesh = renderer.rendererData.mesh;
        return mesh != null && mesh.GetInstanceID() == e.TemplateId;
    }

    /// <summary>The original shared asset of a private clone, or <paramref name="mesh"/> itself.</summary>
    public static KandraMesh GetSource(KandraMesh mesh)
    {
        if (mesh == null) return null;
        return SourceByClone.TryGetValue(mesh.GetInstanceID(), out var src) && src != null ? src : mesh;
    }

    /// <summary>
    /// Isolates every renderer of a character. Returns true when none of them is still <see cref="State.Pending"/>
    /// (each is isolated, refused or has nothing to isolate), i.e. engines may bind them now.
    /// </summary>
    public static bool EnsureIsolated(IList<KandraRenderer> renderers)
    {
        if (renderers == null) return true;
        bool ready = true;
        for (int i = 0; i < renderers.Count; i++)
        {
            if (EnsureIsolated(renderers[i]) == State.Pending)
                ready = false; // keep going: every renderer of the character starts in the same frame
        }
        return ready;
    }

    /// <summary>
    /// Isolates only the renderers of <paramref name="ctx"/> that need private copies according to
    /// <see cref="TargetContext.Isolation"/> (all renderers inside Character Creator; only needed Face / Body groups on
    /// in-world Hero, Inventory previews, and NPCs). Returns true when none of them is still <see cref="State.Pending"/>.
    /// </summary>
    public static bool EnsureIsolated(TargetContext ctx)
    {
        if (ctx == null) return true;
        var list = ctx.GetRenderersToIsolate();
        if (list.Count == 0) return true;
        if (!ctx.IsNpc) return EnsureIsolated(list);
        bool ready = true;
        // The head first: when it cannot get a copy, its companions (body skin carrying the back of the skull, hair, brows,
        // lashes...) must not get one for face edits either - writing only them would tear the head / neck seam.
        var head = ctx.FindHeadRenderer();
        bool headRefused = false;
        bool headListed = false;
        if (head != null)
            for (int i = 0; i < list.Count && !headListed; i++)
                headListed = RuntimeCompat.Same(list[i], head);
        if (headListed)
        {
            var hs = EnsureIsolated(head, NpcReserveFraction);
            if (hs == State.Pending) ready = false;
            headRefused = hs == State.Refused;
        }
        bool bodyNeeded = (ctx.Isolation & IsolationNeeds.Body) != 0;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (r == null || RuntimeCompat.Same(r, head)) continue;
            if (headRefused && !bodyNeeded)
            {
                if (IsIsolated(r)) Release(r);
                continue;
            }
            if (EnsureIsolated(r, NpcReserveFraction) == State.Pending)
                ready = false;
        }
        return ready;
    }

    /// <summary>True when the renderer currently shows a private copy made by this class.</summary>
    public static bool IsIsolated(KandraRenderer renderer)
    {
        if (renderer == null) return false;
        var mesh = renderer.rendererData.mesh;
        return mesh != null && SourceByClone.ContainsKey(mesh.GetInstanceID());
    }

    /// <summary>
    /// Gives a renderer its original shared mesh back (NPC reset / an NPC no longer needs a copy for that renderer).
    /// Returns true when the renderer shows the shared mesh (now or already); false while Kandra still has to release it
    /// (the swap then finishes in <see cref="Tick"/>). The private copy becomes an orphan and is destroyed once unused.
    /// </summary>
    public static bool Release(KandraRenderer renderer)
    {
        if (renderer == null) return true;
        try
        {
            int rid = renderer.GetInstanceID();
            if (!ByRenderer.TryGetValue(rid, out var e))
                return !IsIsolated(renderer);
            if (e.Pending)
            {
                if (!e.Reverting)
                {
                    // An isolation is still in flight: let it finish first, the next call reverts it
                    Advance(e);
                    if (e.Pending) return false;
                    if (!ByRenderer.TryGetValue(rid, out e)) return !IsIsolated(renderer);
                }
                else
                {
                    Advance(e);
                    return !e.Pending;
                }
            }
            if (e.CloneId == 0 || renderer.Destroyed)
            {
                ByRenderer.Remove(rid);
                return true;
            }
            var cur = renderer.rendererData.mesh;
            if (cur == null || cur.GetInstanceID() != e.CloneId)
            {
                Retire(e); // shows something else already
                return true;
            }
            if (e.Source == null)
                return false; // the shared asset is gone (should not happen): keep the copy

            var mgr = KandraRendererManager.Instance;
            if (mgr == null) return false;
            uint id = renderer.RenderingId;
            if (KandraRendererManager.IsInvalidId(id))
            {
                SwapBack(e);
                return true;
            }
            if (KandraRendererManager.IsWaitingId(id))
            {
                SwapBackWhileQueued(e, mgr);
                return true;
            }
            e.Reverting = true;
            e.Pending = true;
            e.PendingSinceFrame = Time.frameCount;
            PendingList.Add(e);
            BeginDeferredUnregister(e);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[MeshIsolation] Release failed: {ex.Message}");
            return false;
        }
    }

    private static void SwapBack(Entry e)
    {
        var r = e.Renderer;
        if (r.rendererData.originalMesh.IsValid)
            r.ReleaseOriginalMesh();
        SetRendererMesh(r, e.Source);
        Retire(e);
        Plugin.Log.LogInfo($"[MeshIsolation] '{e.MeshName}' on '{r.name}' is back on the shared mesh ({LiveCloneCount} live copies).");
    }

    private static void SwapBackWhileQueued(Entry e, KandraRendererManager mgr)
    {
        var r = e.Renderer;
        if (r.isActiveAndEnabled)
        {
            r.enabled = false;
            SwapBack(e);
            if (r != null && !r.Destroyed)
                r.enabled = true;
            return;
        }
        var rig = r.rendererData.rig;
        if (rig != null) rig.UnregisterActiveRenderer(r);
        mgr.Unregister(r);
        SwapBack(e);
    }

    /// <summary>Starts (or advances) isolation of one renderer and returns where it stands.</summary>
    public static State EnsureIsolated(KandraRenderer renderer) => EnsureIsolated(renderer, ReserveFraction);

    /// <summary>Starts (or advances) isolation of one renderer, refusing when a Kandra pool would drop below <paramref name="reserveFraction"/> free.</summary>
    public static State EnsureIsolated(KandraRenderer renderer, float reserveFraction)
    {
        if (renderer == null) return State.None;
        try
        {
            var mesh = renderer.rendererData.mesh;
            if (mesh == null) return State.None;
            int rid = renderer.GetInstanceID();
            int mid = mesh.GetInstanceID();

            if (ByRenderer.TryGetValue(rid, out var e) && e.Pending)
            {
                // Never abandon an in-flight unregistration (isolation OR release): finish it (re-registering the renderer) first
                Advance(e);
                if (e.Pending) return State.Pending;
                mesh = renderer.rendererData.mesh;
                if (mesh == null) return State.None;
                mid = mesh.GetInstanceID();
                ByRenderer.TryGetValue(rid, out e); // Advance drops the entry when it could not finish the swap
            }

            if (e != null)
            {
                if (e.CloneId != 0 && mid == e.CloneId) return State.Isolated;
                if (e.Refused && mid == e.TemplateId)
                {
                    // A pool that was too full may have room now (another copy was released, NPCs streamed out)
                    float now = Time.unscaledTime;
                    bool retry = e.CapacityRefused &&
                                 (e.RefusedEpoch != _releaseEpoch || now - e.RefusedTime >= RefusalRetrySeconds);
                    if (!retry) return State.Refused;
                    var mgrR = KandraRendererManager.Instance;
                    if (mgrR == null || mgrR.MeshManager == null || mgrR.BlendshapesManager == null || mgrR.MeshBroker == null ||
                        !HasCapacity(mgrR, mesh, reserveFraction, out _))
                    {
                        e.RefusedEpoch = _releaseEpoch;
                        e.RefusedTime = now;
                        return State.Refused;
                    }
                    Plugin.Log.LogInfo($"[MeshIsolation] Kandra memory freed up: retrying a private copy of '{e.MeshName}' on '{renderer.name}'.");
                    _refusedLogged.Remove(e.MeshName);
                }
                // The renderer shows another mesh than the one we isolated (new gear in the same slot): start over
                Retire(e);
            }

            if (renderer.Destroyed) return State.None;

            e = new Entry
            {
                Renderer = renderer,
                RendererId = rid,
                Template = mesh,
                TemplateId = mid,
                Source = SourceByClone.TryGetValue(mid, out var src) && src != null ? src : mesh,
                MeshName = mesh.Name ?? mesh.name ?? ""
            };
            ByRenderer[rid] = e;

            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.MeshManager == null || mgr.BlendshapesManager == null || mgr.MeshBroker == null)
            {
                ByRenderer.Remove(rid); // Kandra not up yet: try again later
                return State.Pending;
            }
            if (!HasCapacity(mgr, mesh, reserveFraction, out string why))
            {
                e.Refused = true;
                e.CapacityRefused = true;
                e.RefusedTime = Time.unscaledTime;
                e.RefusedEpoch = _releaseEpoch;
                if (_refusedLogged.Add(e.MeshName))
                    Plugin.Log.LogWarning($"[MeshIsolation] Not isolating '{e.MeshName}' ({why}); it stays shared and RaceMenu will not reshape it.");
                return State.Refused;
            }

            Start(e, mgr);
            return StateOf(e);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[MeshIsolation] EnsureIsolated failed: {ex.Message}");
            return State.Refused;
        }
    }

    /// <summary>Per-frame: finishes deferred swaps and destroys clones nobody uses any more. Call from Update.</summary>
    public static void Tick()
    {
        if (PendingList.Count > 0)
        {
            for (int i = PendingList.Count - 1; i >= 0; i--)
            {
                var e = PendingList[i];
                if (e.Pending)
                {
                    try { Advance(e); }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"[MeshIsolation] Deferred swap of '{e.MeshName}' failed: {ex.Message}");
                        RestoreEnabledIfNeeded(e);
                        e.Pending = false;
                        e.Refused = true;
                    }
                }
                if (!e.Pending) PendingList.RemoveAt(i);
            }
        }

        if (ByRenderer.Count == 0 && Orphans.Count == 0) { _sweepRequested = false; return; }
        if (Time.frameCount < _nextSweepFrame && !_sweepRequested) return;
        _sweepRequested = false;
        _nextSweepFrame = Time.frameCount + SweepIntervalFrames;
        try { Sweep(); }
        catch (Exception ex) { Plugin.Log.LogWarning($"[MeshIsolation] Sweep failed: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ swap

    private static State StateOf(Entry e)
    {
        if (e.Pending) return State.Pending;
        if (e.Refused) return State.Refused;
        return e.CloneId != 0 ? State.Isolated : State.None;
    }

    private static void Start(Entry e, KandraRendererManager mgr)
    {
        var r = e.Renderer;
        uint id = r.RenderingId;
        if (KandraRendererManager.IsInvalidId(id))
        {
            // Not registered: Kandra holds nothing for this renderer; OnEnable registers whatever mesh it then has.
            SwapToClone(e);
            return;
        }
        if (KandraRendererManager.IsWaitingId(id))
        {
            SwapWhileQueued(e, mgr);
            return;
        }

        e.Pending = true;
        e.PendingSinceFrame = Time.frameCount;
        PendingList.Add(e);
        BeginDeferredUnregister(e);
    }

    /// <summary>Registration queued but not finalized: Unregister is synchronous then (it frees the slot and cancels the reads).</summary>
    private static void SwapWhileQueued(Entry e, KandraRendererManager mgr)
    {
        var r = e.Renderer;
        if (r.isActiveAndEnabled)
        {
            // Drive through Unity's OnDisable/OnEnable lifecycle so KandraRendererManager & KandraRig stay exact.
            r.enabled = false;
            SwapToClone(e);
            if (r != null && !r.Destroyed)
                r.enabled = true;
            return;
        }
        var rig = r.rendererData.rig;
        if (rig != null) rig.UnregisterActiveRenderer(r);
        mgr.Unregister(r);
        SwapToClone(e);
    }

    private static void Advance(Entry e)
    {
        var r = e.Renderer;
        if (r == null || r.Destroyed)
        {
            // Destroyed before we could swap: no clone was made (or, while reverting, the copy is simply no longer used).
            e.DisabledByUs = false;
            e.Pending = false;
            e.Reverting = false;
            ByRenderer.Remove(e.RendererId);
            if (e.CloneId != 0) AddOrphan(e);
            return;
        }

        var mgr = KandraRendererManager.Instance;
        if (mgr == null) return;
        uint id = r.RenderingId;
        var cur = r.rendererData.mesh;
        // Normally true; false only if other code replaced the mesh meanwhile (then we just give the renderer back to Kandra)
        bool templateShown = cur != null && cur.GetInstanceID() == e.TemplateId;

        if (e.Reverting)
        {
            AdvanceRevert(e, mgr, id);
            return;
        }

        if (KandraRendererManager.IsInvalidId(id))
        {
            // Kandra finalized the unregistration (MeshManager / MeshBroker / BlendshapesManager released the shared mesh)
            bool ok = templateShown && SwapToClone(e);
            RestoreEnabledIfNeeded(e);
            e.Pending = false;
            if (ok) RaiseCompleted(r);
            else if (!templateShown) ByRenderer.Remove(e.RendererId);
            return;
        }

        if (KandraRendererManager.IsWaitingId(id))
        {
            // Disabled + finalized + re-enabled between two ticks: it is queued again (with the shared mesh)
            e.DisabledByUs = false;
            e.Pending = false;
            if (!templateShown)
            {
                ByRenderer.Remove(e.RendererId);
                return;
            }
            SwapWhileQueued(e, mgr);
            if (e.CloneId != 0) RaiseCompleted(r);
            return;
        }

        // Still registered: if game code re-enabled it inside the same frame (taking Kandra's "cancel unregister" shortcut),
        // disable it again so Kandra queues unregistration. While r.enabled is false we just wait for FinalizeUnregistration.
        if (Time.frameCount - e.PendingSinceFrame > 300)
        {
            // Never stay stuck Pending forever (e.g. if external code fights our disable every frame): restore and refuse.
            RestoreEnabledIfNeeded(e);
            e.Pending = false;
            e.Refused = true;
            if (!e.LoggedSlow)
            {
                e.LoggedSlow = true;
                Plugin.Log.LogWarning($"[MeshIsolation] Timed out waiting for Kandra to release '{e.MeshName}' on '{r.name}'; leaving it shared.");
            }
            return;
        }
        if (r.isActiveAndEnabled)
            BeginDeferredUnregister(e);
    }

    /// <summary>Second half of <see cref="Release"/>: swap back to the shared mesh once Kandra released the clone.</summary>
    private static void AdvanceRevert(Entry e, KandraRendererManager mgr, uint id)
    {
        var r = e.Renderer;
        var cur = r.rendererData.mesh;
        bool cloneShown = cur != null && cur.GetInstanceID() == e.CloneId;
        if (!cloneShown)
        {
            RestoreEnabledIfNeeded(e);
            e.Pending = false;
            e.Reverting = false;
            Retire(e);
            return;
        }
        if (KandraRendererManager.IsInvalidId(id))
        {
            e.Pending = false;
            e.Reverting = false;
            SwapBack(e);
            RestoreEnabledIfNeeded(e);
            return;
        }
        if (KandraRendererManager.IsWaitingId(id))
        {
            e.DisabledByUs = false;
            e.Pending = false;
            e.Reverting = false;
            SwapBackWhileQueued(e, mgr);
            return;
        }
        if (Time.frameCount - e.PendingSinceFrame > 300)
        {
            RestoreEnabledIfNeeded(e);
            e.Pending = false;
            e.Reverting = false; // keep the copy: harmless, it is released when the renderer goes away
            return;
        }
        if (r.isActiveAndEnabled)
            BeginDeferredUnregister(e);
    }

    /// <summary>
    /// Disables the renderer so Unity's own OnDisable queues Kandra unregistration. Keeping r.enabled == false across
    /// the EarlyUpdate -> Update gap guarantees OnDisable cannot fire a second time with an invalid RenderingId if the
    /// renderer is destroyed or deactivated before Tick() runs (KandraRendererManager.Unregister does not check IsInvalidId).
    /// </summary>
    private static void BeginDeferredUnregister(Entry e)
    {
        var r = e.Renderer;
        if (!r.isActiveAndEnabled) return; // OnDisable already queued it (and removed it from the rig)
        e.DisabledByUs = true;
        r.enabled = false;
    }

    private static void RestoreEnabledIfNeeded(Entry e)
    {
        if (!e.DisabledByUs) return;
        e.DisabledByUs = false;
        var r = e.Renderer;
        if (r != null && !r.Destroyed)
            r.enabled = true;
    }

    private static bool SwapToClone(Entry e)
    {
        var r = e.Renderer;
        var clone = CreateClone(e.Template, e.MeshName);
        if (clone == null)
        {
            e.Refused = true;
            Plugin.Log.LogWarning($"[MeshIsolation] Could not copy '{e.MeshName}'; it stays shared and RaceMenu will not reshape it.");
            return false;
        }

        if (r.rendererData.originalMesh.IsValid)
            r.ReleaseOriginalMesh();
        SetRendererMesh(r, clone);
        var now = r.rendererData.mesh;
        int cloneId = clone.GetInstanceID();
        if (now == null || now.GetInstanceID() != cloneId)
        {
            SetRendererMesh(r, e.Template);
            UnityEngine.Object.Destroy(clone);
            e.Refused = true;
            Plugin.Log.LogWarning($"[MeshIsolation] Swapping '{e.MeshName}' did not stick; it stays shared and RaceMenu will not reshape it.");
            return false;
        }

        e.Clone = clone;
        e.CloneId = cloneId;
        SourceByClone[cloneId] = e.Source;
        Plugin.Log.LogInfo($"[MeshIsolation] '{e.MeshName}' on '{r.name}' now uses a private copy ({clone.vertexCount} verts, {LiveCloneCount} live).");
        return true;
    }

    private static KandraMesh CreateClone(KandraMesh template, string name)
    {
        if (template == null) return null;
        var obj = UnityEngine.Object.Instantiate((UnityEngine.Object)template);
        var clone = RuntimeCompat.As<KandraMesh>(obj);
        if (clone == null)
        {
            if (obj != null) UnityEngine.Object.Destroy(obj);
            return null;
        }

        // StreamingManager finds <name>.mdkandra / .ixkandra by KandraMesh.Name (cached lazily from Object.name, which
        // Instantiate suffixes with "(Clone)"). Set both before anything reads Name. Saved sculpts/presets key by it too.
        clone.name = name;
        SetCachedName(clone, name);
        // We own the lifetime (see Sweep); UnloadUnusedAssets must never take it while Kandra still references it.
        clone.hideFlags |= HideFlags.DontUnloadUnusedAsset;

        bool sameLayout = clone.vertexCount == template.vertexCount &&
                          clone.indicesCount == template.indicesCount &&
                          clone.bindposesCount == template.bindposesCount &&
                          (clone.blendshapesNames?.Length ?? 0) == (template.blendshapesNames?.Length ?? 0) &&
                          (clone.submeshes?.Length ?? 0) == (template.submeshes?.Length ?? 0) &&
                          (clone.submeshes?.Length ?? 0) > 0 &&
                          clone.modDirectory == template.modDirectory &&
                          clone.Name == name;
        if (!sameLayout)
        {
            UnityEngine.Object.Destroy(clone);
            return null;
        }
        return clone;
    }

    private static void SetCachedName(KandraMesh mesh, string name)
    {
        try
        {
#if IL2CPP
            mesh._name = name;
#else
            _fCachedName ??= RuntimeCompat.Field(typeof(KandraMesh), "_name");
            _fCachedName?.SetValue(mesh, name);
#endif
        }
        catch { }
    }

    private static void SetRendererMesh(KandraRenderer r, KandraMesh mesh)
    {
#if IL2CPP
        // The interop getter returns a boxed COPY of the struct: modify it and write the whole struct back.
        var rd = r.rendererData;
        rd.mesh = mesh;
        r.rendererData = rd;
#else
        r.rendererData.mesh = mesh;
#endif
    }

    /// <summary>
    /// Kandra pools are fixed-size. A clone needs its own vertices, bind poses, indices and blend-shape deltas; refuse
    /// rather than starve NPCs (a renderer that cannot register is invisible). Checks actual FreeMemoryRegions (total
    /// free space AND contiguous fit) rather than LastBinStart, which falsely fails under fragmentation and wraps when
    /// the trailing region is consumed.
    /// </summary>
    private static bool HasCapacity(KandraRendererManager mgr, KandraMesh mesh, float reserveFraction, out string why)
    {
        why = null;
        uint verts = mesh.vertexCount;
        uint binds = mesh.bindposesCount;
        uint indices = mesh.indicesCount;
        int bsCount = mesh.blendshapesNames?.Length ?? 0;

#if IL2CPP
        var vBk = mgr.MeshManager._verticesMemory;
        var bBk = mgr.MeshManager._bindPosesMemory;
        var iBk = mgr.MeshBroker._indicesMemory;
        var dBk = mgr.BlendshapesManager._blendshapesMemory;
#else
        var meshAccess = new MeshManager.EditorAccess(mgr.MeshManager);
        var vBk = meshAccess.VerticesMemory;
        var bBk = meshAccess.BindPosesMemory;
        var iBk = new MeshBroker.EditorAccess(mgr.MeshBroker).IndicesMemory;
        var dBk = new BlendshapesManager.EditorAccess(mgr.BlendshapesManager).BlendshapesMemory;
#endif

        if (!PoolHasSpace(vBk, verts, 1, reserveFraction, out long vFree, out long vCap))
        {
            why = $"vertex pool {vFree}/{vCap} free, needs {verts}";
            return false;
        }
        // NPC copies keep a larger share of the tiny bind-pose pool (see NpcBindPoseReserveFraction)
        float bindReserve = reserveFraction >= NpcReserveFraction ? Mathf.Max(reserveFraction, NpcBindPoseReserveFraction) : reserveFraction;
        if (!PoolHasSpace(bBk, binds, 1, bindReserve, out long bFree, out long bCap))
        {
            why = $"bind-pose pool {bFree}/{bCap} free, needs {binds}";
            return false;
        }
        if (indices > 0 && !PoolHasSpace(iBk, indices, 1, reserveFraction, out long iFree, out long iCap))
        {
            why = $"index pool {iFree}/{iCap} free, needs {indices}";
            return false;
        }
        if (bsCount > 0 && verts > 0 && !PoolHasSpace(dBk, verts, bsCount, reserveFraction, out long dFree, out long dCap))
        {
            why = $"blend-shape pool {dFree}/{dCap} free, needs {(long)verts * bsCount} ({bsCount}x{verts})";
            return false;
        }
        return true;
    }

    private static unsafe bool PoolHasSpace(MemoryBookkeeper bk, uint chunkSize, int chunkCount, float reserveFraction, out long totalFree, out long cap)
    {
        cap = bk.Capacity;
        var span = new MemoryBookkeeper.EditorAccess(bk).FreeMemoryRegions;
        MemoryBookkeeper.MemoryRegion* ptr = span.Ptr;
        uint len = span.Length;
        totalFree = 0;
        long fitChunks = 0;
        if (ptr != null)
        {
            for (uint i = 0; i < len; i++)
            {
                uint rLen = ptr[i].length;
                totalFree += rLen;
                if (chunkSize > 0 && rLen >= chunkSize)
                    fitChunks += rLen / chunkSize;
            }
        }
        long totalNeeded = (long)chunkSize * chunkCount;
        long reserve = (long)(cap * reserveFraction);
        return (chunkSize == 0 || fitChunks >= chunkCount) && totalFree - totalNeeded >= reserve;
    }

    private static void RaiseCompleted(KandraRenderer r)
    {
        var handler = IsolationCompleted;
        if (handler == null) return;
        try { handler(r); }
        catch (Exception ex) { Plugin.Log.LogWarning($"[MeshIsolation] IsolationCompleted handler failed: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ lifetime

    /// <summary>Drops a finished entry whose renderer now shows another mesh (callers finish pending ones first).</summary>
    private static void Retire(Entry e)
    {
        ByRenderer.Remove(e.RendererId);
        if (e.CloneId != 0)
            AddOrphan(e);
    }

    private static void AddOrphan(Entry e)
    {
        Orphans.Add(new Orphan { Clone = e.Clone, CloneId = e.CloneId, MeshName = e.MeshName, SinceFrame = Time.frameCount });
        e.Clone = null;
        e.CloneId = 0;
    }

    /// <summary>
    /// Clones whose renderer is gone (or shows another mesh) become orphans; an orphan is destroyed once Kandra no
    /// longer has it resident (its renderer's unregistration is finalized at the EarlyUpdate after OnDisable).
    /// </summary>
    private static void Sweep()
    {
        _scratchIds.Clear();
        foreach (var kv in ByRenderer)
        {
            var e = kv.Value;
            if (e.Pending) continue;
            var r = e.Renderer;
            bool alive = r != null;
            if (e.CloneId == 0)
            {
                if (!alive) _scratchIds.Add(kv.Key); // refused entry of a dead renderer
                continue;
            }
            if (alive)
            {
                var m = r.rendererData.mesh;
                if (m != null && m.GetInstanceID() == e.CloneId) continue;
            }
            AddOrphan(e);
            _scratchIds.Add(kv.Key);
        }
        for (int i = 0; i < _scratchIds.Count; i++)
            ByRenderer.Remove(_scratchIds[i]);

        if (Orphans.Count == 0) return;
        var mgr = KandraRendererManager.Instance;
        int frame = Time.frameCount;
        for (int i = Orphans.Count - 1; i >= 0; i--)
        {
            var o = Orphans[i];
            if (frame - o.SinceFrame < 2) continue;
            bool inUse = false;
            try
            {
                if (o.Clone != null && mgr != null)
                {
                    if (mgr.MeshManager != null && mgr.MeshManager.TryGetMeshMemory(o.Clone, out _))
                        inUse = true;
                    else if (mgr.BlendshapesManager != null && mgr.BlendshapesManager.TryGetBlendshapesData(o.Clone, out _))
                        inUse = true;
                    else if (mgr.StreamingManager != null &&
                             (!mgr.StreamingManager.IsMeshDataLoadComplete(o.Clone) || !mgr.StreamingManager.IsIndicesDataLoadComplete(o.Clone)))
                        inUse = true;
                }
            }
            catch { }
            if (inUse)
            {
                // Some renderer still has it registered or queued for async streaming: keep it alive.
                if (!o.LoggedStuck && frame - o.SinceFrame > 1800)
                {
                    o.LoggedStuck = true;
                    Plugin.Log.LogInfo($"[MeshIsolation] Private copy of '{o.MeshName}' is still used by another renderer; keeping it.");
                }
                continue;
            }
            DestroyOrphan(o);
            Orphans.RemoveAt(i);
        }
    }

    private static void DestroyOrphan(Orphan o)
    {
        KandraGpu.Forget(o.CloneId);
        HeadBindingCache.Forget(o.CloneId);
        SourceByClone.Remove(o.CloneId);
        try
        {
            if (o.Clone != null) UnityEngine.Object.Destroy(o.Clone);
        }
        catch { }
        o.Clone = null;
        _releaseEpoch++;
        Plugin.Log.LogInfo($"[MeshIsolation] Released private copy of '{o.MeshName}' ({LiveCloneCount} live).");
    }
}
