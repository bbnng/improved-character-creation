#if IL2CPP
extern alias il2cppunitask;
#endif
using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Managers;
using Awaken.TG.Assets;
using Awaken.TG.Graphics.Cutscenes;
using Awaken.TG.MVC;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Character.Features.Config;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Awaken.TG.Main.Saving;
using Awaken.TG.Main.Saving.SaveSlots;
using Awaken.TG.Main.UI.HeroRendering;
using HarmonyLib;
using RacemenuAvalon.Engines;
using UnityEngine;
using UnityEngine.Rendering;

namespace RacemenuAvalon.Core;

/// <summary>
/// Harmony patches integrating RaceMenu Avalon cleanly into Fall of Avalon's
/// save/load pipeline, body reloads, blendshapes, and native CharacterCreator lifecycle.
/// </summary>
internal static class HarmonyPatches
{
    public static void Install(Harmony harmony)
    {
        // 1. Co-save on real game Save (CaptureSlotInfo runs ONLY after SavePostpone + TrySerialize + BeginSaving succeed)
        TryPatch(harmony,
            AccessTools.Method(typeof(SaveSlot), nameof(SaveSlot.CaptureSlotInfo)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(SaveSlot_CaptureSlotInfo_Prefix)));

        // 2. Co-save restore on game Load (Prefix captures CanLoad so refused loads never wipe ActiveState)
        TryPatch(harmony,
            AccessTools.Method(typeof(LoadSave), nameof(LoadSave.Load), new[] { typeof(SaveSlot), typeof(string) }),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(LoadSave_Load_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(LoadSave_Load_Postfix)));

        // 3. Re-apply RaceMenu customizations whenever Hero's BodyFeatures shows
        TryPatch(harmony,
            AccessTools.Method(typeof(BodyFeatures), nameof(BodyFeatures.Show)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BodyFeatures_Show_Postfix)));

