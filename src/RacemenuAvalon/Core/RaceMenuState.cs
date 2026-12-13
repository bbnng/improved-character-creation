using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

namespace RacemenuAvalon.Core;

[Serializable]
public struct SerializableColor
{
    public float r;
    public float g;
    public float b;
    public float a;

    public SerializableColor(float r, float g, float b, float a = 1f)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
    }

    public static implicit operator Color(SerializableColor c) => new Color(c.r, c.g, c.b, c.a);
    public static implicit operator SerializableColor(Color c) => new SerializableColor(c.r, c.g, c.b, c.a);

    public string ToHex(bool includeAlpha = false)
    {
        Color32 c = (Color)this;
        return includeAlpha
            ? $"#{c.r:X2}{c.g:X2}{c.b:X2}{c.a:X2}"
            : $"#{c.r:X2}{c.g:X2}{c.b:X2}";
    }

    public static bool TryParseHex(string hex, out SerializableColor color)
    {
        color = new SerializableColor(1, 1, 1, 1);
        if (string.IsNullOrWhiteSpace(hex)) return false;
        if (!hex.StartsWith("#")) hex = "#" + hex;
        if (ColorUtility.TryParseHtmlString(hex, out Color parsed))
        {
            color = parsed;
            return true;
        }
        return false;
    }
}

[Serializable]
public struct SerializableVector3
{
    public float x;
    public float y;
    public float z;

    public SerializableVector3(float x, float y, float z)
    {
        this.x = x;
        this.y = y;
        this.z = z;
    }

    public static implicit operator Vector3(SerializableVector3 v) => new Vector3(v.x, v.y, v.z);
    public static implicit operator SerializableVector3(Vector3 v) => new SerializableVector3(v.x, v.y, v.z);
}

[Serializable]
public class BoneTransformEntry
{
    public SerializableVector3 PositionOffset = new SerializableVector3(0f, 0f, 0f);
    public SerializableVector3 RotationOffset = new SerializableVector3(0f, 0f, 0f);
    public SerializableVector3 Scale = new SerializableVector3(1f, 1f, 1f);

    [JsonIgnore]
    public bool IsIdentity =>
        Mathf.Approximately(PositionOffset.x, 0f) &&
        Mathf.Approximately(PositionOffset.y, 0f) &&
        Mathf.Approximately(PositionOffset.z, 0f) &&
        Mathf.Approximately(RotationOffset.x, 0f) &&
        Mathf.Approximately(RotationOffset.y, 0f) &&
        Mathf.Approximately(RotationOffset.z, 0f) &&
        Mathf.Approximately(Scale.x, 1f) &&
        Mathf.Approximately(Scale.y, 1f) &&
        Mathf.Approximately(Scale.z, 1f);

    public BoneTransformEntry Clone() => new BoneTransformEntry
    {
        PositionOffset = PositionOffset,
        RotationOffset = RotationOffset,
        Scale = Scale
    };
}

[Serializable]
public class MuscleMorphEntry
{
    public float Size = 1.0f;
    public float Width = 1.0f;
    public float Depth = 1.0f;
    public float Lift = 0.0f;

    [JsonIgnore]
    public bool IsIdentity =>
        Mathf.Approximately(Size, 1.0f) &&
        Mathf.Approximately(Width, 1.0f) &&
        Mathf.Approximately(Depth, 1.0f) &&
        Mathf.Approximately(Lift, 0.0f);

    public MuscleMorphEntry Clone() => (MuscleMorphEntry)MemberwiseClone();
}

[Serializable]
public class HairColorOverride
{
    public bool Enabled;
    public SerializableColor DiffuseColor = new SerializableColor(0.28f, 0.19f, 0.12f, 1f);
    public float DiffuseStrength = 1f;
    public SerializableColor RootColor = new SerializableColor(0.18f, 0.12f, 0.08f, 1f);
    public SerializableColor EndColor = new SerializableColor(0.38f, 0.27f, 0.17f, 1f);
    public SerializableColor HighlightAColor = new SerializableColor(0.55f, 0.42f, 0.28f, 1f);
    public SerializableColor HighlightBColor = new SerializableColor(0.42f, 0.31f, 0.20f, 1f);
    public SerializableColor SpecularTint = new SerializableColor(0.75f, 0.65f, 0.55f, 1f);
    public SerializableColor ScalpColor = new SerializableColor(0.22f, 0.15f, 0.10f, 1f);

    public HairColorOverride Clone() => (HairColorOverride)MemberwiseClone();
}

