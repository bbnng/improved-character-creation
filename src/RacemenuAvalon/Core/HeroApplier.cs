using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Managers;
using Awaken.TG.MVC;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Awaken.TG.Main.UI.HeroRendering;
using Awaken.TG.Main.UI.RawImageRendering;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>
/// Orchestrates applying the full RaceMenuState (Vanilla Creator Selections -> Custom Assets -> Morphs ->
/// BodyFat -> Colors -> Overlays -> Sculpts -> Bones) onto the active TargetContext. v1.16.0: re-application after
/// loads / spawns is READINESS-driven - it fires in the very frame Kandra finishes registering the hero's meshes
/// (instead of after fixed 0.35-1.25 s timers that raced the streaming and visibly popped in).
/// </summary>
public sealed class HeroApplier
{
    private bool _applying;
    public bool IsApplying => _applying;

    /// <summary>One apply pass (also the queued "next" pass while another apply is still running).</summary>
    private sealed class ApplyRequest
    {
        public CharacterSession Session;
        public TargetContext Ctx;
        public RaceMenuState State;
        public bool IncludeAssets;
        public bool IsPresetLoad;
        /// <summary>Preset loads only: which half of the character this load replaces.</summary>
        public PresetScope Scope = PresetScope.Full;
        /// <summary>Preset loads only: the loaded file carried vanilla creator indices, so restore them in the creator.</summary>
        public bool ReloadVanilla;
        /// <summary>Preset loads only: the state that was on the character before (clears stale assets / colors / morph keys).</summary>
        public RaceMenuState Previous;
    }
    private ApplyRequest _queuedApply;

    // v1.16.0: readiness-driven (not timer-driven) re-application + continuous in-world/preview watcher
    private bool _pending;
    private float _pendingNotBefore;
    private float _pendingDeadline;
    private float _partialReadySince = -1f;
    private int _lastAppliedSignature;
    private int _lastAppliedGpuStateSig;
    private float _nextWatchAt;
    private const float WatchIntervalSeconds = 0.25f;

    // Preview (Inventory / Character Sheet / Transmog / PhotoMode) watcher state
    private int _lastPreviewId;
    private int _lastPreviewSig;
    private int _lastPreviewGpuStateSig;
    private bool _previewApplying;

    // MeshIsolation finished a deferred swap on the current target: re-run the GPU vertex engines once
    private bool _gpuReapplyRequested;

    private static FieldInfo _fPresetData;
    private static FieldInfo _fPresetIndex;
    private static FieldInfo _fChangingLock;
    private static MethodInfo _mRefreshPreset;

    /// <summary>Clears cached signatures on save load / character switch so both in-world and preview re-apply cleanly.</summary>
    public void ResetWatchers()
    {
        _lastAppliedSignature = 0;
        _lastAppliedGpuStateSig = 0;
        _lastPreviewId = 0;
        _lastPreviewSig = 0;
        _lastPreviewGpuStateSig = 0;
        _partialReadySince = -1f;
    }

    /// <summary>
    /// Legacy entry point kept for callers: now means "apply as soon as the target is READY, but not before
    /// <paramref name="delaySeconds"/>". The old behaviour (blindly firing after a fixed timer) applied too late on
    /// fast loads and silently did nothing when Kandra had not registered the meshes yet.
    /// </summary>
    public void ScheduleDeferredReapply(float delaySeconds = 0f)
    {
        RequestApplyWhenReady(delaySeconds);
    }

    public void RequestApplyWhenReady(float minDelaySeconds = 0f)
    {
        float now = Time.unscaledTime;
        float notBefore = now + Mathf.Max(0f, minDelaySeconds);
        if (!_pending || notBefore < _pendingNotBefore)
            _pendingNotBefore = notBefore;
        _pending = true;
        _pendingDeadline = Mathf.Max(_pendingDeadline, notBefore + 30f);
        _partialReadySince = -1f;
    }

    /// <summary>Polled every frame from the host Update (runs AFTER Kandra's EarlyUpdate registration, BEFORE rendering).</summary>
    public void UpdateDeferredReapply()
    {
        float now = Time.unscaledTime;
        UpdateGpuReapply();

        if (_pending)
        {
            if (now < _pendingNotBefore) return;
            if (_applying) return;
            if (Plugin.NativeUI != null && Plugin.NativeUI.IsAttached) return; // creator owns its preview while open

            var ctx = Plugin.Target;
            if (!ctx.Refresh())
            {
                if (now > _pendingDeadline) _pending = false;
                return;
            }

            // While the game is mid-TryReloadBodyWithEquips (perspective swap / equip reload / scene load), wait!
            if (!ctx.IsCharacterCreator)
            {
                var vhc = Hero.Current?.VHeroController;
                if (vhc != null && vhc.InBodyLoading && now <= _pendingDeadline)
                    return;
            }

            // Private mesh copies BEFORE the engines bind (and before readiness: renderers still queued in Kandra switch
            // instantly, registered ones are hidden for a frame while Kandra releases them, then become ready again).
            // Only isolate the groups that will actually receive GPU vertex writes (Face and/or Body) so armor/weapons
            // are never unnecessarily cloned.
            ctx.Isolation = ComputeIsolationNeeds(ctx, Plugin.ActiveState);
            if (ctx.Isolation != IsolationNeeds.None && !Engines.MeshIsolation.EnsureIsolated(ctx) && now <= _pendingDeadline)
                return;

            bool expectHead = ctx.IsCharacterCreator || Hero.TppActive;
            bool ready = IsTargetReady(ctx, out bool coreReady, requireActive: expectHead, requireHead: expectHead);
            if (!ready && now <= _pendingDeadline)
            {
                if (!coreReady) return;
                // Some renderers are live: give stragglers (gear, LODs) a brief 150ms window, then apply immediately -
                // late meshes are picked up by the continuous watcher / KandraGpu.Tick with zero multi-second pop-in.
                if (_partialReadySince < 0f) _partialReadySince = now;
                if (now - _partialReadySince < 0.15f) return;
            }

            _pending = false;
            _partialReadySince = -1f;
            _lastAppliedSignature = ComputeTargetSignature(ctx);
            _lastAppliedGpuStateSig = ComputeGpuStateSignature(Plugin.ActiveState);
            _nextWatchAt = now + WatchIntervalSeconds;
            // Custom assets are re-applied too (idempotent): hairs / beards / eyes / brows / skins / tattoos persist
            // across load, respawn, TPP/FPP switches and body reloads.
            ApplyAllAsync(ctx, Plugin.ActiveState, includeAssets: true).Forget();
            return;
        }

        // Continuous lightweight watcher (every 0.25s while in-world):
        // Catches FPP -> TPP switches, late Addressables head/hair spawns, helmet unequip, cutscenes, AND
        // Inventory / Character Sheet / Transmog / PhotoMode previews even if a Harmony hook was inlined or fired early.
        if (now < _nextWatchAt || _applying) return;
        _nextWatchAt = now + WatchIntervalSeconds;

        var state = Plugin.ActiveState;
        if (state == null || (Plugin.NativeUI != null && Plugin.NativeUI.IsAttached)) return;

        var curCtx = Plugin.Target;
        if (curCtx.Refresh() && !curCtx.IsCharacterCreator)
        {
            var vhc = Hero.Current?.VHeroController;
            if (vhc == null || !vhc.InBodyLoading)
            {
                int sig = ComputeTargetSignature(curCtx);
                int gpuSig = ComputeGpuStateSignature(state);
                if (sig != _lastAppliedSignature || gpuSig != _lastAppliedGpuStateSig)
                {
                    RequestApplyWhenReady(0f);
                    return;
                }
            }
        }

        WatchActivePreviewRenderer(state);
    }

