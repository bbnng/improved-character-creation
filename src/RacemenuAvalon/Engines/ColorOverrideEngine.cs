using System;
using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Character.Features.Config;
using RacemenuAvalon.Core;
using RacemenuAvalon.UI.Native;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Applies unlimited full-spectrum RGBA/HSV color & shader overrides directly to instanced
/// Kandra materials for Skin, Eyes, Eyebrows, Hair, Beard, and 4-channel Face/Body Tattoos.
/// Also reads exact live vanilla colors so color chips & popovers ALWAYS match the character's
/// active color by default (v1.8.0).
/// </summary>
public sealed class ColorOverrideEngine
{
    private static readonly int SkinDiffuseColorId = Shader.PropertyToID("_DiffuseColor");
    private static readonly int EyeIrisTintId = Shader.PropertyToID("_Iris_Tint");
    private static readonly int EyeIrisBaseColorId = Shader.PropertyToID("_Iris_BaseColor");
    private static readonly int EyeIrisTilingId = Shader.PropertyToID("_Iris_Tiling");
    private static readonly int EyePupilSizeId = Shader.PropertyToID("_Pupil_Size");
    private static readonly int EyeLimbalSizeId = Shader.PropertyToID("_Limbal_Ring_Size");
    private static readonly int EyeLimbalIntensityId = Shader.PropertyToID("_Limbal_Ring_Intensity");
    private static readonly int EyeIrisEmissionId = Shader.PropertyToID("_Iris_Emission_Intensity");
    private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");
    private static readonly int EmissiveIntensityId = Shader.PropertyToID("_EmissiveIntensity");
    // The game's eye Shader Graph has no _EmissiveColor: its glow is (iris mask) * _EmissionColor * _Iris_Emission_Intensity,
    // and _EmissionColor is white by default -> the glow ignored the chosen colour and blew out to white/blue.
    private static readonly int EyeEmissionColorId = Shader.PropertyToID("_EmissionColor");

    private readonly Dictionary<int, Texture2D> _cleanedIrisTextures = new Dictionary<int, Texture2D>();
    private readonly HashSet<int> _cleanedIrisResultIds = new HashSet<int>();

    private struct EyeShaderBaseline
    {
        public Color IrisTint;
        public float IrisTiling;
        public float PupilSize;
        public float LimbalSize;
        public float LimbalIntensity;
        public float IrisEmission;
        public Color EmissiveColor;
        public float EmissiveIntensity;
        public Color EmissionColor;
        public Material Mat;
        public bool HasIrisTint, HasIrisTiling, HasPupilSize, HasLimbalSize, HasLimbalIntensity, HasIrisEmission, HasEmissiveColor, HasEmissiveIntensity, HasEmissionColor;
    }

    private readonly Dictionary<int, EyeShaderBaseline> _eyeBaselines = new Dictionary<int, EyeShaderBaseline>();

    private struct HairMaterialBaseline
    {
        public Material Mat;
        public bool HasDiffuseColor, HasDiffuseStrength, HasScalpColor, HasRootColor, HasEndColor, HasHighlightA, HasHighlightB, HasSpecularTint;
        public Color DiffuseColor, ScalpColor, RootColor, EndColor, HighlightA, HighlightB, SpecularTint;
        public float DiffuseStrength;
    }

    private readonly Dictionary<int, HairMaterialBaseline> _hairBaselines = new Dictionary<int, HairMaterialBaseline>();
    private static System.Reflection.FieldInfo _fHairConfig;
    private static System.Reflection.FieldInfo _fBeardConfig;

    // Hair shader properties (exact IDs from CharacterHairColor)
    private static readonly int HairDiffuseColorId = Shader.PropertyToID("_DiffuseColor");
    private static readonly int HairDiffuseStrengthId = Shader.PropertyToID("_DiffuseStrength");
    private static readonly int HairScalpColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int HairSpecularTintId = Shader.PropertyToID("_SpecularTint");
    private static readonly int HairRootColorId = Shader.PropertyToID("_RootColor");
    private static readonly int HairEndColorId = Shader.PropertyToID("_EndColor");
    private static readonly int HairHighlightAColorId = Shader.PropertyToID("_HighlightAColor");
    private static readonly int HairHighlightBColorId = Shader.PropertyToID("_HighlightBColor");

    // Tattoo 4-channel shader properties (exact IDs from TattooFeature)
    private static readonly int TattooWyrdlookId = Shader.PropertyToID("_TattooWyrdlook");
    private static readonly int TattooMapId = Shader.PropertyToID("_TattooMaskMap");
    private static readonly int TattooColorAId = Shader.PropertyToID("_TattooColorA");
    private static readonly int TattooColorBId = Shader.PropertyToID("_TattooColorB");
    private static readonly int TattooColorCId = Shader.PropertyToID("_TattooColorC");
    private static readonly int TattooColorDId = Shader.PropertyToID("_TattooColorD");
    private static readonly int TattooEmissiveAId = Shader.PropertyToID("_TattooEmissiveA");
    private static readonly int TattooEmissiveBId = Shader.PropertyToID("_TattooEmissiveB");
    private static readonly int TattooEmissiveCId = Shader.PropertyToID("_TattooEmissiveC");
    private static readonly int TattooEmissiveDId = Shader.PropertyToID("_TattooEmissiveD");

    private bool _skinAlbedoCalibrated;
    private Color _skinBaseAlbedo = Color.white;

    /// <summary>
    /// Self-calibrates the skin shader's base texture albedo from vanilla's SkinColor table (ui / tint).
    /// When vanilla uses a white tint on top of a peach albedo texture, this maps the picker's visual
    /// skin color seamlessly to the shader's multiplicative _DiffuseColor with zero jump!
    /// </summary>
    public Color GetSkinBaseAlbedo()
    {
        if (_skinAlbedoCalibrated) return _skinBaseAlbedo;
        var tpl = TargetContext.GetTemplate();
        if (tpl == null || tpl.SkinColorsCount <= 0) return Color.white;

        float bestSum = -1f;
        Color bestUi = Color.white;
        Color bestTint = Color.white;
        for (int i = 0; i < tpl.SkinColorsCount; i++)
        {
            var sc = RuntimeCompat.SkinColorAt(tpl, i);
            float tintSum = sc.tint.r + sc.tint.g + sc.tint.b;
            float uiSum = sc.ui.r + sc.ui.g + sc.ui.b;
            if (uiSum > 0.1f && tintSum > bestSum)
            {
                bestSum = tintSum;
                bestUi = sc.ui;
                bestTint = sc.tint;
            }
        }

        if (bestSum > 0.15f)
        {
            _skinBaseAlbedo = new Color(
                Mathf.Clamp(bestUi.r / Mathf.Max(bestTint.r, 0.08f), 0.35f, 1f),
                Mathf.Clamp(bestUi.g / Mathf.Max(bestTint.g, 0.08f), 0.35f, 1f),
                Mathf.Clamp(bestUi.b / Mathf.Max(bestTint.b, 0.08f), 0.35f, 1f),
                1f);
            _skinAlbedoCalibrated = true;
        }
        return _skinBaseAlbedo;
    }

