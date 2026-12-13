using System;
using System.Collections.Generic;
using System.Linq;
using Awaken.Kandra;
using Awaken.TG.MVC;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Awaken.TG.Main.Templates;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>Which groups of a character's renderers need private mesh copies (see <see cref="Engines.MeshIsolation"/>).</summary>
[Flags]
public enum IsolationNeeds
{
    None = 0,
    /// <summary>Head + head-mounted companions (eyes, brows, lashes, teeth, hair, beard) + the body mesh carrying the back of the skull.</summary>
    Face = 1,
    /// <summary>Body skin + every skinned clothing / armour piece that follows body morphs and body sculpts.</summary>
    Body = 2,
    All = Face | Body
}

/// <summary>
/// Resolves a customization target: the open vanilla CharacterCreator preview hero, the live in-game Hero.Current body,
/// a preview (<see cref="FromBodyFeatures"/>) or a world NPC (<see cref="FromNpc"/>).
/// </summary>
public sealed class TargetContext
{
    public bool IsCharacterCreator { get; private set; }

    /// <summary>The world NPC this context targets (null for the hero / creator / previews).</summary>
    public NpcElement Npc { get; private set; }
    /// <summary>When an NPC is being edited inside the real CharacterCreator studio, routes Refresh() to the studio preview.</summary>
    public CharacterCreator StudioCreator { get; set; }
    public bool IsNpc => Npc != null && !IsCharacterCreator;
    /// <summary>Stable per-save key of the NPC (its Location ID), null for the hero.</summary>
    public string NpcKey { get; private set; }
    public string DisplayName { get; set; } = "";

    /// <summary>
    /// For NPCs only: which renderer groups get private mesh copies. The hero / creator / previews always isolate every
    /// renderer (unchanged behaviour); an NPC only clones what will actually receive GPU vertex writes, so customized NPCs
    /// spend as little of Kandra's world-shared vertex / bind-pose / blend-shape pools as possible.
    /// </summary>
    public IsolationNeeds Isolation { get; set; } = IsolationNeeds.All;
    public CharacterCreator ActiveCreator { get; private set; }
    public BodyFeatures Features { get; private set; }
    public GameObject RootObject { get; private set; }
    public KandraRig Rig { get; private set; }
    public KandraRenderer[] Renderers { get; private set; } = Array.Empty<KandraRenderer>();
    public RenderersMarkers Markers { get; private set; }
    public Camera ActiveCamera { get; private set; }
    public Gender CurrentGender => Features != null ? Features.Gender : Gender.Male;

    public bool IsValid => Features != null && RootObject != null;

    public bool Refresh()
    {
        if (StudioCreator != null && !StudioCreator.HasBeenDiscarded)
        {
            var display = StudioCreator.DisplayFeatures;
            var go = display?.SafeGameObject;
            if (display != null && go != null)
            {
                ActiveCreator = StudioCreator;
                IsCharacterCreator = true;
                Features = display;
                RootObject = go;
                Rig = go.GetComponentInChildren<KandraRig>(true);
                Renderers = CollectCharacterRenderers(go, Rig, filterGameplaySockets: false);
                Markers = go.GetComponentInChildren<RenderersMarkers>(true);
                ActiveCamera = StudioCreator.HeroRenderer?.Camera ?? Camera.main;
                return true;
            }
            // Studio preview is still loading: never fall through to the world NPC mid-load
            ActiveCreator = StudioCreator;
            IsCharacterCreator = true;
            Features = null;
            RootObject = null;
            Rig = null;
            Renderers = Array.Empty<KandraRenderer>();
            Markers = null;
            ActiveCamera = StudioCreator.HeroRenderer?.Camera ?? Camera.main;
            return false;
        }

        if (Npc != null) return RefreshNpc();

        var cc = World.Any<CharacterCreator>();
        if (cc != null && !cc.HasBeenDiscarded && Plugin.NpcAddon?.IsNpcCreator(cc) != true)
        {
            ActiveCreator = cc;
            var display = ActiveCreator.DisplayFeatures;
            var go = display?.SafeGameObject;
            if (display != null && go != null)
            {
                IsCharacterCreator = true;
                Features = display;
                RootObject = go;
                Rig = go.GetComponentInChildren<KandraRig>(true);
                Renderers = CollectCharacterRenderers(go, Rig, filterGameplaySockets: false);
                Markers = go.GetComponentInChildren<RenderersMarkers>(true);
                ActiveCamera = ActiveCreator.HeroRenderer?.Camera ?? Camera.main;
                return true;
            }
        }

        IsCharacterCreator = false;
        ActiveCreator = null;

        var hero = Hero.Current;
        if (hero != null && !hero.HasBeenDiscarded)
        {
            var bodyFeatures = hero.BodyFeatures();
            var go = bodyFeatures?.SafeGameObject;
            if (bodyFeatures != null && go != null)
            {
                Features = bodyFeatures;
                RootObject = go;
                Rig = go.GetComponentInChildren<KandraRig>(true);
                Renderers = CollectCharacterRenderers(go, Rig, filterGameplaySockets: true);
                Markers = go.GetComponentInChildren<RenderersMarkers>(true);
                ActiveCamera = Camera.main;
                return true;
            }
        }

        Features = null;
        RootObject = null;
        Rig = null;
        Renderers = Array.Empty<KandraRenderer>();
        Markers = null;
        ActiveCamera = null;
        return false;
    }

