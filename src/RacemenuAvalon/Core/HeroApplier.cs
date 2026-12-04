using System;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>
/// Orchestrates applying the full RaceMenuState (Vanilla Creator Selections -> Custom Assets -> Morphs ->
/// BodyFat -> Colors -> Overlays -> Sculpts -> Bones) onto the active TargetContext. Re-application after
/// loads / spawns is READINESS-driven - it fires in the very frame Kandra finishes registering the hero's meshes
/// (instead of after fixed 0.35-1.25 s timers that raced the streaming and visibly popped in).
/// </summary>
public sealed class HeroApplier
{
    private bool _applying;
    public bool IsApplying => _applying;

    // Readiness-driven (not timer-driven) re-application
    private bool _pending;
    private float _pendingNotBefore;
    private float _pendingDeadline;
    private float _partialReadySince = -1f;
    private int _lastAppliedSignature;
    private int _settleStep = -1;
    private float _settleAt;
    private static readonly float[] SettleDelays = { 0.15f, 0.5f, 1.5f, 4.0f };

    private static FieldInfo _fPresetData;
    private static FieldInfo _fPresetIndex;
    private static FieldInfo _fChangingLock;
    private static MethodInfo _mRefreshPreset;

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

        if (_pending)
        {
            if (now < _pendingNotBefore || _applying) return;

            var ctx = Plugin.Target;
            if (!ctx.Refresh())
            {
                if (now > _pendingDeadline) _pending = false;
                return;
            }

            bool ready = IsTargetReady(ctx, out bool coreReady);
            if (!ready && now <= _pendingDeadline)
            {
                if (!coreReady) return;
                // Some renderers are live: give stragglers (gear, LODs) a brief 100ms window, then apply immediately -
                // late meshes are picked up by the settle passes / KandraGpu cache with zero multi-second pop-in.
                if (_partialReadySince < 0f) _partialReadySince = now;
                if (now - _partialReadySince < 0.10f) return;
            }

            _pending = false;
            _partialReadySince = -1f;
            _lastAppliedSignature = ComputeTargetSignature(ctx);
            _settleStep = 0;
            _settleAt = now + SettleDelays[0];
            // Custom assets are re-applied too (idempotent): hairs / beards / eyes / brows / skins / tattoos persist
            // across load, respawn, TPP/FPP switches and body reloads.
            ApplyAllAsync(ctx, Plugin.ActiveState, includeAssets: true).Forget();
            return;
        }