    private void WatchActivePreviewRenderer(RaceMenuState state)
    {
        if (_previewApplying) return;
        try
        {
            HeroRendererBase preview = World.Any<HeroRenderer>();
            if (preview == null || preview.HasBeenDiscarded)
                preview = World.Any<WorldHeroRenderer>();
            if (preview == null || preview.HasBeenDiscarded)
            {
                _lastPreviewId = 0;
                _lastPreviewSig = 0;
                _lastPreviewGpuStateSig = 0;
                Plugin.Bones?.ClearPreviewRig();
                return;
            }

            // Never interfere with CharacterCreator's own HeroRenderer
            var cc = Plugin.NativeUI?.ActiveCreatorModel ?? World.Any<CharacterCreator>();
            if (cc != null && !cc.HasBeenDiscarded && RuntimeCompat.Same(preview, cc.HeroRenderer))
                return;

            if (preview.IsLoading) return;
            var bf = preview.BodyFeatures();
            if (bf == null) return;
            var pCtx = TargetContext.FromBodyFeatures(bf);
            if (pCtx == null || !pCtx.IsValid) return;

            int pid = pCtx.RootObject.GetInstanceID();
            int psig = ComputeTargetSignature(pCtx);
            int pGpuSig = ComputeGpuStateSignature(state);

            if (pid != _lastPreviewId || psig != _lastPreviewSig || pGpuSig != _lastPreviewGpuStateSig)
            {
                _lastPreviewId = pid;
                _lastPreviewSig = psig;
                _lastPreviewGpuStateSig = pGpuSig;
                ApplyToPreviewAsync(bf, state).Forget();
            }
        }
        catch { }
    }

    private static bool NeedsHeadGpu(RaceMenuState state) =>
        Engines.SculptEngine.HasAnySculptDeltas(state) || HasActiveFaceMorphs(state);