    public static BodyFeatures FeaturesOfNpc(NpcElement npc)
    {
        if (npc == null) return null;
        try { return npc.TryGetElement<BodyFeatures>(); }
        catch { return null; }
    }

    private bool RefreshNpc()
    {
        IsCharacterCreator = false;
        ActiveCreator = null;
        var npc = Npc;
        BodyFeatures features = null;
        GameObject go = null;
        try
        {
            if (!npc.HasBeenDiscarded)
            {
                features = FeaturesOfNpc(npc);
                go = features?.SafeGameObject;
            }
        }
        catch { features = null; go = null; }

        if (features == null || go == null)
        {
            Features = null;
            RootObject = null;
            Rig = null;
            Renderers = Array.Empty<KandraRenderer>();
            Markers = null;
            ActiveCamera = null;
            return false;
        }

        Features = features;
        RootObject = go;
        Rig = go.GetComponentInChildren<KandraRig>(true);
        Renderers = CollectCharacterRenderers(go, Rig, filterGameplaySockets: false);
        Markers = go.GetComponentInChildren<RenderersMarkers>(true);
        ActiveCamera = Camera.main;
        return true;
    }

    /// <summary>A context bound to a world NPC; <see cref="Refresh"/> re-resolves the NPC's (re)spawned body every time.</summary>
    public static TargetContext FromNpc(NpcElement npc, string key, string displayName)
    {
        if (npc == null) return null;
        var ctx = new TargetContext
        {
            Npc = npc,
            NpcKey = key,
            DisplayName = displayName ?? "",
            Isolation = IsolationNeeds.None
        };
        ctx.RefreshNpc();
        return ctx;
    }

    /// <summary>
    /// True when <paramref name="r"/> belongs to a renderer group listed in <see cref="Isolation"/>.
    /// Head companions follow face sliders / head sculpts; everything else (skin + clothing) follows body morphs / sculpts.
    /// The body skin also carries the back of the skull, so face edits need it too.
    /// </summary>
    public bool ShouldIsolate(KandraRenderer r, KandraRenderer head)
    {
        if (r == null) return false;
        var mesh = r.rendererData.mesh;
        string mn = mesh != null ? (mesh.Name ?? "") : "";
        if (IsVfxMannequinMeshName(mn)) return false;
        if (IsCharacterCreator) return true;
        var needs = Isolation;
        if (needs == IsolationNeeds.None) return false;
        if (needs == IsolationNeeds.All) return true;
        if (head != null && RuntimeCompat.Same(r, head)) return (needs & IsolationNeeds.Face) != 0;
        if (IsHeadCompanionMeshName(mn)) return (needs & IsolationNeeds.Face) != 0;
        if ((needs & IsolationNeeds.Body) != 0) return true;
        // Face only: the body skin (back / top of the skull lives on the body mesh). Not the 512-vertex VFX mannequin
        // ('Mesh_VFXBody_Mesh_BaseMannequin', a disabled effect shell nothing writes), not first-person bodies, and not separate hand meshes.
        return mn.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 &&
               mn.IndexOf("fpp", StringComparison.OrdinalIgnoreCase) < 0 &&
               mn.IndexOf("hand", StringComparison.OrdinalIgnoreCase) < 0 &&
               mn.IndexOf("vfx", StringComparison.OrdinalIgnoreCase) < 0 &&
               mn.IndexOf("mannequin", StringComparison.OrdinalIgnoreCase) < 0;
    }