[Serializable]
public class TattooColorOverride
{
    public bool Enabled;
    // Vanilla Fall of Avalon tattoos use Channel C (_TattooColorC) for ink and keep A, B, D transparent (alpha=0)!
    public SerializableColor ColorA = new SerializableColor(0f, 0f, 0f, 0f);
    public SerializableColor ColorB = new SerializableColor(0f, 0f, 0f, 0f);
    public SerializableColor ColorC = new SerializableColor(0.14f, 0.12f, 0.11f, 1f);
    public SerializableColor ColorD = new SerializableColor(0f, 0f, 0f, 0f);
    public float EmissiveA;
    public float EmissiveB;
    public float EmissiveC;
    public float EmissiveD;

    public TattooColorOverride Clone() => (TattooColorOverride)MemberwiseClone();
}

public enum OverlayBlendMode
{
    Alpha = 0,
    Multiply = 1,
    Additive = 2,
    Screen = 3
}

/// <summary>
/// One of the 10 fixed Tattoo &amp; Overlay slots of a zone (<see cref="RaceMenuState.FaceOverlays"/> /
/// <see cref="RaceMenuState.BodyOverlays"/>). <see cref="AssetId"/> is a vanilla creator tattoo
/// (<c>vanilla:face_tattoo:3</c>), a character's own non-creator tattoo (<c>tattooref:...</c>) or a custom disk tattoo /
/// overlay id. Layers saved before slots existed have no SlotIndex (-1) and are given free slots by
/// <see cref="TattooSlots.Migrate"/>.
/// </summary>
[Serializable]
public class OverlayLayer
{
    /// <summary>0..9 = UI slot 1..10; -1 = legacy layer not yet placed in a slot.</summary>
    public int SlotIndex = -1;
    public bool Enabled = true;
    public string AssetId = "";
    public SerializableColor Color = new SerializableColor(1f, 1f, 1f, 1f);
    public float Opacity = 1f;
    public float Emissive = 0f;
    public OverlayBlendMode BlendMode = OverlayBlendMode.Alpha;
    public float OffsetX = 0f;
    public float OffsetY = 0f;
    public float ScaleX = 1f;
    public float ScaleY = 1f;
    public float Rotation = 0f;

    public OverlayLayer Clone() => (OverlayLayer)MemberwiseClone();
}

[Serializable]
public class ColorProfile
{
    public bool SkinColorEnabled;
    public SerializableColor SkinColor = new SerializableColor(1f, 1f, 1f, 1f);

    public bool EyeColorEnabled;
    public SerializableColor EyeColor = new SerializableColor(0.45f, 0.65f, 0.78f, 1f);
    public float EyeEmissive = 0f;
    public float IrisSize = 1.0f;
    public float PupilSize = 1.0f;
    public float LimbalRingSize = 1.0f;
    public float LimbalRingIntensity = 1.0f;

    public bool EyebrowColorEnabled;
    public SerializableColor EyebrowColor = new SerializableColor(0.22f, 0.15f, 0.10f, 1f);
    public bool SyncEyebrowToHair = true;

    public HairColorOverride HairColor = new HairColorOverride();
    public bool SyncDyeChannelsToHair = true;
    public bool HairDyeChannelsDirty = false;
    public HairColorOverride BeardColor = new HairColorOverride();
    public bool SyncBeardToHair = false;

    public TattooColorOverride FaceTattooColor = new TattooColorOverride();
    public TattooColorOverride BodyTattooColor = new TattooColorOverride();

    public ColorProfile Clone() => new ColorProfile
    {
        SkinColorEnabled = SkinColorEnabled,
        SkinColor = SkinColor,
        EyeColorEnabled = EyeColorEnabled,
        EyeColor = EyeColor,
        EyeEmissive = EyeEmissive,
        IrisSize = IrisSize,
        PupilSize = PupilSize,
        LimbalRingSize = LimbalRingSize,
        LimbalRingIntensity = LimbalRingIntensity,
        EyebrowColorEnabled = EyebrowColorEnabled,
        EyebrowColor = EyebrowColor,
        SyncEyebrowToHair = SyncEyebrowToHair,
        HairColor = (HairColor ?? new HairColorOverride()).Clone(),
        SyncDyeChannelsToHair = SyncDyeChannelsToHair,
        HairDyeChannelsDirty = HairDyeChannelsDirty,
        BeardColor = (BeardColor ?? new HairColorOverride()).Clone(),
        SyncBeardToHair = SyncBeardToHair,
        FaceTattooColor = (FaceTattooColor ?? new TattooColorOverride()).Clone(),
        BodyTattooColor = (BodyTattooColor ?? new TattooColorOverride()).Clone()
    };
}