    private static IsolationNeeds ComputeIsolationNeeds(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null) return IsolationNeeds.None;
        if (ctx.IsCharacterCreator) return IsolationNeeds.All;
        if (state == null) return IsolationNeeds.None;
        var needs = IsolationNeeds.None;
        if (NeedsHeadGpu(state)) needs |= IsolationNeeds.Face;
        if (HasActiveBodyMorphs(state) || Engines.SculptEngine.HasAnyBodySculptDeltas(state)) needs |= IsolationNeeds.Body;
        return needs;
    }

    private static int ComputeGpuStateSignature(RaceMenuState state)
    {
        if (state == null) return 0;
        unchecked
        {
            int h = 17;
            h = h * 31 + Mathf.RoundToInt(state.DeltoidSize * 1000f);
            h = h * 31 + Mathf.RoundToInt(state.UpperTorsoSize * 1000f);
            h = h * 31 + Mathf.RoundToInt(state.ChestBustSize * 1000f);
            h = h * 31 + Mathf.RoundToInt(state.GlutesSize * 1000f);

            if (state.FaceMorphs != null)
            {
                int fmXor = 0;
                foreach (var kv in state.FaceMorphs)
                {
                    if (string.Equals(kv.Key, Engines.FaceMorphEngine.BrowSkinFollowId, StringComparison.Ordinal)) continue;
                    int q = Mathf.RoundToInt(kv.Value * 1000f);
                    if (q != 0) fmXor ^= (kv.Key?.GetHashCode() ?? 0) * 397 ^ q;
                }
                h = h * 31 + fmXor;
            }

            if (state.MuscleMorphs != null)
            {
                int mmXor = 0;
                foreach (var kv in state.MuscleMorphs)
                {
                    var m = kv.Value;
                    if (m == null || m.IsIdentity) continue;
                    int mh = (kv.Key?.GetHashCode() ?? 0) * 397
                             ^ Mathf.RoundToInt(m.Size * 1000f)
                             ^ (Mathf.RoundToInt(m.Width * 1000f) * 13)
                             ^ (Mathf.RoundToInt(m.Depth * 1000f) * 29)
                             ^ (Mathf.RoundToInt(m.Lift * 1000f) * 53);
                    mmXor ^= mh;
                }
                h = h * 31 + mmXor;
            }

            // BodyMorphEngine also reads waist/upper-arm/forearm/thigh/calf girth overrides from BoneTransforms.
            if (state.BoneTransforms != null)
            {
                int btXor = 0;
                foreach (var kv in state.BoneTransforms)
                {
                    var b = kv.Value;
                    if (b == null) continue;
                    int sx = Mathf.RoundToInt(b.Scale.x * 1000f);
                    int sy = Mathf.RoundToInt(b.Scale.y * 1000f);
                    int sz = Mathf.RoundToInt(b.Scale.z * 1000f);
                    if (sx == 1000 && sy == 1000 && sz == 1000) continue;
                    btXor ^= (kv.Key?.GetHashCode() ?? 0) * 397 ^ sx ^ (sy * 13) ^ (sz * 29);
                }
                h = h * 31 + btXor;
            }

            if (state.Sculpts != null)
            {
                int scXor = 0;
                foreach (var kv in state.Sculpts)
                {
                    var s = kv.Value;
                    if (s?.VertexDeltas == null || s.VertexDeltas.Count == 0) continue;
                    int dh = (kv.Key?.GetHashCode() ?? 0) * 397 ^ s.VertexCount ^ (s.VertexDeltas.Count * 17);
                    foreach (var d in s.VertexDeltas)
                    {
                        dh ^= d.Key * 73856093
                              ^ (Mathf.RoundToInt(d.Value.x * 10000f) * 19349663)
                              ^ (Mathf.RoundToInt(d.Value.y * 10000f) * 83492791)
                              ^ (Mathf.RoundToInt(d.Value.z * 10000f) * 265443576);
                    }
                    scXor ^= dh;
                }
                h = h * 31 + scXor;
            }

            if (state.HeadShapeBridges != null)
            {
                int brXor = 0;
                foreach (var kv in state.HeadShapeBridges)
                {
                    var s = kv.Value;
                    if (s?.VertexDeltas == null || s.VertexDeltas.Count == 0) continue;
                    brXor ^= (kv.Key?.GetHashCode() ?? 0) * 397 ^ s.VertexCount ^ (s.VertexDeltas.Count * 31);
                }
                h = h * 31 + brXor;
            }

            return h == 0 ? 1 : h;
        }
    }

    /// <summary>
    /// The character will get GPU vertex edits (sculpts, face / body sliders), or is open in the Character Creator where
    /// the player can start them at any moment: give its renderers private mesh copies up front (see MeshIsolation).
    /// The engines also isolate on their own when they bind, so this only avoids a late extra re-apply.
    /// </summary>
    private static bool NeedsPrivateMeshes(TargetContext ctx, RaceMenuState state) =>
        ComputeIsolationNeeds(ctx, state) != IsolationNeeds.None;

    /// <summary>
    /// MeshIsolation finished a DEFERRED swap (Kandra had to release a registered renderer first). Any engine that tried
    /// to bind meanwhile backed off, so re-apply the profile onto the character that owns the renderer.
    /// </summary>
    public void OnRendererIsolated(KandraRenderer renderer)
    {
        if (renderer == null) return;
        try
        {
            var root = Plugin.HeroSession.Target?.RootObject;
            if (root != null && renderer.transform.IsChildOf(root.transform))
            {
                _gpuReapplyRequested = true; // in-world hero or Character Creator preview (see UpdateGpuReapply)
                return;
            }
            // Inventory / Character Sheet preview: the watcher re-applies once the signature (mesh ids) is re-checked
            _lastPreviewSig = 0;
        }
        catch { }
    }

    /// <summary>
    /// Re-runs only the GPU vertex engines on the current target after a deferred isolation. Blend-shape weights,
    /// materials and bones are untouched by a mesh swap, so a full ApplyAllAsync (custom assets etc.) is not needed.
    /// </summary>
    private void UpdateGpuReapply()
    {
        if (!_gpuReapplyRequested || _applying) return;
        if (_pending)
        {
            _gpuReapplyRequested = false; // the pending full apply binds the engines anyway
            return;
        }
        // Character Creator still waiting for its preview body: its own ready step (which waits for isolation) applies everything
        if (Plugin.NativeUI != null && Plugin.NativeUI.IsAttached && Plugin.NativeUI.IsWaitingForPreviewBody)
        {
            _gpuReapplyRequested = false;
            return;
        }

        var state = Plugin.ActiveState;
        var ctx = Plugin.Target;
        if (state == null || !ctx.Refresh())
        {
            _gpuReapplyRequested = false;
            return;
        }
        ctx.Isolation = ComputeIsolationNeeds(ctx, state);
        if (ctx.Isolation != IsolationNeeds.None && !Engines.MeshIsolation.EnsureIsolated(ctx)) return; // another renderer still in flight

        _gpuReapplyRequested = false;
        try
        {
            int gpuSig = ComputeGpuStateSignature(state);
            string owner = CharacterScope.Current?.Key ?? CharacterSession.HeroKey;
            bool fastReused = !ctx.IsCharacterCreator && ctx.Isolation != IsolationNeeds.None &&
                              Engines.KandraGpu.TryApplyFromSourceCache(owner, gpuSig, ctx.GetRenderersToIsolate(), out _);
            if (!fastReused)
            {
                if (Engines.SculptEngine.HasAnySculptDeltas(state))
                    Plugin.Sculpt.ApplyStateToTarget(ctx, state);
                Plugin.BodyMorphs.ApplyAll(ctx, state);
                Plugin.FaceMorphs.ApplyAll(ctx, state);
                if (!ctx.IsCharacterCreator && ctx.Isolation != IsolationNeeds.None)
                    Engines.KandraGpu.CommitSourceSnapshots(owner, gpuSig, ctx.GetRenderersToIsolate());
            }
            Plugin.Assets.NotifyHeadShapeChanged(ctx);
            if (!ctx.IsCharacterCreator)
            {
                _lastAppliedSignature = ComputeTargetSignature(ctx); // the watcher must not re-apply the same meshes again
                _lastAppliedGpuStateSig = gpuSig;
            }
            Plugin.Log.LogInfo($"[HeroApplier] Re-applied GPU customizations onto private mesh copies (creator={ctx.IsCharacterCreator}, fastCache={fastReused}, gpuCached={Engines.KandraGpu.CachedMeshCount}).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[HeroApplier] GPU re-apply after isolation failed: {ex.Message}");
        }
    }

    /// <summary>Root + renderer + mesh instance ids (a respawn, gear / LOD swap or finished mesh isolation changes it).</summary>
    public static int ComputeTargetSignature(TargetContext ctx)
    {
        unchecked
        {
            int h = ctx.RootObject != null ? ctx.RootObject.GetInstanceID() : 0;
            foreach (var r in ctx.Renderers)
            {
                if (r == null || r.rendererData.mesh == null) continue;
                h = h * 31 + r.GetInstanceID();
                h = h * 31 + r.rendererData.mesh.GetInstanceID();
            }
            return h;
        }
    }

    /// <summary>
    /// The target is ready when its rig exists and Kandra has fully registered (GPU-uploaded) every ACTIVE renderer.
    /// Disabled renderers (e.g. the first-person-hidden head) never block unless <paramref name="requireActive"/> is set.
    /// <paramref name="coreReady"/> = at least one active renderer is live (or nothing is active at all when !requireActive).
    /// </summary>
    public static bool IsTargetReady(TargetContext ctx, out bool coreReady, bool requireActive = false, bool requireHead = false)
    {
        coreReady = false;
        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.MeshManager == null || ctx.Rig == null || ctx.Rig.bones == null || ctx.Rig.bones.Length == 0)
            return false;

        if (requireHead && ctx.FindHeadRenderer() == null)
            return false;

        int total = 0, active = 0, live = 0;
        foreach (var r in ctx.Renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            total++;
            if (!r.isActiveAndEnabled) continue;
            active++;
            if (mgr.IsRegistered(r.RenderingId) && mgr.MeshManager.TryGetMeshMemory(r.rendererData.mesh, out _))
                live++;
        }

        if (requireActive && active == 0)
            return false;

        coreReady = live > 0 || (!requireActive && total > 0 && active == 0);
        return total > 0 && live == active;
    }

    /// <summary>Captures all 15 vanilla CharacterCreator part/color/gender indices into state.Vanilla for full preset fidelity.</summary>
    public void CaptureVanillaSelections(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || state == null) return;
        var cc = ctx.ActiveCreator;
        if (cc == null || cc.HasBeenDiscarded) return;

        state.Vanilla ??= new VanillaCreatorSelection();
        state.Vanilla.Captured = true;
        state.Vanilla.Gender = cc.GetGenderIndex();
        state.Vanilla.BodyNormals = cc.GetBodyNormalsIndex();
        state.Vanilla.SkinColor = cc.GetSkinColorIndex();
        state.Vanilla.HeadShape = cc.GetHeadShapeIndex();
        state.Vanilla.FaceSkin = cc.GetFaceSkinIndex();
        state.Vanilla.Eyebrow = cc.GetEyebrowIndex();
        state.Vanilla.EyeColor = cc.GetEyeColorIndex();
        state.Vanilla.Hair = cc.GetHairIndex();
        state.Vanilla.HairColor = cc.GetHairColorIndex();
        state.Vanilla.Beard = cc.GetBeardIndex();
        state.Vanilla.BeardColor = cc.GetBeardColorIndex();
        state.Vanilla.FaceTattoo = cc.GetFaceTattooIndex();
        state.Vanilla.FaceTattooColor = cc.GetFaceTattooColorIndex();
        state.Vanilla.BodyTattoo = cc.GetBodyTattooIndex();
        state.Vanilla.BodyTattooColor = cc.GetBodyTattooColorIndex();
    }

    public UniTask ApplyAllAsync(TargetContext ctx, RaceMenuState state, bool includeAssets = true, bool isPresetLoad = false)
    {
        return RunApplyAsync(new ApplyRequest
        {
            Session = CharacterScope.Current,
            Ctx = ctx,
            State = state,
            IncludeAssets = includeAssets,
            IsPresetLoad = isPresetLoad,
            Scope = PresetScope.Full,
            ReloadVanilla = isPresetLoad && state?.Vanilla != null && state.Vanilla.Captured
        });
    }

    /// <summary>
    /// Loads <paramref name="loadedPreset"/> onto the current character as a <paramref name="loadScope"/> preset (Hero creator
    /// and NPC Editor alike). The live sculpt deltas and live vanilla creator selections are folded into the current state
    /// FIRST, then only the <paramref name="loadScope"/> half is merged over it (RaceMenuState.MergeScope), so the untouched
    /// half of the character is never lost. Any Full preset can be loaded as Face or Body only.
    /// </summary>
    public UniTask ApplyPresetScopeAsync(TargetContext ctx, RaceMenuState loadedPreset, PresetScope loadScope)
    {
        if (ctx == null || !ctx.IsValid || loadedPreset == null) return UniTask.CompletedTask;

        var current = Plugin.ActiveState ?? new RaceMenuState();
        Plugin.Sculpt.SyncDeltasToActiveState();   // head + body sculpts currently on the meshes
        CaptureVanillaSelections(ctx, current);    // live creator indices (gender, body normals, skin, hair, ...)
        var previous = current.Clone();

        var next = current.Clone();
        RaceMenuState.MergeScope(next, loadedPreset, loadScope);
        next.Scope = PresetScope.Full; // the live character state is always a full state
        Plugin.ActiveState = next;

        // latest.json is the HERO's profile: never overwrite it while a preset is loaded onto an NPC
        if (CharacterScope.IsHeroCurrent)
            SaveLatestToCoSave();

        return RunApplyAsync(new ApplyRequest
        {
            Session = CharacterScope.Current,
            Ctx = ctx,
            State = next,
            IncludeAssets = true,
            IsPresetLoad = true,
            Scope = loadScope,
            ReloadVanilla = loadedPreset.Vanilla != null && loadedPreset.Vanilla.Captured,
            Previous = previous
        });
    }

    private async UniTask RunApplyAsync(ApplyRequest req)
    {
        if (req?.Ctx == null || !req.Ctx.IsValid || req.State == null) return;
        if (_applying)
        {
            // Never silently drop a preset load or undo/redo that arrives while an earlier apply is still running.
            var q = _queuedApply;
            if (q != null)
            {
                req.IncludeAssets |= q.IncludeAssets;
                req.ReloadVanilla |= q.ReloadVanilla;
                if (q.IsPresetLoad)
                {
                    // Two different scoped loads stacked up: the merged State already holds both, apply it in full.
                    req.Scope = req.IsPresetLoad && req.Scope == q.Scope ? req.Scope : PresetScope.Full;
                    req.Previous = q.Previous ?? req.Previous; // the older snapshot is what is really on the character
                    req.IsPresetLoad = true;
                }
            }
            _queuedApply = req;
            return;
        }
        _applying = true;
        // The character this apply is for (hero, or the NPC open in the NPC Editor). Code after each await runs again
        // inside a frame for it, so a character switch while assets load can never route engines to the wrong body.
        var session = req.Session ?? CharacterScope.Current;
        var ctx = req.Ctx;
        var state = req.State;
        var scope = req.IsPresetLoad ? req.Scope : PresetScope.Full;
        var previous = req.IsPresetLoad ? req.Previous : null;
        try
        {
            // 1. On Preset Load inside CharacterCreator, restore the vanilla creator selections of the loaded half FIRST.
            //    Full / Face: one RefreshPreset() (Face keeps the live gender + body indices, see MergeScope).
            //    Body: only the 4 body setters - never RefreshPreset(), which would re-spawn the head, hair and face.
            bool vanillaResetRan = false;
            if (req.IsPresetLoad && req.ReloadVanilla && ctx.IsCharacterCreator && ctx.ActiveCreator != null &&
                state.Vanilla != null && state.Vanilla.Captured)
            {
                if (scope == PresetScope.Body)
                {
                    await ApplyVanillaBodySelectionsAsync(ctx.ActiveCreator, state.Vanilla);
                }
                else
                {
                    vanillaResetRan = await ApplyVanillaSelectionsAsync(ctx.ActiveCreator, state.Vanilla,
                        keepLiveGender: scope == PresetScope.Face, dropNpcBodySkin: true);
                }
                ctx.Refresh();
                if (!ctx.IsValid) return;
            }

            // 2. Custom disk assets (hairs, beards, eyes, brows, skins, tattoos): drop the ones this load cleared, then
            //    apply the selected ones. After a vanilla RefreshPreset() every slot is re-asserted (it re-spawns parts
            //    of both halves); a Body-only load touches only the body slots.
            if (previous != null)
                await RemoveClearedAssetsAsync(session, ctx, previous.Assets, state, scope);
            if (req.IncludeAssets)
                await ApplySelectedAssetsScopedAsync(session, ctx, state, vanillaResetRan ? PresetScope.Full : scope);

            using var frame = CharacterScope.Push(session);

            // Refresh renderers in case gender/hair/beard changed
            ctx.Refresh();
            if (!ctx.IsValid) return;

            // 3. Apply morphs (only snapshot current weights as vanilla when Step 1 actually reset vanilla preset;
            //    on NPCs Step 1 is skipped so snapshotting here would bake the previous preset's morphs as "vanilla"!)
            bool forceStructuralRefresh = req.IsPresetLoad || vanillaResetRan || ctx.IsCharacterCreator;
            Plugin.Morphs.ScanTarget(ctx, force: forceStructuralRefresh, snapshotAllAsVanilla: vanillaResetRan);
            if (previous != null)
                ResetDroppedMorphs(ctx, previous.Morphs, state.Morphs);
            // A Body load must not snap the (unsaved, live) face blendshapes back to the vanilla snapshot.
            Plugin.Morphs.ApplyAll(ctx, state, resetUnspecified: req.IsPresetLoad && scope != PresetScope.Body);
            Plugin.Bones.ApplyBodyFatBlendshape(ctx, state.BodyFat);

            // 4. Apply custom colors, overlays, head sculpts, and bone/height/fat proportions
            if (previous != null)
            {
                GeneralUndoHistory.RevertDisabledColors(ctx, previous.Colors, state.Colors);
                if (scope != PresetScope.Body && previous.Colors != null && state.Colors != null)
                {
                    if (previous.Colors.EyeColorEnabled && !state.Colors.EyeColorEnabled)
                        Plugin.Colors.RevertEyeColor(ctx);
                    Plugin.Colors.ApplyEyeShaderParams(ctx, state.Colors, forceApply: true);
                }
            }
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            if (req.IsPresetLoad && ctx.IsCharacterCreator)
            {
                if (scope != PresetScope.Body) TattooSlots.SyncCreatorIndex(ctx, state, isFace: true);
                if (scope != PresetScope.Face) TattooSlots.SyncCreatorIndex(ctx, state, isFace: false);
            }
            Plugin.Overlays.ApplyAll(ctx, state);

            Plugin.Bones.RefreshRig(ctx, force: req.IsPresetLoad || ctx.IsCharacterCreator);
            Plugin.Bones.MigrateLegacyFingerScales(state);
            Plugin.Bones.ApplyTransformsToSkeleton();

            // 5. GPU vertex engines (Sculpt + BodyMorphs + FaceMorphs).
            //    Outside CharacterCreator, reuse pre-packed per-source-mesh GPU snapshots when every isolated renderer hits
            //    for this exact gpuSig (eliminates FPP <-> TPP / reload frame hitch completely!).
            ctx.Isolation = ComputeIsolationNeeds(ctx, state);
            int gpuSig = ComputeGpuStateSignature(state);
            string owner = session?.Key ?? CharacterSession.HeroKey;
            bool gpuFastCache = !ctx.IsCharacterCreator && !req.IsPresetLoad && ctx.Isolation != IsolationNeeds.None &&
                                Engines.KandraGpu.TryApplyFromSourceCache(owner, gpuSig, ctx.GetRenderersToIsolate(), out _);
            if (!gpuFastCache)
            {
                Plugin.Sculpt.ApplyStateToTarget(ctx, state);
                Plugin.BodyMorphs.ApplyAll(ctx, state);
                Plugin.FaceMorphs.ApplyAll(ctx, state);
                if (!ctx.IsCharacterCreator && ctx.Isolation != IsolationNeeds.None)
                    Engines.KandraGpu.CommitSourceSnapshots(owner, gpuSig, ctx.GetRenderersToIsolate());
            }
            Plugin.Assets.NotifyHeadShapeChanged(ctx);

            var head = ctx.FindHeadRenderer();
            string headName = head?.rendererData.mesh != null ? head.rendererData.mesh.Name : "none";
            string scopeTag = req.IsPresetLoad ? $", preset={scope}" : "";
            Plugin.Log.LogInfo(ctx.IsNpc
                ? $"[HeroApplier] Applied profile to NPC '{ctx.DisplayName}' (renderers={ctx.Renderers.Length}, head='{headName}'{scopeTag}, fastCache={gpuFastCache}, gpuCached={Engines.KandraGpu.CachedMeshCount})."
                : $"[HeroApplier] Applied profile (creator={ctx.IsCharacterCreator}, tpp={Hero.TppActive}, renderers={ctx.Renderers.Length}, head='{headName}'{scopeTag}, fastCache={gpuFastCache}, gpuCached={Engines.KandraGpu.CachedMeshCount}).");

            if (req.IsPresetLoad)
                Plugin.NativeUI.OnPresetLoadFinished();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[HeroApplier] ApplyAllAsync failed: {ex}");
        }
        finally
        {
            _applying = false;
            var next = _queuedApply;
            _queuedApply = null;
            if (next != null)
            {
                using (CharacterScope.Push(next.Session))
                    RunApplyAsync(next).Forget();
            }
        }
    }

    /// <summary>Blendshape keys the previous state overrode but the new one no longer has go back to their vanilla weight.</summary>
    private static void ResetDroppedMorphs(TargetContext ctx, Dictionary<string, float> before, Dictionary<string, float> after)
    {
        if (before == null || before.Count == 0) return;
        foreach (var key in before.Keys)
        {
            if (after != null && after.ContainsKey(key)) continue;
            Plugin.Morphs.ApplySingle(ctx, key, Plugin.Morphs.GetDefaultWeight(key));
        }
    }

    /// <summary>
    /// Custom asset slots that were set before this load and are empty now: remove the custom part and restore the
    /// vanilla one, so switching to a simpler preset never leaves a stale hair / skin / tattoo behind. Only the slots
    /// <paramref name="scope"/> owns are considered (the other half's slots are unchanged by the merge anyway).
    /// </summary>
    private static async UniTask RemoveClearedAssetsAsync(CharacterSession session, TargetContext ctx, AssetSelections before, RaceMenuState state, PresetScope scope)
    {
        var after = state?.Assets;
        if (before == null || after == null) return;
        foreach (var (prevId, nextId, cat) in AssetSlots(before, after, scope))
        {
            if (string.IsNullOrEmpty(prevId) || !string.IsNullOrEmpty(nextId)) continue;
            UniTask step;
            using (CharacterScope.Push(session))
            {
                if (ctx == null || !ctx.IsValid) return;
                step = Plugin.Assets.RemoveCustomAsync(ctx, state, cat);
            }
            await step;
        }
    }

    /// <summary>The custom asset slots <paramref name="scope"/> owns (in the original apply order), paired before / after.</summary>
    private static IEnumerable<(string before, string after, Engines.CustomAssetCategory cat)> AssetSlots(AssetSelections a, AssetSelections b, PresetScope scope)
    {
        bool face = scope != PresetScope.Body;
        bool body = scope != PresetScope.Face;
        if (face) yield return (a.HairAssetId, b.HairAssetId, Engines.CustomAssetCategory.Hair);
        if (face) yield return (a.BeardAssetId, b.BeardAssetId, Engines.CustomAssetCategory.Beard);
        if (face) yield return (a.EyeTextureId, b.EyeTextureId, Engines.CustomAssetCategory.Eyes);
        if (face) yield return (a.EyebrowAssetId, b.EyebrowAssetId, Engines.CustomAssetCategory.Eyebrows);
        if (face) yield return (a.FaceSkinAssetId, b.FaceSkinAssetId, Engines.CustomAssetCategory.FaceSkin);
        if (body) yield return (a.BodySkinAssetId, b.BodySkinAssetId, Engines.CustomAssetCategory.BodySkin);
        if (face) yield return (a.FaceTattooAssetId, b.FaceTattooAssetId, Engines.CustomAssetCategory.FaceTattoo);
        if (body) yield return (a.BodyTattooAssetId, b.BodyTattooAssetId, Engines.CustomAssetCategory.BodyTattoo);
    }

    /// <summary>
    /// Body-only vanilla restore: body normals, skin tone, body tattoo + its color through the creator's own setters.
    /// Each setter refreshes just its own feature, so the head, hair, beard, eyes and face shapes are never re-spawned.
    /// </summary>
    private static async UniTask ApplyVanillaBodySelectionsAsync(CharacterCreator cc, VanillaCreatorSelection v)
    {
        var host = Plugin.NativeUI;
        try
        {
            var tpl = cc?.Template;
            if (tpl == null || v == null) return;
            _fChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");

            float waitStart = Time.unscaledTime;
            while (IsCreatorBusy(cc) && Time.unscaledTime - waitStart < 3f)
                await UniTask.Yield();
            if (IsCreatorBusy(cc))
            {
                Plugin.Log.LogWarning("[HeroApplier] Skipped vanilla body selections because CharacterCreator stayed busy for 3s.");
                return;
            }

            static int ClampIdx(int saved, int count) => count <= 0 ? 0 : Mathf.Clamp(saved, 0, count - 1);

            // Suppress our own SetXxxIndex prefixes (they would treat this as a user pick and drop custom parts).
            if (host != null) host.SuppressNextPresetRefresh = true;
            if (v.BodyNormals >= 0) cc.SetBodyNormalsIndex(ClampIdx(v.BodyNormals, tpl.BodyNormalsCount));
            if (v.SkinColor >= 0) cc.SetSkinColorIndex(ClampIdx(v.SkinColor, tpl.SkinColorsCount));
            if (v.BodyTattoo >= 0) cc.SetBodyTattooIndex(ClampIdx(v.BodyTattoo, tpl.BodyTattooCount));
            if (v.BodyTattooColor >= 0) cc.SetBodyTattooColorIndex(ClampIdx(v.BodyTattooColor, tpl.TattooColorsCount));
            if (host != null) host.SuppressNextPresetRefresh = false;

            await UniTask.Yield();
            Plugin.Log.LogInfo($"[HeroApplier] Restored vanilla body selections (Normals={cc.GetBodyNormalsIndex()}, Skin={cc.GetSkinColorIndex()}, BodyTattoo={cc.GetBodyTattooIndex()}/{cc.GetBodyTattooColorIndex()}).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[HeroApplier] ApplyVanillaBodySelectionsAsync failed: {ex.Message}");
        }
        finally
        {
            if (host != null) host.SuppressNextPresetRefresh = false;
        }
    }

    /// <summary>
    /// Restores every vanilla creator index through one RefreshPreset(). <paramref name="keepLiveGender"/> (Face loads,
    /// and always for NPCs) keeps the current gender; <paramref name="dropNpcBodySkin"/> (Full loads only) drops an NPC's
    /// own body skin so the loaded face skin matches the hero body skin. Returns true when the refresh actually ran.
    /// </summary>
    private static async UniTask<bool> ApplyVanillaSelectionsAsync(CharacterCreator cc, VanillaCreatorSelection v,
        bool keepLiveGender = false, bool dropNpcBodySkin = true)
    {
        try
        {
            var tpl = cc.Template;
            if (tpl == null) return false;

            _fPresetData ??= RuntimeCompat.Field(typeof(CharacterCreator), "_presetData");
            _fPresetIndex ??= RuntimeCompat.Field(typeof(CharacterCreator), "_presetIndex");
            _fChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            _mRefreshPreset ??= AccessTools.Method(typeof(CharacterCreator), "RefreshPreset");
            if (_fPresetData == null || _mRefreshPreset == null) return false;

            // Wait briefly if CharacterCreator is mid-transition
            float waitStart = Time.unscaledTime;
            while (IsCreatorBusy(cc) && Time.unscaledTime - waitStart < 3f)
                await UniTask.Yield();
            if (IsCreatorBusy(cc))
            {
                Plugin.Log.LogWarning("[HeroApplier] Skipped vanilla preset refresh because CharacterCreator stayed busy for 3s.");
                return false;
            }

            // Keep NPC gender fixed inside the CharacterCreator studio (an NPC's in-world skeleton/prefab cannot swap genders),
            // and drop any old NPC BodySkin so the loaded preset's FaceSkin matches the default Hero body skin cleanly!
            bool isNpcCreator = Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(cc);
            if (isNpcCreator && dropNpcBodySkin && cc.DisplayFeatures != null && cc.DisplayFeatures.BodySkin != null)
                cc.DisplayFeatures.BodySkin = null;
            bool lockGender = isNpcCreator || keepLiveGender;
            int genderIdx = lockGender
                ? cc.GetGenderIndex()
                : Mathf.Clamp(v.Gender >= 0 ? v.Gender : cc.GetGenderIndex(), 0, 1);
            Gender g = CharacterCreatorTemplate.GenderOfIndex(genderIdx);

            static int ClampIdx(int saved, int fallback, int count)
            {
                if (count <= 0) return 0;
                int val = saved >= 0 ? saved : fallback;
                return Mathf.Clamp(val, 0, count - 1);
            }

            var data = new CharacterPresetData
            {
                random = false,
                gender = genderIdx,
                skinColor = ClampIdx(v.SkinColor, cc.GetSkinColorIndex(), tpl.SkinColorsCount),
                headShape = ClampIdx(v.HeadShape, cc.GetHeadShapeIndex(), tpl.CalculateHeadShapesCount(g)),
                faceSkin = ClampIdx(v.FaceSkin, cc.GetFaceSkinIndex(), tpl.FaceSkinCount),
                hair = ClampIdx(v.Hair, cc.GetHairIndex(), tpl.CalculateHairsCount(g)),
                beard = ClampIdx(v.Beard, cc.GetBeardIndex(), tpl.CalculateBeardsCount(g)),
                hairColor = ClampIdx(v.HairColor, cc.GetHairColorIndex(), tpl.HairColorsCount),
                beardColor = ClampIdx(v.BeardColor, cc.GetBeardColorIndex(), tpl.HairColorsCount),
                bodyNormals = ClampIdx(v.BodyNormals, cc.GetBodyNormalsIndex(), tpl.BodyNormalsCount),
                eyeColor = ClampIdx(v.EyeColor, cc.GetEyeColorIndex(), tpl.EyeColorsCount),
                eyebrow = ClampIdx(v.Eyebrow, cc.GetEyebrowIndex(), tpl.CalculateEyebrowsCount(g)),
                bodyTattoo = ClampIdx(v.BodyTattoo, cc.GetBodyTattooIndex(), tpl.BodyTattooCount),
                bodyTattooColor = ClampIdx(v.BodyTattooColor, cc.GetBodyTattooColorIndex(), tpl.TattooColorsCount),
                faceTattoo = ClampIdx(v.FaceTattoo, cc.GetFaceTattooIndex(), tpl.FaceTattooCount),
                faceTattooColor = ClampIdx(v.FaceTattooColor, cc.GetFaceTattooColorIndex(), tpl.TattooColorsCount)
            };

            _fPresetData.SetValue(cc, data);
            _fPresetIndex?.SetValue(cc, null);

            Plugin.NativeUI.SuppressNextPresetRefresh = true;
            _mRefreshPreset.Invoke(cc, null);

            // Wait for RefreshPreset() (gender reload, hair/beard/skin Addressables) to finish cleanly!
            await UniTask.Yield();
            await UniTask.Yield();
            float deadline = Time.unscaledTime + 6f;
            while (IsCreatorBusy(cc) && Time.unscaledTime < deadline)
                await UniTask.Yield();
            await UniTask.Yield();

            Plugin.NativeUI.SuppressNextPresetRefresh = false;
            Plugin.Log.LogInfo($"[HeroApplier] Restored vanilla preset selections (Gender={g}, Head={data.headShape}, Hair={data.hair}, Skin={data.skinColor}).");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.NativeUI.SuppressNextPresetRefresh = false;
            Plugin.Log.LogWarning($"[HeroApplier] ApplyVanillaSelectionsAsync failed: {ex.Message}");
            return false;
        }
    }

    private static bool IsCreatorBusy(CharacterCreator cc)
    {
        if (cc == null || cc.HasBeenDiscarded) return false;
        bool locked = _fChangingLock?.GetValue(cc) is bool b && b;
        bool loading = cc.HeroRenderer != null && cc.HeroRenderer.IsLoading;
        return locked || loading;
    }

    private static async UniTask ApplySelectedAssetsScopedAsync(CharacterSession session, TargetContext ctx, RaceMenuState state,
        PresetScope scope = PresetScope.Full)
    {
        var a = state?.Assets;
        if (a == null || ctx == null || !ctx.IsValid) return;
        // Re-push session before each step so post-await continuations never leak onto HeroSession if the editor closed
        foreach (var (_, id, cat) in AssetSlots(a, a, scope))
        {
            if (string.IsNullOrEmpty(id)) continue;
            UniTask step;
            using (CharacterScope.Push(session))
            {
                if (!ctx.IsValid) return;
                var entry = Plugin.Assets.FindById(id);
                if (entry != null)
                    step = Plugin.Assets.ApplyAssetAsync(ctx, state, entry);
                else if (Engines.CustomAssetRegistry.IsCustomId(id) &&
                         (cat == Engines.CustomAssetCategory.Hair || cat == Engines.CustomAssetCategory.Beard))
                    step = Plugin.Assets.RemoveCustomAsync(ctx, state, cat);
                else
                    step = UniTask.CompletedTask;
            }
            await step;
        }
    }

    /// <summary>
    /// Applies the active RaceMenu profile onto an Inventory / Character Sheet / Transmog HeroRendererBase preview.
    /// Crucial when loading into First-Person (where Hero.Current has no head mesh) so the player's customized face,
    /// sculpts, colors, and overlays appear immediately in previews and populate KandraGpu.Cache for the head mesh.
    /// Fast path: if KandraGpu already caches the head/body meshes for this state, skips all disk/CPU mesh rebinding!
    /// </summary>
    public async UniTaskVoid ApplyToPreviewAsync(Awaken.TG.Main.Character.Features.BodyFeatures previewFeatures, RaceMenuState state)
    {
        if (previewFeatures == null || state == null || _previewApplying) return;
        _previewApplying = true;
        try
        {
            // Wait until the preview body and its head renderer are spawned and registered in Kandra BEFORE
            // checking what needs GPU upload (previously checked head on frame 0 and exited early if null!).
            // The preview shares its body / gear / head KandraMesh assets with NPCs: give it private copies first.
            TargetContext ctx = null;
            float deadline = Time.unscaledTime + 3.0f;
            while (Time.unscaledTime < deadline)
            {
                if (previewFeatures.HasBeenDiscarded) return;
                ctx = TargetContext.FromBodyFeatures(previewFeatures);
                if (ctx != null && ctx.IsValid)
                {
                    ctx.Isolation = ComputeIsolationNeeds(ctx, Plugin.HeroState ?? state);
                    bool isolated = ctx.Isolation == IsolationNeeds.None || Engines.MeshIsolation.EnsureIsolated(ctx);
                    if (isolated && IsTargetReady(ctx, out _, requireActive: true, requireHead: true))
                        break;
                }
                await UniTask.Yield();
            }

            if (previewFeatures.HasBeenDiscarded) return;
            ctx = TargetContext.FromBodyFeatures(previewFeatures);
            if (ctx == null || !ctx.IsValid) return;

            using var heroFrame = CharacterScope.Hero(); // previews always show the hero
            state = Plugin.HeroState ?? state;
            ctx.Isolation = ComputeIsolationNeeds(ctx, state);

            // 1. Per-instance CPU/material overrides (morph weights, body fat, bone rig, custom assets, colors, overlays)
            Plugin.Morphs.ApplyAllToRoot(ctx.RootObject, state);
            Plugin.Bones.ApplyBodyFatBlendshape(ctx, state.BodyFat);
            Plugin.Bones.SetPreviewRig(ctx);
            Plugin.Assets.ApplySelectedToPreview(ctx, state);
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            if (TattooSlots.HasAny(state, isFace: true) || TattooSlots.HasAny(state, isFace: false))
                Plugin.Overlays.ApplyAll(ctx, state);

            // 2. GPU vertex overrides (sculpts, body morphs, face morphs):
            //    Fast path: upload pre-packed Hero snapshots directly to the preview clones without disk I/O, CPU
            //    mesh rebinding, or clobbering HeroSession's live bound engines!
            var head = ctx.FindHeadRenderer();
            var headMesh = head?.rendererData.mesh;
            int gpuSig = ComputeGpuStateSignature(state);
            bool fastReused = ctx.Isolation != IsolationNeeds.None &&
                              Engines.KandraGpu.TryApplyFromSourceCache(CharacterSession.HeroKey, gpuSig, ctx.GetRenderersToIsolate(), out _);
            bool needSculpt = false, needFace = false, needBody = false;
            if (!fastReused && ctx.Isolation != IsolationNeeds.None)
            {
                needSculpt = Engines.SculptEngine.HasAnySculptDeltas(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
                needFace = HasActiveFaceMorphs(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
                needBody = HasActiveBodyMorphs(state) && Engines.BodyMorphEngine.IsPrimaryBodyMeshUncached(ctx, head);

                if (needSculpt)
                    Plugin.Sculpt.ApplyStateToTarget(ctx, state);
                if (needBody)
                    Plugin.BodyMorphs.ApplyAll(ctx, state);
                if (needFace)
                    Plugin.FaceMorphs.ApplyAll(ctx, state);
                Engines.KandraGpu.CommitSourceSnapshots(CharacterSession.HeroKey, gpuSig, ctx.GetRenderersToIsolate());
            }
            if (fastReused || needSculpt || needFace)
                Plugin.Assets.NotifyHeadShapeChanged(ctx);

            _lastPreviewId = ctx.RootObject.GetInstanceID();
            _lastPreviewSig = ComputeTargetSignature(ctx);
            _lastPreviewGpuStateSig = gpuSig;
            Plugin.Log.LogInfo($"[HeroApplier] Applied profile to Preview (renderers={ctx.Renderers.Length}, head='{(headMesh != null ? headMesh.Name : "none")}', fastCache={fastReused}, sculpt={needSculpt}, face={needFace}, body={needBody}, gpuCached={Engines.KandraGpu.CachedMeshCount}).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[HeroApplier] ApplyToPreviewAsync failed: {ex.Message}");
        }
        finally
        {
            _previewApplying = false;
        }
    }

    public static bool HasActiveFaceMorphs(RaceMenuState state)
    {
        if (state?.FaceMorphs == null || state.FaceMorphs.Count == 0) return false;
        foreach (var kv in state.FaceMorphs)
        {
            if (string.Equals(kv.Key, Engines.FaceMorphEngine.BrowSkinFollowId, StringComparison.Ordinal)) continue;
            if (Mathf.Abs(kv.Value) > 0.002f) return true;
        }
        return false;
    }

    public static bool HasActiveBodyMorphs(RaceMenuState state) =>
        Engines.BodyMorphEngine.IsAnyMorphActive(state);

    /// <summary>Writes only latest.json (never overwrites any save slot's co-save before the player actually saves).</summary>
    public void SaveLatestToCoSave()
    {
        // latest.json is the HERO's profile (also when a preset is loaded onto an NPC in the NPC Editor)
        Plugin.CoSave.SaveLatestOnly(Plugin.HeroState);
    }
}
