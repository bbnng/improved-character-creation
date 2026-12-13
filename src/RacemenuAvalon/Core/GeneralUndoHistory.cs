using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Cysharp.Threading.Tasks;
using RacemenuAvalon.Engines;
using RacemenuAvalon.UI.Native;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>
/// Separate Ctrl+Z (Undo) / Ctrl+Shift+Z (Redo) history for all Character Creator edits
/// OUTSIDE of Sculpt mode (sliders, morphs, bones, colors, dye channels, overlays, custom assets,
/// and vanilla creator selections). Completely isolated from SculptEngine's vertex undo history.
/// </summary>
public sealed class GeneralUndoHistory
{
    private const int MaxUndoSteps = 50;
    private const float GestureSettleSeconds = 0.18f;

    private readonly Stack<RaceMenuState> _undoStack = new Stack<RaceMenuState>();
    private readonly Stack<RaceMenuState> _redoStack = new Stack<RaceMenuState>();

    private RaceMenuState _committedSnapshot;
    private int _committedSignature;
    private bool _initialized;

    private bool _dirty;
    private int _pendingSignature;
    private float _lastChangeTime;
    private bool _isRestoring;

    // NPC Editor studio only: the exact vanilla look (BodyFeatures copies) + sculpts belonging to each snapshot. An NPC's
    // look usually comes from its prefab / own BodyFeatures, which creator indices cannot express (index 0 = bald default).
    private sealed class NpcLookBox
    {
        public object Look;
        public Dictionary<string, SculptMeshDelta> Sculpts;
        public int SculptSig;
    }
    private ConditionalWeakTable<RaceMenuState, NpcLookBox> _npcLooks = new ConditionalWeakTable<RaceMenuState, NpcLookBox>();

    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public bool IsRestoring => _isRestoring;

