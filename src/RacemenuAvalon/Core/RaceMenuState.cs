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

[Serializable]
public class OverlayLayer
{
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
        HairColor = HairColor.Clone(),
        SyncDyeChannelsToHair = SyncDyeChannelsToHair,
        HairDyeChannelsDirty = HairDyeChannelsDirty,
        BeardColor = BeardColor.Clone(),
        SyncBeardToHair = SyncBeardToHair,
        FaceTattooColor = FaceTattooColor.Clone(),
        BodyTattooColor = BodyTattooColor.Clone()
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
            VertexDeltas = new Dictionary<int, SerializableVector3>(VertexDeltas.Count)
        };
        foreach (var kv in VertexDeltas)
            copy.VertexDeltas[kv.Key] = kv.Value;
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
/// Full RaceMenu Avalon character customization state.
/// Serialized directly to Presets and Co-Saves.
/// </summary>
[Serializable]
public class RaceMenuState
{
    public int FormatVersion = 2;
    public string PresetName = "Untitled";
    public string Author = "";
    public string CreatedUtc = "";
    public string CharacterName = "";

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

    public RaceMenuState Clone()
    {
        var clone = new RaceMenuState
        {
            FormatVersion = FormatVersion,
            PresetName = PresetName,
            Author = Author,
            CreatedUtc = CreatedUtc,
            CharacterName = CharacterName,
            Vanilla = (Vanilla ?? new VanillaCreatorSelection()).Clone(),
            Assets = Assets.Clone(),
            Colors = Colors.Clone(),
            OverallHeight = OverallHeight,
            BodyFat = BodyFat,
            GlutesSize = GlutesSize,
            DeltoidSize = DeltoidSize,
            UpperTorsoSize = UpperTorsoSize,
            ChestBustSize = ChestBustSize
        };

        foreach (var kv in Morphs)
            clone.Morphs[kv.Key] = kv.Value;

        foreach (var kv in BoneTransforms)
            clone.BoneTransforms[kv.Key] = kv.Value.Clone();

        foreach (var kv in MuscleMorphs)
            clone.MuscleMorphs[kv.Key] = kv.Value.Clone();

        if (FaceMorphs != null)
        {
            foreach (var kv in FaceMorphs)
                clone.FaceMorphs[kv.Key] = kv.Value;
        }

        foreach (var layer in FaceOverlays)
            clone.FaceOverlays.Add(layer.Clone());

        foreach (var layer in BodyOverlays)
            clone.BodyOverlays.Add(layer.Clone());

        foreach (var kv in Sculpts)
            clone.Sculpts[kv.Key] = kv.Value.Clone();

        return clone;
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
    }
}