    public SerializableColor GetDisplaySkinColor(TargetContext ctx, ColorProfile colors)
    {
        if (colors != null && colors.SkinColorEnabled)
            return colors.SkinColor;

        var cc = ctx?.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc != null && tpl != null)
        {
            int idx = cc.GetSkinColorIndex();
            if (idx >= 0 && idx < tpl.SkinColorsCount)
            {
                var sc = RuntimeCompat.SkinColorAt(tpl, idx);
                if (sc.ui.r + sc.ui.g + sc.ui.b > 0.05f)
                    return new Color(sc.ui.r, sc.ui.g, sc.ui.b, 1f);
                return new Color(sc.tint.r, sc.tint.g, sc.tint.b, 1f);
            }
        }

        if (ctx != null && ctx.IsValid)
        {
            var baseAlb = GetSkinBaseAlbedo();
            if (ctx.Features?.SkinColor != null)
            {
                Color t = ctx.Features.SkinColor.Color;
                return new Color(Mathf.Clamp01(t.r * baseAlb.r), Mathf.Clamp01(t.g * baseAlb.g), Mathf.Clamp01(t.b * baseAlb.b), 1f);
            }
            var skins = ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Skin | RendererMarkerMaterialType.Face);
            if (skins.Count > 0 && skins[0].mat.HasProperty(SkinDiffuseColorId))
            {
                Color t = skins[0].mat.GetColor(SkinDiffuseColorId);
                return new Color(Mathf.Clamp01(t.r * baseAlb.r), Mathf.Clamp01(t.g * baseAlb.g), Mathf.Clamp01(t.b * baseAlb.b), 1f);
            }
        }

        return colors != null ? colors.SkinColor : new SerializableColor(0.86f, 0.70f, 0.59f, 1f);
    }

    public SerializableColor GetDisplayEyeColor(TargetContext ctx, ColorProfile colors)
    {
        if (colors != null && colors.EyeColorEnabled)
            return colors.EyeColor;

        var cc = ctx?.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc != null && tpl != null)
        {
            int idx = cc.GetEyeColorIndex();
            if (idx >= 0 && idx < tpl.EyeColorsCount)
            {
                var ec = RuntimeCompat.EyeColorAt(tpl, idx);
                if (ec.tint.r + ec.tint.g + ec.tint.b > 0.05f && (ec.tint.r < 0.98f || ec.tint.g < 0.98f || ec.tint.b < 0.98f))
                    return new Color(ec.tint.r, ec.tint.g, ec.tint.b, 1f);
                if (ec.ui.r + ec.ui.g + ec.ui.b > 0.05f)
                    return new Color(ec.ui.r, ec.ui.g, ec.ui.b, 1f);
            }
        }

        if (ctx != null && ctx.IsValid)
        {
            if (ctx.Features?.Eyes != null)
            {
                Color c = ctx.Features.Eyes.Color;
                return new Color(c.r, c.g, c.b, 1f);
            }
            var eyes = ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes);
            if (eyes.Count > 0 && eyes[0].mat.HasProperty(EyeIrisTintId))
            {
                Color c = eyes[0].mat.GetColor(EyeIrisTintId);
                return new Color(c.r, c.g, c.b, 1f);
            }
        }

        return colors != null ? colors.EyeColor : new SerializableColor(0.45f, 0.65f, 0.78f, 1f);
    }

    public SerializableColor GetDisplayHairColor(TargetContext ctx, ColorProfile colors, bool isBeard)
    {
        var cfg = colors != null ? (isBeard ? colors.BeardColor : colors.HairColor) : null;
        if (cfg != null && cfg.Enabled)
            return cfg.DiffuseColor;

        if (isBeard && colors != null && colors.SyncBeardToHair && colors.HairColor.Enabled)
            return colors.HairColor.DiffuseColor;

        if (TryGetVanillaHairData(ctx, isBeard, out var data))
        {
            Color c = data.diffuseColor.active ? data.diffuseColor.value : data.tint;
            return new Color(c.r, c.g, c.b, 1f);
        }

        if (ctx != null && ctx.IsValid)
        {
            foreach (var hc in ctx.RootObject.GetComponentsInChildren<HairController>(true))
            {
                if (hc == null || hc.IsBeard != isBeard) continue;
                var kr = hc.GetComponentInChildren<KandraRenderer>(true);
                var mats = kr?.rendererData.RenderingMaterials;
                if (mats != null && mats.Length > 0 && mats[0] != null && mats[0].HasProperty(HairDiffuseColorId))
                {
                    Color c = mats[0].GetColor(HairDiffuseColorId);
                    return new Color(c.r, c.g, c.b, 1f);
                }
            }
        }

        return cfg != null ? cfg.DiffuseColor : new SerializableColor(0.28f, 0.19f, 0.12f, 1f);
    }

    public SerializableColor GetDisplayEyebrowColor(TargetContext ctx, ColorProfile colors)
    {
        if (colors != null && colors.SyncEyebrowToHair && colors.HairColor.Enabled)
            return colors.HairColor.DiffuseColor;

        if (colors != null && colors.EyebrowColorEnabled)
            return colors.EyebrowColor;

        if (ctx != null && ctx.IsValid)
        {
            var brows = ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyebrows);
            if (brows.Count > 0 && brows[0].mat.HasProperty(HairDiffuseColorId))
            {
                Color c = brows[0].mat.GetColor(HairDiffuseColorId);
                if (c.r + c.g + c.b > 0.02f)
                    return new Color(c.r, c.g, c.b, 1f);
            }
        }

        return GetDisplayHairColor(ctx, colors, isBeard: false);
    }

    public SerializableColor GetDisplayTattooColor(TargetContext ctx, ColorProfile colors, bool isFace)
    {
        var tc = colors != null ? (isFace ? colors.FaceTattooColor : colors.BodyTattooColor) : null;
        if (tc != null && tc.Enabled)
            return tc.ColorC;

        var marker = isFace ? (RendererMarkerMaterialType.Face | RendererMarkerMaterialType.Head) : RendererMarkerMaterialType.Body;
        if (ctx != null && ctx.IsValid)
        {
            foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
            {
                if (MaterialHasActiveTattoo(mat) && mat.HasProperty(TattooColorCId))
                {
                    Color c = mat.GetColor(TattooColorCId);
                    if (c.a > 0.05f)
                        return new Color(c.r, c.g, c.b, 1f);
                }
            }
        }

        var cc = ctx?.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc != null && tpl != null)
        {
            int idx = isFace ? cc.GetFaceTattooColorIndex() : cc.GetBodyTattooColorIndex();
            if (idx >= 0 && idx < tpl.TattooColorsCount)
            {
                var col = RuntimeCompat.TattooColorAt(tpl, idx);
                Color c = (col.ui.r + col.ui.g + col.ui.b > 0.02f) ? col.ui : col.tint;
                return new Color(c.r, c.g, c.b, 1f);
            }
        }

        return tc != null ? tc.ColorC : new SerializableColor(0.14f, 0.12f, 0.11f, 1f);
    }

    /// <summary>
    /// Seeds all 8 channels of a HairColorOverride from the character's currently active vanilla hair/beard
    /// config before the user edits any single channel, preventing hardcoded fallback colors from overriding dye channels.
    /// </summary>
    public void SeedHairOverrideFromVanilla(TargetContext ctx, HairColorOverride target, bool isBeard)
    {
        if (target == null || target.Enabled) return;
        if (!TryGetVanillaHairData(ctx, isBeard, out var d)) return;

        ApplyVanillaHairDataToOverride(d, target, isBeard, applyDyeChannels: true);
    }

    public static void DeriveDyeChannelsFromBase(HairColorOverride target, Color baseCol)
    {
        if (target == null) return;
        Color c = new Color(baseCol.r, baseCol.g, baseCol.b, 1f);
        // Matches vanilla default hair (#8C7967) channel proportions:
        // Scalp = #29231E (~0.291x), Root/Tip = base, Highlights = warm brighter (~1.30x/1.22x), Specular = muted (~0.55x)
        const float ScalpDarkenRatio = 0.291f;
        target.ScalpColor = new Color(c.r * ScalpDarkenRatio, c.g * ScalpDarkenRatio, c.b * ScalpDarkenRatio, 1f);
        target.RootColor = c;
        target.EndColor = c;
        target.HighlightAColor = new Color(Mathf.Clamp01(c.r * 1.30f), Mathf.Clamp01(c.g * 1.30f), Mathf.Clamp01(c.b * 1.30f), 1f);
        target.HighlightBColor = new Color(Mathf.Clamp01(c.r * 1.22f), Mathf.Clamp01(c.g * 1.22f), Mathf.Clamp01(c.b * 1.22f), 1f);
        target.SpecularTint = new Color(c.r * 0.55f, c.g * 0.55f, c.b * 0.55f, 1f);
    }

    public static void ApplyVanillaHairDataToOverride(CharacterHairColor d, HairColorOverride target, bool isBeard, bool applyDyeChannels)
    {
        if (target == null) return;
        Color baseCol = d.diffuseColor.active ? d.diffuseColor.value : d.tint;
        target.DiffuseColor = new Color(baseCol.r, baseCol.g, baseCol.b, 1f);
        if (!applyDyeChannels) return;
        if (isBeard)
        {
            if (d.beardDiffuseStrength.active) target.DiffuseStrength = d.beardDiffuseStrength.value;
            target.ScalpColor = d.beardScalpColor.active ? d.beardScalpColor.value : baseCol;
            target.RootColor = d.beardRootColor.active ? d.beardRootColor.value : baseCol * 0.75f;
            target.EndColor = d.beardEndColor.active ? d.beardEndColor.value : baseCol;
            target.HighlightAColor = d.beardHighlightAColor.active ? d.beardHighlightAColor.value : baseCol * 1.2f;
            target.HighlightBColor = d.beardHighlightBColor.active ? d.beardHighlightBColor.value : baseCol * 1.1f;
            target.SpecularTint = d.beardSpecularTintColor.active ? d.beardSpecularTintColor.value : Color.white;
        }
        else
        {
            if (d.diffuseStrength.active) target.DiffuseStrength = d.diffuseStrength.value;
            target.ScalpColor = d.scalpColor.active ? d.scalpColor.value : baseCol;
            target.RootColor = d.rootColor.active ? d.rootColor.value : baseCol * 0.75f;
            target.EndColor = d.endColor.active ? d.endColor.value : baseCol;
            target.HighlightAColor = d.highlightAColor.active ? d.highlightAColor.value : baseCol * 1.2f;
            target.HighlightBColor = d.highlightBColor.active ? d.highlightBColor.value : baseCol * 1.1f;
            target.SpecularTint = d.specularTintColor.active ? d.specularTintColor.value : Color.white;
        }
    }

    private static bool HasAuthoredColor(Color c) => c.a > 0.01f;

    public List<ColorPresetSwatch> GetVanillaSkinPresets()
    {
        var list = new List<ColorPresetSwatch>();
        var tpl = TargetContext.GetTemplate();
        if (tpl == null) return list;
        for (int i = 0; i < tpl.SkinColorsCount; i++)
        {
            var sc = RuntimeCompat.SkinColorAt(tpl, i);
            Color ui = HasAuthoredColor(sc.ui) ? sc.ui : sc.tint;
            ui.a = 1f;
            list.Add(new ColorPresetSwatch(ui, ui));
        }
        return list;
    }

    public List<ColorPresetSwatch> GetVanillaEyePresets()
    {
        var list = new List<ColorPresetSwatch>();
        var tpl = TargetContext.GetTemplate();
        if (tpl == null) return list;
        for (int i = 0; i < tpl.EyeColorsCount; i++)
        {
            var ec = RuntimeCompat.EyeColorAt(tpl, i);
            Color ui = HasAuthoredColor(ec.ui) ? ec.ui : ec.tint;
            Color tint = HasAuthoredColor(ec.tint) ? ec.tint : ui;
            ui.a = 1f;
            tint.a = 1f;
            list.Add(new ColorPresetSwatch(ui, tint));
        }
        return list;
    }

    public List<ColorPresetSwatch> GetVanillaHairPresets(Action<CharacterHairColor> onPresetSelected = null)
    {
        var list = new List<ColorPresetSwatch>();
        var tpl = TargetContext.GetTemplate();
        if (tpl == null) return list;
        for (int i = 0; i < tpl.HairColorsCount; i++)
        {
            var hc = RuntimeCompat.HairColorAt(tpl, i);
            bool hasConfig = hc.config != null;
            CharacterHairColor data = hasConfig ? hc.config.data : default;
            Color diffuse = hasConfig
                ? (data.diffuseColor.active ? data.diffuseColor.value : data.tint)
                : hc.ui;
            Color ui = HasAuthoredColor(hc.ui) ? hc.ui : diffuse;
            Color pick = HasAuthoredColor(diffuse) ? diffuse : ui;
            ui.a = 1f;
            pick.a = 1f;
            Action cb = (onPresetSelected != null && hasConfig) ? () => onPresetSelected(data) : null;
            list.Add(new ColorPresetSwatch(ui, pick, cb));
        }
        return list;
    }

    public List<ColorPresetSwatch> GetVanillaTattooPresets()
    {
        var list = new List<ColorPresetSwatch>();
        var tpl = TargetContext.GetTemplate();
        if (tpl == null) return list;
        for (int i = 0; i < tpl.TattooColorsCount; i++)
        {
            var tc = RuntimeCompat.TattooColorAt(tpl, i);
            Color ui = HasAuthoredColor(tc.ui) ? tc.ui : tc.tint;
            Color tint = HasAuthoredColor(tc.tint) ? tc.tint : ui;
            ui.a = 1f;
            tint.a = 1f;
            list.Add(new ColorPresetSwatch(ui, tint));
        }
        return list;
    }

    private static bool TryGetVanillaHairData(TargetContext ctx, bool isBeard, out CharacterHairColor data)
    {
        data = default;
        var cc = ctx?.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc == null || tpl == null) return false;
        int idx = isBeard ? cc.GetBeardColorIndex() : cc.GetHairColorIndex();
        if (idx < 0 || idx >= tpl.HairColorsCount) return false;
        var hc = RuntimeCompat.HairColorAt(tpl, idx).config;
        if (hc == null) return false;
        data = hc.data;
        return true;
    }

    public void ApplyAll(TargetContext ctx, ColorProfile colors)
    {
        if (ctx == null || !ctx.IsValid || colors == null) return;

        if (colors.SkinColorEnabled)
            ApplySkinColor(ctx, colors.SkinColor);

        if (colors.EyeColorEnabled)
            ApplyEyeColor(ctx, colors.EyeColor, colors.EyeEmissive);
        else if (_eyeBaselines.Count > 0)
            RevertEyeColor(ctx); // e.g. preset/co-save without a custom eye colour: drop a previous custom tint + glow

        ApplyEyeShaderParams(ctx, colors);

        if (colors.SyncEyebrowToHair && colors.HairColor.Enabled)
            ApplyEyebrowColor(ctx, colors.HairColor.DiffuseColor);
        else if (colors.EyebrowColorEnabled)
            ApplyEyebrowColor(ctx, colors.EyebrowColor);

        if (colors.HairColor.Enabled)
            ApplyHairOrBeardColor(ctx, colors.HairColor, isBeard: false);

        if (colors.SyncBeardToHair && colors.HairColor.Enabled)
            ApplyHairOrBeardColor(ctx, colors.HairColor, isBeard: true);
        else if (colors.BeardColor.Enabled)
            ApplyHairOrBeardColor(ctx, colors.BeardColor, isBeard: true);

        if (colors.FaceTattooColor.Enabled)
            ApplyTattooColors(ctx, RendererMarkerMaterialType.Face | RendererMarkerMaterialType.Head, colors.FaceTattooColor);

        if (colors.BodyTattooColor.Enabled)
            ApplyTattooColors(ctx, RendererMarkerMaterialType.Body, colors.BodyTattooColor);
    }

    public void ApplySkinColor(TargetContext ctx, Color displayColor)
    {
        if (ctx == null || !ctx.IsValid) return;
        Color baseAlb = GetSkinBaseAlbedo();
        Color shaderTint = new Color(
            Mathf.Clamp(displayColor.r / Mathf.Max(baseAlb.r, 0.25f), 0f, 2.2f),
            Mathf.Clamp(displayColor.g / Mathf.Max(baseAlb.g, 0.25f), 0f, 2.2f),
            Mathf.Clamp(displayColor.b / Mathf.Max(baseAlb.b, 0.25f), 0f, 2.2f),
            1f);

        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Skin | RendererMarkerMaterialType.Face | RendererMarkerMaterialType.Head | RendererMarkerMaterialType.Body))
        {
            if (mat.HasProperty(SkinDiffuseColorId))
                mat.SetColor(SkinDiffuseColorId, shaderTint);
        }
    }

    private EyeShaderBaseline GetOrCaptureEyeBaseline(Material mat)
    {
        int id = mat.GetInstanceID();
        if (_eyeBaselines.TryGetValue(id, out var existing))
            return existing;

        // Kandra eye materials are per-renderer Instantiate()d copies (MaterialBroker.CreateInstanced) that vanilla only
        // ever touches through _Iris_Tint, so the first read of a fresh instance is the true vanilla value.
        // Instances are Destroy()ed when released, so prune baselines of DEAD instances only (never a live one: re-capturing a
        // live, already-modified material would bake our own override into its "vanilla" baseline).
        if (_eyeBaselines.Count > 32)
        {
            var dead = new List<int>();
            foreach (var kv in _eyeBaselines)
                if (kv.Value.Mat == null) dead.Add(kv.Key);
            foreach (int k in dead) _eyeBaselines.Remove(k);
        }

        var b = new EyeShaderBaseline
        {
            Mat = mat,
            HasIrisTint = mat.HasProperty(EyeIrisTintId),
            HasIrisTiling = mat.HasProperty(EyeIrisTilingId),
            HasPupilSize = mat.HasProperty(EyePupilSizeId),
            HasLimbalSize = mat.HasProperty(EyeLimbalSizeId),
            HasLimbalIntensity = mat.HasProperty(EyeLimbalIntensityId),
            HasIrisEmission = mat.HasProperty(EyeIrisEmissionId),
            HasEmissiveColor = mat.HasProperty(EmissiveColorId),
            HasEmissiveIntensity = mat.HasProperty(EmissiveIntensityId),
            HasEmissionColor = mat.HasProperty(EyeEmissionColorId)
        };
        b.IrisTint = b.HasIrisTint ? mat.GetColor(EyeIrisTintId) : Color.white;
        b.IrisTiling = b.HasIrisTiling ? mat.GetFloat(EyeIrisTilingId) : 3.88f;
        b.PupilSize = b.HasPupilSize ? mat.GetFloat(EyePupilSizeId) : 1.0f;
        b.LimbalSize = b.HasLimbalSize ? mat.GetFloat(EyeLimbalSizeId) : 0.273f;
        b.LimbalIntensity = b.HasLimbalIntensity ? mat.GetFloat(EyeLimbalIntensityId) : 4.42f;
        b.IrisEmission = b.HasIrisEmission ? mat.GetFloat(EyeIrisEmissionId) : 1.0f;
        b.EmissiveColor = b.HasEmissiveColor ? mat.GetColor(EmissiveColorId) : Color.black;
        b.EmissiveIntensity = b.HasEmissiveIntensity ? mat.GetFloat(EmissiveIntensityId) : 0f;
        b.EmissionColor = b.HasEmissionColor ? mat.GetColor(EyeEmissionColorId) : Color.white;
        _eyeBaselines[id] = b;
        return b;
    }

    public static bool HasCustomEyeShaderParams(ColorProfile colors)
    {
        if (colors == null) return false;
        return Mathf.Abs(colors.IrisSize - 1.0f) > 0.002f ||
               Mathf.Abs(colors.PupilSize - 1.0f) > 0.002f ||
               Mathf.Abs(colors.LimbalRingSize - 1.0f) > 0.002f ||
               Mathf.Abs(colors.LimbalRingIntensity - 1.0f) > 0.002f;
    }

    /// <summary>
    /// Scales the captured vanilla value by <paramref name="mult"/>. At (near) neutral the EXACT vanilla value is written
    /// back, so Reset Iris / slider at 100% can never alter the vanilla look (the old absolute clamps such as 0.55 for the
    /// limbal size or the "&lt;0.05 means 1.0" substitution changed vanilla materials whose values lay outside them).
    /// </summary>
    private static float ScaleFromBaseline(float baseline, float mult, float substituteIfZero)
    {
        if (Mathf.Abs(mult - 1f) <= 0.002f) return baseline;
        float b = Mathf.Abs(baseline) < 1e-4f ? substituteIfZero : baseline;
        return b * mult;
    }

    // Exact TG/Character/Eye/Eye pixel-shader radial UV equation (from disassembled GBuffer/Forward PS):
    //   r_irisUV(d) = d * (_Iris_Tiling + max(0, 1 - 8*d) * (8 * _Pupil_Size - 6))
    // Iris disc fills ~0.48 radius in irisUV space; pupil disc fills ~0.14 radius in irisUV space.
    private const float ShaderIrisUvRadius = 0.48f;
    private const float ShaderPupilUvRadius = 0.14f;

    private static float EvalEyeShaderUvRadius(float d, float irisTiling, float pupilK)
    {
        float pm = Mathf.Max(0f, 1f - 8f * d);
        return d * (irisTiling + pm * pupilK);
    }

    private static float SolveEyeRadiusForTarget(float irisTiling, float pupilK, float targetUvR)
    {
        float lo = 0f;
        for (int i = 1; i <= 500; i++)
        {
            float d = i * 0.001f;
            if (EvalEyeShaderUvRadius(d, irisTiling, pupilK) >= targetUvR)
            {
                float hi = d;
                for (int it = 0; it < 18; it++)
                {
                    float mid = 0.5f * (lo + hi);
                    if (EvalEyeShaderUvRadius(mid, irisTiling, pupilK) >= targetUvR)
                        hi = mid;
                    else
                        lo = mid;
                }
                return hi;
            }
            lo = d;
        }
        return float.NaN;
    }

    /// <summary>
    /// Solves the exact coupled shader equation of <c>TG/Character/Eye/Eye</c> so that:
    ///   - <paramref name="irisMult"/> scales ONLY the outer iris diameter (&gt;1 = bigger iris, &lt;1 = smaller iris),
    ///   - <paramref name="pupilMult"/> scales ONLY the pupil diameter (&gt;1 = larger/dilated pupil, &lt;1 = smaller/pinpoint pupil)
    ///     without EVER shrinking or expanding the outer iris,
    ///   - Neither a second iris ring on the sclera nor UV foldover inside the pupil can occur,
    ///   - At (1.0, 1.0) the exact vanilla baseline floats are returned untouched.
    /// </summary>
    private static void SolveDecoupledIrisAndPupil(float baseT, float baseP, float irisMult, float pupilMult, out float outT, out float outP)
    {
        if (Mathf.Abs(irisMult - 1f) <= 0.002f && Mathf.Abs(pupilMult - 1f) <= 0.002f)
        {
            outT = baseT;
            outP = baseP;
            return;
        }

        float k0 = 8f * baseP - 6f;
        float dI0 = SolveEyeRadiusForTarget(baseT, k0, ShaderIrisUvRadius);
        float dP0 = SolveEyeRadiusForTarget(baseT, k0, ShaderPupilUvRadius);
        if (float.IsNaN(dI0) || float.IsNaN(dP0) || dI0 <= 1e-4f || dP0 <= 1e-4f)
        {
            outT = baseT / irisMult;
            outP = baseP;
            return;
        }

        float dI = dI0 * irisMult;
        float pmI = Mathf.Max(0f, 1f - 8f * dI);
        float baseTAtEdge = ShaderIrisUvRadius / dI;

        // Safe upper bound on K = 8*P - 6 (smallest/pinpoint pupil):
        //  1) If dI < 0.125, T must stay > 8*R_iris so f(0.125) > R_iris (prevents second iris ring on sclera).
        //     Exact cancellation: (R_iris/dI - 8*R_iris)/(1 - 8*dI) == R_iris/dI.
        //  2) Keep f'(min(dI, 0.125)) >= 0 so f(d) never peaks above R_iris before reaching dI.
        float kMax = 10f;
        if (pmI > 1e-4f)
            kMax = Mathf.Min(kMax, baseTAtEdge * 0.98f);
        float dCheck = Mathf.Min(dI, 0.125f);
        float coefPeak = 16f * dCheck - 1f + pmI;
        if (coefPeak > 1e-4f)
            kMax = Mathf.Min(kMax, (baseTAtEdge / coefPeak) * 0.96f);

        // Safe lower bound on K (largest/dilated pupil): keep any negative UV trough strictly inside the black pupil disc.
        float kMin = (1f - pmI > 1e-4f)
            ? (-1.0f - baseTAtEdge) / (1f - pmI)
            : -baseTAtEdge;
        kMin = Mathf.Max(kMin, -10f);
        if (kMin > kMax) kMin = kMax;

        // Map pupilMult [0..1] -> [dPMin..dPMid] and [1..2] -> [dPMid..dPMax] smoothly with zero dead zone.
        float dPMin = SolveEyeRadiusForTarget(baseTAtEdge - pmI * kMax, kMax, ShaderPupilUvRadius);
        float dPMax = SolveEyeRadiusForTarget(baseTAtEdge - pmI * kMin, kMin, ShaderPupilUvRadius);
        if (float.IsNaN(dPMin) || float.IsNaN(dPMax))
        {
            outT = baseTAtEdge;
            outP = baseP;
            return;
        }
        float dPMid = Mathf.Clamp(dP0 * irisMult, dPMin, dPMax);
        float dP = pupilMult <= 1f
            ? Mathf.Lerp(dPMin, dPMid, Mathf.Clamp01(pupilMult))
            : Mathf.Lerp(dPMid, dPMax, Mathf.Clamp01(pupilMult - 1f));

        float pmP = Mathf.Max(0f, 1f - 8f * dP);
        float denom = pmP - pmI;
        float k;
        if (Mathf.Abs(denom) < 1e-4f)
        {
            k = 0f;
            outT = baseTAtEdge;
        }
        else
        {
            k = ((ShaderPupilUvRadius / dP) - baseTAtEdge) / denom;
            k = Mathf.Clamp(k, kMin, kMax);
            outT = baseTAtEdge - pmI * k;
        }
        outP = (k + 6f) * 0.125f;
    }

    /// <summary>
    /// Eliminates the dark '+' cross artifact across the sclera when resizing the iris or pupil.
    /// In <c>TG/Character/Eye/Eye</c>, <c>_Iris_BaseColor</c> is sampled with <c>Clamp</c> + explicit mip LOD,
    /// and its painted iris disc bleeds non-zero alpha into the 4 cardinal border pixels on mip levels.
    /// Clamping <c>irisUV</c> outside [0,1] then smears that alpha horizontally &amp; vertically across the sclera,
    /// where the shader multiplies it by pure-black limbal shadow. Zeroing the outer border alpha in every mip level
    /// of a cached copy guarantees <c>iris.a == 0</c> everywhere outside [0,1] at every iris size and distance.
    /// </summary>
    /// <summary>Registers an iris texture that already has a transparent border on every mip (custom eye assets).</summary>
    public void MarkIrisTextureClean(Texture2D tex)
    {
        if (tex != null) _cleanedIrisResultIds.Add(tex.GetInstanceID());
    }

    private void EnsureCleanIrisTexture(Material mat)
    {
        if (mat == null || !mat.HasProperty(EyeIrisBaseColorId)) return;
        if (!(mat.GetTexture(EyeIrisBaseColorId) is Texture2D src) || src.width < 16 || src.height < 16) return;

        int srcId = src.GetInstanceID();
        if (_cleanedIrisResultIds.Contains(srcId)) return;

        if (_cleanedIrisTextures.TryGetValue(srcId, out var cached) && cached != null)
        {
            mat.SetTexture(EyeIrisBaseColorId, cached);
            return;
        }

        int w = src.width;
        int h = src.height;
        bool isSrgb = UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(src.graphicsFormat);
        var rw = isSrgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
        RenderTexture rt = null;
        RenderTexture prev = RenderTexture.active;
        try
        {
            rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, rw);
            rt.filterMode = FilterMode.Bilinear;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;

            var clean = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true, linear: !isSrgb)
            {
                name = src.name + "_RMNoCross",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = src.filterMode,
                anisoLevel = src.anisoLevel,
                mipMapBias = src.mipMapBias,
                hideFlags = HideFlags.HideAndDontSave
            };
            clean.ReadPixels(new Rect(0, 0, w, h), 0, 0, recalculateMipMaps: false);
            clean.Apply(updateMipmaps: true, makeNoLongerReadable: false);

            int mipCount = clean.mipmapCount;
            for (int m = 0; m < mipCount; m++)
            {
                int mw = Mathf.Max(1, w >> m);
                int mh = Mathf.Max(1, h >> m);
                if (mw < 4 || mh < 4) break;
                Color32[] pix = clean.GetPixels32(m);
                int pad = (m == 0 && mw >= 256 && mh >= 256) ? 2 : 1;
                for (int y = 0; y < mh; y++)
                {
                    bool yEdge = y < pad || y >= mh - pad;
                    int row = y * mw;
                    if (yEdge)
                    {
                        for (int x = 0; x < mw; x++)
                            pix[row + x].a = 0;
                    }
                    else
                    {
                        for (int x = 0; x < pad; x++)
                        {
                            pix[row + x].a = 0;
                            pix[row + (mw - 1 - x)].a = 0;
                        }
                    }
                }
                clean.SetPixels32(pix, m);
            }
            clean.Apply(updateMipmaps: false, makeNoLongerReadable: true);

            _cleanedIrisTextures[srcId] = clean;
            _cleanedIrisResultIds.Add(clean.GetInstanceID());
            mat.SetTexture(EyeIrisBaseColorId, clean);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Colors] Iris border-alpha cleanup skipped: {ex.Message}");
        }
        finally
        {
            RenderTexture.active = prev;
            if (rt != null) RenderTexture.ReleaseTemporary(rt);
        }
    }

    public void ApplyEyeShaderParamsToMaterial(Material mat, ColorProfile colors, bool forceApply = false)
    {
        if (mat == null || colors == null) return;
        bool hasCustom = HasCustomEyeShaderParams(colors);
        if (!hasCustom && !forceApply && !_eyeBaselines.ContainsKey(mat.GetInstanceID())) return;

        // Multipliers are bounded here (UI: Iris 55-155%, Pupil 0-200%, Limbal 25-200%, Intensity 0-180%)
        float irisSize = Mathf.Clamp(colors.IrisSize, 0.50f, 1.60f);
        float pupilMult = Mathf.Clamp(colors.PupilSize, 0.0f, 2.0f);
        float limbalSizeMult = Mathf.Clamp(colors.LimbalRingSize, 0.15f, 2.5f);
        float limbalIntMult = Mathf.Clamp(colors.LimbalRingIntensity, 0.0f, 2.0f);

        var b = GetOrCaptureEyeBaseline(mat);
        if (hasCustom)
            EnsureCleanIrisTexture(mat);

        float baseT = b.IrisTiling > 0.1f ? b.IrisTiling : 3.88f;
        float baseP = b.HasPupilSize ? b.PupilSize : 1.0f;
        SolveDecoupledIrisAndPupil(baseT, baseP, irisSize, pupilMult, out float finalTiling, out float finalPupil);

        if (b.HasIrisTiling)
            mat.SetFloat(EyeIrisTilingId, finalTiling);
        if (b.HasPupilSize)
            mat.SetFloat(EyePupilSizeId, finalPupil);
        // _Limbal_Ring_Size is already evaluated in normalized irisUV space (0..1 from iris edge inward),
        // so it scales directly without needing irisSize coupling.
        if (b.HasLimbalSize)
            mat.SetFloat(EyeLimbalSizeId, Mathf.Clamp(ScaleFromBaseline(b.LimbalSize, limbalSizeMult, 0.273f), 0.02f, 0.85f));
        if (b.HasLimbalIntensity)
            mat.SetFloat(EyeLimbalIntensityId, Mathf.Max(0f, ScaleFromBaseline(b.LimbalIntensity, limbalIntMult, 4.42f)));
    }

    public void ApplyEyeShaderParams(TargetContext ctx, ColorProfile colors, bool forceApply = false)
    {
        if (ctx == null || !ctx.IsValid || colors == null) return;
        bool hasCustom = HasCustomEyeShaderParams(colors);
        if (!hasCustom && !forceApply && _eyeBaselines.Count == 0) return;

        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes))
            ApplyEyeShaderParamsToMaterial(mat, colors, forceApply);
    }

    public void ApplyEyeColor(TargetContext ctx, Color irisColor, float emissive)
    {
        if (ctx == null || !ctx.IsValid) return;
        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes))
            ApplyEyeColorToMaterial(mat, irisColor, emissive);
    }

    /// <summary>Custom iris tint + glow on one eye material (also used for vanilla re-spawns and HeroRenderer previews).</summary>
    /// <summary>
    /// Temporary cap: above this the eye shader's glow (iris texture * intensity, ignores the tint) washes out to
    /// white/blue instead of the picked colour. Also clamps older presets saved with a higher value.
    /// </summary>
    public const float MaxEyeGlow = 1.81f;

    public void ApplyEyeColorToMaterial(Material mat, Color irisColor, float emissive)
    {
        if (mat == null) return;
        emissive = Mathf.Min(emissive, MaxEyeGlow);
        var b = GetOrCaptureEyeBaseline(mat);
        if (mat.HasProperty(EyeIrisTintId))
            mat.SetColor(EyeIrisTintId, irisColor);
        bool glow = emissive > 0.001f;
        if (b.HasIrisEmission)
            mat.SetFloat(EyeIrisEmissionId, glow ? Mathf.Clamp(b.IrisEmission + emissive * 2.4f, 0f, 12f) : b.IrisEmission);
        if (b.HasEmissiveColor)
            mat.SetColor(EmissiveColorId, glow ? irisColor * emissive : b.EmissiveColor);
        if (b.HasEmissiveIntensity)
            mat.SetFloat(EmissiveIntensityId, glow ? emissive : b.EmissiveIntensity);
        if (b.HasEmissionColor)
            mat.SetColor(EyeEmissionColorId, glow ? GlowHue(irisColor) : b.EmissionColor);
    }

    /// <summary>
    /// The picked colour at full brightness (max channel = 1, hue + saturation kept), so the Glow slider alone controls
    /// brightness and bright glows stay the chosen colour instead of washing out to white under HDR tonemapping.
    /// </summary>
    private static Color GlowHue(Color c)
    {
        float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        if (m < 1e-3f) return Color.black;
        return new Color(c.r / m, c.g / m, c.b / m, 1f);
    }

    /// <summary>
    /// Reverts the custom iris tint AND glow to vanilla without re-spawning the feature (EyeColorFeature.Spawn() only
    /// re-sets _Iris_Tint, so the glow used to stay on after "Revert", and every extra Spawn leaked a material refcount).
    /// </summary>
    public void RevertEyeColor(TargetContext ctx)
    {
        if (ctx == null || !ctx.IsValid) return;
        Color? vanillaTint = ctx.Features?.Eyes != null ? ctx.Features.Eyes.Color : (Color?)null;
        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes))
        {
            if (mat == null) continue;
            bool hasBase = _eyeBaselines.TryGetValue(mat.GetInstanceID(), out var b);
            if (mat.HasProperty(EyeIrisTintId))
            {
                if (vanillaTint.HasValue) mat.SetColor(EyeIrisTintId, vanillaTint.Value);
                else if (hasBase && b.HasIrisTint) mat.SetColor(EyeIrisTintId, b.IrisTint);
            }
            if (!hasBase) continue;
            if (b.HasIrisEmission) mat.SetFloat(EyeIrisEmissionId, b.IrisEmission);
            if (b.HasEmissiveColor) mat.SetColor(EmissiveColorId, b.EmissiveColor);
            if (b.HasEmissiveIntensity) mat.SetFloat(EmissiveIntensityId, b.EmissiveIntensity);
            if (b.HasEmissionColor) mat.SetColor(EyeEmissionColorId, b.EmissionColor);
        }
    }

    public void ApplyEyebrowColor(TargetContext ctx, Color color)
    {
        if (ctx == null || !ctx.IsValid) return;
        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyebrows))
        {
            if (mat.HasProperty(HairDiffuseColorId))
                mat.SetColor(HairDiffuseColorId, color);
            if (mat.HasProperty(HairRootColorId))
                mat.SetColor(HairRootColorId, color * 0.8f);
            if (mat.HasProperty(HairEndColorId))
                mat.SetColor(HairEndColorId, color);
        }
    }

    private void CaptureHairBaseline(Material mat)
    {
        if (mat == null) return;
        int id = mat.GetInstanceID();
        if (_hairBaselines.ContainsKey(id)) return;
        if (_hairBaselines.Count > 64)
        {
            var dead = new List<int>();
            foreach (var kv in _hairBaselines)
                if (kv.Value.Mat == null) dead.Add(kv.Key);
            foreach (int k in dead) _hairBaselines.Remove(k);
        }
        var b = new HairMaterialBaseline
        {
            Mat = mat,
            HasDiffuseColor = mat.HasProperty(HairDiffuseColorId),
            HasDiffuseStrength = mat.HasProperty(HairDiffuseStrengthId),
            HasScalpColor = mat.HasProperty(HairScalpColorId),
            HasRootColor = mat.HasProperty(HairRootColorId),
            HasEndColor = mat.HasProperty(HairEndColorId),
            HasHighlightA = mat.HasProperty(HairHighlightAColorId),
            HasHighlightB = mat.HasProperty(HairHighlightBColorId),
            HasSpecularTint = mat.HasProperty(HairSpecularTintId)
        };
        if (b.HasDiffuseColor) b.DiffuseColor = mat.GetColor(HairDiffuseColorId);
        if (b.HasDiffuseStrength) b.DiffuseStrength = mat.GetFloat(HairDiffuseStrengthId);
        if (b.HasScalpColor) b.ScalpColor = mat.GetColor(HairScalpColorId);
        if (b.HasRootColor) b.RootColor = mat.GetColor(HairRootColorId);
        if (b.HasEndColor) b.EndColor = mat.GetColor(HairEndColorId);
        if (b.HasHighlightA) b.HighlightA = mat.GetColor(HairHighlightAColorId);
        if (b.HasHighlightB) b.HighlightB = mat.GetColor(HairHighlightBColorId);
        if (b.HasSpecularTint) b.SpecularTint = mat.GetColor(HairSpecularTintId);
        _hairBaselines[id] = b;
    }

    public void ApplyHairOrBeardColor(TargetContext ctx, HairColorOverride cfg, bool isBeard)
    {
        if (ctx == null || !ctx.IsValid || cfg == null) return;

        var controllers = ctx.RootObject.GetComponentsInChildren<HairController>(true);
        foreach (var hc in controllers)
        {
            if (hc == null || hc.IsBeard != isBeard) continue;
            hc.EnsureInitialized();
            var kr = hc.GetComponentInChildren<KandraRenderer>(true);
            if (kr == null) continue;
            kr.EnsureInitialized();
            var mats = kr.rendererData.RenderingMaterials;
            if (mats == null) continue;
            var refCounts = kr.rendererData.materialsInstancesRefCount;
            for (int i = 0; i < mats.Length; i++)
            {
                // Always instance before writing so NPCs whose HairController never called SetHairColor never mutate shared hair assets
                if (refCounts != null && i < refCounts.Length && refCounts[i] == 0)
                    kr.UseInstancedMaterial(i);
                var mat = kr.rendererData.RenderingMaterials[i];
                if (mat == null) continue;
                CaptureHairBaseline(mat);
                ApplyHairPropertiesToMaterial(mat, cfg);
            }
        }

        // Custom .obj / .bundle hairs & beards (their own per-instance materials; never Renderer.materials, which leaks copies)
        Plugin.Assets?.ApplyHairOverrideToCustom(ctx, cfg, isBeard);
    }

    /// <summary>
    /// Restores vanilla hair or beard colour on BOTH the Character Creator Hero and in-world NPCs (via BodyFeatures'
    /// stored HairConfig when present, or the captured pre-edit material baseline for bespoke NPC hair materials).
    /// </summary>
    public void RevertHairOrBeardColor(TargetContext ctx, bool isBeard)
    {
        if (ctx == null || !ctx.IsValid) return;

        var cc = ctx.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc != null && tpl != null && ctx.Features != null)
        {
            int idx = isBeard ? cc.GetBeardColorIndex() : cc.GetHairColorIndex();
            if (idx >= 0 && idx < tpl.HairColorsCount)
            {
                var cfg = RuntimeCompat.HairColorAt(tpl, idx).config;
                if (isBeard) ctx.Features.ChangeBeardColor(cfg);
                else ctx.Features.ChangeHairColor(cfg);
                return;
            }
        }

        if (ctx.Features != null)
        {
            try
            {
                _fHairConfig ??= RuntimeCompat.Field(typeof(BodyFeatures), "_hairConfig");
                _fBeardConfig ??= RuntimeCompat.Field(typeof(BodyFeatures), "_beardConfig");
                var cfg = (isBeard ? _fBeardConfig : _fHairConfig)?.GetValue(ctx.Features) as HairConfig;
                if (cfg != null)
                {
                    if (isBeard) ctx.Features.ChangeBeardColor(cfg);
                    else ctx.Features.ChangeHairColor(cfg);
                    return;
                }
            }
            catch { }
        }

        // Fallback for bespoke NPCs whose hair material has no HairConfig: restore the captured vanilla shader baseline
        if (ctx.RootObject == null) return;
        foreach (var hc in ctx.RootObject.GetComponentsInChildren<HairController>(true))
        {
            if (hc == null || hc.IsBeard != isBeard) continue;
            var kr = hc.GetComponentInChildren<KandraRenderer>(true);
            var mats = kr?.rendererData.RenderingMaterials;
            if (mats == null) continue;
            foreach (var mat in mats)
            {
                if (mat == null || !_hairBaselines.TryGetValue(mat.GetInstanceID(), out var b)) continue;
                if (b.HasDiffuseColor) mat.SetColor(HairDiffuseColorId, b.DiffuseColor);
                if (b.HasDiffuseStrength) mat.SetFloat(HairDiffuseStrengthId, b.DiffuseStrength);
                if (b.HasScalpColor) mat.SetColor(HairScalpColorId, b.ScalpColor);
                if (b.HasRootColor) mat.SetColor(HairRootColorId, b.RootColor);
                if (b.HasEndColor) mat.SetColor(HairEndColorId, b.EndColor);
                if (b.HasHighlightA) mat.SetColor(HairHighlightAColorId, b.HighlightA);
                if (b.HasHighlightB) mat.SetColor(HairHighlightBColorId, b.HighlightB);
                if (b.HasSpecularTint) mat.SetColor(HairSpecularTintId, b.SpecularTint);
            }
        }
    }

    private static readonly int LitBaseColorMapId = Shader.PropertyToID("_BaseColorMap");

    /// <summary>HDRP/Lit fallback hair material: its _BaseColor is the albedo tint (on RealHair _BaseColor is the scalp colour).</summary>
    public static void ApplyLitHairColor(Material mat, Color diffuse)
    {
        if (mat != null && mat.HasProperty(HairScalpColorId)) mat.SetColor(HairScalpColorId, new Color(diffuse.r, diffuse.g, diffuse.b, 1f));
    }

    public static void ApplyHairPropertiesToMaterial(Material mat, HairColorOverride cfg)
    {
        if (mat == null || cfg == null) return;
        if (!mat.HasProperty(HairRootColorId) && mat.HasProperty(LitBaseColorMapId))
        {
            ApplyLitHairColor(mat, cfg.DiffuseColor);
            return;
        }
        if (mat.HasProperty(HairDiffuseColorId)) mat.SetColor(HairDiffuseColorId, cfg.DiffuseColor);
        if (mat.HasProperty(HairDiffuseStrengthId)) mat.SetFloat(HairDiffuseStrengthId, cfg.DiffuseStrength);
        if (mat.HasProperty(HairScalpColorId)) mat.SetColor(HairScalpColorId, cfg.ScalpColor);
        if (mat.HasProperty(HairRootColorId)) mat.SetColor(HairRootColorId, cfg.RootColor);
        if (mat.HasProperty(HairEndColorId)) mat.SetColor(HairEndColorId, cfg.EndColor);
        if (mat.HasProperty(HairHighlightAColorId)) mat.SetColor(HairHighlightAColorId, cfg.HighlightAColor);
        if (mat.HasProperty(HairHighlightBColorId)) mat.SetColor(HairHighlightBColorId, cfg.HighlightBColor);
        if (mat.HasProperty(HairSpecularTintId)) mat.SetColor(HairSpecularTintId, cfg.SpecularTint);
    }

    private static bool MaterialHasActiveTattoo(Material mat)
    {
        if (mat == null) return false;
        if (!mat.HasProperty(TattooMapId) || mat.GetTexture(TattooMapId) == null) return false;
        if (mat.HasProperty(TattooWyrdlookId) && mat.GetInt(TattooWyrdlookId) == 0) return false;
        return true;
    }

    public bool HasActiveTattoo(TargetContext ctx, RendererMarkerMaterialType markerType)
    {
        if (ctx == null || !ctx.IsValid) return false;
        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(markerType))
        {
            if (MaterialHasActiveTattoo(mat)) return true;
        }
        return false;
    }

    /// <summary>
    /// Only tints materials that actually have an equipped tattoo mask (_TattooMaskMap != null and _TattooWyrdlook == 1).
    /// Matches vanilla TattooConfig(config, color): Character Creator tattoos use Channel C (_TattooColorC / _TattooEmissiveC),
    /// while Channels A, B, and D MUST remain transparent (alpha = 0) so the mask's alpha channel never paints bare skin!
    /// </summary>
    public bool ApplyTattooColors(TargetContext ctx, RendererMarkerMaterialType markerType, TattooColorOverride cfg)
    {
        if (ctx == null || !ctx.IsValid || cfg == null) return false;
        bool appliedAny = false;
        // Overlay layers (OverlayEngine) may own ink channels A / B on this zone: never blank them
        bool isFaceZone = (markerType & (RendererMarkerMaterialType.Face | RendererMarkerMaterialType.Head)) != 0;
        var ov = Plugin.Overlays;
        // The Tattoo & Overlay slots own this zone's whole ink setup (each slot has its own colour): legacy single-tattoo
        // colour overrides never touch it.
        if (ov != null && ov.IsZoneActive(isFaceZone)) return false;
        bool ownA = ov != null && ov.OwnsChannel(isFaceZone, 0), ownB = ov != null && ov.OwnsChannel(isFaceZone, 1), ownD = ov != null && ov.OwnsChannel(isFaceZone, 3);
        bool ownC = ov != null && ov.OwnsChannel(isFaceZone, 2); // overlays use Blue only while no tattoo is worn
        Color transparent = new Color(0f, 0f, 0f, 0f);
        Color inkC = new Color(cfg.ColorC.r, cfg.ColorC.g, cfg.ColorC.b, 1f);

        foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(markerType))
        {
            if (!MaterialHasActiveTattoo(mat)) continue;
            appliedAny = true;
            if (!ownA && mat.HasProperty(TattooColorAId)) mat.SetColor(TattooColorAId, transparent);
            if (!ownB && mat.HasProperty(TattooColorBId)) mat.SetColor(TattooColorBId, transparent);
            if (ownC) continue;
            if (mat.HasProperty(TattooColorCId)) mat.SetColor(TattooColorCId, inkC);
            if (!ownD && mat.HasProperty(TattooColorDId)) mat.SetColor(TattooColorDId, transparent);
            if (!ownA && mat.HasProperty(TattooEmissiveAId)) mat.SetFloat(TattooEmissiveAId, 0f);
            if (!ownB && mat.HasProperty(TattooEmissiveBId)) mat.SetFloat(TattooEmissiveBId, 0f);
            if (mat.HasProperty(TattooEmissiveCId)) mat.SetFloat(TattooEmissiveCId, cfg.EmissiveC);
            if (!ownD && mat.HasProperty(TattooEmissiveDId)) mat.SetFloat(TattooEmissiveDId, 0f);
        }
        return appliedAny;
    }

    public void CaptureFromCurrent(TargetContext ctx, ColorProfile colors)
    {
        if (ctx == null || !ctx.IsValid || colors == null) return;
        if (!colors.SkinColorEnabled) colors.SkinColor = GetDisplaySkinColor(ctx, colors);
        if (!colors.EyeColorEnabled) colors.EyeColor = GetDisplayEyeColor(ctx, colors);
        if (!colors.EyebrowColorEnabled) colors.EyebrowColor = GetDisplayEyebrowColor(ctx, colors);
        SeedHairOverrideFromVanilla(ctx, colors.HairColor, isBeard: false);
        SeedHairOverrideFromVanilla(ctx, colors.BeardColor, isBeard: true);
    }
}
