using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.TG.Assets;
using Awaken.TG.Graphics.Cutscenes;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Heroes.CharacterCreators;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>
/// Extension point implemented by the companion <c>RacemenuAvalon.NpcEditor</c> plugin and registered via
/// <see cref="Plugin.RegisterNpcAddon"/>. Keeps <c>RacemenuAvalon.dll</c> free of NPC Editor hotkeys, UI, and config
/// when the companion add-on is not installed.
/// </summary>
public interface INpcAddon
{
    /// <summary>True when <paramref name="cc"/> is a CharacterCreator studio opened by the NPC Editor.</summary>
    bool IsNpcCreator(CharacterCreator cc);

    /// <summary>The NPC <see cref="CharacterSession"/> currently open inside CharacterCreator, or null.</summary>
    CharacterSession ActiveCreatorSession { get; }

    /// <summary>Returns the live NPC session owning <paramref name="features"/>, or null if not a customized NPC.</summary>
    CharacterSession SessionFor(BodyFeatures features);

    /// <summary>Live NPC sessions that have bone / height / body-fat transforms (plus the active NPC creator session if any).</summary>
    IReadOnlyList<CharacterSession> GetBoneSessions();

    /// <summary>Called when <see cref="Engines.MeshIsolation"/> finishes isolating a renderer. Returns true if owned by an NPC.</summary>
    bool OnRendererIsolated(KandraRenderer renderer);

    /// <summary>Called when an NPC's <see cref="BodyFeatures.Show"/> runs.</summary>
    void OnFeaturesShown(BodyFeatures features);

    /// <summary>Called when an NPC's <see cref="BlendShapesFeature.Spawn"/> runs.</summary>
    void OnBlendShapesSpawned(BodyFeatures features);

    /// <summary>Per-frame update (hotkey polling, NPC watcher, deferred applies, picker updates).</summary>
    void Tick();

    /// <summary>Intercepts <see cref="CharacterCreator.SaveAndClose"/> for an NPC creator. Return true if handled.</summary>
    bool OnCharacterCreatorSaveAndClose(CharacterCreator cc);

    /// <summary>Intercepts <see cref="CharacterCreator.SetGenderIndex"/> for an NPC creator. Return false to block.</summary>
    bool AllowGenderChange(CharacterCreator cc);

    /// <summary>
    /// Intercepts <see cref="CustomHeroClothes.LoadEquipped"/> when spawning the studio preview for an NPC creator.
    /// Returns true if handled (suppresses Hero's armor) and populates <paramref name="outClothRefs"/> with the NPC's clothes.
    /// </summary>
    bool TryGetStudioNpcClothes(CustomHeroClothes clothes, List<ARAssetReference> outClothRefs);

    /// <summary>Called once the studio preview body for an NPC creator finishes loading (mirrors baked prefab blendshapes/skin).</summary>
    void OnStudioPreviewReady(CharacterCreator cc);

    /// <summary>Adds NPC Editor header/controls inside the real <see cref="VCharacterCreator"/> overlay.</summary>
    void CustomizeCreatorUI(CharacterCreator cc, VCharacterCreator view, Transform overlayRoot);

    /// <summary>Called when RaceMenu detaches from <paramref name="cc"/>.</summary>
    void OnCreatorDetached(CharacterCreator cc);

    /// <summary>Closes any open NPC Editor / picker cleanly before save load or plugin unload.</summary>
    void ForceClose();

    void OnGameSaved(string slotKey);
    void OnGameLoaded(string slotKey);
    void OnNewGame();
}
