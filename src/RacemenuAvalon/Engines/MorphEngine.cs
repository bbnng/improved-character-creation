using System;
using System.Collections.Generic;
using System.IO;
using Awaken.Kandra;
using Newtonsoft.Json;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public enum MorphCategory
{
    All,
    HeadAndFace,
    Eyes,
    Brow,
    Nose,
    MouthAndLips,
    JawAndChin,
    CheeksAndEars,
    Body,
    Other
}

public sealed class DiscoveredMorph
{
    public string Name;
    public string DisplayName;
    public MorphCategory Category;
    public float VanillaWeight;
    public List<KandraRenderer> TargetRenderers = new List<KandraRenderer>();
}

/// <summary>
/// Discovers all Kandra blendshapes across the Hero's head, body, hair, and beard meshes,
/// snapshots the active vanilla preset baseline so Reset restores vanilla cleanly (not 0),
/// and maps raw internal names to pure-ASCII human labels (overrideable via MorphLabels.json).
/// </summary>
public sealed class MorphEngine
{
    private readonly List<DiscoveredMorph> _discovered = new List<DiscoveredMorph>();
    private readonly Dictionary<string, DiscoveredMorph> _byName = new Dictionary<string, DiscoveredMorph>(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _labelMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _vanillaSnapshot = new Dictionary<string, float>(StringComparer.Ordinal);
    private GameObject _lastScannedRoot;
    private bool _snapshotDirty = true;

    public IReadOnlyList<DiscoveredMorph> DiscoveredMorphs => _discovered;

    public MorphEngine()
    {
        SeedDefaultLabels();
        LoadUserLabelOverrides();
    }

    private void SeedDefaultLabels()
    {
        // Honest pure-ASCII labels for the 20 vanilla Kandra preset-variant blendshapes
        // (individual anatomical sliders live in FaceMorphEngine so every slider matches its exact name!)
        _labelMap["CC_Base_Face_01"] = "Face Preset 1";
        _labelMap["CC_Base_Face_02"] = "Face Preset 2";
        _labelMap["CC_Base_Face_03"] = "Face Preset 3";
        _labelMap["CC_Base_Face_04"] = "Face Preset 4";
        _labelMap["CC_Base_Face_05"] = "Face Preset 5";
        _labelMap["CC_Base_Face_06"] = "Face Preset 6";
        _labelMap["CC_Base_Face_07"] = "Face Preset 7";
        _labelMap["CC_Base_Face_08"] = "Face Preset 8";

        _labelMap["CC_Nose_01"] = "Nose Preset 1";
        _labelMap["CC_Nose_02"] = "Nose Preset 2";
        _labelMap["CC_Nose_03"] = "Nose Preset 3";
        _labelMap["CC_Nose_04"] = "Nose Preset 4";

        _labelMap["CC_Mouth_01"] = "Mouth Preset 1";
        _labelMap["CC_Mouth_02"] = "Mouth Preset 2";

        _labelMap["CC_Jaw_01"] = "Jaw Preset 1";
        _labelMap["CC_Jaw_02"] = "Jaw Preset 2";

        _labelMap["CC_Eyes_01"] = "Eyes Preset 1";
        _labelMap["CC_Eyes_02"] = "Eyes Preset 2";
        _labelMap["CC_Eyes_03"] = "Eyes Preset 3";

        _labelMap["CC_Ears_01"] = "Ears Preset 1";
    }

    private void LoadUserLabelOverrides()
    {
        try
        {
            string path = Path.Combine(Plugin.PluginDir ?? ".", "MorphLabels.json");
            if (!File.Exists(path)) return;
            var custom = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
            if (custom == null) return;
            foreach (var kv in custom)
                if (!string.IsNullOrWhiteSpace(kv.Value))
                    _labelMap[kv.Key] = kv.Value.Trim();
        }
        catch { }
    }

    public void MarkVanillaSnapshotDirty()
    {
        _snapshotDirty = true;
    }

    public void ScanTarget(TargetContext ctx, bool force = false, bool snapshotAllAsVanilla = false)
    {
        if (ctx == null || !ctx.IsValid) return;
        // Always re-scan when _snapshotDirty or snapshotAllAsVanilla is set.
        if (!force && !_snapshotDirty && !snapshotAllAsVanilla && _lastScannedRoot == ctx.RootObject && _discovered.Count > 0) return;

        bool rootChanged = _lastScannedRoot != ctx.RootObject;
        _lastScannedRoot = ctx.RootObject;
        _discovered.Clear();
        _byName.Clear();

        if (rootChanged || snapshotAllAsVanilla)
            _vanillaSnapshot.Clear();

        var activeMorphs = Plugin.ActiveState?.Morphs;

        foreach (var renderer in ctx.Renderers)
        {
            if (renderer == null || renderer.rendererData.mesh == null) continue;
            renderer.EnsureInitialized();
            var names = renderer.rendererData.mesh.blendshapesNames;
            if (names == null || names.Length == 0) continue;

            for (ushort i = 0; i < names.Length; i++)
            {
                string shapeName = names[i];
                if (string.IsNullOrEmpty(shapeName)) continue;

                string lower = shapeName.ToLowerInvariant();
                if (lower.Contains("viseme") || lower.Contains("phoneme") || lower.Contains("salsa") ||
                    lower.Contains("blink") || lower.StartsWith("exp_") || lower.StartsWith("expr_"))
                    continue;

                if (!_byName.TryGetValue(shapeName, out var entry))
                {
                    float rawW = renderer.HasBlendshape(i) ? NormalizeWeight(renderer.GetBlendshapeWeight(i)) : 0f;
                    // When vanilla preset just settled (snapshotAllAsVanilla), mesh holds pure vanilla -> capture all.
                    bool isOverridden = !snapshotAllAsVanilla && activeMorphs != null && activeMorphs.ContainsKey(shapeName);
                    if ((rootChanged || _snapshotDirty || snapshotAllAsVanilla || !_vanillaSnapshot.ContainsKey(shapeName)) && !isOverridden)
                        _vanillaSnapshot[shapeName] = rawW;
                    else if (!_vanillaSnapshot.ContainsKey(shapeName))
                        _vanillaSnapshot[shapeName] = 0f;

                    var cat = ClassifyMorph(shapeName);
                    entry = new DiscoveredMorph
                    {
                        Name = shapeName,
                        DisplayName = FormatDisplayName(shapeName),
                        Category = cat,
                        VanillaWeight = _vanillaSnapshot[shapeName]
                    };
                    _byName[shapeName] = entry;
                    _discovered.Add(entry);
                }

                if (!entry.TargetRenderers.Contains(renderer))
                    entry.TargetRenderers.Add(renderer);
            }
        }

        _snapshotDirty = false;
        _discovered.Sort((a, b) =>
        {
            int c = a.Category.CompareTo(b.Category);
            return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
    }

    public float GetDefaultWeight(string morphName)
    {
        return _vanillaSnapshot.TryGetValue(morphName, out float v) ? v : 0f;
    }

    public void CaptureCurrentIntoState(TargetContext ctx, RaceMenuState state)
    {
        ScanTarget(ctx, force: false);
        foreach (var m in _discovered)
        {
            if (m.TargetRenderers.Count == 0) continue;
            var r = m.TargetRenderers[0];
            if (r == null) continue;
            int idx = r.GetBlendshapeIndex(m.Name);
            if (idx >= 0)
            {
                float w = NormalizeWeight(r.GetBlendshapeWeight((ushort)idx));
                if (Mathf.Abs(w - GetDefaultWeight(m.Name)) > 0.002f || state.Morphs.ContainsKey(m.Name))
                    state.Morphs[m.Name] = w;
            }
        }
    }

    /// <summary>Captures ALL live head/face blendshape weights for preset saving so loading onto any other vanilla preset restores the exact face!</summary>
    public void CaptureAllForPreset(TargetContext ctx, RaceMenuState state)
    {
        ScanTarget(ctx, force: true);
        foreach (var m in _discovered)
        {
            if (m.Category == MorphCategory.Body) continue;
            string lower = m.Name.ToLowerInvariant();
            if (lower == "female" || lower == "male" || lower.Contains("gender")) continue;
            if (m.TargetRenderers.Count == 0) continue;
            var r = m.TargetRenderers[0];
            if (r == null) continue;
            int idx = r.GetBlendshapeIndex(m.Name);
            if (idx >= 0)
            {
                float w = NormalizeWeight(r.GetBlendshapeWeight((ushort)idx));
                state.Morphs[m.Name] = w;
            }
        }
    }

    public void SetMorph(TargetContext ctx, RaceMenuState state, string morphName, float weight)
    {
        if (string.IsNullOrEmpty(morphName)) return;
        float def = GetDefaultWeight(morphName);
        if (Mathf.Abs(weight - def) < 0.002f)
            state.Morphs.Remove(morphName);
        else
            state.Morphs[morphName] = weight;
        ApplySingle(ctx, morphName, weight);
    }

    public float GetMorph(TargetContext ctx, RaceMenuState state, string morphName)
    {
        if (state.Morphs.TryGetValue(morphName, out float val))
            return val;

        if (_vanillaSnapshot.TryGetValue(morphName, out float snap))
            return snap;

        if (_byName.TryGetValue(morphName, out var entry) && entry.TargetRenderers.Count > 0)
        {
            var r = entry.TargetRenderers[0];
            if (r != null)
            {
                int idx = r.GetBlendshapeIndex(morphName);
                if (idx >= 0) return NormalizeWeight(r.GetBlendshapeWeight((ushort)idx));
            }
        }
        return 0f;
    }

    public void ApplySingle(TargetContext ctx, string morphName, float weight)
    {
        if (ctx == null || !ctx.IsValid || ctx.RootObject == null) return;
        // Always query live renderers so newly equipped hair/scalp/beard KandraRenderers NEVER miss morph weights!
        var renderers = ctx.RootObject.GetComponentsInChildren<KandraRenderer>(true);
        foreach (var r in renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            r.EnsureInitialized();
            int idx = r.GetBlendshapeIndex(morphName);
            if (idx >= 0)
                r.SetBlendshapeWeightChecked((ushort)idx, weight);
        }
    }

    public void ApplyAll(TargetContext ctx, RaceMenuState state, bool resetUnspecified = false)
    {
        if (ctx == null || !ctx.IsValid || ctx.RootObject == null || state == null) return;
        if (!resetUnspecified && state.Morphs.Count == 0) return;

        var renderers = ctx.RootObject.GetComponentsInChildren<KandraRenderer>(true);
        foreach (var r in renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            r.EnsureInitialized();

            if (resetUnspecified)
            {
                foreach (var m in _discovered)
                {
                    if (m.Category == MorphCategory.Body) continue;
                    string lower = m.Name.ToLowerInvariant();
                    if (lower == "female" || lower == "male" || lower.Contains("gender")) continue;
                    if (state.Morphs.ContainsKey(m.Name)) continue;
                    int defIdx = r.GetBlendshapeIndex(m.Name);
                    if (defIdx >= 0)
                        r.SetBlendshapeWeightChecked((ushort)defIdx, GetDefaultWeight(m.Name));
                }
            }

            foreach (var kv in state.Morphs)
            {
                int idx = r.GetBlendshapeIndex(kv.Key);
                if (idx >= 0)
                    r.SetBlendshapeWeightChecked((ushort)idx, kv.Value);
            }
        }
    }

    /// <summary>
    /// v1.16.0: applies the state's blendshape overrides (and the BodyFat body shape) straight onto every Kandra renderer
    /// under <paramref name="root"/>. Used right inside BlendShapesFeature.Spawn for the in-world hero and for
    /// HeroRenderer previews (inventory / character sheet), so face shapes never pop in a few frames later.
    /// </summary>
    public void ApplyAllToRoot(GameObject root, RaceMenuState state)
    {
        if (root == null || state == null) return;
        bool hasFat = state.BodyFat > 0f;
        if (state.Morphs.Count == 0 && !hasFat) return;

        float fatWeight = hasFat ? Mathf.Clamp(state.BodyFat * 1.35f, 0f, 1.5f) : 0f;
        var renderers = root.GetComponentsInChildren<KandraRenderer>(true);
        foreach (var r in renderers)
        {
            if (r == null || r.rendererData.mesh == null) continue;
            r.EnsureInitialized();

            foreach (var kv in state.Morphs)
            {
                int idx = r.GetBlendshapeIndex(kv.Key);
                if (idx >= 0)
                    r.SetBlendshapeWeightChecked((ushort)idx, kv.Value);
            }

            if (hasFat && r.rendererData.mesh.blendshapesNames != null)
            {
                var bsNames = r.rendererData.mesh.blendshapesNames;
                for (int i = 0; i < bsNames.Length; i++)
                {
                    if (bsNames[i] != null && bsNames[i].IndexOf("fat", StringComparison.OrdinalIgnoreCase) >= 0)
                        r.SetBlendshapeWeightChecked((ushort)i, fatWeight);
                }
            }
        }
    }

    public void ResetCategory(TargetContext ctx, RaceMenuState state, MorphCategory category)
    {
        foreach (var m in _discovered)
        {
            if (category == MorphCategory.All || m.Category == category)
            {
                state.Morphs.Remove(m.Name);
                ApplySingle(ctx, m.Name, GetDefaultWeight(m.Name));
            }
        }
    }

    public void Randomize(TargetContext ctx, RaceMenuState state, MorphCategory category, float intensity = 0.55f)
    {
        foreach (var m in _discovered)
        {
            if (category != MorphCategory.All && m.Category != category) continue;
            string lower = m.Name.ToLowerInvariant();
            if (lower.Contains("female") || lower.Contains("male") || lower.Contains("gender"))
                continue;

            float w = UnityEngine.Random.Range(-intensity, intensity);
            state.Morphs[m.Name] = w;
            ApplySingle(ctx, m.Name, w);
        }
    }

    private static float NormalizeWeight(float raw)
    {
        if (Mathf.Abs(raw) > 5f) return Mathf.Clamp(raw / 100f, -2.5f, 2.5f);
        return raw;
    }

    private string FormatDisplayName(string raw)
    {
        if (_labelMap.TryGetValue(raw, out string mapped))
            return mapped;

        string s = raw;
        string[] prefixes = { "CC_Base_", "CC_", "BS_", "Shape_", "Face_", "Body_" };
        foreach (string p in prefixes)
        {
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(p.Length);
                break;
            }
        }
        s = s.Replace('_', ' ').Trim();
        if (s.Length >= 3 && s[s.Length - 2] == '0' && char.IsDigit(s[s.Length - 1]) && s[s.Length - 3] == ' ')
            s = s.Substring(0, s.Length - 2) + s[s.Length - 1];
        return s;
    }

    private static MorphCategory ClassifyMorph(string name)
    {
        string l = name.ToLowerInvariant();
        if (l.Contains("eye") && !l.Contains("brow")) return MorphCategory.Eyes;
        if (l.Contains("brow") || l.Contains("forehead")) return MorphCategory.Brow;
        if (l.Contains("nose") || l.Contains("nostril") || l.Contains("bridge")) return MorphCategory.Nose;
        if (l.Contains("mouth") || l.Contains("lip") || l.Contains("smile")) return MorphCategory.MouthAndLips;
        if (l.Contains("jaw") || l.Contains("chin")) return MorphCategory.JawAndChin;
        if (l.Contains("cheek") || l.Contains("ear") || l.Contains("temple")) return MorphCategory.CheeksAndEars;
        if (l.Contains("body") || l.Contains("muscle") || l.Contains("fat") || l.Contains("thin") ||
            l.Contains("chest") || l.Contains("breast") || l.Contains("waist") || l.Contains("hip") ||
            l.Contains("shoulder") || l.Contains("weight") || l.Contains("female") || l.Contains("male"))
            return MorphCategory.Body;
        if (l.Contains("head") || l.Contains("face") || l.Contains("skull") || l.Contains("neck"))
            return MorphCategory.HeadAndFace;
        return MorphCategory.Other;
    }
}