[Serializable]
public class AssetSelections
{
    public int GenderIndex = -1; // -1 = unchanged, 0 = Male, 1 = Female
    public string HairAssetId = "";
    public string BeardAssetId = "";
    public string EyeTextureId = "";
    public string EyebrowAssetId = "";
    public string FaceSkinAssetId = "";
    public string BodySkinAssetId = "";
    public string BodyNormalAssetId = "";
    public string FaceTattooAssetId = "";
    public string BodyTattooAssetId = "";
    public bool AllowCrossGender = false;

    public AssetSelections Clone() => (AssetSelections)MemberwiseClone();
}

[Serializable]
public class SculptMeshDelta
{
    public string MeshName;
    public int VertexCount;
    // Sparse vertex index -> position delta (in mesh local space)
    public Dictionary<int, SerializableVector3> VertexDeltas = new Dictionary<int, SerializableVector3>();

    public SculptMeshDelta Clone()
    {
        var copy = new SculptMeshDelta
        {
            MeshName = MeshName,
            VertexCount = VertexCount,
            VertexDeltas = new Dictionary<int, SerializableVector3>(VertexDeltas?.Count ?? 0)
        };
        if (VertexDeltas != null)
        {
            foreach (var kv in VertexDeltas)
                copy.VertexDeltas[kv.Key] = kv.Value;
        }
        return copy;
    }
}

[Serializable]
public class VanillaCreatorSelection
{
    public bool Captured;
    public int Gender = -1;
    public int BodyNormals = -1;
    public int SkinColor = -1;
    public int HeadShape = -1;
    public int FaceSkin = -1;
    public int Eyebrow = -1;
    public int EyeColor = -1;
    public int Hair = -1;
    public int HairColor = -1;
    public int Beard = -1;
    public int BeardColor = -1;
    public int FaceTattoo = -1;
    public int FaceTattooColor = -1;
    public int BodyTattoo = -1;
    public int BodyTattooColor = -1;

    public VanillaCreatorSelection Clone() => (VanillaCreatorSelection)MemberwiseClone();
}

/// <summary>
/// Which half of a character a preset carries / a load touches. Files without a "Scope" field (every preset saved
/// before scoped presets existed) deserialize as <see cref="Full"/>.
/// </summary>
public enum PresetScope
{
    Full = 0,
    Face = 1,
    Body = 2
}

/// <summary>
/// Full RaceMenu Avalon character customization state.
/// Serialized directly to Presets and Co-Saves.
/// </summary>
[Serializable]
public class RaceMenuState
{
    public int FormatVersion = 3; // 3 = 10-slot Tattoo & Overlay layers (older files are migrated by TattooSlots.Migrate)