        // 3a. Preserve active GeneralBodyState (e.g. prologue Red Death skin) across F8 showracemenu exit (ActualSaveAndClose).
        //     Vanilla VHeroController.LoadBodyPrefab() calls HeroPerspectiveChanged(), which wipes _bodyState = None.
        //     Only suppress it during F8 exit (not initial save load, where face RedDeath materials can still be unloaded).
        TryPatch(harmony,
            AccessTools.Method(typeof(BodyFeatures), nameof(BodyFeatures.HeroPerspectiveChanged)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BodyFeatures_HeroPerspectiveChanged_Prefix)));

        // 3a-ii. Safety guard: never let a null material reach KandraRenderer.UseOriginalMaterial(int, Material),
        //        which would blank the face submesh and throw inside BodyFeatures.ShowTaskInternal before Hair spawns.
        TryPatch(harmony,
            AccessTools.Method(typeof(KandraRenderer), nameof(KandraRenderer.UseOriginalMaterial), new[] { typeof(int), typeof(Material) }),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(KandraRenderer_UseOriginalMaterial_Prefix)));

        // 3b. Apply full RaceMenu profile (face morphs, sculpts, colors, overlays, body morphs) to Inventory/Sheet previews
        TryPatch(harmony,
            AccessTools.Method(typeof(VHeroRendererBase), nameof(VHeroRendererBase.ShowBody)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VHeroRendererBase_ShowBody_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(HeroRendererBase), nameof(HeroRendererBase.ShowBody)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(HeroRendererBase_ShowBody_Postfix)));

        // 4. Preserve extended morph weights when vanilla BlendShapesFeature spawns
        TryPatch(harmony,
            AccessTools.Method(typeof(BlendShapesFeature), nameof(BlendShapesFeature.Spawn)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BlendShapesFeature_Spawn_Postfix)));

        // 5. Persist RaceMenu state & detach UI when CharacterCreator finishes (or hand off to NPC Editor add-on)
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SaveAndClose)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SaveAndClose_Prefix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), "ActualSaveAndClose"),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_ActualSaveAndClose_Prefix)));

        // 5b. When CharacterCreator is opened for an NPC, load that NPC's equipped clothes instead of Hero's armor!
        TryPatch(harmony,
            AccessTools.Method(typeof(CustomHeroClothes), nameof(CustomHeroClothes.LoadEquipped)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CustomHeroClothes_LoadEquipped_Prefix)));
        // NPC Editor studio: the Hero body prefab's CharacterDefaultClothes (bra + pants) must not be put on an NPC
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterDefaultClothes), nameof(CharacterDefaultClothes.AddTo)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterDefaultClothes_AddTo_Prefix)));

        // 6. Attach native uGUI after CharacterCreator.OnFullyInitialized completes (View, Tabs & Body tab are all live).
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), "OnFullyInitialized"),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_OnFullyInitialized_Postfix)));

        // 7. Inject RaceMenu extensions seamlessly into vanilla Body, Face, Hair, and Tattoos tabs
        TryPatch(harmony,
            AccessTools.Method(typeof(VCharacterCreatorBody), "OnFullyInitialized"),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VCharacterCreatorTab_OnFullyInitialized_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(VCharacterCreatorFace), "OnFullyInitialized"),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VCharacterCreatorTab_OnFullyInitialized_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(VCharacterCreatorHair), "OnFullyInitialized"),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VCharacterCreatorTab_OnFullyInitialized_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(VCharacterCreatorTattoo), "OnFullyInitialized"),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VCharacterCreatorTab_OnFullyInitialized_Postfix)));

        // 8. Reset Face morphs & sculpts when user picks a different vanilla Face / Preset / Gender / Randomize.
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetHeadShapeIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetHeadShapeIndex_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetHeadShapeIndex_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetPresetIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetPresetIndex_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_HeadChanged_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetGenderIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetGenderIndex_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_HeadChanged_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.RandomizePreset)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_PresetOrGender_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_HeadChanged_Postfix)));

        // 9. Re-apply custom tattoo colors when a tattoo pattern spawns with a real mask
        TryPatch(harmony,
            AccessTools.Method(typeof(TattooFeature), "ApplyModifications", new[] { typeof(Material), typeof(KandraRenderer) }),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(TattooFeature_ApplyModifications_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(TattooFeature_ApplyModifications_Postfix)));

        // 9b. Re-apply custom eye color / glow + Iris/Pupil/Limbal shader overrides whenever vanilla EyeColorFeature modifies the eye material
        TryPatch(harmony,
            AccessTools.Method(typeof(EyeColorFeature), "ApplyModifications", new[] { typeof(Material), typeof(KandraRenderer) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(EyeColorFeature_ApplyModifications_Postfix)));

        // 10. Re-apply custom hair/beard colors when hair or beard changes mesh
        TryPatch(harmony,
            AccessTools.Method(typeof(BodyFeatures), nameof(BodyFeatures.AddHairFeature), new[] { typeof(HairController) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BodyFeatures_AddHairFeature_Postfix)));

        // 10b. Keep the creator camera's zoom across tab switches: kill vanilla's per-tab camera tween once our controller owns the camera
        TryPatch(harmony,
            AccessTools.Method(typeof(Awaken.TG.Main.UI.RawImageRendering.VHeroRenderer), nameof(Awaken.TG.Main.UI.RawImageRendering.VHeroRenderer.SetViewTarget),
                new[] { typeof(Awaken.TG.Main.UI.RawImageRendering.HeroRenderer.Target), typeof(bool) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(VHeroRenderer_SetViewTarget_Postfix)));

        // 11. Hide Fall of Avalon's custom OS cursor cleanly during Active Sculpt Mode (game's ProcessEndFrame otherwise forces Cursor.visible=true every frame!)
        var cursorType = AccessTools.TypeByName("Awaken.TG.Main.UI.Cursors.Cursor");
        if (cursorType != null)
        {
            TryPatch(harmony,
                AccessTools.Method(cursorType, "ProcessEndFrame"),
                prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(GameCursor_ProcessEndFrame_Prefix)));
        }

        // 11b. The game's UI dispatcher hands a click to EVERY handler under the pointer (it raycasts through our UI),
        // so a click on the colour popover card would also press whatever game button sits behind it.
        var rayHandlerType = AccessTools.TypeByName("Awaken.TG.MVC.UI.Sources.RaycastHandlerSource");
        if (rayHandlerType != null)
        {
            TryPatch(harmony,
                AccessTools.Method(rayHandlerType, "ProvideHandlers"),
                prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(RaycastHandlerSource_ProvideHandlers_Prefix)));
        }

        // 12. True Kandra affine bone scaling (PreLateUpdate before Kandra reads transforms + bypass .orthonormal() before GPU upload!)
        TryPatch(harmony,
            AccessTools.Method(typeof(RigManager), nameof(RigManager.CollectBoneMatrices)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(RigManager_CollectBoneMatrices_Prefix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(RigManager), nameof(RigManager.UnlockBuffer), new[] { typeof(CommandBuffer) }),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(RigManager_UnlockBuffer_Prefix)));

        // 13. v1.16.0: Kandra re-uploads VANILLA vertices whenever a mesh (re-)registers (hero spawn after load, inventory /
        //     character preview HeroRenderer, gear/LOD swaps). Re-upload our cached sculpt + body-morph vertices in the
        //     SAME call so customizations never pop in late.
        TryPatch(harmony,
            AccessTools.Method(typeof(MeshManager), nameof(MeshManager.RegisterMesh)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(MeshManager_RegisterMesh_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(MeshManager_RegisterMesh_Postfix)));

        // 14. Custom assets: re-assert custom eyebrow / skin textures whenever a vanilla feature (re)writes the material,
        //     keep overlays composited over a changing base tattoo, and refresh custom hair colours.
        TryPatch(harmony,
            AccessTools.Method(typeof(EyebrowFeature), "ApplyModifications", new[] { typeof(Material), typeof(KandraRenderer) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(EyebrowFeature_ApplyModifications_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(SkinTexturesFeature), "ApplyModifications", new[] { typeof(Material), typeof(KandraRenderer) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(SkinTexturesFeature_ApplyModifications_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(TattooFeature), "CleanupModification", new[] { typeof(Material), typeof(KandraRenderer) }),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(TattooFeature_CleanupModification_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(BodyFeatures), nameof(BodyFeatures.ChangeHairColor)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BodyFeatures_ChangeHairColor_Postfix)));
        TryPatch(harmony,
            AccessTools.Method(typeof(BodyFeatures), nameof(BodyFeatures.ChangeBeardColor)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(BodyFeatures_ChangeHairColor_Postfix)));

        // 15. Picking a vanilla part in the creator replaces the custom one of that category (also when re-clicking the
        //     still-highlighted vanilla tile).
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetHairIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetHairIndex_Prefix)));
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetBeardIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetBeardIndex_Prefix)));
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetEyebrowIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetEyebrowIndex_Prefix)));
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetFaceSkinIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetFaceSkinIndex_Prefix)));
        // 15b. Tattoo & Overlay slots: a click on a vanilla Face / Body Tattoo tile assigns that tattoo to the ACTIVE slot
        //      (None clears only that slot). The click is caught at the tile (CCGridSelectOption.Select, the UI entry for
        //      mouse and gamepad) and consumed in SetFace/BodyTattooIndex BEFORE CharacterCreator.SetIndex's
        //      "index == current" early-out, so re-clicking the highlighted tile (or None while already None) always works.
        //      Programmatic calls (presets, undo, our own highlight sync) pass through untouched.
        TryPatch(harmony, AccessTools.Method(typeof(Awaken.TG.Main.Heroes.CharacterCreators.Parts.CCGridSelectOption), nameof(Awaken.TG.Main.Heroes.CharacterCreators.Parts.CCGridSelectOption.Select)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CCGridSelectOption_Select_Prefix)),
            postfix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CCGridSelectOption_Select_Postfix)));
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetFaceTattooIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetFaceTattooIndex_Prefix)));
        TryPatch(harmony, AccessTools.Method(typeof(CharacterCreator), nameof(CharacterCreator.SetBodyTattooIndex)),
            prefix: new HarmonyMethod(typeof(HarmonyPatches), nameof(CharacterCreator_SetBodyTattooIndex_Prefix)));

        Plugin.Log.LogInfo("[Harmony] RaceMenu Avalon hooks installed.");
    }

    private static void VHeroRenderer_SetViewTarget_Postfix(Awaken.TG.Main.UI.RawImageRendering.VHeroRenderer __instance)
    {
        try
        {
            var cam = Plugin.NativeUI?.ViewportCam;
            if (cam != null && cam.OwnsCamera(__instance))
                cam.SuppressVanillaCameraMove();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Camera] SetViewTarget suppress failed: {ex.Message}");
        }
    }

    private static void TryPatch(Harmony harmony, MethodBase target, HarmonyMethod prefix = null, HarmonyMethod postfix = null)
    {
        if (target == null)
        {
            Plugin.Log.LogWarning("[Harmony] Target method not found, skipping patch.");
            return;
        }
        try
        {
            harmony.Patch(target, prefix: prefix, postfix: postfix);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony] Failed patching {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
        }
    }

    private static void SaveSlot_CaptureSlotInfo_Prefix(SaveSlot __instance)
    {
        try
        {
            if (__instance == null) return;
            using (CharacterScope.Hero())
            {
                Plugin.Sculpt?.SyncDeltasToActiveState();
                string heroId = __instance.HeroId.ToString();
                if (!Persistence.CoSaveManager.IsValidHeroKey(heroId) && Hero.Current != null)
                    heroId = Hero.Current.HeroID.ToString();
                Plugin.CoSave.SaveForSlot(__instance.SaveFileName, __instance.ID, heroId, Plugin.HeroState);
            }
            // Optional NPC Editor add-on persists its per-save overrides next to the hero co-save
            string slotKey = !string.IsNullOrEmpty(__instance.SaveFileName) ? __instance.SaveFileName : __instance.ID;
            Plugin.NpcAddon?.OnGameSaved(slotKey);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.Save] {ex.Message}");
        }
    }

    private static void LoadSave_Load_Prefix(SaveSlot saveSlot, out bool __state)
    {
        __state = false;
        try
        {
            __state = saveSlot != null && saveSlot.CanLoad();
            if (__state) Plugin.NpcAddon?.ForceClose();
        }
        catch { }
    }

    private static void LoadSave_Load_Postfix(SaveSlot saveSlot, bool __state)
    {
        if (!__state || saveSlot == null) return;
        try
        {
            using (CharacterScope.Hero())
            {
                var loaded = Plugin.CoSave.LoadForSlot(saveSlot.SaveFileName, saveSlot.ID, saveSlot.HeroId.ToString());
                if (loaded != null)
                {
                    Plugin.HeroState = loaded;
                    Plugin.Log.LogInfo($"[CoSave] Restored RaceMenu profile for slot '{saveSlot.SaveFileName ?? saveSlot.ID}'.");
                }
                else
                {
                    Plugin.HeroState = new RaceMenuState();
                }
                // Drop GPU vertices & bound mesh caches for the previous character, then apply the new profile once live
                Plugin.Sculpt?.ResetSessionState();
                Plugin.FaceMorphs?.ResetSessionState();
                Plugin.BodyMorphs?.ResetSessionState();
                KandraGpu.ClearCache();
                Plugin.Applier.ResetWatchers();
                Plugin.Applier.RequestApplyWhenReady(0f);
            }
            string slotKey = !string.IsNullOrEmpty(saveSlot.SaveFileName) ? saveSlot.SaveFileName : saveSlot.ID;
            Plugin.NpcAddon?.OnGameLoaded(slotKey);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.Load] {ex.Message}");
        }
    }

    private static FieldInfo _fBodyState;
    private static FieldInfo _fCustomBodyMaterialsApplied;
    private static FieldInfo _fOriginalKandraMaterials;
    private static float _preserveBodyStateUntil;

    private static bool KandraRenderer_UseOriginalMaterial_Prefix(KandraRenderer __instance, int materialIndex, Material newOriginalMaterial)
    {
        if (newOriginalMaterial == null)
        {
            Plugin.Log.LogWarning($"[BodyState] Skipped null material assignment on '{__instance?.name}' slot {materialIndex}.");
            return false;
        }
        return true;
    }

    private static bool BodyFeatures_HeroPerspectiveChanged_Prefix(BodyFeatures __instance)
    {
        try
        {
            if (__instance == null) return true;
            if (Time.unscaledTime > _preserveBodyStateUntil) return true;
            var hero = Hero.Current;
            if (hero == null || !RuntimeCompat.Same(__instance.ParentModel, hero)) return true;

            _preserveBodyStateUntil = 0f;

            _fBodyState ??= RuntimeCompat.Field(typeof(BodyFeatures), "_bodyState");
            if (_fBodyState == null) return true;

            var rawState = _fBodyState.GetValue(__instance);
            if (rawState == null || Convert.ToInt32(rawState) == 0) // GeneralBodyState.None
                return true;

            // Keep _bodyState (e.g. GeneralBodyState.RedDeath) intact across F8 ActualSaveAndClose body reload.
            // Clear stale original-material entries from the unloaded prefab and reset _customBodyMaterialsApplied so
            // Show() re-applies the state materials cleanly onto the newly instantiated body prefab.
            _fCustomBodyMaterialsApplied ??= RuntimeCompat.Field(typeof(BodyFeatures), "_customBodyMaterialsApplied");
            _fOriginalKandraMaterials ??= RuntimeCompat.Field(typeof(BodyFeatures), "_originalKandraMaterials");

            var origList = _fOriginalKandraMaterials?.GetValue(__instance);
            origList?.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(origList, null);

            var go = __instance.SafeGameObject;
            bool hasMarkers = go != null && go.GetComponentInChildren<RenderersMarkers>(true) != null;
            if (_fCustomBodyMaterialsApplied != null)
                _fCustomBodyMaterialsApplied.SetValue(__instance, !hasMarkers);

            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.BodyFeatures.HeroPerspectiveChanged] {ex.Message}");
            return true;
        }
    }

    private static void BodyFeatures_Show_Postfix(BodyFeatures __instance)
    {
        try
        {
            if (__instance == null) return;
            var hero = Hero.Current;
            if (hero != null && RuntimeCompat.Same(__instance.ParentModel, hero))
            {
                Plugin.Applier.RequestApplyWhenReady(0f); // fires the very frame Kandra registers the hero meshes
                return;
            }
            Plugin.NpcAddon?.OnFeaturesShown(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.BodyFeatures.Show] {ex.Message}");
        }
    }

    private static void VHeroRendererBase_ShowBody_Postfix(VHeroRendererBase __instance)
    {
        try
        {
            if (__instance == null || Plugin.HeroState == null) return;
            using (CharacterScope.Hero())
                TriggerPreviewApply(__instance.Target);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.VHeroRendererBase.ShowBody] {ex.Message}");
        }
    }

    private static void HeroRendererBase_ShowBody_Postfix(HeroRendererBase __instance)
    {
        try
        {
            if (__instance == null || Plugin.HeroState == null) return;
            using (CharacterScope.Hero())
                TriggerPreviewApply(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.HeroRendererBase.ShowBody] {ex.Message}");
        }
    }

    private static void TriggerPreviewApply(HeroRendererBase target)
    {
        if (target == null || target.HasBeenDiscarded) return;

        // Skip CharacterCreator's own HeroRenderer — NativeRaceMenuHost handles it directly
        var cc = Plugin.NativeUI?.ActiveCreatorModel ?? World.Any<CharacterCreator>();
        if (cc != null && !cc.HasBeenDiscarded && RuntimeCompat.Same(target, cc.HeroRenderer))
            return;

        var bf = target.BodyFeatures();
        if (bf != null)
            Plugin.Applier.ApplyToPreviewAsync(bf, Plugin.ActiveState).Forget();
    }

    private static void BlendShapesFeature_Spawn_Postfix(BlendShapesFeature __instance)
    {
        try
        {
            if (__instance == null || __instance.Features == null) return;

            // Check live CharacterCreator studio first (routes to Hero or to the NPC currently being edited in the studio)
            var cc = Plugin.NativeUI?.ActiveCreatorModel;
            if (cc != null && !cc.HasBeenDiscarded && RuntimeCompat.Same(__instance.Features, cc.DisplayFeatures))
            {
                var studioSession = Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(cc)
                    ? Plugin.NpcAddon.ActiveCreatorSession
                    : Plugin.HeroSession;
                if (studioSession?.State == null) return;
                if (Plugin.NativeUI != null && Plugin.NativeUI.IsVanillaFaceResetting) return;
                using var studioFrame = CharacterScope.Push(studioSession);
                if (studioSession.State.Morphs.Count == 0 && studioSession.State.BodyFat <= 0f) return;
                Plugin.Target.Refresh();
                Plugin.Morphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
                Plugin.NativeUI.ScheduleQuickMorphReapply(0.08f);
                return;
            }

            var npcSession = Plugin.NpcAddon?.SessionFor(__instance.Features);
            if (npcSession != null)
            {
                Plugin.NpcAddon.OnBlendShapesSpawned(__instance.Features);
                return;
            }
            using var heroFrame = CharacterScope.Hero();
            if (Plugin.ActiveState == null)
                return;
            var st = Plugin.ActiveState;
            if (st.Morphs.Count == 0 && st.BodyFat <= 0f)
                return;
            if (Plugin.NativeUI != null && Plugin.NativeUI.IsVanillaFaceResetting)
                return;

            // Handle in-world Hero.Current: blendshape weights are plain CPU data -> apply them RIGHT NOW (zero pop-in),
            // then let the readiness poll apply the GPU-side customizations as soon as the meshes are registered.
            var hero = Hero.Current;
            if (hero != null && RuntimeCompat.Same(__instance.Features.ParentModel, hero))
            {
                Plugin.Morphs.ApplyAllToRoot(__instance.Features.SafeGameObject, st);
                Plugin.Applier.RequestApplyWhenReady(0f);
                return;
            }

            // Inventory / character-sheet preview (HeroRenderer copies the hero's BodyFeatures onto its own renderers):
            // mirror the hero's RaceMenu face/body morphs onto the preview instantly. Sculpts & vertex morphs are applied
            // to the preview's own private mesh copies by HeroApplier.ApplyToPreviewAsync (see MeshIsolation).
            if (hero != null && RuntimeCompat.Is<HeroRendererBase>(__instance.Features.ParentModel))
                Plugin.Morphs.ApplyAllToRoot(__instance.Features.SafeGameObject, st);
        }
        catch { }
    }

    /// <summary>
    /// While the Tattoo &amp; Overlay slots own a zone (any slot occupied), the vanilla TattooFeature must not write the mask:
    /// the slots' composite already draws every tattoo of that zone (vanilla ones included). Skipping the original also
    /// leaves the feature's _applied false, so its later CleanupModification never wipes the composite.
    /// </summary>
    private static bool TattooFeature_ApplyModifications_Prefix(TattooFeature __instance, Material material)
    {
        try
        {
            if (__instance == null || material == null) return true;
            var session = ResolveSession(__instance.Features);
            if (session?.State == null) return true;
            using var frame = CharacterScope.Push(session);
            bool isFace = RuntimeCompat.Is<FaceTattooFeature>(__instance);
            if (OverlayEngine.OwnsZone(session.State, isFace)) return false;
            // Not owned (any more) but a stale composite still sits there: hand the slot back to vanilla
            if (Plugin.Overlays.IsZoneActive(isFace)) Plugin.Overlays.BeforeVanillaTattooApply(material);
        }
        catch { }
        return true;
    }

    private static void TattooFeature_ApplyModifications_Postfix(TattooFeature __instance, Material material, KandraRenderer renderer)
    {
        try
        {
            if (__instance == null) return;
            var session = ResolveSession(__instance.Features);
            if (session == null || session.State == null) return;
            using var frame = CharacterScope.Push(session);
            bool isFaceTat = RuntimeCompat.Is<FaceTattooFeature>(__instance);
            bool owned = OverlayEngine.OwnsZone(session.State, isFaceTat);
            var colors = Plugin.ActiveState.Colors;
            // Legacy single-tattoo colour override (only for states that were never migrated into slots)
            bool needColor = !owned && ((isFaceTat && colors.FaceTattooColor.Enabled) || (!isFaceTat && colors.BodyTattooColor.Enabled));
            if (!owned && !needColor) return;

            // A (re)initialized material of an owned zone (new renderer, body reload, preview): the live composite goes
            // straight onto it; only without one is the zone re-composited.
            if (owned && Plugin.Overlays.ReassertOnMaterial(isFaceTat, material, renderer)) return;

            var tatCtx = session.IsHero ? TargetContext.FromBodyFeatures(__instance.Features) : session.Target;
            if (tatCtx == null || !tatCtx.IsValid)
            {
                Plugin.Target.Refresh();
                tatCtx = Plugin.Target;
            }
            if (owned)
            {
                Plugin.Overlays.RefreshZone(tatCtx, Plugin.ActiveState, isFaceTat);
                return;
            }
            if (isFaceTat)
                Plugin.Colors.ApplyTattooColors(tatCtx, RendererMarkerMaterialType.Face | RendererMarkerMaterialType.Head, colors.FaceTattooColor);
            else
                Plugin.Colors.ApplyTattooColors(tatCtx, RendererMarkerMaterialType.Body, colors.BodyTattooColor);
        }
        catch { }
    }

    /// <summary>
    /// The character whose RaceMenu profile governs <paramref name="features"/>: the hero (in-world, Character Creator
    /// preview, Inventory / Character Sheet previews), a customized NPC, or null (any other NPC: leave it alone).
    /// </summary>
    private static CharacterSession ResolveSession(BodyFeatures features)
    {
        if (features == null) return null;
        var cc = Plugin.NativeUI?.ActiveCreatorModel ?? World.Any<CharacterCreator>();
        if (cc != null && !cc.HasBeenDiscarded && RuntimeCompat.Same(features, cc.DisplayFeatures))
            return Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(cc)
                ? Plugin.NpcAddon.ActiveCreatorSession
                : Plugin.HeroSession;
        var hero = Hero.Current;
        if (hero != null && (RuntimeCompat.Same(features.ParentModel, hero) || RuntimeCompat.Is<HeroRendererBase>(features.ParentModel)))
            return Plugin.HeroSession;
        return Plugin.NpcAddon?.SessionFor(features);
    }

    private static void EyeColorFeature_ApplyModifications_Postfix(EyeColorFeature __instance, Material material)
    {
        try
        {
            if (__instance == null || material == null) return;
            var session = ResolveSession(__instance.Features);
            if (session == null) return;
            using var frame = CharacterScope.Push(session);
            var st = Plugin.ActiveState;
            var colors = st?.Colors;
            if (colors == null) return;
            bool hasCustomIris = CustomAssetRegistry.IsCustomId(st.Assets?.EyeTextureId);
            bool hasCustomEyeParams = ColorOverrideEngine.HasCustomEyeShaderParams(colors);
            if (!hasCustomIris && !colors.EyeColorEnabled && !hasCustomEyeParams) return;
            // Custom iris texture survives every vanilla eye re-spawn
            if (hasCustomIris)
                Plugin.Assets.OnEyeMaterialModified(material, st);
            // Vanilla just wrote its own _Iris_Tint: re-assert the custom iris colour + glow (live creator, hero respawn AND
            // inventory / character-sheet HeroRenderer previews, which previously always showed the vanilla eye colour).
            if (colors.EyeColorEnabled)
                Plugin.Colors.ApplyEyeColorToMaterial(material, colors.EyeColor, colors.EyeEmissive);
            if (hasCustomEyeParams)
                Plugin.Colors.ApplyEyeShaderParamsToMaterial(material, colors);
        }
        catch { }
    }

    private static void BodyFeatures_AddHairFeature_Postfix(BodyFeatures __instance, HairController hair)
    {
        try
        {
            if (__instance == null || hair == null) return;
            var session = ResolveSession(__instance);
            if (session == null || session.State == null) return;
            using var frame = CharacterScope.Push(session);

            var kr = hair.GetComponentInChildren<KandraRenderer>(true);
            // Keep a native hair material template for custom .obj hairs / beards (captured before any custom swap)
            if (kr?.rendererData.materials != null)
                foreach (var m in kr.rendererData.materials) HairMaterialFactory.TryCapture(m, false);
            if (kr != null && kr.rendererData.mesh != null)
            {
                int bsCount = kr.rendererData.mesh.blendshapesNames?.Length ?? 0;
                Plugin.Log.LogInfo($"[HairSync] Equipped {(hair.IsBeard ? "Beard" : "Hair")} '{kr.rendererData.mesh.Name}' ({bsCount} blendshapes).");
            }

            Plugin.Target.Refresh();
            if (!session.IsHero && Plugin.Target.IsValid)
            {
                // A customized NPC re-spawned its own hair / beard: keep it hidden under a custom one
                var a = Plugin.ActiveState.Assets;
                string customId = hair.IsBeard ? a?.BeardAssetId : a?.HairAssetId;
                if (CustomAssetRegistry.IsCustomId(customId))
                    CustomAssetRegistry.SetNpcVanillaHairHidden(Plugin.Target, hair.IsBeard, hidden: true);
            }
            if (Plugin.ActiveState.Morphs.Count > 0)
            {
                Plugin.Morphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
                if (session.IsHero || ReferenceEquals(session, CharacterScope.EditSession))
                    Plugin.NativeUI.ScheduleQuickMorphReapply(0.08f);
            }

            var colors = Plugin.ActiveState.Colors;
            if (!hair.IsBeard && colors.HairColor.Enabled)
                Plugin.Colors.ApplyHairOrBeardColor(Plugin.Target, colors.HairColor, isBeard: false);
            else if (hair.IsBeard && (colors.SyncBeardToHair ? colors.HairColor.Enabled : colors.BeardColor.Enabled))
                Plugin.Colors.ApplyHairOrBeardColor(Plugin.Target, colors.SyncBeardToHair ? colors.HairColor : colors.BeardColor, isBeard: true);

            if (Plugin.ActiveState.FaceMorphs != null && Plugin.ActiveState.FaceMorphs.Count > 0)
                Plugin.FaceMorphs?.ApplyAll(Plugin.Target, Plugin.ActiveState);
        }
        catch { }
    }

    private static bool CharacterCreator_SaveAndClose_Prefix(CharacterCreator __instance)
    {
        try
        {
            if (__instance != null && Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(__instance))
                return !Plugin.NpcAddon.OnCharacterCreatorSaveAndClose(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Harmony.NpcSaveAndClose] {ex}");
        }
        return true;
    }

    private static bool CharacterCreator_ActualSaveAndClose_Prefix(CharacterCreator __instance)
    {
        try
        {
            if (__instance != null && Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(__instance))
                return !Plugin.NpcAddon.OnCharacterCreatorSaveAndClose(__instance);

            using var heroFrame = CharacterScope.Hero();
            // Preserve active prologue GeneralBodyState (e.g. Red Death) across ActualSaveAndClose's TryReloadBodyWithEquips()
            _preserveBodyStateUntil = Time.unscaledTime + 6f;
            Plugin.Sculpt.SyncDeltasToActiveState();
            Plugin.Applier.CaptureVanillaSelections(Plugin.Target, Plugin.ActiveState);
            Plugin.Applier.SaveLatestToCoSave();
            Plugin.Applier.RequestApplyWhenReady(1.25f); // wait out the creator's ToBlack(1f) + TryReloadBodyWithEquips, then apply
            Plugin.NativeUI.Detach(suppressCurrent: true); // prevent re-attach during ToBlack/reload window
        }
        catch { }
        return true;
    }

    private static bool CustomHeroClothes_LoadEquipped_Prefix(
        CustomHeroClothes __instance,
#if IL2CPP
        ref il2cppunitask::Cysharp.Threading.Tasks.UniTask __result)