        // Settle passes: re-apply ONLY if renderers/meshes changed after the first apply (late gear, async LOD swaps)
        if (_settleStep >= 0 && now >= _settleAt)
        {
            _settleStep++;
            _settleAt = _settleStep < SettleDelays.Length ? now + SettleDelays[_settleStep] : 0f;
            if (_settleStep >= SettleDelays.Length) _settleStep = -1;

            var ctx = Plugin.Target;
            if (ctx.Refresh() && ComputeTargetSignature(ctx) != _lastAppliedSignature)
                RequestApplyWhenReady(0f);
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
    /// Disabled renderers (e.g. the first-person-hidden head) never block: applying while they are hidden still fills
    /// the KandraGpu cache, so the instant they register (inventory preview, camera switch) they show customized.
    /// <paramref name="coreReady"/> = at least one active renderer is live (or nothing is active at all).
    /// </summary>
    private static bool IsTargetReady(TargetContext ctx, out bool coreReady)
    {
        coreReady = false;
        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.MeshManager == null || ctx.Rig == null || ctx.Rig.bones == null || ctx.Rig.bones.Length == 0)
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
        coreReady = live > 0 || (total > 0 && active == 0);
        // When active == 0 (e.g. first-person camera hiding body/head), apply immediately once renderers exist so
        // KandraGpu.Cache is populated on frame 1 before the player opens Inventory or switches camera!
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
        if (_applying || ctx == null || !ctx.IsValid || state == null) return;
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
            Plugin.Bones.ApplyTransformsToSkeleton();
            Plugin.BodyMorphs.ApplyAll(ctx, state);
            Plugin.FaceMorphs.ApplyAll(ctx, state);
            Plugin.Assets.NotifyHeadShapeChanged(ctx);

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
        }
    }

    private static async UniTask ApplyVanillaSelectionsAsync(CharacterCreator cc, VanillaCreatorSelection v)
    {
        try
        {
            var tpl = cc.Template;
            if (tpl == null) return;

            _fPresetData ??= AccessTools.Field(typeof(CharacterCreator), "_presetData");
            _fPresetIndex ??= AccessTools.Field(typeof(CharacterCreator), "_presetIndex");
            _fChangingLock ??= AccessTools.Field(typeof(CharacterCreator), "_changingLock");
            _mRefreshPreset ??= AccessTools.Method(typeof(CharacterCreator), "RefreshPreset");
            if (_fPresetData == null || _mRefreshPreset == null) return;

            // Wait briefly if CharacterCreator is mid-transition
            float waitStart = Time.unscaledTime;
            while (IsCreatorBusy(cc) && Time.unscaledTime - waitStart < 3f)
                await UniTask.Yield();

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
        if (previewFeatures == null || state == null) return;
        try
        {
            var ctx = TargetContext.FromBodyFeatures(previewFeatures);
            if (ctx == null || !ctx.IsValid)
            {
                await UniTask.Yield();
                ctx = TargetContext.FromBodyFeatures(previewFeatures);
                if (ctx == null || !ctx.IsValid) return;
            }

            // 1. Cheap per-instance CPU/material overrides (morph weights, custom assets, colors, overlays) — <0.1ms when cached
            Plugin.Morphs.ApplyAllToRoot(ctx.RootObject, state);
            Plugin.Assets.ApplySelectedToPreview(ctx, state);
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            if (state.FaceOverlays.Count > 0 || state.BodyOverlays.Count > 0)
                Plugin.Overlays.ApplyAll(ctx, state);

            // 2. Check whether any GPU vertex work is actually needed (skip entirely if empty or already cached in KandraGpu!)
            var head = ctx.FindHeadRenderer();
            var headMesh = head?.rendererData.mesh;
            bool needSculpt = Engines.SculptEngine.HasAnySculptDeltas(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
            bool needFace = HasActiveFaceMorphs(state) && headMesh != null && !Engines.KandraGpu.IsCached(headMesh);
            bool needBody = HasActiveBodyMorphs(state) && HasUncachedBodyMesh(ctx, head);

            if (!needSculpt && !needFace && !needBody)
                return;

            // Only wait for Kandra GPU registration when we actually need to upload uncached vertex buffers
            float deadline = Time.unscaledTime + 2.0f;
            while (!IsTargetReady(ctx, out _) && Time.unscaledTime < deadline)
            {
                await UniTask.Yield();
                ctx = TargetContext.FromBodyFeatures(previewFeatures);
                if (ctx == null || !ctx.IsValid) return;
            }

            if (needSculpt)
                Plugin.Sculpt.ApplyStateToTarget(ctx, state);
            if (needBody)
                Plugin.BodyMorphs.ApplyAll(ctx, state);
            if (needFace)
                Plugin.FaceMorphs.ApplyAll(ctx, state);
            if (needSculpt || needFace)
                Plugin.Assets.NotifyHeadShapeChanged(ctx);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[HeroApplier] ApplyToPreviewAsync failed: {ex.Message}");
        }
    }

    private static bool HasActiveFaceMorphs(RaceMenuState state)
    {
        if (state?.FaceMorphs == null || state.FaceMorphs.Count == 0) return false;
        foreach (var kv in state.FaceMorphs)
            if (Mathf.Abs(kv.Value) > 0.002f) return true;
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

    private static bool HasUncachedBodyMesh(TargetContext ctx, KandraRenderer head)
    {
        if (ctx?.Renderers == null) return false;
        foreach (var r in ctx.Renderers)
        {
            if (r == null || r == head || r.rendererData.mesh == null) continue;
            if (!Engines.KandraGpu.IsCached(r.rendererData.mesh)) return true;
        }
        return false;
    }

    public void SaveCurrentToCoSave()
    {
        string heroId = Plugin.CoSave.CurrentHeroKey;
        if (string.IsNullOrEmpty(heroId))
            heroId = Hero.Current?.ID ?? "default";
        Plugin.CoSave.SaveForSlot(Plugin.CoSave.CurrentSlotKey, heroId, Plugin.ActiveState);
    }
}