    /// <summary>What this preset file carries. The live character state is always Full.</summary>
    [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
    public PresetScope Scope = PresetScope.Full;

    public string PresetName = "Untitled";
    public string Author = "";
    public string CreatedUtc = "";
    public string CharacterName = "";
    public string CoSaveHeroId;

    public VanillaCreatorSelection Vanilla = new VanillaCreatorSelection();
    public AssetSelections Assets = new AssetSelections();
    public Dictionary<string, float> Morphs = new Dictionary<string, float>(StringComparer.Ordinal);
    public ColorProfile Colors = new ColorProfile();
    public Dictionary<string, BoneTransformEntry> BoneTransforms = new Dictionary<string, BoneTransformEntry>(StringComparer.Ordinal);
    public Dictionary<string, MuscleMorphEntry> MuscleMorphs = new Dictionary<string, MuscleMorphEntry>(StringComparer.Ordinal);
    public Dictionary<string, float> FaceMorphs = new Dictionary<string, float>(StringComparer.Ordinal);
    public float OverallHeight = 1.0f;
    public float BodyFat = 0.0f;
    public float GlutesSize = 1.0f;
    public float DeltoidSize = 1.0f;
    public float UpperTorsoSize = 1.0f;
    public float ChestBustSize = 1.0f;

    public List<OverlayLayer> FaceOverlays = new List<OverlayLayer>();
    public List<OverlayLayer> BodyOverlays = new List<OverlayLayer>();

    // MeshName -> sparse vertex deltas
    public Dictionary<string, SculptMeshDelta> Sculpts = new Dictionary<string, SculptMeshDelta>(StringComparer.Ordinal);

    /// <summary>
    /// NPC Editor only (never set for the hero, never written into presets): EXACT head mesh name -> sparse vertex deltas
    /// that stand in for head blendshapes the target mesh does not have. The Character Creator head
    /// (<c>*_CharacterCreator_*</c>: CC_Base_Face_01..08) and the in-world NPC head (<c>*_Random_Talking_*</c>:
    /// CC_Base_Old / Thin / Heavy / Manly + expressions) share their topology but NOT their head-shape blendshapes, so a
    /// look built on one of them is "bridged" onto the other as a vertex offset. SculptEngine adds it on top of the sculpt
    /// of that exact mesh and never saves it back into <see cref="Sculpts"/>.
    /// </summary>
    public Dictionary<string, SculptMeshDelta> HeadShapeBridges;

    public bool ShouldSerializeHeadShapeBridges() => HeadShapeBridges != null && HeadShapeBridges.Count > 0;

    public RaceMenuState Clone()
    {
        var clone = new RaceMenuState
        {
            FormatVersion = FormatVersion,
            Scope = Scope,
            PresetName = PresetName,
            Author = Author,
            CreatedUtc = CreatedUtc,
            CharacterName = CharacterName,
            CoSaveHeroId = CoSaveHeroId,
            Vanilla = (Vanilla ?? new VanillaCreatorSelection()).Clone(),
            Assets = (Assets ?? new AssetSelections()).Clone(),
            Colors = (Colors ?? new ColorProfile()).Clone(),
            OverallHeight = OverallHeight,
            BodyFat = BodyFat,
            GlutesSize = GlutesSize,
            DeltoidSize = DeltoidSize,
            UpperTorsoSize = UpperTorsoSize,
            ChestBustSize = ChestBustSize
        };

        if (Morphs != null)
        {
            foreach (var kv in Morphs)
                clone.Morphs[kv.Key] = kv.Value;
        }

        if (BoneTransforms != null)
        {
            foreach (var kv in BoneTransforms)
                if (kv.Value != null) clone.BoneTransforms[kv.Key] = kv.Value.Clone();
        }

        if (MuscleMorphs != null)
        {
            foreach (var kv in MuscleMorphs)
                if (kv.Value != null) clone.MuscleMorphs[kv.Key] = kv.Value.Clone();
        }

        if (FaceMorphs != null)
        {
            foreach (var kv in FaceMorphs)
                clone.FaceMorphs[kv.Key] = kv.Value;
        }

        if (FaceOverlays != null)
        {
            foreach (var layer in FaceOverlays)
                if (layer != null) clone.FaceOverlays.Add(layer.Clone());
        }

        if (BodyOverlays != null)
        {
            foreach (var layer in BodyOverlays)
                if (layer != null) clone.BodyOverlays.Add(layer.Clone());
        }

        if (Sculpts != null)
        {
            foreach (var kv in Sculpts)
                if (kv.Value != null) clone.Sculpts[kv.Key] = kv.Value.Clone();
        }

        if (HeadShapeBridges != null && HeadShapeBridges.Count > 0)
        {
            clone.HeadShapeBridges = new Dictionary<string, SculptMeshDelta>(StringComparer.Ordinal);
            foreach (var kv in HeadShapeBridges)
                if (kv.Value != null) clone.HeadShapeBridges[kv.Key] = kv.Value.Clone();
        }

        return clone;
    }

    private static float SafeFloat(float v, float fallback) =>
        float.IsNaN(v) || float.IsInfinity(v) ? fallback : v;

    private static SerializableVector3 SafeVec(SerializableVector3 v, float fallback) =>
        new SerializableVector3(SafeFloat(v.x, fallback), SafeFloat(v.y, fallback), SafeFloat(v.z, fallback));

    private static SerializableColor SafeCol(SerializableColor c) =>
        new SerializableColor(SafeFloat(c.r, 1f), SafeFloat(c.g, 1f), SafeFloat(c.b, 1f), SafeFloat(c.a, 1f));

    /// <summary>Normalizes a freshly deserialized state so null entries or NaN/Inf floats can never crash Update/Undo/GPU.</summary>
    public void Sanitize()
    {
        Vanilla ??= new VanillaCreatorSelection();
        Assets ??= new AssetSelections();
        Colors ??= new ColorProfile();
        Colors.HairColor ??= new HairColorOverride();
        Colors.BeardColor ??= new HairColorOverride();
        Colors.FaceTattooColor ??= new TattooColorOverride();
        Colors.BodyTattooColor ??= new TattooColorOverride();
        Morphs ??= new Dictionary<string, float>(StringComparer.Ordinal);
        BoneTransforms ??= new Dictionary<string, BoneTransformEntry>(StringComparer.Ordinal);
        MuscleMorphs ??= new Dictionary<string, MuscleMorphEntry>(StringComparer.Ordinal);
        FaceMorphs ??= new Dictionary<string, float>(StringComparer.Ordinal);
        FaceOverlays ??= new List<OverlayLayer>();
        BodyOverlays ??= new List<OverlayLayer>();
        Sculpts ??= new Dictionary<string, SculptMeshDelta>(StringComparer.Ordinal);
        if (HeadShapeBridges != null)
        {
            List<string> badBridges = null;
            foreach (var kv in HeadShapeBridges)
                if (kv.Value?.VertexDeltas == null || kv.Value.VertexDeltas.Count == 0 || kv.Value.VertexCount <= 0)
                    (badBridges ??= new List<string>()).Add(kv.Key);
            if (badBridges != null) foreach (var k in badBridges) HeadShapeBridges.Remove(k);
        }
        if (!Enum.IsDefined(typeof(PresetScope), Scope)) Scope = PresetScope.Full;

        OverallHeight = SafeFloat(OverallHeight, 1.0f);
        BodyFat = SafeFloat(BodyFat, 0.0f);
        GlutesSize = SafeFloat(GlutesSize, 1.0f);
        DeltoidSize = SafeFloat(DeltoidSize, 1.0f);
        UpperTorsoSize = SafeFloat(UpperTorsoSize, 1.0f);
        ChestBustSize = SafeFloat(ChestBustSize, 1.0f);

        SanitizeFloatDict(Morphs, 0f);
        SanitizeFloatDict(FaceMorphs, 0f);

        List<string> dropKeys = null;
        foreach (var kv in BoneTransforms)
        {
            if (kv.Value == null) { (dropKeys ??= new List<string>()).Add(kv.Key); continue; }
            kv.Value.PositionOffset = SafeVec(kv.Value.PositionOffset, 0f);
            kv.Value.RotationOffset = SafeVec(kv.Value.RotationOffset, 0f);
            kv.Value.Scale = SafeVec(kv.Value.Scale, 1f);
        }
        if (dropKeys != null) { foreach (var k in dropKeys) BoneTransforms.Remove(k); dropKeys.Clear(); }

        foreach (var kv in MuscleMorphs)
        {
            if (kv.Value == null) { (dropKeys ??= new List<string>()).Add(kv.Key); continue; }
            kv.Value.Size = SafeFloat(kv.Value.Size, 1f);
            kv.Value.Width = SafeFloat(kv.Value.Width, 1f);
            kv.Value.Depth = SafeFloat(kv.Value.Depth, 1f);
            kv.Value.Lift = SafeFloat(kv.Value.Lift, 0f);
        }
        if (dropKeys != null) { foreach (var k in dropKeys) MuscleMorphs.Remove(k); dropKeys.Clear(); }

        SanitizeOverlays(FaceOverlays);
        SanitizeOverlays(BodyOverlays);
        // Legacy single tattoo (vanilla index / custom id / colour override) + unslotted overlays -> 10 tattoo slots
        TattooSlots.Migrate(this);

        foreach (var kv in Sculpts)
        {
            if (kv.Value == null) { (dropKeys ??= new List<string>()).Add(kv.Key); continue; }
            kv.Value.VertexDeltas ??= new Dictionary<int, SerializableVector3>();
            List<int> badVerts = null;
            foreach (var vkv in kv.Value.VertexDeltas)
            {
                var sv = vkv.Value;
                if (float.IsNaN(sv.x) || float.IsInfinity(sv.x) ||
                    float.IsNaN(sv.y) || float.IsInfinity(sv.y) ||
                    float.IsNaN(sv.z) || float.IsInfinity(sv.z))
                    (badVerts ??= new List<int>()).Add(vkv.Key);
            }
            if (badVerts != null) foreach (int idx in badVerts) kv.Value.VertexDeltas.Remove(idx);
        }
        if (dropKeys != null) foreach (var k in dropKeys) Sculpts.Remove(k);
    }

    private static void SanitizeFloatDict(Dictionary<string, float> dict, float fallback)
    {
        List<string> bad = null;
        foreach (var kv in dict)
            if (float.IsNaN(kv.Value) || float.IsInfinity(kv.Value))
                (bad ??= new List<string>()).Add(kv.Key);
        if (bad != null) foreach (var k in bad) dict[k] = fallback;
    }

    private static void SanitizeOverlays(List<OverlayLayer> list)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var l = list[i];
            if (l == null) { list.RemoveAt(i); continue; }
            l.Color = SafeCol(l.Color);
            l.Opacity = SafeFloat(l.Opacity, 1f);
            l.Emissive = SafeFloat(l.Emissive, 0f);
            l.OffsetX = SafeFloat(l.OffsetX, 0f);
            l.OffsetY = SafeFloat(l.OffsetY, 0f);
            l.ScaleX = SafeFloat(l.ScaleX, 1f);
            l.ScaleY = SafeFloat(l.ScaleY, 1f);
            l.Rotation = SafeFloat(l.Rotation, 0f);
            l.AssetId ??= "";
            if (l.SlotIndex >= TattooSlots.SlotCount) l.SlotIndex = -1;
        }
        // Two layers can never share a slot: the later one is re-placed by TattooSlots.Migrate
        var seen = new bool[TattooSlots.SlotCount];
        foreach (var l in list)
        {
            if (l.SlotIndex < 0) continue;
            if (seen[l.SlotIndex]) l.SlotIndex = -1;
            else seen[l.SlotIndex] = true;
        }
    }

    public void ResetToDefaults()
    {
        Vanilla = new VanillaCreatorSelection();
        Assets = new AssetSelections();
        Morphs.Clear();
        Colors = new ColorProfile();
        BoneTransforms.Clear();
        MuscleMorphs.Clear();
        FaceMorphs?.Clear();
        OverallHeight = 1.0f;
        BodyFat = 0.0f;
        GlutesSize = 1.0f;
        DeltoidSize = 1.0f;
        UpperTorsoSize = 1.0f;
        ChestBustSize = 1.0f;
        FaceOverlays.Clear();
        BodyOverlays.Clear();
        Sculpts.Clear();
        HeadShapeBridges?.Clear();
    }

    // =========================================================================================================
    // Scoped presets (Full / Face / Body): one partition table used for BOTH saving (ExtractScope) and loading (MergeScope)
    // =========================================================================================================

    /// <summary>
    /// Body-half blendshape key: anything with fat / body / muscle (the same rule the vanilla face-reset uses), plus the
    /// remaining MorphEngine "Body" category words (chest, waist, hips...) unless the name is clearly facial.
    /// </summary>
    public static bool IsBodyMorphKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        string l = key.ToLowerInvariant();
        if (l.Contains("fat") || l.Contains("body") || l.Contains("muscle")) return true;
        if (l.Contains("eye") || l.Contains("brow") || l.Contains("forehead") || l.Contains("nose") || l.Contains("nostril") ||
            l.Contains("bridge") || l.Contains("mouth") || l.Contains("lip") || l.Contains("smile") || l.Contains("jaw") ||
            l.Contains("chin") || l.Contains("cheek") || l.Contains("ear") || l.Contains("temple") || l.Contains("head") ||
            l.Contains("face") || l.Contains("skull") || l.Contains("neck"))
            return false;
        return l.Contains("thin") || l.Contains("chest") || l.Contains("breast") || l.Contains("waist") ||
               l.Contains("hip") || l.Contains("shoulder") || l.Contains("weight");
    }

    /// <summary>Head-half sculpt mesh key (same head/face rule SculptEngine.TryFindCompatibleSculpt uses).</summary>
    public static bool IsHeadSculptKey(string meshKey)
    {
        if (string.IsNullOrEmpty(meshKey)) return false;
        string l = meshKey.ToLowerInvariant();
        return l.Contains("head") || l.Contains("face");
    }

    /// <summary>Head-half bone key: Head / Neck (and the facial rig bones that hang off the head: jaw, eyes, tongue, teeth).</summary>
    public static bool IsHeadBoneKey(string boneKey)
    {
        if (string.IsNullOrEmpty(boneKey)) return false;
        string l = boneKey;
        int colon = l.LastIndexOf(':');
        if (colon >= 0 && colon + 1 < l.Length) l = l.Substring(colon + 1);
        l = l.ToLowerInvariant();
        return l.Contains("head") || l.Contains("neck") || l.Contains("jaw") || l.Contains("eye") ||
               l.Contains("tongue") || l.Contains("teeth");
    }

    /// <summary>
    /// A standalone copy of just the <paramref name="scope"/> half of this state (with <see cref="Scope"/> set), for saving
    /// a Face- or Body-only preset: a Face preset never stores body sculpts / proportions, a Body preset never stores head
    /// sculpts / face sliders. The vanilla Gender index is kept as information only (scoped loads never apply it).
    /// </summary>
    public RaceMenuState ExtractScope(PresetScope scope)
    {
        if (scope == PresetScope.Full)
        {
            var full = Clone();
            full.Scope = PresetScope.Full;
            full.HeadShapeBridges = null; // NPC-only, tied to one NPC's head mesh: never part of a portable preset
            return full;
        }

        var src = Vanilla ?? new VanillaCreatorSelection();
        var part = new RaceMenuState
        {
            FormatVersion = FormatVersion,
            Scope = scope,
            PresetName = PresetName,
            Author = Author,
            CreatedUtc = CreatedUtc,
            CharacterName = CharacterName,
            Vanilla = new VanillaCreatorSelection { Captured = src.Captured, Gender = src.Gender }
        };
        part.Assets.AllowCrossGender = Assets?.AllowCrossGender ?? false;
        MergeScope(part, this, scope);
        part.Scope = scope;
        return part;
    }

    /// <summary>
    /// Overwrites the <paramref name="scope"/>-owned half of <paramref name="target"/> with <paramref name="source"/>'s and
    /// leaves the other half exactly as it was (Full = everything). <paramref name="target"/> keeps its own Scope and save
    /// identity (CoSaveHeroId); the vanilla Gender is only ever taken by a Full merge.
    /// </summary>
    public static void MergeScope(RaceMenuState target, RaceMenuState source, PresetScope scope)
    {
        if (target == null || source == null) return;
        target.Sanitize();
        // Sanitize() on a live/source state only fills nulls and clamps NaNs - it never drops valid data.
        source.Sanitize();

        if (scope == PresetScope.Full)
        {
            MergeFull(target, source);
            return;
        }

        bool face = scope == PresetScope.Face;
        var sv = source.Vanilla;
        var tv = target.Vanilla;

        // ---- Vanilla creator indices (only when the preset actually captured them) ----
        if (sv.Captured)
        {
            if (face)
            {
                tv.HeadShape = sv.HeadShape;
                tv.FaceSkin = sv.FaceSkin;
                tv.Eyebrow = sv.Eyebrow;
                tv.EyeColor = sv.EyeColor;
                tv.Hair = sv.Hair;
                tv.HairColor = sv.HairColor;
                tv.Beard = sv.Beard;
                tv.BeardColor = sv.BeardColor;
                tv.FaceTattoo = sv.FaceTattoo;
                tv.FaceTattooColor = sv.FaceTattooColor;
            }
            else
            {
                tv.BodyNormals = sv.BodyNormals;
                tv.SkinColor = sv.SkinColor;
                tv.BodyTattoo = sv.BodyTattoo;
                tv.BodyTattooColor = sv.BodyTattooColor;
            }
            tv.Captured = true;
        }

        // ---- Blendshape morphs: replace only this half's keys ----
        ReplaceKeys(target.Morphs, source.Morphs, k => IsBodyMorphKey(k) != face, v => v);

        // ---- Sculpts: head meshes for Face, every other mesh for Body ----
        ReplaceKeys(target.Sculpts, source.Sculpts, k => IsHeadSculptKey(k) == face, v => v?.Clone());

        // ---- Bones: Head / Neck (+ facial rig) for Face, everything else for Body ----
        ReplaceKeys(target.BoneTransforms, source.BoneTransforms, k => IsHeadBoneKey(k) == face, v => v?.Clone());

        var ta = target.Assets;
        var sa = source.Assets;
        var tc = target.Colors;
        var sc = source.Colors;

        if (face)
        {
            if (sv.Captured) target.HeadShapeBridges?.Clear();
            target.FaceMorphs.Clear();
            foreach (var kv in source.FaceMorphs) target.FaceMorphs[kv.Key] = kv.Value;

            ta.HairAssetId = sa.HairAssetId ?? "";
            ta.BeardAssetId = sa.BeardAssetId ?? "";
            ta.EyeTextureId = sa.EyeTextureId ?? "";
            ta.EyebrowAssetId = sa.EyebrowAssetId ?? "";
            ta.FaceSkinAssetId = sa.FaceSkinAssetId ?? "";
            ta.FaceTattooAssetId = sa.FaceTattooAssetId ?? "";

            tc.EyeColorEnabled = sc.EyeColorEnabled;
            tc.EyeColor = sc.EyeColor;
            tc.EyeEmissive = sc.EyeEmissive;
            tc.IrisSize = sc.IrisSize;
            tc.PupilSize = sc.PupilSize;
            tc.LimbalRingSize = sc.LimbalRingSize;
            tc.LimbalRingIntensity = sc.LimbalRingIntensity;
            tc.EyebrowColorEnabled = sc.EyebrowColorEnabled;
            tc.EyebrowColor = sc.EyebrowColor;
            tc.SyncEyebrowToHair = sc.SyncEyebrowToHair;
            tc.HairColor = sc.HairColor.Clone();
            tc.SyncDyeChannelsToHair = sc.SyncDyeChannelsToHair;
            tc.HairDyeChannelsDirty = sc.HairDyeChannelsDirty;
            tc.BeardColor = sc.BeardColor.Clone();
            tc.SyncBeardToHair = sc.SyncBeardToHair;
            tc.FaceTattooColor = sc.FaceTattooColor.Clone();

            target.FaceOverlays = CloneOverlays(source.FaceOverlays);
        }
        else
        {
            target.OverallHeight = source.OverallHeight;
            target.BodyFat = source.BodyFat;
            target.GlutesSize = source.GlutesSize;
            target.DeltoidSize = source.DeltoidSize;
            target.UpperTorsoSize = source.UpperTorsoSize;
            target.ChestBustSize = source.ChestBustSize;

            target.MuscleMorphs.Clear();
            foreach (var kv in source.MuscleMorphs)
                if (kv.Value != null) target.MuscleMorphs[kv.Key] = kv.Value.Clone();

            ta.BodySkinAssetId = sa.BodySkinAssetId ?? "";
            ta.BodyTattooAssetId = sa.BodyTattooAssetId ?? "";
            ta.BodyNormalAssetId = sa.BodyNormalAssetId ?? "";

            tc.SkinColorEnabled = sc.SkinColorEnabled;
            tc.SkinColor = sc.SkinColor;
            tc.BodyTattooColor = sc.BodyTattooColor.Clone();

            target.BodyOverlays = CloneOverlays(source.BodyOverlays);
        }
    }

    private static void MergeFull(RaceMenuState target, RaceMenuState source)
    {
        var copy = source.Clone();
        target.FormatVersion = copy.FormatVersion;
        target.PresetName = copy.PresetName;
        target.Author = copy.Author;
        target.CreatedUtc = copy.CreatedUtc;
        target.CharacterName = copy.CharacterName;
        // An uncaptured (legacy) preset has no vanilla indices: keep the target's so nothing is reset to -1.
        if (copy.Vanilla.Captured)
        {
            target.Vanilla = copy.Vanilla;
            target.HeadShapeBridges?.Clear();
        }
        target.Assets = copy.Assets;
        target.Morphs = copy.Morphs;
        target.Colors = copy.Colors;
        target.BoneTransforms = copy.BoneTransforms;
        target.MuscleMorphs = copy.MuscleMorphs;
        target.FaceMorphs = copy.FaceMorphs;
        target.OverallHeight = copy.OverallHeight;
        target.BodyFat = copy.BodyFat;
        target.GlutesSize = copy.GlutesSize;
        target.DeltoidSize = copy.DeltoidSize;
        target.UpperTorsoSize = copy.UpperTorsoSize;
        target.ChestBustSize = copy.ChestBustSize;
        target.FaceOverlays = copy.FaceOverlays;
        target.BodyOverlays = copy.BodyOverlays;
        target.Sculpts = copy.Sculpts;
    }

    /// <summary>Removes every target key the predicate owns, then copies the source's owned keys in.</summary>
    private static void ReplaceKeys<T>(Dictionary<string, T> target, Dictionary<string, T> source, Func<string, bool> owned, Func<T, T> copy)
    {
        List<string> drop = null;
        foreach (var kv in target)
            if (owned(kv.Key)) (drop ??= new List<string>()).Add(kv.Key);
        if (drop != null) foreach (var k in drop) target.Remove(k);

        foreach (var kv in source)
        {
            if (!owned(kv.Key)) continue;
            var v = copy(kv.Value);
            if (v != null) target[kv.Key] = v;
        }
    }

    private static List<OverlayLayer> CloneOverlays(List<OverlayLayer> src)
    {
        var list = new List<OverlayLayer>(src?.Count ?? 0);
        if (src != null)
            foreach (var l in src)
                if (l != null) list.Add(l.Clone());
        return list;
    }
}