#else
        ref Cysharp.Threading.Tasks.UniTask __result)
#endif
    {
        try
        {
            if (__instance == null || Plugin.NpcAddon == null) return true;
            var clothRefs = new List<ARAssetReference>();
            if (!Plugin.NpcAddon.TryGetStudioNpcClothes(__instance, clothRefs))
                return true;

            for (int i = 0; i < clothRefs.Count; i++)
            {
                var r = clothRefs[i];
                if (r != null && r.IsSet)
                    __instance.Equip(r.DeepCopy());
            }
#if IL2CPP
            __result = il2cppunitask::Cysharp.Threading.Tasks.UniTask.CompletedTask;
#else
            __result = Cysharp.Threading.Tasks.UniTask.CompletedTask;
#endif
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.CustomHeroClothes] {ex.Message}");
            return true;
        }
    }

    private static FieldInfo _fDefaultClothesMeshes;

    /// <summary>
    /// VHeroRendererBase.LoadAllBodyFeatures adds the Hero body prefab's default underwear (CharacterDefaultClothes:
    /// female bra + pants) as extra MeshFeatures. On an NPC studio that is a phantom Hero bra the NPC never wears: skip it
    /// (the NPC's own underwear comes with its copied BodyFeatures). The removal cache is set to an empty array so the
    /// game's later RemoveClothesSpawnedFromPrefab stays a silent no-op.
    /// </summary>
    private static bool CharacterDefaultClothes_AddTo_Prefix(
        CharacterDefaultClothes __instance,
        BodyFeatures features,
        bool cacheForFutureRemoval,
#if IL2CPP
        ref il2cppunitask::Cysharp.Threading.Tasks.UniTask __result)