    public void Reset()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _committedSnapshot = null;
        _committedSignature = 0;
        _initialized = false;
        _dirty = false;
        _pendingSignature = 0;
        _lastChangeTime = 0f;
        _isRestoring = false;
        _npcLooks = new ConditionalWeakTable<RaceMenuState, NpcLookBox>();
    }

    public void Tick(TargetContext ctx, RaceMenuState state, bool isBlocked)
    {
        if (isBlocked || _isRestoring || ctx == null || !ctx.IsValid || state == null)
            return;

        var cc = ctx.ActiveCreator;
        int sig = ComputeNonSculptSignature(state, cc);

        if (!_initialized)
        {
            _committedSnapshot = Snapshot(state, cc);
            _committedSignature = sig;
            _initialized = true;
            _dirty = false;
            return;
        }

        if (sig != _committedSignature)
        {
            if (!_dirty || sig != _pendingSignature)
            {
                _dirty = true;
                _pendingSignature = sig;
                _lastChangeTime = Time.unscaledTime;
            }

            // Coalesce continuous drags (sliders / HSV square) into one undo step after mouse release
            if (!Input.GetMouseButton(0) && (Time.unscaledTime - _lastChangeTime) >= GestureSettleSeconds)
            {
                CommitCurrent(state, cc, sig);
            }
        }
        else
        {
            _dirty = false;
            RefreshBaselineSculpts(state);
        }
    }

    private void CommitCurrent(RaceMenuState state, CharacterCreator cc, int sig)
    {
        if (_committedSnapshot != null)
            PushCapped(_undoStack, _committedSnapshot);
        _redoStack.Clear();
        _committedSnapshot = Snapshot(state, cc);
        _committedSignature = sig;
        _dirty = false;
    }

    private static void PushCapped(Stack<RaceMenuState> stack, RaceMenuState snap)
    {
        stack.Push(snap);
        if (stack.Count > MaxUndoSteps)
        {
            var list = new List<RaceMenuState>(stack);
            list.RemoveAt(list.Count - 1);
            stack.Clear();
            for (int i = list.Count - 1; i >= 0; i--)
                stack.Push(list[i]);
        }
    }

    public async UniTask UndoAsync(TargetContext ctx, NativeRaceMenuHost owner)
    {
        if (_isRestoring || ctx == null || !ctx.IsValid || Plugin.ActiveState == null)
            return;

        var cc = ctx.ActiveCreator;
        var state = Plugin.ActiveState;

        // If user hit Ctrl+Z immediately after a gesture before the settle timer fired, flush it first
        if (_initialized)
        {
            int curSig = ComputeNonSculptSignature(state, cc);
            if (_dirty || curSig != _committedSignature)
                CommitCurrent(state, cc, curSig);
        }

        if (_undoStack.Count == 0)
        {
            owner?.ShowToast("Nothing to undo", 1.0f);
            return;
        }

        var currentSnap = Snapshot(state, cc);
        var targetSnap = _undoStack.Pop();
        PushCapped(_redoStack, currentSnap);

        await RestoreSnapshotAsync(ctx, owner, currentSnap, targetSnap, "Undo");
    }

    public async UniTask RedoAsync(TargetContext ctx, NativeRaceMenuHost owner)
    {
        if (_isRestoring || ctx == null || !ctx.IsValid || Plugin.ActiveState == null)
            return;

        if (_redoStack.Count == 0)
        {
            owner?.ShowToast("Nothing to redo", 1.0f);
            return;
        }

        var cc = ctx.ActiveCreator;
        var state = Plugin.ActiveState;
        var currentSnap = Snapshot(state, cc);
        var targetSnap = _redoStack.Pop();
        PushCapped(_undoStack, currentSnap);

        await RestoreSnapshotAsync(ctx, owner, currentSnap, targetSnap, "Redo");
    }

    private async UniTask RestoreSnapshotAsync(
        TargetContext ctx,
        NativeRaceMenuHost owner,
        RaceMenuState previousSnap,
        RaceMenuState targetSnap,
        string toastLabel)
    {
        _isRestoring = true;
        try
        {
            owner?.ColorPopover?.Close();

            bool vanillaChanged = !VanillaEquals(previousSnap.Vanilla, targetSnap.Vanilla);
            bool assetsChanged = !AssetsEquals(previousSnap.Assets, targetSnap.Assets);

            // NPC Editor studio: the vanilla look is restored from the exact BodyFeatures snapshot of that step, never
            // re-derived from creator indices (an NPC's original hair / face / skin is not a creator index).
            var studioCc = ctx.ActiveCreator;
            var targetBox = NpcLookOf(targetSnap);
            var previousBox = NpcLookOf(previousSnap);
            bool npcLook = targetBox?.Look != null && studioCc != null && !studioCc.HasBeenDiscarded &&
                           Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(studioCc);
            bool npcLookChanged = false;
            if (npcLook)
            {
                npcLookChanged = vanillaChanged || previousBox?.Look == null || Plugin.NpcAddon.StudioLooksDiffer(previousBox.Look, targetBox.Look);
                vanillaChanged = false;
            }

            // Preserve live Sculpt deltas — general undo/redo is completely unrelated to sculpt mode
            CopyNonSculptInto(targetSnap, Plugin.ActiveState);
            // ...except across an NPC look change (preset load / reset): the sculpts of that step belong to that look
            if (npcLookChanged && targetBox.Sculpts != null && targetBox.SculptSig != SculptSignature(Plugin.ActiveState.Sculpts))
                Plugin.ActiveState.Sculpts = CloneSculpts(targetBox.Sculpts);
            // Creator tattoo index follows the restored active slot BEFORE the composite is re-applied
            TattooSlots.SyncCreatorIndices(ctx, Plugin.ActiveState);

            if (npcLookChanged)
            {
                await Plugin.NpcAddon.RestoreStudioLookAsync(studioCc, targetBox.Look);
                ctx.Refresh();
                if (!ctx.IsValid) return;
            }

            if (npcLookChanged || (npcLook && assetsChanged))
            {
                if (assetsChanged && previousSnap.Assets != null && targetSnap.Assets != null)
                {
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.HairAssetId, targetSnap.Assets.HairAssetId, CustomAssetCategory.Hair);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BeardAssetId, targetSnap.Assets.BeardAssetId, CustomAssetCategory.Beard);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.EyeTextureId, targetSnap.Assets.EyeTextureId, CustomAssetCategory.Eyes);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.EyebrowAssetId, targetSnap.Assets.EyebrowAssetId, CustomAssetCategory.Eyebrows);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.FaceSkinAssetId, targetSnap.Assets.FaceSkinAssetId, CustomAssetCategory.FaceSkin);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BodySkinAssetId, targetSnap.Assets.BodySkinAssetId, CustomAssetCategory.BodySkin);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.FaceTattooAssetId, targetSnap.Assets.FaceTattooAssetId, CustomAssetCategory.FaceTattoo);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BodyTattooAssetId, targetSnap.Assets.BodyTattooAssetId, CustomAssetCategory.BodyTattoo);
                }
                if (!npcLookChanged)
                    RevertDisabledColors(ctx, previousSnap.Colors, Plugin.ActiveState.Colors);
                // The restored vanilla parts re-spawned: custom parts (hair, skins, ...) are re-asserted on top of them
                await Plugin.Applier.ApplyAllAsync(ctx, Plugin.ActiveState, includeAssets: true, isPresetLoad: false);
                ctx.Refresh();
                if (ctx.IsValid)
                    Plugin.Morphs.ApplyAll(ctx, Plugin.ActiveState, resetUnspecified: true); // dropped morph keys -> restored look's weights
                if (owner != null)
                    RefreshOwnerUI(owner);
            }
            else if (vanillaChanged || assetsChanged)
            {
                // When undoing/redoing a custom asset back to vanilla ("") without a vanilla preset reload,
                // explicitly remove the old custom part first so ApplyAllAsync doesn't skip the empty ID!
                if (assetsChanged && !vanillaChanged && previousSnap.Assets != null && targetSnap.Assets != null)
                {
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.HairAssetId, targetSnap.Assets.HairAssetId, CustomAssetCategory.Hair);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BeardAssetId, targetSnap.Assets.BeardAssetId, CustomAssetCategory.Beard);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.EyeTextureId, targetSnap.Assets.EyeTextureId, CustomAssetCategory.Eyes);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.EyebrowAssetId, targetSnap.Assets.EyebrowAssetId, CustomAssetCategory.Eyebrows);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.FaceSkinAssetId, targetSnap.Assets.FaceSkinAssetId, CustomAssetCategory.FaceSkin);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BodySkinAssetId, targetSnap.Assets.BodySkinAssetId, CustomAssetCategory.BodySkin);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.FaceTattooAssetId, targetSnap.Assets.FaceTattooAssetId, CustomAssetCategory.FaceTattoo);
                    await RemoveClearedCustomAssetAsync(ctx, previousSnap.Assets.BodyTattooAssetId, targetSnap.Assets.BodyTattooAssetId, CustomAssetCategory.BodyTattoo);
                }
                await Plugin.Applier.ApplyAllAsync(ctx, Plugin.ActiveState, includeAssets: assetsChanged, isPresetLoad: vanillaChanged);
                if (!vanillaChanged && owner != null)
                    RefreshOwnerUI(owner);
            }
            else
            {
                // Fast synchronous path: zero reload flicker for sliders, colors, bones, overlays
                ApplyFastNonAssetChanges(ctx, previousSnap.Colors, Plugin.ActiveState);
                if (owner != null)
                    RefreshOwnerUI(owner);
            }

            // Re-sync committed baseline after restore so we never record the restore itself as a new edit
            var cc = ctx.ActiveCreator;
            _committedSnapshot = Snapshot(Plugin.ActiveState, cc);
            _committedSignature = ComputeNonSculptSignature(Plugin.ActiveState, cc);
            _initialized = true;
            _dirty = false;

            owner?.ShowToast(toastLabel, 1.0f);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[GeneralUndo] {toastLabel} failed: {ex}");
        }
        finally
        {
            _isRestoring = false;
        }
    }

    private static void RefreshOwnerUI(NativeRaceMenuHost owner)
    {
        if (owner.ActiveCustomTab != CustomCreatorTab.None)
            owner.RebuildCustomTabContent(saveScrollFirst: true);
        else
            owner.RefreshActiveVanillaTabIfOpen();
    }

    public static void RevertDisabledColors(TargetContext ctx, ColorProfile prevColors, ColorProfile curColors)
    {
        if (ctx == null || prevColors == null || curColors == null) return;
        if (prevColors.SkinColorEnabled && !curColors.SkinColorEnabled)
            ctx.Features?.SkinColor?.Spawn();

        bool prevBrowActive = prevColors.EyebrowColorEnabled || (prevColors.SyncEyebrowToHair && prevColors.HairColor.Enabled);
        bool curBrowActive = curColors.EyebrowColorEnabled || (curColors.SyncEyebrowToHair && curColors.HairColor.Enabled);
        if (prevBrowActive && !curBrowActive)
            ctx.Features?.Eyebrows?.Spawn();

        if (prevColors.HairColor.Enabled && !curColors.HairColor.Enabled)
            RestoreVanillaHairOrBeard(ctx, isBeard: false);

        bool prevBeardActive = prevColors.BeardColor.Enabled || (prevColors.SyncBeardToHair && prevColors.HairColor.Enabled);
        bool curBeardActive = curColors.BeardColor.Enabled || (curColors.SyncBeardToHair && curColors.HairColor.Enabled);
        if (prevBeardActive && !curBeardActive)
            RestoreVanillaHairOrBeard(ctx, isBeard: true);

        if (prevColors.FaceTattooColor.Enabled && !curColors.FaceTattooColor.Enabled)
            ctx.Features?.FaceTattoo?.Spawn();

        if (prevColors.BodyTattooColor.Enabled && !curColors.BodyTattooColor.Enabled)
            ctx.Features?.BodyTattoo?.Spawn();
    }

    private static void ApplyFastNonAssetChanges(TargetContext ctx, ColorProfile prevColors, RaceMenuState state)
    {
        // Revert any color overrides that transitioned from Enabled -> Disabled
        RevertDisabledColors(ctx, prevColors, state.Colors);

        Plugin.Morphs.ApplyAll(ctx, state, resetUnspecified: true);
        Plugin.Bones.ApplyBodyFatBlendshape(ctx, state.BodyFat);
        Plugin.Colors.ApplyAll(ctx, state.Colors);
        Plugin.Colors.ApplyEyeShaderParams(ctx, state.Colors, forceApply: true);
        Plugin.Overlays.ApplyAll(ctx, state);
        Plugin.Bones.ApplyTransformsToSkeleton();
        Plugin.BodyMorphs.ApplyAll(ctx, state);
        Plugin.FaceMorphs.ApplyAll(ctx, state);
    }

    private static void RestoreVanillaHairOrBeard(TargetContext ctx, bool isBeard)
    {
        Plugin.Colors?.RevertHairOrBeardColor(ctx, isBeard);
    }

    /// <summary>A non-sculpt snapshot; inside an NPC studio it also carries the exact vanilla look and the sculpts.</summary>
    private RaceMenuState Snapshot(RaceMenuState state, CharacterCreator cc)
    {
        var snap = CloneNonSculpt(state, cc);
        object look = null;
        try
        {
            if (cc != null && !cc.HasBeenDiscarded && Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(cc))
                look = Plugin.NpcAddon.CaptureStudioLook(cc);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[GeneralUndo] Capturing the NPC studio look failed: {ex.Message}");
        }
        if (look != null)
        {
            _npcLooks.Add(snap, new NpcLookBox
            {
                Look = look,
                Sculpts = CloneSculpts(state.Sculpts),
                SculptSig = SculptSignature(state.Sculpts)
            });
        }
        return snap;
    }

    private NpcLookBox NpcLookOf(RaceMenuState snap) =>
        snap != null && _npcLooks.TryGetValue(snap, out var box) ? box : null;

    /// <summary>
    /// Sculpt strokes are synced into the state at stroke end but never commit a general undo step: keep the committed
    /// baseline's sculpts current, so undoing a later NPC preset load returns to the sculpts that were really there.
    /// </summary>
    private void RefreshBaselineSculpts(RaceMenuState state)
    {
        var box = NpcLookOf(_committedSnapshot);
        if (box == null || state == null) return;
        int sig = SculptSignature(state.Sculpts);
        if (sig == box.SculptSig) return;
        box.Sculpts = CloneSculpts(state.Sculpts);
        box.SculptSig = sig;
    }

    private static Dictionary<string, SculptMeshDelta> CloneSculpts(Dictionary<string, SculptMeshDelta> src)
    {
        var copy = new Dictionary<string, SculptMeshDelta>(StringComparer.Ordinal);
        if (src == null) return copy;
        foreach (var kv in src)
            if (kv.Value != null) copy[kv.Key] = kv.Value.Clone();
        return copy;
    }

    private static int SculptSignature(Dictionary<string, SculptMeshDelta> sculpts)
    {
        if (sculpts == null || sculpts.Count == 0) return 0;
        unchecked
        {
            int h = 0;
            foreach (var kv in sculpts)
            {
                var d = kv.Value;
                if (d?.VertexDeltas == null) continue;
                float sum = 0f;
                foreach (var v in d.VertexDeltas)
                    sum += v.Key * 0.0001f + v.Value.x * 3f + v.Value.y * 5f + v.Value.z * 7f;
                h ^= HashStr(kv.Key) * 397 ^ d.VertexDeltas.Count * 31 ^ Mathf.RoundToInt(sum * 100000f);
            }
            return h;
        }
    }

    private static RaceMenuState CloneNonSculpt(RaceMenuState src, CharacterCreator cc)
    {
        var clone = new RaceMenuState
        {
            FormatVersion = src.FormatVersion,
            PresetName = src.PresetName,
            Author = src.Author,
            CreatedUtc = src.CreatedUtc,
            CharacterName = src.CharacterName,
            Vanilla = CaptureVanillaLive(src.Vanilla, cc),
            Assets = (src.Assets ?? new AssetSelections()).Clone(),
            Colors = (src.Colors ?? new ColorProfile()).Clone(),
            OverallHeight = src.OverallHeight,
            BodyFat = src.BodyFat,
            GlutesSize = src.GlutesSize,
            DeltoidSize = src.DeltoidSize,
            UpperTorsoSize = src.UpperTorsoSize,
            ChestBustSize = src.ChestBustSize
        };

        if (src.Morphs != null)
            foreach (var kv in src.Morphs) clone.Morphs[kv.Key] = kv.Value;

        if (src.BoneTransforms != null)
            foreach (var kv in src.BoneTransforms) if (kv.Value != null) clone.BoneTransforms[kv.Key] = kv.Value.Clone();

        if (src.MuscleMorphs != null)
            foreach (var kv in src.MuscleMorphs) if (kv.Value != null) clone.MuscleMorphs[kv.Key] = kv.Value.Clone();

        if (src.FaceMorphs != null)
            foreach (var kv in src.FaceMorphs) clone.FaceMorphs[kv.Key] = kv.Value;

        if (src.FaceOverlays != null)
            foreach (var layer in src.FaceOverlays) if (layer != null) clone.FaceOverlays.Add(layer.Clone());

        if (src.BodyOverlays != null)
            foreach (var layer in src.BodyOverlays) if (layer != null) clone.BodyOverlays.Add(layer.Clone());

        // Sculpts intentionally omitted so SculptEngine undo/redo stays completely independent
        return clone;
    }

    private static void CopyNonSculptInto(RaceMenuState src, RaceMenuState dst)
    {
        dst.Vanilla = (src.Vanilla ?? new VanillaCreatorSelection()).Clone();
        dst.Assets = (src.Assets ?? new AssetSelections()).Clone();
        dst.Colors = (src.Colors ?? new ColorProfile()).Clone();
        dst.OverallHeight = src.OverallHeight;
        dst.BodyFat = src.BodyFat;
        dst.GlutesSize = src.GlutesSize;
        dst.DeltoidSize = src.DeltoidSize;
        dst.UpperTorsoSize = src.UpperTorsoSize;
        dst.ChestBustSize = src.ChestBustSize;

        dst.Morphs.Clear();
        foreach (var kv in src.Morphs) dst.Morphs[kv.Key] = kv.Value;

        dst.BoneTransforms.Clear();
        foreach (var kv in src.BoneTransforms) dst.BoneTransforms[kv.Key] = kv.Value.Clone();

        dst.MuscleMorphs.Clear();
        foreach (var kv in src.MuscleMorphs) dst.MuscleMorphs[kv.Key] = kv.Value.Clone();

        dst.FaceMorphs ??= new Dictionary<string, float>(StringComparer.Ordinal);
        dst.FaceMorphs.Clear();
        foreach (var kv in src.FaceMorphs) dst.FaceMorphs[kv.Key] = kv.Value;

        dst.FaceOverlays.Clear();
        foreach (var layer in src.FaceOverlays) dst.FaceOverlays.Add(layer.Clone());

        dst.BodyOverlays.Clear();
        foreach (var layer in src.BodyOverlays) dst.BodyOverlays.Add(layer.Clone());
    }

    private static VanillaCreatorSelection CaptureVanillaLive(VanillaCreatorSelection fallback, CharacterCreator cc)
    {
        if (cc != null && !cc.HasBeenDiscarded)
        {
            return new VanillaCreatorSelection
            {
                Captured = true,
                Gender = cc.GetGenderIndex(),
                BodyNormals = cc.GetBodyNormalsIndex(),
                SkinColor = cc.GetSkinColorIndex(),
                HeadShape = cc.GetHeadShapeIndex(),
                FaceSkin = cc.GetFaceSkinIndex(),
                Eyebrow = cc.GetEyebrowIndex(),
                EyeColor = cc.GetEyeColorIndex(),
                Hair = cc.GetHairIndex(),
                HairColor = cc.GetHairColorIndex(),
                Beard = cc.GetBeardIndex(),
                BeardColor = cc.GetBeardColorIndex(),
                FaceTattoo = cc.GetFaceTattooIndex(),
                FaceTattooColor = cc.GetFaceTattooColorIndex(),
                BodyTattoo = cc.GetBodyTattooIndex(),
                BodyTattooColor = cc.GetBodyTattooColorIndex()
            };
        }
        return (fallback ?? new VanillaCreatorSelection()).Clone();
    }

    private static bool VanillaEquals(VanillaCreatorSelection a, VanillaCreatorSelection b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        return a.Captured == b.Captured &&
               a.Gender == b.Gender &&
               a.BodyNormals == b.BodyNormals &&
               a.SkinColor == b.SkinColor &&
               a.HeadShape == b.HeadShape &&
               a.FaceSkin == b.FaceSkin &&
               a.Eyebrow == b.Eyebrow &&
               a.EyeColor == b.EyeColor &&
               a.Hair == b.Hair &&
               a.HairColor == b.HairColor &&
               a.Beard == b.Beard &&
               a.BeardColor == b.BeardColor &&
               // Face / body tattoo indices only mirror the active tattoo slot (TattooSlots.SyncCreatorIndex): the slots
               // themselves are undone through FaceOverlays / BodyOverlays, so these never force a vanilla reload.
               a.FaceTattooColor == b.FaceTattooColor &&
               a.BodyTattooColor == b.BodyTattooColor;
    }

    private static async UniTask RemoveClearedCustomAssetAsync(TargetContext ctx, string prevId, string nextId, CustomAssetCategory cat)
    {
        if (!string.IsNullOrEmpty(prevId) && string.IsNullOrEmpty(nextId))
            await Plugin.Assets.RemoveCustomAsync(ctx, Plugin.ActiveState, cat);
    }

    private static bool AssetsEquals(AssetSelections a, AssetSelections b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        return a.GenderIndex == b.GenderIndex &&
               a.AllowCrossGender == b.AllowCrossGender &&
               string.Equals(a.HairAssetId, b.HairAssetId, StringComparison.Ordinal) &&
               string.Equals(a.BeardAssetId, b.BeardAssetId, StringComparison.Ordinal) &&
               string.Equals(a.EyeTextureId, b.EyeTextureId, StringComparison.Ordinal) &&
               string.Equals(a.EyebrowAssetId, b.EyebrowAssetId, StringComparison.Ordinal) &&
               string.Equals(a.FaceSkinAssetId, b.FaceSkinAssetId, StringComparison.Ordinal) &&
               string.Equals(a.BodySkinAssetId, b.BodySkinAssetId, StringComparison.Ordinal) &&
               string.Equals(a.BodyNormalAssetId, b.BodyNormalAssetId, StringComparison.Ordinal) &&
               string.Equals(a.FaceTattooAssetId, b.FaceTattooAssetId, StringComparison.Ordinal) &&
               string.Equals(a.BodyTattooAssetId, b.BodyTattooAssetId, StringComparison.Ordinal);
    }

    private static int ComputeNonSculptSignature(RaceMenuState s, CharacterCreator cc)
    {
        unchecked
        {
            int h = 17;

            // Live vanilla selections
            if (cc != null && !cc.HasBeenDiscarded)
            {
                h = h * 31 + cc.GetGenderIndex();
                h = h * 31 + cc.GetBodyNormalsIndex();
                h = h * 31 + cc.GetSkinColorIndex();
                h = h * 31 + cc.GetHeadShapeIndex();
                h = h * 31 + cc.GetFaceSkinIndex();
                h = h * 31 + cc.GetEyebrowIndex();
                h = h * 31 + cc.GetEyeColorIndex();
                h = h * 31 + cc.GetHairIndex();
                h = h * 31 + cc.GetHairColorIndex();
                h = h * 31 + cc.GetBeardIndex();
                h = h * 31 + cc.GetBeardColorIndex();
                // (face / body tattoo indices follow the active tattoo slot - switching slots is not an edit)
                h = h * 31 + cc.GetFaceTattooColorIndex();
                h = h * 31 + cc.GetBodyTattooColorIndex();
            }

            // Custom assets
            var a = s.Assets;
            if (a != null)
            {
                h = h * 31 + a.GenderIndex;
                h = h * 31 + (a.AllowCrossGender ? 1 : 0);
                h = h * 31 + HashStr(a.HairAssetId);
                h = h * 31 + HashStr(a.BeardAssetId);
                h = h * 31 + HashStr(a.EyeTextureId);
                h = h * 31 + HashStr(a.EyebrowAssetId);
                h = h * 31 + HashStr(a.FaceSkinAssetId);
                h = h * 31 + HashStr(a.BodySkinAssetId);
                h = h * 31 + HashStr(a.BodyNormalAssetId);
                h = h * 31 + HashStr(a.FaceTattooAssetId);
                h = h * 31 + HashStr(a.BodyTattooAssetId);
            }

            // Scalar proportions
            h = h * 31 + HashFloat(s.OverallHeight);
            h = h * 31 + HashFloat(s.BodyFat);
            h = h * 31 + HashFloat(s.GlutesSize);
            h = h * 31 + HashFloat(s.DeltoidSize);
            h = h * 31 + HashFloat(s.UpperTorsoSize);
            h = h * 31 + HashFloat(s.ChestBustSize);

            // Colors
            var c = s.Colors;
            if (c != null)
            {
                h = h * 31 + (c.SkinColorEnabled ? 1 : 0);
                h = h * 31 + HashCol(c.SkinColor);
                h = h * 31 + (c.EyeColorEnabled ? 1 : 0);
                h = h * 31 + HashCol(c.EyeColor);
                h = h * 31 + HashFloat(c.EyeEmissive);
                h = h * 31 + HashFloat(c.IrisSize);
                h = h * 31 + HashFloat(c.PupilSize);
                h = h * 31 + HashFloat(c.LimbalRingSize);
                h = h * 31 + HashFloat(c.LimbalRingIntensity);
                h = h * 31 + (c.EyebrowColorEnabled ? 1 : 0);
                h = h * 31 + HashCol(c.EyebrowColor);
                h = h * 31 + (c.SyncEyebrowToHair ? 1 : 0);
                h = h * 31 + (c.SyncDyeChannelsToHair ? 1 : 0);
                h = h * 31 + (c.SyncBeardToHair ? 1 : 0);
                h = h * 31 + HashHair(c.HairColor);
                h = h * 31 + HashHair(c.BeardColor);
                h = h * 31 + HashTattoo(c.FaceTattooColor);
                h = h * 31 + HashTattoo(c.BodyTattooColor);
            }

            // Order-independent XOR/sum hashing for dictionaries so key iteration order never causes drift
            int dictH = 0;
            if (s.Morphs != null)
                foreach (var kv in s.Morphs)
                    dictH ^= HashStr(kv.Key) * 397 ^ HashFloat(kv.Value);
            h = h * 31 + dictH;

            int faceH = 0;
            if (s.FaceMorphs != null)
                foreach (var kv in s.FaceMorphs)
                    faceH ^= HashStr(kv.Key) * 397 ^ HashFloat(kv.Value);
            h = h * 31 + faceH;

            int boneH = 0;
            if (s.BoneTransforms != null)
                foreach (var kv in s.BoneTransforms)
                {
                    var b = kv.Value;
                    int bh = HashVec(b.PositionOffset) * 31 + HashVec(b.RotationOffset);
                    bh = bh * 31 + HashVec(b.Scale);
                    boneH ^= HashStr(kv.Key) * 397 ^ bh;
                }
            h = h * 31 + boneH;

            int musH = 0;
            if (s.MuscleMorphs != null)
                foreach (var kv in s.MuscleMorphs)
                {
                    var m = kv.Value;
                    int mh = HashFloat(m.Size) * 31 + HashFloat(m.Width);
                    mh = mh * 31 + HashFloat(m.Depth);
                    mh = mh * 31 + HashFloat(m.Lift);
                    musH ^= HashStr(kv.Key) * 397 ^ mh;
                }
            h = h * 31 + musH;

            h = h * 31 + HashOverlays(s.FaceOverlays);
            h = h * 31 + HashOverlays(s.BodyOverlays);
            return h;
        }
    }

    private static int HashStr(string s) => string.IsNullOrEmpty(s) ? 0 : StringComparer.Ordinal.GetHashCode(s);
    private static int HashFloat(float v) => Mathf.RoundToInt(v * 10000f);
    private static int HashVec(SerializableVector3 v) => unchecked((HashFloat(v.x) * 31 + HashFloat(v.y)) * 31 + HashFloat(v.z));
    private static int HashCol(SerializableColor c) => unchecked(((HashFloat(c.r) * 31 + HashFloat(c.g)) * 31 + HashFloat(c.b)) * 31 + HashFloat(c.a));

    private static int HashHair(HairColorOverride hc)
    {
        if (hc == null) return 0;
        unchecked
        {
            int h = hc.Enabled ? 1 : 0;
            h = h * 31 + HashCol(hc.DiffuseColor);
            h = h * 31 + HashFloat(hc.DiffuseStrength);
            h = h * 31 + HashCol(hc.RootColor);
            h = h * 31 + HashCol(hc.EndColor);
            h = h * 31 + HashCol(hc.HighlightAColor);
            h = h * 31 + HashCol(hc.HighlightBColor);
            h = h * 31 + HashCol(hc.SpecularTint);
            h = h * 31 + HashCol(hc.ScalpColor);
            return h;
        }
    }

    private static int HashTattoo(TattooColorOverride tc)
    {
        if (tc == null) return 0;
        unchecked
        {
            int h = tc.Enabled ? 1 : 0;
            h = h * 31 + HashCol(tc.ColorA);
            h = h * 31 + HashCol(tc.ColorB);
            h = h * 31 + HashCol(tc.ColorC);
            h = h * 31 + HashCol(tc.ColorD);
            h = h * 31 + HashFloat(tc.EmissiveA);
            h = h * 31 + HashFloat(tc.EmissiveB);
            h = h * 31 + HashFloat(tc.EmissiveC);
            h = h * 31 + HashFloat(tc.EmissiveD);
            return h;
        }
    }

    private static int HashOverlays(List<OverlayLayer> layers)
    {
        if (layers == null) return 0;
        unchecked
        {
            int h = layers.Count;
            for (int i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                if (l == null) continue;
                h = h * 31 + l.SlotIndex;
                h = h * 31 + (l.Enabled ? 1 : 0);
                h = h * 31 + HashStr(l.AssetId);
                h = h * 31 + HashCol(l.Color);
                h = h * 31 + HashFloat(l.Opacity);
                h = h * 31 + HashFloat(l.Emissive);
                h = h * 31 + (int)l.BlendMode;
                h = h * 31 + HashFloat(l.OffsetX);
                h = h * 31 + HashFloat(l.OffsetY);
                h = h * 31 + HashFloat(l.ScaleX);
                h = h * 31 + HashFloat(l.ScaleY);
                h = h * 31 + HashFloat(l.Rotation);
            }
            return h;
        }
    }
}
