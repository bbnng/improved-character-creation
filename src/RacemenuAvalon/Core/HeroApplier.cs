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

    private struct QueuedApply
    {
        public bool HasValue;
        public TargetContext Ctx;
        public RaceMenuState State;
        public bool IncludeAssets;
        public bool IsPresetLoad;
    }
    private QueuedApply _queuedApply;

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
            if (NeedsPrivateMeshes(ctx, Plugin.ActiveState) && !Engines.MeshIsolation.EnsureIsolated(ctx.Renderers) && now <= _pendingDeadline)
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

            if (state.Sculpts != null)
            {
                int scXor = 0;
                foreach (var kv in state.Sculpts)
                {
                    var s = kv.Value;
                    if (s?.VertexDeltas == null || s.VertexDeltas.Count == 0) continue;
                    scXor ^= (kv.Key?.GetHashCode() ?? 0) * 397 ^ s.VertexCount ^ (s.VertexDeltas.Count * 17);
                }
                h = h * 31 + scXor;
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
        ctx != null && (ctx.IsCharacterCreator || (state != null && (NeedsHeadGpu(state) || HasActiveBodyMorphs(state))));

    /// <summary>
    /// MeshIsolation finished a DEFERRED swap (Kandra had to release a registered renderer first). Any engine that tried
    /// to bind meanwhile backed off, so re-apply the profile onto the character that owns the renderer.
    /// </summary>
    public void OnRendererIsolated(KandraRenderer renderer)
    {
        if (renderer == null) return;
        try
        {
            var root = Plugin.Target?.RootObject;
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
        if (!Engines.MeshIsolation.EnsureIsolated(ctx.Renderers)) return; // another renderer still in flight

        _gpuReapplyRequested = false;
        try
        {
            if (Engines.SculptEngine.HasAnySculptDeltas(state))
                Plugin.Sculpt.ApplyStateToTarget(ctx, state);
            Plugin.BodyMorphs.ApplyAll(ctx, state);
            Plugin.FaceMorphs.ApplyAll(ctx, state);
            Plugin.Assets.NotifyHeadShapeChanged(ctx);
            if (!ctx.IsCharacterCreator)
            {
                _lastAppliedSignature = ComputeTargetSignature(ctx); // the watcher must not re-apply the same meshes again
                _lastAppliedGpuStateSig = ComputeGpuStateSignature(state);
            }
            Plugin.Log.LogInfo($"[HeroApplier] Re-applied GPU customizations onto private mesh copies (creator={ctx.IsCharacterCreator}, gpuCached={Engines.KandraGpu.CachedMeshCount}).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[HeroApplier] GPU re-apply after isolation failed: {ex.Message}");
        }
    }

    private static int ComputeTargetSignature(TargetContext ctx)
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
    private static bool IsTargetReady(TargetContext ctx, out bool coreReady, bool requireActive = false, bool requireHead = false)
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

    public async UniTask ApplyAllAsync(TargetContext ctx, RaceMenuState state, bool includeAssets = true, bool isPresetLoad = false)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;
        if (_applying)
        {
            // Never silently drop a preset load or undo/redo that arrives while an earlier apply is still running.
            _queuedApply = new QueuedApply
            {
                HasValue = true,
                Ctx = ctx,
                State = state,
                IncludeAssets = _queuedApply.HasValue ? (_queuedApply.IncludeAssets || includeAssets) : includeAssets,
                IsPresetLoad = _queuedApply.HasValue ? (_queuedApply.IsPresetLoad || isPresetLoad) : isPresetLoad
            };
            return;
        }
        _applying = true;
        try
        {
            // 1. On Preset Load inside CharacterCreator, restore vanilla gender/face/hair/beard/eyes/skin/tattoos FIRST!
            if (isPresetLoad && ctx.IsCharacterCreator && ctx.ActiveCreator != null &&
                state.Vanilla != null && state.Vanilla.Captured)
            {
                await ApplyVanillaSelectionsAsync(ctx.ActiveCreator, state.Vanilla);
                ctx.Refresh();
                if (!ctx.IsValid) return;
            }

            // 2. Apply custom disk assets (hairs, beards, eyes, brows, skins, tattoos)
            if (includeAssets)
                await ApplySelectedAssetsAsync(ctx, state);

            // Refresh renderers in case gender/hair/beard changed
            ctx.Refresh();
            if (!ctx.IsValid) return;

            // 3. Apply morphs (resetting any unspecified head morphs cleanly on Preset Load)
            Plugin.Morphs.ScanTarget(ctx, force: true, snapshotAllAsVanilla: isPresetLoad);
            Plugin.Morphs.ApplyAll(ctx, state, resetUnspecified: isPresetLoad);
            Plugin.Bones.ApplyBodyFatBlendshape(ctx, state.BodyFat);

            // 4. Apply custom colors, overlays, head sculpts, and bone/height/fat proportions
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            Plugin.Overlays.ApplyAll(ctx, state);
            Plugin.Sculpt.ApplyStateToTarget(ctx, state);

            Plugin.Bones.RefreshRig(ctx, force: true);
            Plugin.Bones.MigrateLegacyFingerScales(state);
            Plugin.Bones.ApplyTransformsToSkeleton();
            Plugin.BodyMorphs.ApplyAll(ctx, state);
            Plugin.FaceMorphs.ApplyAll(ctx, state);
            Plugin.Assets.NotifyHeadShapeChanged(ctx);

            var head = ctx.FindHeadRenderer();
            string headName = head?.rendererData.mesh != null ? head.rendererData.mesh.Name : "none";
            Plugin.Log.LogInfo($"[HeroApplier] Applied profile (creator={ctx.IsCharacterCreator}, tpp={Hero.TppActive}, renderers={ctx.Renderers.Length}, head='{headName}', gpuCached={Engines.KandraGpu.CachedMeshCount}).");

            if (isPresetLoad)
                Plugin.NativeUI.OnPresetLoadFinished();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[HeroApplier] ApplyAllAsync failed: {ex}");
        }
        finally
        {
            _applying = false;
            if (_queuedApply.HasValue)
            {
                var next = _queuedApply;
                _queuedApply = default;
                ApplyAllAsync(next.Ctx, next.State, next.IncludeAssets, next.IsPresetLoad).Forget();
            }
        }
    }

    private static async UniTask ApplyVanillaSelectionsAsync(CharacterCreator cc, VanillaCreatorSelection v)
    {
        try
        {
            var tpl = cc.Template;
            if (tpl == null) return;

            _fPresetData ??= RuntimeCompat.Field(typeof(CharacterCreator), "_presetData");
            _fPresetIndex ??= RuntimeCompat.Field(typeof(CharacterCreator), "_presetIndex");
            _fChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            _mRefreshPreset ??= AccessTools.Method(typeof(CharacterCreator), "RefreshPreset");
            if (_fPresetData == null || _mRefreshPreset == null) return;

            // Wait briefly if CharacterCreator is mid-transition
            float waitStart = Time.unscaledTime;
            while (IsCreatorBusy(cc) && Time.unscaledTime - waitStart < 3f)
                await UniTask.Yield();
            if (IsCreatorBusy(cc))
            {
                Plugin.Log.LogWarning("[HeroApplier] Skipped vanilla preset refresh because CharacterCreator stayed busy for 3s.");
                return;
            }

            int genderIdx = Mathf.Clamp(v.Gender >= 0 ? v.Gender : cc.GetGenderIndex(), 0, 1);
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
        }
        catch (Exception ex)
        {
            Plugin.NativeUI.SuppressNextPresetRefresh = false;
            Plugin.Log.LogWarning($"[HeroApplier] ApplyVanillaSelectionsAsync failed: {ex.Message}");
        }
    }

    private static bool IsCreatorBusy(CharacterCreator cc)
    {
        if (cc == null || cc.HasBeenDiscarded) return false;
        bool locked = _fChangingLock?.GetValue(cc) is bool b && b;
        bool loading = cc.HeroRenderer != null && cc.HeroRenderer.IsLoading;
        return locked || loading;
    }

    private static UniTask ApplySelectedAssetsAsync(TargetContext ctx, RaceMenuState state)
        => Plugin.Assets.ApplySelectedAsync(ctx, state);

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
                    bool isolated = !NeedsPrivateMeshes(ctx, state) || Engines.MeshIsolation.EnsureIsolated(ctx.Renderers);
                    if (isolated && IsTargetReady(ctx, out _, requireActive: true, requireHead: true))
                        break;
                }
                await UniTask.Yield();
            }

            if (previewFeatures.HasBeenDiscarded) return;
            ctx = TargetContext.FromBodyFeatures(previewFeatures);
            if (ctx == null || !ctx.IsValid) return;

            // 1. Per-instance CPU/material overrides (morph weights, body fat, bone rig, custom assets, colors, overlays)
            Plugin.Morphs.ApplyAllToRoot(ctx.RootObject, state);
            Plugin.Bones.ApplyBodyFatBlendshape(ctx, state.BodyFat);
            Plugin.Bones.SetPreviewRig(ctx);
            Plugin.Assets.ApplySelectedToPreview(ctx, state);
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            if (state.FaceOverlays.Count > 0 || state.BodyOverlays.Count > 0)
                Plugin.Overlays.ApplyAll(ctx, state);

            // 2. GPU vertex overrides (sculpts, body morphs, face morphs) — populate KandraGpu.Cache whenever uncached
            var head = ctx.FindHeadRenderer();
            var headMesh = head?.rendererData.mesh;
            bool needSculpt = Engines.SculptEngine.HasAnySculptDeltas(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
            bool needFace = HasActiveFaceMorphs(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
            bool needBody = HasActiveBodyMorphs(state) && Engines.BodyMorphEngine.IsPrimaryBodyMeshUncached(ctx, head);

            if (needSculpt)
                Plugin.Sculpt.ApplyStateToTarget(ctx, state);
            if (needBody)
                Plugin.BodyMorphs.ApplyAll(ctx, state);
            if (needFace)
                Plugin.FaceMorphs.ApplyAll(ctx, state);
            if (needSculpt || needFace)
                Plugin.Assets.NotifyHeadShapeChanged(ctx);

            _lastPreviewId = ctx.RootObject.GetInstanceID();
            _lastPreviewSig = ComputeTargetSignature(ctx);
            _lastPreviewGpuStateSig = ComputeGpuStateSignature(state);
            Plugin.Log.LogInfo($"[HeroApplier] Applied profile to Preview (renderers={ctx.Renderers.Length}, head='{(headMesh != null ? headMesh.Name : "none")}', sculpt={needSculpt}, face={needFace}, body={needBody}, gpuCached={Engines.KandraGpu.CachedMeshCount}).");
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

    private static bool HasActiveFaceMorphs(RaceMenuState state)
    {
        if (state?.FaceMorphs == null || state.FaceMorphs.Count == 0) return false;
        foreach (var kv in state.FaceMorphs)
        {
            if (string.Equals(kv.Key, Engines.FaceMorphEngine.BrowSkinFollowId, StringComparison.Ordinal)) continue;
            if (Mathf.Abs(kv.Value) > 0.002f) return true;
        }
        return false;
    }

    private static bool HasActiveBodyMorphs(RaceMenuState state)
    {
        if (state == null) return false;
        if (Mathf.Abs(state.DeltoidSize - 1f) > 0.002f ||
            Mathf.Abs(state.UpperTorsoSize - 1f) > 0.002f ||
            Mathf.Abs(state.ChestBustSize - 1f) > 0.002f ||
            Mathf.Abs(state.GlutesSize - 1f) > 0.002f)
            return true;
        if (state.MuscleMorphs != null && state.MuscleMorphs.Count > 0)
        {
            foreach (var kv in state.MuscleMorphs)
                if (kv.Value != null && !kv.Value.IsIdentity) return true;
        }
        return false;
    }

    /// <summary>Writes only latest.json (never overwrites any save slot's co-save before the player actually saves).</summary>
    public void SaveLatestToCoSave()
    {
        Plugin.CoSave.SaveLatestOnly(Plugin.ActiveState);
    }
}