#else
        ref Cysharp.Threading.Tasks.UniTask __result)
#endif
    {
        try
        {
            if (__instance == null || features == null || Plugin.NpcAddon == null) return true;
            if (!Plugin.NpcAddon.SkipStudioDefaultClothes(features)) return true;

            if (cacheForFutureRemoval)
            {
                _fDefaultClothesMeshes ??= RuntimeCompat.Field(typeof(CharacterDefaultClothes), "_meshes");
                if (_fDefaultClothesMeshes != null && _fDefaultClothesMeshes.GetValue(__instance) == null)
                {
#if IL2CPP
                    _fDefaultClothesMeshes.SetValue(__instance, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<MeshFeature>(0));
#else
                    _fDefaultClothesMeshes.SetValue(__instance, new MeshFeature[0]);
#endif
                }
            }
#if IL2CPP
            __result = il2cppunitask::Cysharp.Threading.Tasks.UniTask.CompletedTask;
#else
            __result = Cysharp.Threading.Tasks.UniTask.CompletedTask;
#endif
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.CharacterDefaultClothes] {ex.Message}");
            return true;
        }
    }

    private static void CharacterCreator_OnFullyInitialized_Postfix(CharacterCreator __instance)
    {
        try
        {
            Plugin.NativeUI.AttachTo(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.CharacterCreator] {ex.Message}");
        }
    }

    private static void VCharacterCreatorTab_OnFullyInitialized_Postfix(VCharacterCreatorTab __instance)
    {
        try
        {
            Plugin.NativeUI.OnVanillaTabSpawned(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.VCharacterCreatorTab] {ex.Message}");
        }
    }

    private static FieldInfo _fCreatorChangingLock;
    private static FieldInfo _fCreatorOnlyPanel;
    private static FieldInfo _fCreatorPresetData;
    private static FieldInfo _fCreatorFeatures;

    private static bool CharacterCreator_SetPresetIndex_Prefix(CharacterCreator __instance)
    {
        try
        {
            if (__instance == null || Plugin.NativeUI == null) return true;

            // During CharacterCreator.OnFullyInitialized (before NativeUI attaches), vanilla ALWAYS calls SetPresetIndex(0).
            // For mid-game F8 showracemenu (_onlyCharacterPanel == true), SKIP SetPresetIndex(0) so vanilla never overwrites
            // the player's actual Hero appearance with Preset 0 and never wipes RaceMenu ActiveState!
            if (!Plugin.NativeUI.IsAttached)
            {
                _fCreatorOnlyPanel ??= RuntimeCompat.Field(typeof(CharacterCreator), "_onlyCharacterPanel");
                bool isMidGame = _fCreatorOnlyPanel?.GetValue(__instance) is bool onlyPanel && onlyPanel;
                if (isMidGame)
                {
                    SeedCreatorPresetDataForMidGame(__instance);
                    return false;
                }
                return true;
            }

            if (Plugin.NativeUI.SuppressNextPresetRefresh) return true;
            _fCreatorChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            if (_fCreatorChangingLock?.GetValue(__instance) is bool locked && locked) return true;

            // Restore outgoing GPU body meshes cleanly in case Preset switches gender!
            Plugin.BodyMorphs?.ResetSessionState();
            ClearFaceMorphsAndSculptsForVanillaChange();
            Plugin.Assets?.ClearAllCustomForVanillaReset(Plugin.Target, Plugin.ActiveState);
            ClearTattooSlotsForVanillaPreset();
        }
        catch { }
        return true;
    }

    private static void SeedCreatorPresetDataForMidGame(CharacterCreator cc)
    {
        try
        {
            _fCreatorPresetData ??= RuntimeCompat.Field(typeof(CharacterCreator), "_presetData");
            _fCreatorFeatures ??= RuntimeCompat.Field(typeof(CharacterCreator), "_features");
            if (_fCreatorPresetData == null) return;

            var tpl = cc.Template;
            var heroFeatures = _fCreatorFeatures?.GetValue(cc) as BodyFeatures;
            Gender g = heroFeatures != null ? heroFeatures.Gender : Gender.Male;
            int genderIdx = g == Gender.Female ? 1 : 0;

            static int ClampIdx(int saved, int count) => count <= 0 ? 0 : Mathf.Clamp(saved >= 0 ? saved : 0, 0, count - 1);

            var v = Plugin.ActiveState?.Vanilla;
            if (v != null && v.Captured && tpl != null)
            {
                var data = new CharacterPresetData
                {
                    random = false,
                    gender = genderIdx,
                    skinColor = ClampIdx(v.SkinColor, tpl.SkinColorsCount),
                    headShape = ClampIdx(v.HeadShape, tpl.CalculateHeadShapesCount(g)),
                    faceSkin = ClampIdx(v.FaceSkin, tpl.FaceSkinCount),
                    hair = ClampIdx(v.Hair, tpl.CalculateHairsCount(g)),
                    beard = ClampIdx(v.Beard, tpl.CalculateBeardsCount(g)),
                    hairColor = ClampIdx(v.HairColor, tpl.HairColorsCount),
                    beardColor = ClampIdx(v.BeardColor, tpl.HairColorsCount),
                    bodyNormals = ClampIdx(v.BodyNormals, tpl.BodyNormalsCount),
                    eyeColor = ClampIdx(v.EyeColor, tpl.EyeColorsCount),
                    eyebrow = ClampIdx(v.Eyebrow, tpl.CalculateEyebrowsCount(g)),
                    bodyTattoo = ClampIdx(v.BodyTattoo, tpl.BodyTattooCount),
                    bodyTattooColor = ClampIdx(v.BodyTattooColor, tpl.TattooColorsCount),
                    faceTattoo = ClampIdx(v.FaceTattoo, tpl.FaceTattooCount),
                    faceTattooColor = ClampIdx(v.FaceTattooColor, tpl.TattooColorsCount)
                };
                _fCreatorPresetData.SetValue(cc, data);
            }
            else
            {
                var data = new CharacterPresetData { random = false, gender = genderIdx };
                _fCreatorPresetData.SetValue(cc, data);
            }
        }
        catch { }
    }

    private static void ClearFaceMorphsAndSculptsForVanillaChange()
    {
        if (Plugin.ActiveState != null)
        {
            var keysToRemove = new System.Collections.Generic.List<string>();
            foreach (var kv in Plugin.ActiveState.Morphs)
            {
                string l = kv.Key.ToLowerInvariant();
                if (!l.Contains("fat") && !l.Contains("body") && !l.Contains("muscle"))
                    keysToRemove.Add(kv.Key);
            }
            foreach (string k in keysToRemove)
                Plugin.ActiveState.Morphs.Remove(k);
            Plugin.ActiveState.FaceMorphs?.Clear();
        }
        Plugin.FaceMorphs?.ResetSessionState();
        Plugin.Sculpt?.ClearAllSculptsForVanillaReset();
    }

    private static void CharacterCreator_SetHeadShapeIndex_Prefix(CharacterCreator __instance, int index)
    {
        try
        {
            if (__instance == null || Plugin.NativeUI == null || Plugin.NativeUI.SuppressNextPresetRefresh) return;
            _fCreatorChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            if (_fCreatorChangingLock?.GetValue(__instance) is bool locked && locked) return;
            if (index == __instance.GetHeadShapeIndex()) return;

            Plugin.NativeUI.IsVanillaFaceResetting = true;
            ClearFaceMorphsAndSculptsForVanillaChange();
        }
        catch { }
    }

    private static void CharacterCreator_SetHeadShapeIndex_Postfix()
    {
        try
        {
            if (Plugin.NativeUI != null && Plugin.NativeUI.IsVanillaFaceResetting)
            {
                Plugin.NativeUI.IsVanillaFaceResetting = false;
                Plugin.Target.Refresh();
                Plugin.Morphs.MarkVanillaSnapshotDirty();
                Plugin.Morphs.ScanTarget(Plugin.Target, force: true, snapshotAllAsVanilla: true);
                Plugin.NativeUI.RefreshActiveVanillaTabIfOpen();
            }
        }
        catch { }
    }

    private static bool CharacterCreator_SetGenderIndex_Prefix(CharacterCreator __instance, int index)
    {
        try
        {
            if (__instance == null || Plugin.NativeUI == null || Plugin.NativeUI.SuppressNextPresetRefresh) return true;
            _fCreatorChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            if (_fCreatorChangingLock?.GetValue(__instance) is bool locked && locked) return true;
            if (index == __instance.GetGenderIndex()) return true;

            if (Plugin.NpcAddon != null && !Plugin.NpcAddon.AllowGenderChange(__instance))
                return false;

            // Restore outgoing gender's GPU body meshes cleanly & reset all body proportions/morphs before switching gender!
            Plugin.BodyMorphs?.ResetSessionState();
            if (Plugin.ActiveState != null)
                Plugin.Bones?.ResetAll(Plugin.ActiveState);
            ClearFaceMorphsAndSculptsForVanillaChange();
            Plugin.Assets?.ClearAllCustomForVanillaReset(Plugin.Target, Plugin.ActiveState);
        }
        catch { }
        return true;
    }

    private static void CharacterCreator_PresetOrGender_Prefix(CharacterCreator __instance)
    {
        try
        {
            if (__instance == null || Plugin.NativeUI == null || !Plugin.NativeUI.IsAttached || Plugin.NativeUI.SuppressNextPresetRefresh) return;
            _fCreatorChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            if (_fCreatorChangingLock?.GetValue(__instance) is bool locked && locked) return;

            // Restore outgoing GPU body meshes cleanly in case Preset/Randomize switches gender!
            Plugin.BodyMorphs?.ResetSessionState();
            ClearFaceMorphsAndSculptsForVanillaChange();
            Plugin.Assets?.ClearAllCustomForVanillaReset(Plugin.Target, Plugin.ActiveState);
            ClearTattooSlotsForVanillaPreset();
        }
        catch { }
    }

    private static void CharacterCreator_HeadChanged_Postfix(bool __runOriginal)
    {
        try
        {
            if (!__runOriginal || Plugin.NativeUI == null || !Plugin.NativeUI.IsAttached) return;
            Plugin.Morphs.MarkVanillaSnapshotDirty();
            Plugin.NativeUI.NotifyVanillaPresetChanging(); // re-snapshot once async RefreshPreset completes
        }
        catch { }
    }

    private static void EyebrowFeature_ApplyModifications_Postfix(EyebrowFeature __instance, Material material)
    {
        try
        {
            if (__instance == null || material == null) return;
            var session = ResolveSession(__instance.Features);
            var st = session?.State;
            if (st?.Assets == null) return;
            if (!CustomAssetRegistry.IsCustomId(st.Assets.EyebrowAssetId)) return;
            using var frame = CharacterScope.Push(session);
            Plugin.Assets.OnEyebrowMaterialModified(material, st);
        }
        catch { }
    }

    private static void SkinTexturesFeature_ApplyModifications_Postfix(SkinTexturesFeature __instance, Material material)
    {
        try
        {
            if (__instance == null || material == null) return;
            var session = ResolveSession(__instance.Features);
            var st = session?.State;
            if (st?.Assets == null) return;
            bool isFace = RuntimeCompat.Is<FaceSkinTexturesFeature>(__instance);
            string id = isFace ? st.Assets.FaceSkinAssetId : st.Assets.BodySkinAssetId;
            if (!CustomAssetRegistry.IsCustomId(id)) return;
            using var frame = CharacterScope.Push(session);
            Plugin.Assets.OnSkinMaterialModified(material, isFace, st);
        }
        catch { }
    }

    private static void TattooFeature_CleanupModification_Postfix(TattooFeature __instance)
    {
        try
        {
            if (__instance == null) return;
            var session = ResolveSession(__instance.Features);
            var st = session?.State;
            if (st == null) return;
            using var frame = CharacterScope.Push(session);
            bool isFace = RuntimeCompat.Is<FaceTattooFeature>(__instance);
            // A vanilla feature that had applied before the slots took the zone over just wiped the material: put the
            // slots' composite back (an un-owned zone is vanilla's business).
            if (!OverlayEngine.OwnsZone(st, isFace)) return;
            var ctx = session.IsHero ? TargetContext.FromBodyFeatures(__instance.Features) : session.Target;
            Plugin.Overlays.RefreshZone(ctx, st, isFace);
        }
        catch { }
    }

    private static void BodyFeatures_ChangeHairColor_Postfix(BodyFeatures __instance)
    {
        try
        {
            if (__instance == null) return;
            var session = ResolveSession(__instance);
            var a = session?.State?.Assets;
            if (a == null) return;
            if (!CustomAssetRegistry.IsCustomId(a.HairAssetId) && !CustomAssetRegistry.IsCustomId(a.BeardAssetId)) return;
            using var frame = CharacterScope.Push(session);
            var hairCtx = session.IsHero ? TargetContext.FromBodyFeatures(__instance) : session.Target;
            Plugin.Assets.RefreshCustomHairColors(hairCtx, Plugin.ActiveState);
        }
        catch { }
    }

    private static void OnVanillaPart(CharacterCreator cc, CustomAssetCategory cat, int index, int current)
    {
        try
        {
            if (cc == null || Plugin.NativeUI == null || !Plugin.NativeUI.IsAttached || Plugin.NativeUI.SuppressNextPresetRefresh) return;
            _fCreatorChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            if (_fCreatorChangingLock?.GetValue(cc) is bool locked && locked) return;
            Plugin.Assets.OnVanillaPartSelected(cc, cat, index, current);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Harmony.VanillaPart] {ex.Message}");
        }
    }

    private static void CharacterCreator_SetHairIndex_Prefix(CharacterCreator __instance, int index) => OnVanillaPart(__instance, CustomAssetCategory.Hair, index, __instance?.GetHairIndex() ?? -1);
    private static void CharacterCreator_SetBeardIndex_Prefix(CharacterCreator __instance, int index) => OnVanillaPart(__instance, CustomAssetCategory.Beard, index, __instance?.GetBeardIndex() ?? -1);
    private static void CharacterCreator_SetEyebrowIndex_Prefix(CharacterCreator __instance, int index) => OnVanillaPart(__instance, CustomAssetCategory.Eyebrows, index, __instance?.GetEyebrowIndex() ?? -1);
    private static void CharacterCreator_SetFaceSkinIndex_Prefix(CharacterCreator __instance, int index)
    {
        OnVanillaPart(__instance, CustomAssetCategory.FaceSkin, index, __instance?.GetFaceSkinIndex() ?? -1);
        try
        {
            // When picking a vanilla FaceSkin on an NPC, drop any stale NPC BodySkin so Face & Body share the matching base skin!
            if (__instance != null && Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(__instance) &&
                __instance.DisplayFeatures != null && __instance.DisplayFeatures.BodySkin != null)
            {
                __instance.DisplayFeatures.BodySkin = null;
            }
        }
        catch { }
    }
    // Tattoo & Overlay slots: vanilla tile clicks are routed to the active slot (see 15b in Install).
    private static void CCGridSelectOption_Select_Prefix() => TattooSlots.GridClickActive = true;
    private static void CCGridSelectOption_Select_Postfix() => TattooSlots.GridClickActive = false;

    private static bool CharacterCreator_SetFaceTattooIndex_Prefix(CharacterCreator __instance, int index) =>
        !TattooSlots.HandleVanillaTileClick(__instance, isFace: true, index);

    private static bool CharacterCreator_SetBodyTattooIndex_Prefix(CharacterCreator __instance, int index) =>
        !TattooSlots.HandleVanillaTileClick(__instance, isFace: false, index);

    /// <summary>A vanilla preset / randomize re-rolls the whole look: the tattoo slots start over from what it spawns
    /// (seeded into slot 1 when the Tattoos tab opens), so the preset's own tattoo is not hidden behind old slots.</summary>
    private static void ClearTattooSlotsForVanillaPreset()
    {
        var st = Plugin.ActiveState;
        if (st == null) return;
        bool face = TattooSlots.HasAny(st, true), body = TattooSlots.HasAny(st, false);
        st.FaceOverlays.Clear();
        st.BodyOverlays.Clear();
        TattooSlots.SetActive(true, 0);
        TattooSlots.SetActive(false, 0);
        var ctx = Plugin.Target;
        if (ctx == null || !ctx.IsValid) return;
        // Re-spawn the (suppressed) vanilla feature: if vanilla skips the refresh (same preset clicked again) the
        // character still shows its tattoo, which the Tattoos tab then seeds back into slot 1.
        if (face) Plugin.Overlays.Restore(ctx, isFace: true, respawnVanilla: true);
        if (body) Plugin.Overlays.Restore(ctx, isFace: false, respawnVanilla: true);
    }

    private static bool RaycastHandlerSource_ProvideHandlers_Prefix()
    {
        try
        {
            var ui = Plugin.NativeUI;
            if (ui != null && ui.ColorPopover.IsOpen && ui.ColorPopover.ContainsScreenPoint(Input.mousePosition))
                return false; // pointer is on our popover card: game UI gets no handlers under it
        }
        catch { }
        return true;
    }

    private static bool GameCursor_ProcessEndFrame_Prefix()
    {
        try
        {
            // Menu middle-mouse autoscroll owns the pointer (up/down arrow cursor) until the button is released
            if (Plugin.NativeUI != null && Plugin.NativeUI.IsAttached && UI.Native.MiddleMouseAutoScroll.IsScrolling) return false;
            if (Plugin.NativeUI != null && Plugin.NativeUI.ShouldHideGameCursor)
            {
                UnityEngine.Cursor.lockState = CursorLockMode.None;
                UnityEngine.Cursor.visible = false;
                return false;
            }
        }
        catch { }
        return true;
    }

    private static void RigManager_CollectBoneMatrices_Prefix()
    {
        try
        {
            using (CharacterScope.Hero())
                Plugin.Bones?.ApplyTransformsToSkeleton();
        }
        catch { }
        // Weapon sockets follow the edited (GPU) hands. Must run here: after animation, before Kandra reads the bones of a
        // held bow and before the weapons' Drake render entities are synced from their Transforms.
        try
        {
            using (CharacterScope.Hero())
                Plugin.Bones?.UpdateHeldItemAnchors();
        }
        catch { }
        // Customized NPCs with bone / height / body-fat edits (each with its own rig binding)
        var npcs = Plugin.NpcAddon?.GetBoneSessions();
        if (npcs == null) return;
        for (int i = 0; i < npcs.Count; i++)
        {
            try
            {
                using (CharacterScope.Push(npcs[i]))
                    npcs[i].Bones.ApplyTransformsToSkeleton();
            }
            catch { }
        }
    }

    private static void MeshManager_RegisterMesh_Prefix(KandraMesh mesh, out bool __state)
    {
        __state = true;
        try
        {
            __state = KandraGpu.IsResident(mesh);
        }
        catch { }
    }

    private static void MeshManager_RegisterMesh_Postfix(KandraMesh mesh, bool __state)
    {
        try
        {
            KandraGpu.OnMeshRegistered(mesh, __state);
        }
        catch { }
    }

    private static void RigManager_UnlockBuffer_Prefix(RigManager __instance)
    {
        // One pass over every driven rig: hero (+ its Inventory / Character Sheet preview rig) and every nearby
        // customized NPC. Destroyed / unregistered NPC rigs simply have no Kandra memory region and are skipped.
        try
        {
            using (CharacterScope.Hero())
                Plugin.Bones?.InjectScaledBonesIntoKandra(__instance);
        }
        catch { }
        var npcs = Plugin.NpcAddon?.GetBoneSessions();
        if (npcs == null) return;
        for (int i = 0; i < npcs.Count; i++)
        {
            try
            {
                using (CharacterScope.Push(npcs[i]))
                    npcs[i].Bones.InjectScaledBonesIntoKandra(__instance);
            }
            catch { }
        }
    }
}