    public static bool IsVfxMannequinMeshName(string meshName)
    {
        if (string.IsNullOrEmpty(meshName)) return false;
        return meshName.IndexOf("vfxbody", StringComparison.OrdinalIgnoreCase) >= 0 ||
               (meshName.IndexOf("vfx", StringComparison.OrdinalIgnoreCase) >= 0 &&
                meshName.IndexOf("mannequin", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    public static bool IsHeadCompanionMeshName(string meshName)
    {
        string ml = (meshName ?? "").ToLowerInvariant();
        return ml.Contains("head") || ml.Contains("face") || ml.Contains("hair") || ml.Contains("beard") ||
               ml.Contains("eye") || ml.Contains("brow") || ml.Contains("lash") || ml.Contains("teeth") || ml.Contains("tongue");
    }

    /// <summary>
    /// Collects only character body/face/clothing KandraRenderers under <paramref name="go"/>, excluding foreign-rig
    /// weapons/bows/props, weapon/spell/sheath socket subtrees (MainHand/OffHand/Wrists/VSG_*), and VFX mannequins.
    /// Prevents weapon equip/unequip, spell casting hand raises, and combat VFX in 3rd person from churning signatures
    /// and forcing full-character isolation / morph rebinds.
    /// </summary>
    private static KandraRenderer[] CollectCharacterRenderers(GameObject go, KandraRig rig, bool filterGameplaySockets)
    {
        if (go == null) return Array.Empty<KandraRenderer>();
        var raw = go.GetComponentsInChildren<KandraRenderer>(true);
        if (raw == null || raw.Length == 0) return Array.Empty<KandraRenderer>();

        Transform mainHand = null, offHand = null, mainWrist = null, offWrist = null;
        if (filterGameplaySockets)
        {
            try
            {
                var vhc = Hero.Current?.VHeroController;
                var body = vhc != null && !vhc.InBodyLoading ? vhc.BodyData : null;
                if (body != null)
                {
                    mainHand = body.mainHand;
                    offHand = body.offHand;
                    mainWrist = body.mainHandWrist;
                    offWrist = body.offHandWrist;
                }
            }
            catch { }
        }

        Transform rootTf = go.transform;
        List<KandraRenderer> kept = null;
        for (int i = 0; i < raw.Length; i++)
        {
            var r = raw[i];
            if (r == null) continue;
            var mesh = r.rendererData.mesh;
            if (mesh != null && IsVfxMannequinMeshName(mesh.Name))
            {
                if (kept == null) { kept = new List<KandraRenderer>(raw.Length); for (int j = 0; j < i; j++) if (raw[j] != null) kept.Add(raw[j]); }
                continue;
            }
            // Weapons (bows, animated staves, props) carry their own KandraRig: never treat them as hero body/armor.
            if (rig != null && r.rendererData.rig != null && !RuntimeCompat.Same(r.rendererData.rig, rig))
            {
                if (kept == null) { kept = new List<KandraRenderer>(raw.Length); for (int j = 0; j < i; j++) if (raw[j] != null) kept.Add(raw[j]); }
                continue;
            }
            if (filterGameplaySockets && IsUnderGameplayWeaponOrVfxSocket(r.transform, rootTf, mainHand, offHand, mainWrist, offWrist))
            {
                if (kept == null) { kept = new List<KandraRenderer>(raw.Length); for (int j = 0; j < i; j++) if (raw[j] != null) kept.Add(raw[j]); }
                continue;
            }
            kept?.Add(r);
        }
        return kept != null ? kept.ToArray() : raw;
    }

    private static bool IsUnderGameplayWeaponOrVfxSocket(Transform tf, Transform rootTf,
        Transform mainHand, Transform offHand, Transform mainWrist, Transform offWrist)
    {
        if (tf == null) return false;
        int guard = 0;
        for (var cur = tf; cur != null && !RuntimeCompat.Same(cur, rootTf) && guard++ < 64; cur = cur.parent)
        {
            if ((mainHand != null && RuntimeCompat.Same(cur, mainHand)) ||
                (offHand != null && RuntimeCompat.Same(cur, offHand)) ||
                (mainWrist != null && RuntimeCompat.Same(cur, mainWrist)) ||
                (offWrist != null && RuntimeCompat.Same(cur, offWrist)))
                return true;
            string n = cur.name;
            if (n != null && n.StartsWith("VSG_", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>The renderers <see cref="Engines.MeshIsolation"/> should give private copies to.</summary>
    public List<KandraRenderer> GetRenderersToIsolate()
    {
        var list = new List<KandraRenderer>(Renderers.Length);
        if (!IsCharacterCreator && Isolation == IsolationNeeds.None) return list;
        var head = FindHeadRenderer();
        foreach (var r in Renderers)
            if (ShouldIsolate(r, head)) list.Add(r);
        return list;
    }

    public static CharacterCreatorTemplate GetTemplate()
    {
        var cc = World.Any<CharacterCreator>();
        if (cc != null && cc.Template != null)
            return cc.Template;

        try
        {
            var provider = World.Services?.TryGet<TemplatesProvider>();
            if (provider != null)
                return provider.GetAllOfType<CharacterCreatorTemplate>().FirstOrDefault();
        }
        catch { }

        return null;
    }

    public static TargetContext FromBodyFeatures(BodyFeatures features)
    {
        var go = features?.SafeGameObject;
        if (features == null || go == null) return null;
        var rig = go.GetComponentInChildren<KandraRig>(true);
        return new TargetContext
        {
            IsCharacterCreator = false,
            ActiveCreator = null,
            Features = features,
            RootObject = go,
            Rig = rig,
            Renderers = CollectCharacterRenderers(go, rig, filterGameplaySockets: false),
            Markers = go.GetComponentInChildren<RenderersMarkers>(true),
            ActiveCamera = Camera.main
        };
    }

    public KandraRenderer FindHeadRenderer()
    {
        if (Markers != null && Markers.KandraMarkers != null)
        {
            foreach (var m in Markers.KandraMarkers)
            {
                if (m.Renderer == null || m.Renderer.rendererData.mesh == null) continue;
                if ((m.MaterialType & (RendererMarkerMaterialType.Head | RendererMarkerMaterialType.Face)) == 0) continue;
                string mn = m.Renderer.rendererData.mesh.Name ?? "";
                if (mn.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    mn.IndexOf("head", StringComparison.OrdinalIgnoreCase) < 0 &&
                    mn.IndexOf("face", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                return m.Renderer;
            }
        }

        foreach (var r in Renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            string n = r.rendererData.mesh.Name;
            if (n.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0)
                return r;
        }

        // Fallback: renderer with facial blendshapes (never bind a body/clothing mesh like Fpp_Body — which has 1 BodyFat
        // blendshape — as a head in FPP, or HeroApplier will loop re-applying head morphs/sculpts every 0.25s!).
        KandraRenderer best = null;
        int bestCount = 3; // real head meshes have dozens of facial blendshapes; body/clothing meshes have 0-2
        foreach (var r in Renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            string mn = r.rendererData.mesh.Name ?? "";
            if (mn.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 &&
                mn.IndexOf("head", StringComparison.OrdinalIgnoreCase) < 0 &&
                mn.IndexOf("face", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            int c = r.rendererData.mesh.blendshapesNames?.Length ?? 0;
            if (c > bestCount)
            {
                bestCount = c;
                best = r;
            }
        }
        return best;
    }

    public List<KandraRenderer> FindRenderersByMarker(RendererMarkerMaterialType type)
    {
        var result = new List<KandraRenderer>();
        if (Markers != null && Markers.KandraMarkers != null)
        {
            foreach (var m in Markers.KandraMarkers)
            {
                if (m.Renderer != null && (m.MaterialType & type) != 0 && !result.Contains(m.Renderer))
                    result.Add(m.Renderer);
            }
        }
        return result;
    }

    public List<(KandraRenderer renderer, int matIndex, Material mat)> GetInstancedMaterialsByMarker(RendererMarkerMaterialType type)
    {
        var result = new List<(KandraRenderer, int, Material)>();
        if (Markers == null || Markers.KandraMarkers == null) return result;

        foreach (var m in Markers.KandraMarkers)
        {
            if (m.Renderer == null) continue;
            if ((m.MaterialType & type) == 0) continue;
            m.Renderer.EnsureInitialized();
            var mats = m.Renderer.rendererData.RenderingMaterials;
            if (mats == null || m.Index < 0 || m.Index >= mats.Length) continue;
            if (m.Renderer.rendererData.materialsInstancesRefCount[m.Index] == 0)
                m.Renderer.UseInstancedMaterial(m.Index);
            var mat = m.Renderer.rendererData.RenderingMaterials[m.Index];
            if (mat != null)
                result.Add((m.Renderer, m.Index, mat));
        }
        return result;
    }

    public Transform FindHeadBone()
    {
        if (Rig != null && Rig.bones != null && Rig.boneNames != null)
        {
            for (int i = 0; i < Rig.bones.Length && i < Rig.boneNames.Length; i++)
            {
                string bn = Rig.boneNames[i].ToString();
                if (bn.Equals("Head", StringComparison.OrdinalIgnoreCase) ||
                    bn.Equals("head", StringComparison.OrdinalIgnoreCase) ||
                    bn.EndsWith("Head", StringComparison.OrdinalIgnoreCase))
                {
                    if (Rig.bones[i] != null) return Rig.bones[i];
                }
            }
        }

        if (RootObject != null)
        {
            foreach (var t in RootObject.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.Equals("Head", StringComparison.OrdinalIgnoreCase) ||
                    t.name.EndsWith("Head", StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }

        return RootObject != null ? RootObject.transform : null;
    }
}
