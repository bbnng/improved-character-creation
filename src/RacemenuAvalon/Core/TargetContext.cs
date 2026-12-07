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

/// <summary>
/// Resolves the active customization target: either the open vanilla CharacterCreator preview hero
/// or the live in-game Hero.Current body.
/// </summary>
public sealed class TargetContext
{
    public bool IsCharacterCreator { get; private set; }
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
        ActiveCreator = World.Any<CharacterCreator>();
        if (ActiveCreator != null && !ActiveCreator.HasBeenDiscarded)
        {
            var display = ActiveCreator.DisplayFeatures;
            var go = display?.SafeGameObject;
            if (display != null && go != null)
            {
                IsCharacterCreator = true;
                Features = display;
                RootObject = go;
                Rig = go.GetComponentInChildren<KandraRig>(true);
                Renderers = go.GetComponentsInChildren<KandraRenderer>(true);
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
                Renderers = go.GetComponentsInChildren<KandraRenderer>(true);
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
        return new TargetContext
        {
            IsCharacterCreator = false,
            ActiveCreator = null,
            Features = features,
            RootObject = go,
            Rig = go.GetComponentInChildren<KandraRig>(true),
            Renderers = go.GetComponentsInChildren<KandraRenderer>(true),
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
