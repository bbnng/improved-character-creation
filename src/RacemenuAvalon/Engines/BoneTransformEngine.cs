using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.AnimationPostProcess;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using HarmonyLib;
using RacemenuAvalon.Core;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public enum ProportionScaleMode
{
    TorsoGirth,      // Non-propagating width & depth (height = 1) — Hips, Waist, Chest, Neck
    LimbGirth,       // Non-propagating cross-section perpendicular to bone length — Arms, Legs
    ShouldersSpan,   // Clavicle girth + outward arm-tree shift
    Hierarchical     // Uniform scale propagating to descendant bones around joint pivot — Head, Hands, Feet
}

public sealed class ProportionGroup
{
    public string Id;
    public string Label;
    public string[] BonePatterns;
    public bool MirrorPair;
    public ProportionScaleMode Mode;
    public float DepthRatio = 0.85f;
}

/// <summary>
/// Skeleton / Bone Transform Engine (v1.8.0 — Non-Propagating Kandra Affine Matrices, Floor-Anchored Height & Anatomical BodyFat).
/// Computes exact final affine float3x4 bone matrices directly for Kandra's RigManager._inputBonesArray WITHOUT mutating
/// Unity Transform.localScale (so scaling Hips/Waist/Chest NEVER stretches or squashes child bones!).
/// </summary>
public sealed class BoneTransformEngine
{
    public static readonly ProportionGroup[] StandardProportions =
    {
        new ProportionGroup { Id = "Head", Label = "Head Scale", BonePatterns = new[] { "head" }, Mode = ProportionScaleMode.Hierarchical },
        new ProportionGroup { Id = "Neck", Label = "Neck Width", BonePatterns = new[] { "neck" }, Mode = ProportionScaleMode.TorsoGirth, DepthRatio = 0.90f },
        new ProportionGroup { Id = "Shoulders", Label = "Shoulder Width", BonePatterns = new[] { "clavicle", "shoulder" }, MirrorPair = true, Mode = ProportionScaleMode.ShouldersSpan, DepthRatio = 0.50f },
        new ProportionGroup { Id = "Waist", Label = "Waist / Mid Spine", BonePatterns = new[] { "spine_01", "spine_02", "spine1", "waist", "spine" }, Mode = ProportionScaleMode.TorsoGirth, DepthRatio = 0.85f },
        new ProportionGroup { Id = "Pelvis", Label = "Hip Width", BonePatterns = new[] { "pelvis", "hips" }, Mode = ProportionScaleMode.TorsoGirth, DepthRatio = 0.65f },
        new ProportionGroup { Id = "UpperArms", Label = "Upper Arms", BonePatterns = new[] { "upperarm", "leftarm", "rightarm", "arm_l", "arm_r" }, MirrorPair = true, Mode = ProportionScaleMode.LimbGirth },
        new ProportionGroup { Id = "Forearms", Label = "Forearms", BonePatterns = new[] { "lowerarm", "forearm" }, MirrorPair = true, Mode = ProportionScaleMode.LimbGirth },
        new ProportionGroup { Id = "Hands", Label = "Hands", BonePatterns = new[] { "hand_l", "hand_r", "lefthand", "righthand" }, MirrorPair = true, Mode = ProportionScaleMode.Hierarchical },
        new ProportionGroup { Id = "Thighs", Label = "Thighs", BonePatterns = new[] { "thigh", "upleg" }, MirrorPair = true, Mode = ProportionScaleMode.LimbGirth },
        new ProportionGroup { Id = "Calves", Label = "Calves / Shins", BonePatterns = new[] { "calf", "shin", "leftleg", "rightleg", "leg_l", "leg_r" }, MirrorPair = true, Mode = ProportionScaleMode.LimbGirth },
        new ProportionGroup { Id = "Feet", Label = "Feet", BonePatterns = new[] { "foot_l", "foot_r", "leftfoot", "rightfoot" }, MirrorPair = true, Mode = ProportionScaleMode.Hierarchical },
    };

    private enum AnatomicalRole
    {
        None,
        Hips,
        LowerSpine,
        MidSpine,
        UpperSpine,
        Neck,
        Head,
        ShoulderL,
        ShoulderR,
        ShoulderMuscleFix,
        Breast,
        UpperArmL,
        UpperArmR,
        Forearm,
        Hand,
        Thigh,
        Calf,
        Foot
    }

    private struct BoneMeta
    {
        public string Name;
        public int ParentIndex;
        public int WidthAxis;   // Local axis (0=X,1=Y,2=Z) closest to rig.right
        public int HeightAxis;  // Local axis closest to rig.up
        public int DepthAxis;   // Remaining axis (closest to rig.forward)
        public int LengthAxis;  // Local axis closest to child bone direction (for limbs)
        public AnatomicalRole Role;
        public bool IsHierarchicalRoot; // Head, Hand, Foot
    }

    private readonly List<string> _availableBones = new List<string>();
    private readonly Dictionary<string, int> _boneNameToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private BoneMeta[] _boneMeta = Array.Empty<BoneMeta>();
    private KandraRig _cachedRig;
    private Transform _cachedRoot;
    private float _forwardSign = 1f;
    private bool _hasBreastBones;

    // Reusable per-frame scratch buffers for hierarchical / shoulder offset propagation (zero GC!)
    private Vector3[] _scratchWorldPos = Array.Empty<Vector3>();
    private float3x4[] _scratchMatrices = Array.Empty<float3x4>();
    private int _preparedFrame = -1;
    private KandraRig _preparedRig;

    // Optional secondary rig for Inventory / Character Sheet / Transmog preview HeroRenderer so both the
    // world hero and preview mannequin receive live bone scaling simultaneously without overwriting _cachedRig.
    private KandraRig _previewRig;
    private BoneMeta[] _previewBoneMeta = Array.Empty<BoneMeta>();
    private float _previewForwardSign = 1f;
    private Vector3[] _previewWorldPos = Array.Empty<Vector3>();
    private float3x4[] _previewMatrices = Array.Empty<float3x4>();

    // GPU-injection scratch for the primary rig. Kept apart from _scratchMatrices (the transform-based per-frame cache
    // used by SculptEngine / CustomMeshAttach / held-item anchors) so the injection never overwrites that cache.
    private Vector3[] _injectWorldPos = Array.Empty<Vector3>();
    private float3x4[] _injectMatrices = Array.Empty<float3x4>();

    // Primary rig bone lookup by Transform instance ID (IL2CPP-safe: interop wrappers are not reference-stable).
    private readonly Dictionary<int, int> _boneIndexByInstanceId = new Dictionary<int, int>();
    // Same lookup + per-frame final matrices for the preview rig (Inventory / Character Sheet HeroRenderer)
    private readonly Dictionary<int, int> _previewBoneIndexByInstanceId = new Dictionary<int, int>();
    private Vector3[] _previewAnchorPos = Array.Empty<Vector3>();
    private float3x4[] _previewAnchorMatrices = Array.Empty<float3x4>();
    private int _previewAnchorFrame = -1;

    /// <summary>
    /// A weapon socket (HeroBodyData.mainHand / offHand) that RaceMenu shifts so held items stay in the hand the player SEES.
    /// Bone edits only change the GPU skinning matrices, while weapons, bows, shields and hand VFX hang off the Unity
    /// socket Transforms. Without this, Overall Height / Shoulder Width / Hands scale draw the hand somewhere the weapon
    /// is not. The shift is delta-tracked so anything else that writes the socket (the game re-zeroes it after a ragdoll,
    /// other mods) is respected instead of overwritten.
    /// </summary>
    private sealed class HeldItemAnchor
    {
        public Transform Socket;
        public int SocketId;
        public bool Preview;      // socket of the Inventory / Character Sheet preview body, not the world hero
        public Vector3 BaseLocal; // pristine localPosition before our shift (avoids cumulative float drift)
        public Vector3 Applied;
        public Vector3 Written;
    }

    // World-space shift+restore by other mods at large map coords (±3000m) has ~0.5mm float32 round-trip error;
    // a 3mm (1e-5 sqr) tolerance keeps that from falsely triggering runaway socket drift while still respecting real resets.
    private const float AnchorMatchSqrEps = 1e-5f;

    private readonly List<HeldItemAnchor> _heldAnchors = new List<HeldItemAnchor>(8);

    // Per-frame anchor candidates (Transform + preview flag) and their instance IDs; reused, zero GC.
    private readonly List<Transform> _anchorCandidates = new List<Transform>(8);
    private readonly List<bool> _anchorCandidatePreview = new List<bool>(8);
    private readonly HashSet<int> _liveAnchorIds = new HashSet<int>();

    // Visible Sheath Gear (VSG) compatibility, by Transform name only (no reference to VSG.dll). VSG parents sheathed and
    // reserve weapons, shields, bows and quivers to 4 ROOT sockets it creates as direct children of HeroBodyData.hips
    // (MainHand / OffHand hip slots) and HeroBodyData.torso, falling back to spine2 -> spine -> hips (the 2 back bases).
    // Their offset / reserve child sockets and the items themselves are written by VSG (game back-slot offsets, its
    // placement sliders, Weapon Placement Preset); we only shift the 4 roots, so VSG's own edits ride along untouched.
    private static readonly string[] VsgRootSocketNames =
        { "VSG_MainHandEqSlot", "VSG_OffHandEqSlot", "VSG_BackWeaponEqSlotBase", "VSG_BackEqSlotBase" };
    private readonly Transform[] _vsgSockets = new Transform[4];
    private readonly bool[] _vsgFound = new bool[4];
    private int _vsgBodyId, _vsgHipParentId, _vsgBackParentId;
    private int _vsgHipChildCount = -1, _vsgBackChildCount = -1;

    // Instance IDs of every Transform that has a skinning bone of the rig somewhere BELOW it (hand, forearm, ...).
    // Such a Transform is never shifted: Kandra would read the moved bones and the GPU edits would apply a second time.
    private readonly HashSet<int> _rigAncestorIds = new HashSet<int>();
    private readonly HashSet<int> _previewRigAncestorIds = new HashSet<int>();

    private static AccessTools.FieldRef<RigManager, uint> _refBonesInFlight;
    private static AccessTools.FieldRef<RigManager, JobHandle> _refReadTransform;
    private static AccessTools.FieldRef<RigManager, NativeArray<Bone>> _refInputBonesArray;
    private static bool _rigRefsResolved;

    public IReadOnlyList<string> AvailableBones => _availableBones;

    public bool HasActiveOverrides
    {
        get
        {
            var state = Plugin.ActiveState;
            if (state == null) return false;
            if (!Mathf.Approximately(state.OverallHeight, 1.0f)) return true;
            if (!Mathf.Approximately(state.BodyFat, 0.0f)) return true;
            if (state.BoneTransforms == null || state.BoneTransforms.Count == 0) return false;
            foreach (var kv in state.BoneTransforms)
            {
                if (kv.Value != null && !kv.Value.IsIdentity) return true;
            }
            return false;
        }
    }

    public void RefreshRig(TargetContext ctx, bool force = false)
    {
        if (ctx == null || !ctx.IsValid) return;
        if (!force && _cachedRig == ctx.Rig && _cachedRoot == ctx.RootObject.transform &&
            _boneMeta.Length > 0 && ctx.Rig != null && ctx.Rig.bones != null && _boneMeta.Length == ctx.Rig.bones.Length)
            return;

        if (!RuntimeCompat.Same(_cachedRig, ctx.Rig))
            ReleaseHeldItemAnchors();

        _cachedRig = ctx.Rig;
        _cachedRoot = ctx.RootObject.transform;
        _availableBones.Clear();
        _boneNameToIndex.Clear();
        _boneIndexByInstanceId.Clear();
        _rigAncestorIds.Clear();
        _preparedFrame = -1;
        _preparedRig = null;

        if (_cachedRig == null || _cachedRig.bones == null || _cachedRig.bones.Length == 0)
        {
            _boneMeta = Array.Empty<BoneMeta>();
            return;
        }

        BuildRigMeta(_cachedRig, out _boneMeta, out _forwardSign, out _hasBreastBones, _boneNameToIndex, _availableBones);
        int count = _boneMeta.Length;
        _scratchWorldPos = new Vector3[count];
        _scratchMatrices = new float3x4[count];
        _injectWorldPos = new Vector3[count];
        _injectMatrices = new float3x4[count];
        var rigBones = _cachedRig.bones;
        for (int i = 0; i < rigBones.Length; i++)
        {
            var t = rigBones[i];
            if (t == null) continue;
            int id = t.GetInstanceID();
            if (!_boneIndexByInstanceId.ContainsKey(id)) _boneIndexByInstanceId[id] = i;
        }
        CollectRigAncestorIds(rigBones, _rigAncestorIds);

        _availableBones.Sort(StringComparer.OrdinalIgnoreCase);
        Plugin.Log.LogInfo($"[Bones] Bound rig ({count} bones, hasBreast={_hasBreastBones}, fwdSign={_forwardSign:+0;-0}).");
    }

    /// <summary>Binds a secondary preview rig (Inventory / Character Sheet) without disturbing the world hero's primary rig.</summary>
    public void SetPreviewRig(TargetContext ctx)
    {
        if (ctx == null || !ctx.IsValid || ctx.Rig == null || ctx.Rig.bones == null || ctx.Rig.bones.Length == 0)
            return;
        if (RuntimeCompat.Same(ctx.Rig, _cachedRig))
        {
            ClearPreviewRig();
            return;
        }
        if (RuntimeCompat.Same(ctx.Rig, _previewRig) && _previewBoneMeta.Length == ctx.Rig.bones.Length)
            return;

        _previewRig = ctx.Rig;
        BuildRigMeta(_previewRig, out _previewBoneMeta, out _previewForwardSign, out _, null, null);
        int count = _previewBoneMeta.Length;
        _previewWorldPos = new Vector3[count];
        _previewMatrices = new float3x4[count];
        BuildPreviewBoneLookup();
    }

    public void ClearPreviewRig()
    {
        _previewRig = null;
        _previewBoneMeta = Array.Empty<BoneMeta>();
        _previewBoneIndexByInstanceId.Clear();
        _previewRigAncestorIds.Clear();
        _previewAnchorFrame = -1;
    }

    private void BuildPreviewBoneLookup()
    {
        _previewBoneIndexByInstanceId.Clear();
        _previewRigAncestorIds.Clear();
        _previewAnchorFrame = -1;
        var bones = _previewRig != null ? _previewRig.bones : null;
        if (bones == null) return;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] == null) continue;
            int id = bones[i].GetInstanceID();
            if (!_previewBoneIndexByInstanceId.ContainsKey(id)) _previewBoneIndexByInstanceId[id] = i;
        }
        CollectRigAncestorIds(bones, _previewRigAncestorIds);
    }

    /// <summary>Instance IDs of every strict ancestor of a skinning bone (see <see cref="_rigAncestorIds"/>).</summary>
    private static void CollectRigAncestorIds(Transform[] bones, HashSet<int> into)
    {
        into.Clear();
        if (bones == null) return;
        for (int i = 0; i < bones.Length; i++)
        {
            var t = bones[i];
            if (t == null) continue;
            int guard = 0;
            for (var p = t.parent; p != null && guard++ < 256; p = p.parent)
            {
                if (!into.Add(p.GetInstanceID())) break; // the rest of this chain is already recorded
            }
        }
    }

    private static void BuildRigMeta(KandraRig rig, out BoneMeta[] boneMeta, out float forwardSign, out bool hasBreast,
        Dictionary<string, int> nameToIndex, List<string> availableBones)
    {
        Transform[] bones = rig.bones;
        int count = bones.Length;
        boneMeta = new BoneMeta[count];

        var transformToIdx = new Dictionary<Transform, int>(count);
        for (int i = 0; i < count; i++)
        {
            var t = bones[i];
            if (t == null) continue;
            if (!transformToIdx.ContainsKey(t))
                transformToIdx[t] = i;

            string name = (rig.boneNames != null && i < rig.boneNames.Length)
                ? rig.boneNames[i].ToString()
                : t.name;
            if (string.IsNullOrEmpty(name)) name = t.name;

            boneMeta[i].Name = name;
            boneMeta[i].ParentIndex = -1;

            if (nameToIndex != null && !nameToIndex.ContainsKey(name))
            {
                nameToIndex[name] = i;
                availableBones?.Add(name);
            }
        }

        // Resolve parent bone indices strictly from Transform hierarchy
        for (int i = 0; i < count; i++)
        {
            var t = bones[i];
            if (t == null) continue;
            var p = t.parent;
            while (p != null)
            {
                if (transformToIdx.TryGetValue(p, out int pIdx) && pIdx != i)
                {
                    boneMeta[i].ParentIndex = pIdx;
                    break;
                }
                p = p.parent;
            }
        }

        // Compute anatomical local axes & primary child bone length axis
        Transform rigTf = rig.transform;
        Vector3 rigRight = rigTf != null ? rigTf.right.normalized : Vector3.right;
        Vector3 rigUp = rigTf != null ? rigTf.up.normalized : Vector3.up;
        Vector3 rigFwd = rigTf != null ? rigTf.forward.normalized : Vector3.forward;

        // Verify true anatomical front direction using Foot -> Toe vector (fallback +1f)
        forwardSign = 1f;
        Transform footTf = null, toeTf = null;
        for (int i = 0; i < count; i++)
        {
            var t = bones[i];
            if (t == null) continue;
            string l = (boneMeta[i].Name ?? "").ToLowerInvariant();
            if (footTf == null && (l == "leftfoot" || l.EndsWith("foot_l"))) footTf = t;
            if (toeTf == null && (l.Contains("lefttoe") || l.Contains("toe_l") || l.Contains("toebase"))) toeTf = t;
        }
        if (footTf != null && toeTf != null)
        {
            Vector3 ft = toeTf.position - footTf.position;
            if (ft.sqrMagnitude > 1e-5f && Vector3.Dot(ft.normalized, rigFwd) < -0.1f)
                forwardSign = -1f;
        }

        // First child map (skipping fix/hair/twist/ik bones) for limb length axis detection
        var primaryChild = new int[count];
        for (int i = 0; i < count; i++) primaryChild[i] = -1;
        for (int i = 0; i < count; i++)
        {
            int p = boneMeta[i].ParentIndex;
            if (p < 0 || p >= count || primaryChild[p] >= 0) continue;
            string n = (boneMeta[i].Name ?? "").ToLowerInvariant();
            if (n.Contains("fix") || n.Contains("hair") || n.Contains("twist") || n.Contains("ik") || n.Contains("socket"))
                continue;
            primaryChild[p] = i;
        }

        hasBreast = false;
        for (int i = 0; i < count; i++)
        {
            var t = bones[i];
            if (t == null) continue;

            Vector3 ax0 = t.right.normalized;
            Vector3 ax1 = t.up.normalized;
            Vector3 ax2 = t.forward.normalized;

            int wAxis = PickBestAxis(ax0, ax1, ax2, rigRight, excludeA: -1);
            int hAxis = PickBestAxis(ax0, ax1, ax2, rigUp, excludeA: wAxis);
            int dAxis = 3 - wAxis - hAxis;

            int lenAxis = hAxis;
            int cIdx = primaryChild[i];
            if (cIdx >= 0 && bones[cIdx] != null)
            {
                Vector3 toChild = bones[cIdx].position - t.position;
                if (toChild.sqrMagnitude > 1e-6f)
                    lenAxis = PickBestAxis(ax0, ax1, ax2, toChild.normalized, excludeA: -1);
            }

            var role = ClassifyRole(boneMeta[i].Name);
            if (role == AnatomicalRole.Breast) hasBreast = true;
            boneMeta[i].WidthAxis = wAxis;
            boneMeta[i].HeightAxis = hAxis;
            boneMeta[i].DepthAxis = dAxis;
            boneMeta[i].LengthAxis = lenAxis;
            boneMeta[i].Role = role;
            boneMeta[i].IsHierarchicalRoot = role == AnatomicalRole.Head || role == AnatomicalRole.Hand || role == AnatomicalRole.Foot;
        }
    }

    private static int PickBestAxis(Vector3 a0, Vector3 a1, Vector3 a2, Vector3 targetDir, int excludeA)
    {
        float d0 = excludeA == 0 ? -1f : Mathf.Abs(Vector3.Dot(a0, targetDir));
        float d1 = excludeA == 1 ? -1f : Mathf.Abs(Vector3.Dot(a1, targetDir));
        float d2 = excludeA == 2 ? -1f : Mathf.Abs(Vector3.Dot(a2, targetDir));
        if (d0 >= d1 && d0 >= d2) return 0;
        if (d1 >= d0 && d1 >= d2) return 1;
        return 2;
    }

    private static AnatomicalRole ClassifyRole(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return AnatomicalRole.None;
        string l = rawName.ToLowerInvariant();

        // Catch dedicated breast/pec and shoulder/deltoid fix bones before skipping generic "fix"
        if (l.Contains("breast") || l.Contains("boob") || l.Contains("pectoral"))
            return AnatomicalRole.Breast;
        if (l.Contains("deltoid") || l.Contains("delt") || (l.Contains("shoulder") && l.Contains("fix")))
            return AnatomicalRole.ShoulderMuscleFix;

        if (l.Contains("fix") || l.Contains("hair") || l.Contains("twist") || l.Contains("ik") ||
            l.Contains("socket") || l.Contains("finger") || l.Contains("toe") || l.Contains("thumb") ||
            l.Contains("index") || l.Contains("middle") || l.Contains("ring") || l.Contains("pinky"))
            return AnatomicalRole.None;

        if (l == "hips" || l == "pelvis" || l.EndsWith(":hips") || l.EndsWith("_hips") || l.EndsWith("_pelvis"))
            return AnatomicalRole.Hips;
        if (l == "spine" || l == "spine_01" || l.EndsWith(":spine"))
            return AnatomicalRole.LowerSpine;
        if (l == "spine1" || l == "spine_02" || l.Contains("waist"))
            return AnatomicalRole.MidSpine;
        if (l == "spine2" || l == "spine_03" || l.Contains("chest"))
            return AnatomicalRole.UpperSpine;
        if (l.Contains("neck"))
            return AnatomicalRole.Neck;
        if (l == "head" || l.EndsWith(":head") || l.EndsWith("_head"))
            return AnatomicalRole.Head;
        if (l.Contains("shoulder") || l.Contains("clavicle"))
            return l.Contains("right") || l.EndsWith("_r") ? AnatomicalRole.ShoulderR : AnatomicalRole.ShoulderL;
        if (l.Contains("forearm") || l.Contains("lowerarm"))
            return AnatomicalRole.Forearm;
        if (l.Contains("upperarm") || l == "leftarm" || l == "rightarm" || l.EndsWith("arm_l") || l.EndsWith("arm_r"))
            return l.Contains("right") || l.EndsWith("_r") ? AnatomicalRole.UpperArmR : AnatomicalRole.UpperArmL;
        if (l == "lefthand" || l == "righthand" || l.EndsWith("hand_l") || l.EndsWith("hand_r"))
            return AnatomicalRole.Hand;
        if (l.Contains("upleg") || l.Contains("thigh"))
            return AnatomicalRole.Thigh;
        if (l == "leftleg" || l == "rightleg" || l.Contains("calf") || l.Contains("shin") || l.EndsWith("leg_l") || l.EndsWith("leg_r"))
            return AnatomicalRole.Calf;
        if (l == "leftfoot" || l == "rightfoot" || l.EndsWith("foot_l") || l.EndsWith("foot_r"))
            return AnatomicalRole.Foot;

        return AnatomicalRole.None;
    }

    /// <summary>
    /// Slider label for local scale axis <paramref name="axis"/> (0=X,1=Y,2=Z) of <paramref name="boneName"/>, naming the
    /// anatomical direction that local axis actually maps to on this rig (Length / Width / Height / Depth / Girth).
    /// Hierarchical roots (Head, Hands, Feet) use X as their uniform whole-part scale and Y/Z as relative stretches.
    /// </summary>
    public string DescribeScaleAxis(string boneName, int axis)
    {
        string axisName = axis == 0 ? "X" : (axis == 1 ? "Y" : "Z");
        if (string.IsNullOrEmpty(boneName) || !_boneNameToIndex.TryGetValue(boneName, out int idx) || idx < 0 || idx >= _boneMeta.Length)
            return "Scale " + axisName;

        var meta = _boneMeta[idx];
        if (meta.IsHierarchicalRoot && axis == 0)
            return "Scale X (Uniform)";

        string role;
        bool isLimb = meta.Role == AnatomicalRole.UpperArmL || meta.Role == AnatomicalRole.UpperArmR || meta.Role == AnatomicalRole.Forearm ||
                      meta.Role == AnatomicalRole.Thigh || meta.Role == AnatomicalRole.Calf || meta.Role == AnatomicalRole.Hand ||
                      meta.Role == AnatomicalRole.Foot;
        if (isLimb && axis == meta.LengthAxis) role = "Length";
        else if (isLimb) role = "Girth";
        else if (axis == meta.WidthAxis) role = "Width";
        else if (axis == meta.HeightAxis) role = "Height";
        else role = "Depth";
        return "Scale " + axisName + " (" + role + ")";
    }

    public List<string> FindMatchingBones(ProportionGroup group)
    {
        var matches = new List<string>();
        foreach (string b in _availableBones)
        {
            string lower = b.ToLowerInvariant();
            if (lower.Contains("twist") || lower.Contains("ik") || lower.Contains("socket") ||
                lower.Contains("finger") || lower.Contains("toe") || lower.Contains("fix") || lower.Contains("hair"))
                continue;

            // Avoid matching "spine2" inside Waist's "spine" pattern
            if (group.Id == "Waist" && (lower.Contains("spine2") || lower.Contains("spine_03")))
                continue;

            // Head / Hands / Feet scale their whole sub-tree from the root bone ONLY. "lefthand" also matched
            // LeftHandThumb1, LeftHandIndex2, ... so every finger joint was scaled a SECOND time around its own pivot
            // (175% -> ~306% per joint) and the finger segments overlapped.
            if (group.Mode == ProportionScaleMode.Hierarchical)
            {
                var role = ClassifyRole(b);
                if (role != AnatomicalRole.Head && role != AnatomicalRole.Hand && role != AnatomicalRole.Foot)
                    continue;
            }

            foreach (string pat in group.BonePatterns)
            {
                if (pat == "spine" ? (lower == "spine" || lower.EndsWith(":spine")) : lower.Contains(pat))
                {
                    matches.Add(b);
                    break;
                }
            }
        }
        return matches;
    }

    /// <summary>
    /// User scale of the lower (Spine) and mid (Spine1) waist bones expressed in the character frame as
    /// (width, height, depth). Used by BodyMorphEngine to taper the waist smoothly into the pelvis.
    /// </summary>
    public void GetWaistScales(RaceMenuState state, out Vector3 lower, out Vector3 mid)
    {
        lower = Vector3.one;
        mid = Vector3.one;
        if (state?.BoneTransforms == null || state.BoneTransforms.Count == 0) return;
        for (int i = 0; i < _boneMeta.Length; i++)
        {
            var meta = _boneMeta[i];
            if (meta.Role != AnatomicalRole.LowerSpine && meta.Role != AnatomicalRole.MidSpine) continue;
            if (string.IsNullOrEmpty(meta.Name) || !state.BoneTransforms.TryGetValue(meta.Name, out var e) || e == null) continue;
            Vector3 s = e.Scale;
            var whd = new Vector3(GetAxis(s, meta.WidthAxis), GetAxis(s, meta.HeightAxis), GetAxis(s, meta.DepthAxis));
            if (meta.Role == AnatomicalRole.LowerSpine) lower = whd;
            else mid = whd;
        }
    }

    /// <summary>
    /// Total girth multiplier the skeleton applies to the left / right UPPER-ARM bone (user Upper Arms / Individual
    /// Bones girth x Body Fat girth). BodyMorphEngine uses it to taper that girth toward the shoulder and the elbow.
    /// </summary>
    public float GetUpperArmGirth(RaceMenuState state, bool left)
    {
        if (state == null) return 1f;
        float fat = Mathf.Clamp(state.BodyFat, -0.50f, 1.00f);
        float fatG = Mathf.Abs(fat) > 0.001f ? Mathf.Clamp(1f + 0.38f * fat, 0.35f, 2.5f) : 1f;
        float user = 1f;
        var want = left ? AnatomicalRole.UpperArmL : AnatomicalRole.UpperArmR;
        if (state.BoneTransforms != null && state.BoneTransforms.Count > 0)
        {
            for (int i = 0; i < _boneMeta.Length; i++)
            {
                var meta = _boneMeta[i];
                if (meta.Role != want) continue;
                if (string.IsNullOrEmpty(meta.Name) || !state.BoneTransforms.TryGetValue(meta.Name, out var e) || e == null) break;
                Vector3 s = e.Scale;
                float a = meta.LengthAxis == 0 ? s.y : s.x;
                float b = meta.LengthAxis == 2 ? s.y : s.z;
                user = (a + b) * 0.5f;
                break;
            }
        }
        return user * fatG;
    }

    /// <summary>Total skeleton girth multiplier on the left / right FOREARM bone (user girth x Body Fat girth).</summary>
    public float GetForearmGirth(RaceMenuState state, bool left)
    {
        if (state == null) return 1f;
        float fat = Mathf.Clamp(state.BodyFat, -0.50f, 1.00f);
        float fatG = Mathf.Abs(fat) > 0.001f ? Mathf.Clamp(1f + 0.22f * fat, 0.35f, 2.5f) : 1f;
        float user = 1f;
        if (state.BoneTransforms != null && state.BoneTransforms.Count > 0)
        {
            for (int i = 0; i < _boneMeta.Length; i++)
            {
                var meta = _boneMeta[i];
                if (meta.Role != AnatomicalRole.Forearm || IsLeftName(meta.Name) != left) continue;
                if (string.IsNullOrEmpty(meta.Name) || !state.BoneTransforms.TryGetValue(meta.Name, out var e) || e == null) break;
                Vector3 s = e.Scale;
                float a = meta.LengthAxis == 0 ? s.y : s.x;
                float b = meta.LengthAxis == 2 ? s.y : s.z;
                user = (a + b) * 0.5f;
                break;
            }
        }
        return user * fatG;
    }

    /// <summary>Total skeleton girth multiplier on the left / right THIGH bone (user girth x Body Fat girth).</summary>
    public float GetThighGirth(RaceMenuState state, bool left) => GetLimbGirth(state, AnatomicalRole.Thigh, left, 0.36f);

    /// <summary>Total skeleton girth multiplier on the left / right CALF / shin bone (user girth x Body Fat girth).</summary>
    public float GetCalfGirth(RaceMenuState state, bool left) => GetLimbGirth(state, AnatomicalRole.Calf, left, 0.20f);

    private float GetLimbGirth(RaceMenuState state, AnatomicalRole role, bool left, float fatCoef)
    {
        if (state == null) return 1f;
        float fat = Mathf.Clamp(state.BodyFat, -0.50f, 1.00f);
        float fatG = Mathf.Abs(fat) > 0.001f ? Mathf.Clamp(1f + fatCoef * fat, 0.35f, 2.5f) : 1f;
        float user = 1f;
        if (state.BoneTransforms != null && state.BoneTransforms.Count > 0)
        {
            for (int i = 0; i < _boneMeta.Length; i++)
            {
                var meta = _boneMeta[i];
                if (meta.Role != role || IsLeftName(meta.Name) != left) continue;
                if (string.IsNullOrEmpty(meta.Name) || !state.BoneTransforms.TryGetValue(meta.Name, out var e) || e == null) break;
                Vector3 s = e.Scale;
                float a = meta.LengthAxis == 0 ? s.y : s.x;
                float b = meta.LengthAxis == 2 ? s.y : s.z;
                user = (a + b) * 0.5f;
                break;
            }
        }
        return user * fatG;
    }

    public static bool IsThighBoneName(string rawName, out bool left)
    {
        left = IsLeftName(rawName);
        return ClassifyRole(rawName) == AnatomicalRole.Thigh;
    }

    public static bool IsCalfBoneName(string rawName, out bool left)
    {
        left = IsLeftName(rawName);
        return ClassifyRole(rawName) == AnatomicalRole.Calf;
    }

    /// <summary>True for any bone whose girth has a body-morph taper (waist, arm and leg segments).</summary>
    public static bool HasGirthTaper(string rawName)
        => IsWaistBoneName(rawName) || IsUpperArmBoneName(rawName, out _) || IsForearmBoneName(rawName, out _) ||
           IsThighBoneName(rawName, out _) || IsCalfBoneName(rawName, out _);

    private static bool IsLeftName(string rawName)
    {
        string l = (rawName ?? "").ToLowerInvariant();
        return l.Contains("left") || l.EndsWith("_l") || l.Contains("_l_");
    }

    /// <summary>True for the left / right forearm bone (LeftForeArm, lowerarm_l, ...).</summary>
    public static bool IsForearmBoneName(string rawName, out bool left)
    {
        left = IsLeftName(rawName);
        return ClassifyRole(rawName) == AnatomicalRole.Forearm;
    }

    /// <summary>True for the left / right upper-arm bone (LeftArm, upperarm_l, ...).</summary>
    public static bool IsUpperArmBoneName(string rawName, out bool left)
    {
        var role = ClassifyRole(rawName);
        left = role == AnatomicalRole.UpperArmL;
        return role == AnatomicalRole.UpperArmL || role == AnatomicalRole.UpperArmR;
    }

    public static bool IsWaistBoneName(string rawName)
    {
        var role = ClassifyRole(rawName);
        return role == AnatomicalRole.LowerSpine || role == AnatomicalRole.MidSpine;
    }

    public float GetGroupUniformScale(RaceMenuState state, ProportionGroup group)
    {
        var bones = FindMatchingBones(group);
        if (bones.Count == 0) return 1f;
        string b = bones[0];
        if (!state.BoneTransforms.TryGetValue(b, out var entry) || entry == null) return 1f;

        if (!_boneNameToIndex.TryGetValue(b, out int idx) || idx < 0 || idx >= _boneMeta.Length)
            return entry.Scale.x;

        var meta = _boneMeta[idx];
        Vector3 s = entry.Scale;
        if (group.Mode == ProportionScaleMode.Hierarchical)
            return s.x;
        if (group.Mode == ProportionScaleMode.LimbGirth)
            return GetAxis(s, meta.LengthAxis == 0 ? 1 : 0);
        return GetAxis(s, meta.WidthAxis);
    }

    public void SetGroupScale(RaceMenuState state, ProportionGroup group, float value)
    {
        // v1.16.0: only the axes this proportion group OWNS are written; any other per-axis edit made in Individual
        // Bones on the same bone (e.g. an Upper Arm LENGTH stretch, a Neck HEIGHT, Head relative Y/Z) is preserved.
        var bones = FindMatchingBones(group);
        foreach (string b in bones)
        {
            state.BoneTransforms.TryGetValue(b, out var existing);
            Vector3 cur = existing != null ? new Vector3(existing.Scale.x, existing.Scale.y, existing.Scale.z) : Vector3.one;
            Vector3 next;

            if (!_boneNameToIndex.TryGetValue(b, out int idx) || idx < 0 || idx >= _boneMeta.Length)
            {
                next = new Vector3(value, value, value);
            }
            else
            {
                var meta = _boneMeta[idx];
                next = cur;
                switch (group.Mode)
                {
                    case ProportionScaleMode.Hierarchical:
                    {
                        // X = uniform part scale; Y/Z are stored relative to X -> keep their ratios
                        float oldX = Mathf.Abs(cur.x) > 0.01f ? cur.x : 1f;
                        next = new Vector3(value, cur.y / oldX * value, cur.z / oldX * value);
                        break;
                    }
                    case ProportionScaleMode.LimbGirth:
                    {
                        float g = Mathf.Clamp(value, 0.35f, 2.5f);
                        if (meta.LengthAxis != 0) next.x = g;
                        if (meta.LengthAxis != 1) next.y = g;
                        if (meta.LengthAxis != 2) next.z = g;
                        break;
                    }
                    case ProportionScaleMode.TorsoGirth:
                    case ProportionScaleMode.ShouldersSpan:
                    {
                        float depthVal = 1f + (value - 1f) * group.DepthRatio;
                        SetAxisV(ref next, meta.WidthAxis, Mathf.Clamp(value, 0.35f, 2.5f));
                        SetAxisV(ref next, meta.DepthAxis, Mathf.Clamp(depthVal, 0.35f, 2.5f));
                        break;
                    }
                }
            }

            var entry = existing ?? GetOrCreateBoneEntry(state, b);
            entry.Scale = new SerializableVector3(next.x, next.y, next.z);
            if (entry.IsIdentity) state.BoneTransforms.Remove(b);
        }
    }

    /// <summary>
    /// Repairs states saved before the Hands fix: the Hands slider also wrote its uniform scale onto every finger bone.
    /// A finger entry whose scale is uniform and equal to its hand's scale (and has no offset) is that leftover - reset it.
    /// </summary>
    public int MigrateLegacyFingerScales(RaceMenuState state)
    {
        if (state?.BoneTransforms == null || state.BoneTransforms.Count == 0) return 0;
        int fixedCount = 0;
        var toReset = new List<string>();
        foreach (var hand in state.BoneTransforms)
        {
            if (hand.Value == null || ClassifyRole(hand.Key) != AnatomicalRole.Hand) continue;
            float h = hand.Value.Scale.x;
            if (Mathf.Abs(h - 1f) < 1e-4f) continue;
            foreach (var kv in state.BoneTransforms)
            {
                if (kv.Value == null || kv.Key.Length <= hand.Key.Length) continue;
                if (!kv.Key.StartsWith(hand.Key, StringComparison.OrdinalIgnoreCase)) continue;
                Vector3 s = kv.Value.Scale;
                Vector3 o = kv.Value.PositionOffset;
                if (o.sqrMagnitude > 1e-10f) continue;
                if (Mathf.Abs(s.x - h) < 1e-4f && Mathf.Abs(s.y - h) < 1e-4f && Mathf.Abs(s.z - h) < 1e-4f)
                    toReset.Add(kv.Key);
            }
        }
        foreach (string k in toReset)
        {
            state.BoneTransforms.Remove(k);
            fixedCount++;
        }
        if (fixedCount > 0) Plugin.Log.LogInfo($"[Bones] Removed {fixedCount} legacy finger scale(s) written by the old Hands slider.");
        return fixedCount;
    }

    private static void SetAxisV(ref Vector3 v, int axis, float val)
    {
        if (axis == 0) v.x = val;
        else if (axis == 1) v.y = val;
        else v.z = val;
    }

    /// <summary>Drives vanilla 'Fat' body blendshape cleanly alongside anatomical bone girth.</summary>
    public void ApplyBodyFatBlendshape(TargetContext ctx, float bodyFat)
    {
        if (ctx == null || !ctx.IsValid) return;
        float bsWeight = bodyFat > 0f ? Mathf.Clamp(bodyFat * 1.35f, 0f, 1.5f) : 0f;
        foreach (var m in Plugin.Morphs.DiscoveredMorphs)
        {
            if (m.Category == MorphCategory.Body && m.Name.IndexOf("fat", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Plugin.Morphs.ApplySingle(ctx, m.Name, bsWeight);
            }
        }
    }

    public BoneTransformEntry GetOrCreateBoneEntry(RaceMenuState state, string boneName)
    {
        if (!state.BoneTransforms.TryGetValue(boneName, out var entry))
        {
            entry = new BoneTransformEntry();
            state.BoneTransforms[boneName] = entry;
        }
        return entry;
    }

    public static readonly string[] BoneCategoryOrder =
    {
        "Head & Spine Bones",
        "Torso & Shoulder Bones",
        "Arm & Hand Bones",
        "Leg & Foot Bones",
        "Fingers & Toes",
        "Hair & Auxiliary Bones"
    };

    public string FindMirrorBone(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return null;

        string candidate = null;
        if (rawName.IndexOf("Left", StringComparison.Ordinal) >= 0)
            candidate = rawName.Replace("Left", "Right");
        else if (rawName.IndexOf("Right", StringComparison.Ordinal) >= 0)
            candidate = rawName.Replace("Right", "Left");
        else if (rawName.IndexOf("left", StringComparison.Ordinal) >= 0)
            candidate = rawName.Replace("left", "right");
        else if (rawName.IndexOf("right", StringComparison.Ordinal) >= 0)
            candidate = rawName.Replace("right", "left");
        else if (rawName.EndsWith("_L", StringComparison.Ordinal))
            candidate = rawName.Substring(0, rawName.Length - 2) + "_R";
        else if (rawName.EndsWith("_R", StringComparison.Ordinal))
            candidate = rawName.Substring(0, rawName.Length - 2) + "_L";
        else if (rawName.EndsWith("_l", StringComparison.Ordinal))
            candidate = rawName.Substring(0, rawName.Length - 2) + "_r";
        else if (rawName.EndsWith("_r", StringComparison.Ordinal))
            candidate = rawName.Substring(0, rawName.Length - 2) + "_l";
        else if (rawName.Contains("_L_"))
            candidate = rawName.Replace("_L_", "_R_");
        else if (rawName.Contains("_R_"))
            candidate = rawName.Replace("_R_", "_L_");

        if (!string.IsNullOrEmpty(candidate) && _boneNameToIndex.ContainsKey(candidate))
            return candidate;
        return null;
    }

    public static string GetBoneCategory(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return "Hair & Auxiliary Bones";
        string l = rawName.ToLowerInvariant();
        if (l.Contains("hair") || l.Contains("cloth") || l.Contains("cape") || l.Contains("skirt") ||
            l.Contains("cloak") || l.Contains("beard") || l.Contains("socket") || l.Contains("ik") ||
            l.Contains("root") || l.Contains("weapon") || l.Contains("prop") || l.Contains("camera"))
            return "Hair & Auxiliary Bones";

        if (l.Contains("thumb") || l.Contains("index") || l.Contains("middle") || l.Contains("ring") ||
            l.Contains("pinky") || l.Contains("finger") || l.Contains("toe"))
            return "Fingers & Toes";

        if (l.Contains("head") || l.Contains("neck") || l.Contains("spine") || l == "hips" || l == "pelvis" ||
            l.EndsWith(":hips") || l.EndsWith("_hips") || l.EndsWith("_pelvis") || l.Contains("jaw") || l.Contains("eye"))
            return "Head & Spine Bones";

        if (l.Contains("shoulder") || l.Contains("clavicle") || l.Contains("breast") || l.Contains("chest") ||
            l.Contains("pectoral") || l.Contains("deltoid") || l.Contains("scapula") || l.Contains("rib") || l.Contains("trap"))
            return "Torso & Shoulder Bones";

        if (l.Contains("arm") || l.Contains("elbow") || l.Contains("wrist") || l.Contains("hand") ||
            l.Contains("bicep") || l.Contains("tricep"))
            return "Arm & Hand Bones";

        if (l.Contains("leg") || l.Contains("thigh") || l.Contains("calf") || l.Contains("shin") ||
            l.Contains("knee") || l.Contains("ankle") || l.Contains("foot") || l.Contains("heel") ||
            l.Contains("glute") || l.Contains("butt") || l.Contains("hip"))
            return "Leg & Foot Bones";

        return "Hair & Auxiliary Bones";
    }

    public static string GetFriendlyBoneName(string rawName)
    {
        if (string.IsNullOrEmpty(rawName)) return "";
        string s = rawName;
        int colon = s.LastIndexOf(':');
        if (colon >= 0 && colon + 1 < s.Length) s = s.Substring(colon + 1);

        string lower = s.ToLowerInvariant();
        if (lower == "hips" || lower == "pelvis") return "Pelvis / Hips";
        if (lower == "spine" || lower == "spine_01") return "Lower Spine";
        if (lower == "spine1" || lower == "spine_02") return "Mid Spine";
        if (lower == "spine2" || lower == "spine_03") return "Upper Spine";
        if (lower == "neck" || lower == "neck_01") return "Neck";
        if (lower == "head") return "Head";
        if (lower == "leftshoulder" || lower == "clavicle_l") return "Clavicle / Shoulder (Left)";
        if (lower == "rightshoulder" || lower == "clavicle_r") return "Clavicle / Shoulder (Right)";
        if (lower == "leftbreast" || lower == "breast_l") return "Chest / Breast Bone (Left)";
        if (lower == "rightbreast" || lower == "breast_r") return "Chest / Breast Bone (Right)";
        if (lower == "leftarm" || lower == "upperarm_l") return "Upper Arm (Left)";
        if (lower == "rightarm" || lower == "upperarm_r") return "Upper Arm (Right)";
        if (lower == "leftforearm" || lower == "lowerarm_l") return "Forearm (Left)";
        if (lower == "rightforearm" || lower == "lowerarm_r") return "Forearm (Right)";
        if (lower == "lefthand" || lower == "hand_l") return "Hand (Left)";
        if (lower == "righthand" || lower == "hand_r") return "Hand (Right)";
        if (lower == "leftupleg" || lower == "thigh_l") return "Thigh (Left)";
        if (lower == "rightupleg" || lower == "thigh_r") return "Thigh (Right)";
        if (lower == "leftleg" || lower == "calf_l") return "Calf / Shin (Left)";
        if (lower == "rightleg" || lower == "calf_r") return "Calf / Shin (Right)";
        if (lower == "leftfoot" || lower == "foot_l") return "Foot (Left)";
        if (lower == "rightfoot" || lower == "foot_r") return "Foot (Right)";
        if (lower == "lefttoebase" || lower == "toe_l") return "Toes (Left)";
        if (lower == "righttoebase" || lower == "toe_r") return "Toes (Right)";

        string sideTag = null;
        if (s.StartsWith("Left", StringComparison.OrdinalIgnoreCase)) { sideTag = "Left"; s = s.Substring(4); }
        else if (s.StartsWith("Right", StringComparison.OrdinalIgnoreCase)) { sideTag = "Right"; s = s.Substring(5); }
        else if (s.EndsWith("_L", StringComparison.OrdinalIgnoreCase)) { sideTag = "Left"; s = s.Substring(0, s.Length - 2); }
        else if (s.EndsWith("_R", StringComparison.OrdinalIgnoreCase)) { sideTag = "Right"; s = s.Substring(0, s.Length - 2); }
        else if (s.Contains("_L_")) { sideTag = "Left"; s = s.Replace("_L_", "_"); }
        else if (s.Contains("_R_")) { sideTag = "Right"; s = s.Replace("_R_", "_"); }

        // Prettify common rig tokens
        s = s.Replace("HandThumb", "Thumb ")
             .Replace("HandIndex", "Index Finger ")
             .Replace("HandMiddle", "Middle Finger ")
             .Replace("HandRing", "Ring Finger ")
             .Replace("HandPinky", "Pinky Finger ")
             .Replace("UpLeg", "Thigh")
             .Replace("ForeArm", "Forearm")
             .Replace("ToeBase", "Toes")
             .Replace("Fix", " Joint ")
             .Replace("_F_", " Front ")
             .Replace("_B_", " Back ")
             .Replace("_", " ");

        // Insert spaces in CamelCase / digit boundaries
        var sb = new System.Text.StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i > 0 && c != ' ' && s[i - 1] != ' ')
            {
                bool prevLower = char.IsLower(s[i - 1]);
                bool curUpper = char.IsUpper(c);
                bool curDigit = char.IsDigit(c) && !char.IsDigit(s[i - 1]);
                if ((prevLower && curUpper) || curDigit)
                    sb.Append(' ');
            }
            sb.Append(c);
        }

        string cleaned = System.Text.RegularExpressions.Regex.Replace(sb.ToString().Trim(), @"\s+", " ");
        if (string.IsNullOrEmpty(cleaned)) cleaned = rawName;
        return sideTag != null ? $"{cleaned} ({sideTag})" : cleaned;
    }

    public void ResetAll(RaceMenuState state)
    {
        state.OverallHeight = 1.0f;
        state.BodyFat = 0.0f;
        state.GlutesSize = 1.0f;
        state.DeltoidSize = 1.0f;
        state.UpperTorsoSize = 1.0f;
        state.ChestBustSize = 1.0f;
        state.BoneTransforms.Clear();
        state.MuscleMorphs.Clear();
        ReleaseHeldItemAnchors();
        if (Plugin.Target.IsValid)
        {
            ApplyBodyFatBlendshape(Plugin.Target, 0f);
            Plugin.BodyMorphs?.ForceRestoreBase(Plugin.Target);
        }
    }

    /// <summary>Ensures rig metadata stays bound to the active hero before Kandra reads transforms.</summary>
    public void ApplyTransformsToSkeleton()
    {
        if (!HasActiveOverrides) return;
        if (_cachedRig == null || _cachedRoot == null || (Plugin.Target.Rig != null && _cachedRig != Plugin.Target.Rig))
        {
            if (Plugin.Target.Refresh())
                RefreshRig(Plugin.Target, force: true);
        }
        _preparedFrame = -1;
    }

    public static float3x4 MatrixToAffine3x4(Matrix4x4 m)
    {
        return Affine.FromMatrix(in m);
    }

    /// <summary>
    /// Computes ALL final bone matrices for the hero's rig once per frame (used identically by BOTH
    /// Kandra GPU skinning AND SculptEngine CPU raycasting!).
    /// </summary>
    public void PrepareFrameMatrices(KandraRig rig)
    {
        if (rig == null || rig.bones == null) return;
        if (_preparedFrame == Time.frameCount && _preparedRig == rig && _scratchMatrices.Length >= rig.bones.Length)
            return;

        if (_cachedRig != rig || _boneMeta.Length != rig.bones.Length)
        {
            if (Plugin.Target.Rig == rig)
                RefreshRig(Plugin.Target, force: true);
        }

        ComputeRigMatrices(rig, _boneMeta, _forwardSign, ref _scratchWorldPos, ref _scratchMatrices,
            default, 0, 0, false, IsFirstPersonGameplayRig(rig));
        _preparedFrame = Time.frameCount;
        _preparedRig = rig;
    }

    /// <summary>
    /// True while <paramref name="rig"/> is the world hero's FIRST-PERSON body (arms in front of the gameplay camera).
    /// The FPP camera, the FPP arm animations, the weapons and every first-person mod (First Person Arms Adjuster, VFPB)
    /// are authored around the vanilla arm placement, so the edits that MOVE bones through space (floor-anchored Overall
    /// Height, Shoulder Width arm shift) are skipped there: they would only lift / spread the arms away from the camera
    /// and the weapons in them. Girth, body fat and per-bone shape edits still apply.
    /// </summary>
    private bool IsFirstPersonGameplayRig(KandraRig rig)
    {
        if (rig == null || !RuntimeCompat.Same(rig, _cachedRig)) return false;
        try
        {
            var ctx = Plugin.Target;
            if (ctx == null || ctx.IsCharacterCreator || ctx.IsNpc) return false;
            var hero = Hero.Current;
            if (hero == null || hero.HasBeenDiscarded) return false;
            return !Hero.TppActive;
        }
        catch
        {
            return false;
        }
    }

    /// <param name="baseBones">When <paramref name="useBaseBones"/> is set: Kandra's collected bone buffer. Each bone's
    /// starting matrix is then taken from it (index <paramref name="baseStart"/> + i) instead of re-reading the Transform,
    /// so whatever other mods wrote into the buffer after Kandra's collection (First Person Arms Adjuster's camera-space
    /// offset and shoulder retraction, ...) is preserved and our edits are composed ON TOP of it, and the body keeps the
    /// exact pose snapshot the weapons / cloth / culling were built from.</param>
    /// <param name="firstPersonSafe">Skip the bone-MOVING edits (height, shoulder span) - see <see cref="IsFirstPersonGameplayRig"/>.</param>
    private static void ComputeRigMatrices(KandraRig rig, BoneMeta[] boneMeta, float forwardSign,
        ref Vector3[] scratchWorldPos, ref float3x4[] scratchMatrices,
        NativeArray<Bone> baseBones, int baseStart, int baseLimit, bool useBaseBones, bool firstPersonSafe)
    {
        Transform[] bones = rig.bones;
        int count = bones.Length;
        if (scratchMatrices.Length < count)
        {
            scratchMatrices = new float3x4[count];
            scratchWorldPos = new Vector3[count];
        }

        var state = Plugin.ActiveState;
        float height = state != null && !firstPersonSafe ? Mathf.Clamp(state.OverallHeight, 0.60f, 1.50f) : 1.0f;
        float fat = state != null ? Mathf.Clamp(state.BodyFat, -0.50f, 1.00f) : 0.0f;

        Transform rigTf = rig.transform;
        Vector3 floorPivot = rigTf != null ? rigTf.position : Vector3.zero;
        Vector3 rigRight = rigTf != null ? rigTf.right.normalized : Vector3.right;
        Vector3 rigUp = rigTf != null ? rigTf.up.normalized : Vector3.up;
        Vector3 rigForward = (rigTf != null ? (Vector3)rigTf.forward.normalized : Vector3.forward) * forwardSign;

        // Precompute shoulder-span outward offset (so Shoulder Width genuinely widens/narrows arms cleanly!)
        bool hasBoneEntries = state != null && state.BoneTransforms != null && state.BoneTransforms.Count > 0;
        float shoulderSpanShiftL = 0f;
        float shoulderSpanShiftR = 0f;
        if (hasBoneEntries && !firstPersonSafe && boneMeta.Length == count)
        {
            for (int i = 0; i < count; i++)
            {
                var role = boneMeta[i].Role;
                if (role != AnatomicalRole.ShoulderL && role != AnatomicalRole.ShoulderR) continue;
                if (state.BoneTransforms.TryGetValue(boneMeta[i].Name, out var sEntry) && sEntry != null)
                {
                    float sw = GetAxis(sEntry.Scale, boneMeta[i].WidthAxis);
                    float shift = (sw - 1f) * 0.048f;
                    if (role == AnatomicalRole.ShoulderL) shoulderSpanShiftL = shift;
                    else shoulderSpanShiftR = shift;
                }
            }
        }

        // Pass 1: Read pristine posed world matrices (preserving Kandra's exact native bone scale — ZERO jump at 100%!)
        int refBone = -1;
        for (int i = 0; i < count; i++)
        {
            var t = bones[i];
            if (t == null)
            {
                scratchMatrices[i] = Affine.Identity;
                scratchWorldPos[i] = Vector3.zero;
                continue;
            }
            float3x4 m;
            int bi = baseStart + i;
            if (useBaseBones && bi >= 0 && bi < baseLimit)
            {
                m = baseBones[bi].boneTransform;
                if (refBone < 0 || (boneMeta.Length == count && boneMeta[i].Role == AnatomicalRole.Hips && boneMeta[refBone].Role != AnatomicalRole.Hips))
                    refBone = i;
            }
            else
            {
                m = MatrixToAffine3x4(t.localToWorldMatrix);
            }
            scratchMatrices[i] = m;
            scratchWorldPos[i] = new Vector3(m.c3.x, m.c3.y, m.c3.z);
        }

        // The collected buffer may already carry a whole-body translation from another mod (or from a LateUpdate move
        // of the hero after Kandra's collection): carry the floor pivot along with it so Overall Height scales the body
        // around its own feet instead of also scaling that translation.
        if (refBone >= 0 && bones[refBone] != null)
            floorPivot += scratchWorldPos[refBone] - bones[refBone].position;

        if (state != null && boneMeta.Length == count)
        {
            // Determine side sign for Left/Right arms so Shoulder Span always shifts outward regardless of rig facing
            float signL = -1f, signR = 1f;
            int idxArmL = -1, idxArmR = -1;
            for (int i = 0; i < count; i++)
            {
                if (boneMeta[i].Role == AnatomicalRole.UpperArmL) idxArmL = i;
                else if (boneMeta[i].Role == AnatomicalRole.UpperArmR) idxArmR = i;
            }
            if (idxArmL >= 0 && idxArmR >= 0)
            {
                Vector3 diff = scratchWorldPos[idxArmR] - scratchWorldPos[idxArmL];
                float proj = Vector3.Dot(diff, rigRight);
                signR = proj >= 0f ? 1f : -1f;
                signL = -signR;
            }

            // Pass 2: Apply per-bone non-propagating scales, BodyFat anatomy, individual offsets, shoulder arm shifts, & hierarchical scales
            for (int i = 0; i < count; i++)
            {
                var meta = boneMeta[i];
                var m = scratchMatrices[i];

                // 2a. Start with non-propagating local scale = (1, 1, 1) and world offset = 0
                Vector3 localScale = Vector3.one;
                Vector3 worldPosOffset = Vector3.zero;

                // 2b. Anatomical BodyFat girth + forward belly protrusion
                if (Mathf.Abs(fat) > 0.001f)
                {
                    ApplyFatToBone(meta, fat, rigForward, ref localScale, ref worldPosOffset);
                }

                // 2c. User bone transforms (non-propagating for torso/limbs/individual bones; hierarchical handled in 2d!)
                if (hasBoneEntries && !string.IsNullOrEmpty(meta.Name) && state.BoneTransforms.TryGetValue(meta.Name, out var entry) && entry != null)
                {
                    if (!meta.IsHierarchicalRoot)
                    {
                        Vector3 es = entry.Scale;
                        localScale = new Vector3(localScale.x * es.x, localScale.y * es.y, localScale.z * es.z);
                    }
                    Vector3 po = entry.PositionOffset;
                    if (po.sqrMagnitude > 1e-10f)
                        worldPosOffset += rigRight * po.x + rigUp * po.y + rigForward * po.z;
                }

                // 2d. Walk ancestors for Hierarchical uniform scales (Head, Hands, Feet) AND Shoulder-span arm shift!
                float hierScale = 1f;
                Vector3 hierPivot = Vector3.zero;
                bool hasHier = false;
                Vector3 armShift = Vector3.zero;

                if (hasBoneEntries)
                {
                    int cursor = i;
                    int guard = 0;
                    while (cursor >= 0 && cursor < count && guard++ < 64)
                    {
                        var cm = boneMeta[cursor];
                        if (cm.IsHierarchicalRoot && !string.IsNullOrEmpty(cm.Name) &&
                            state.BoneTransforms.TryGetValue(cm.Name, out var he) && he != null)
                        {
                            float hs = he.Scale.x;
                            if (!Mathf.Approximately(hs, 1f))
                            {
                                if (!hasHier)
                                {
                                    hierPivot = scratchWorldPos[cursor];
                                    hasHier = true;
                                }
                                hierScale *= hs;
                            }
                            // If cursor == i and user edited non-uniform Scale X/Y/Z on Head/Hand/Foot in Advanced Bones:
                            if (cursor == i && (!Mathf.Approximately(he.Scale.y, he.Scale.x) || !Mathf.Approximately(he.Scale.z, he.Scale.x)))
                            {
                                float inv = Mathf.Abs(he.Scale.x) > 0.01f ? 1f / he.Scale.x : 1f;
                                localScale = new Vector3(localScale.x, localScale.y * he.Scale.y * inv, localScale.z * he.Scale.z * inv);
                            }
                        }

                        if (cm.Role == AnatomicalRole.UpperArmL && Mathf.Abs(shoulderSpanShiftL) > 1e-5f)
                            armShift += rigRight * (signL * shoulderSpanShiftL);
                        else if (cm.Role == AnatomicalRole.UpperArmR && Mathf.Abs(shoulderSpanShiftR) > 1e-5f)
                            armShift += rigRight * (signR * shoulderSpanShiftR);

                        cursor = cm.ParentIndex;
                    }
                }

                // Apply hierarchical scale around joint pivot
                if (hasHier)
                {
                    Vector3 curPos = new Vector3(m.c3.x, m.c3.y, m.c3.z);
                    Vector3 scaledPos = hierPivot + (curPos - hierPivot) * hierScale;
                    m.c3 = Affine.F3(scaledPos);
                    localScale *= hierScale;
                }

                // Apply local scale to bone basis columns (non-propagating!)
                Affine.Scale(ref m.c0, localScale.x);
                Affine.Scale(ref m.c1, localScale.y);
                Affine.Scale(ref m.c2, localScale.z);

                // Apply world offsets (belly forward shift + shoulder span shift + individual bone offset)
                Vector3 totalOff = worldPosOffset + armShift;
                if (totalOff.sqrMagnitude > 1e-10f)
                {
                    m.c3.x += totalOff.x; m.c3.y += totalOff.y; m.c3.z += totalOff.z;
                }

                // 2e. Floor-anchored Overall Height (scales EVERYTHING cleanly from the character's feet!)
                if (!Mathf.Approximately(height, 1.0f))
                {
                    Affine.Scale(ref m.c0, height);
                    Affine.Scale(ref m.c1, height);
                    Affine.Scale(ref m.c2, height);
                    m.c3.x = floorPivot.x + (m.c3.x - floorPivot.x) * height;
                    m.c3.y = floorPivot.y + (m.c3.y - floorPivot.y) * height;
                    m.c3.z = floorPivot.z + (m.c3.z - floorPivot.z) * height;
                }

                scratchMatrices[i] = m;
            }
        }
    }

    private static void ApplyFatToBone(BoneMeta meta, float fat, Vector3 rigForward, ref Vector3 scale, ref Vector3 worldOffset)
    {
        // Positive fat (0..1) builds realistic heavy belly, hips, waist, chest, thighs, arms & neck;
        // Negative fat (-0.5..0) slims the silhouette cleanly.
        float f = fat;
        Vector3 s = Vector3.one;
        switch (meta.Role)
        {
            case AnatomicalRole.Hips:
                s = MakeAnatomicalScale(meta, 1f + 0.34f * f, 1f + 0.42f * f, 1f);
                worldOffset += rigForward * (0.010f * f);
                break;
            case AnatomicalRole.LowerSpine:
                s = MakeAnatomicalScale(meta, 1f + 0.42f * f, 1f + 0.68f * f, 1f);
                worldOffset += rigForward * (0.032f * f);
                break;
            case AnatomicalRole.MidSpine:
                s = MakeAnatomicalScale(meta, 1f + 0.38f * f, 1f + 0.56f * f, 1f);
                worldOffset += rigForward * (0.022f * f);
                break;
            case AnatomicalRole.UpperSpine:
                s = MakeAnatomicalScale(meta, 1f + 0.26f * f, 1f + 0.34f * f, 1f);
                worldOffset += rigForward * (0.008f * f);
                break;
            case AnatomicalRole.Neck:
                s = MakeAnatomicalScale(meta, 1f + 0.30f * f, 1f + 0.30f * f, 1f);
                break;
            case AnatomicalRole.Thigh:
                s = MakeLimbGirthScale(meta, 1f + 0.36f * f);
                break;
            case AnatomicalRole.Calf:
                s = MakeLimbGirthScale(meta, 1f + 0.20f * f);
                break;
            case AnatomicalRole.UpperArmL:
            case AnatomicalRole.UpperArmR:
                s = MakeLimbGirthScale(meta, 1f + 0.38f * f);
                break;
            case AnatomicalRole.Forearm:
                s = MakeLimbGirthScale(meta, 1f + 0.22f * f);
                break;
            default:
                return;
        }
        scale = new Vector3(scale.x * s.x, scale.y * s.y, scale.z * s.z);
    }

    /// <summary>True when <paramref name="rig"/> is the rig whose bone matrices RaceMenu injects into Kandra.</summary>
    /// <summary>World direction the bound character's body faces (rig root forward, flipped when the rig is authored backwards).</summary>
    public bool TryGetFacing(out Vector3 forward)
    {
        forward = Vector3.forward;
        if (_cachedRig == null) return false;
        Transform t = _cachedRig.transform;
        if (t == null) return false;
        forward = (Vector3)t.forward * _forwardSign;
        return true;
    }

    public bool IsDrivingRig(KandraRig rig) => rig != null && RuntimeCompat.Same(rig, _cachedRig);

    public float3x4 ComputeFinalBoneMatrix(KandraRig rig, int boneIndex)
    {
        if (rig == null || rig.bones == null || boneIndex < 0 || boneIndex >= rig.bones.Length)
            return Affine.Identity;

        PrepareFrameMatrices(rig);
        return _scratchMatrices[boneIndex];
    }

    /// <summary>
    /// Runs right before RigManager.UnlockBuffer uploads _inputBonesArray to the GPU.
    /// Writes our exact non-propagating affine + floor-anchored height + BodyFat bone matrices into _inputBonesArray!
    /// </summary>
    public void InjectScaledBonesIntoKandra(RigManager rigManager)
    {
        if (rigManager == null || !HasActiveOverrides) return;
        if (_previewRig == null) _previewBoneMeta = Array.Empty<BoneMeta>();
        int primaryStart = 0, primaryLen = 0;
        bool hasPrimary = false;
        if (_cachedRig != null && rigManager.TryGetMemoryRegionFor(_cachedRig, out var pReg))
        {
            hasPrimary = true;
            primaryStart = (int)pReg.start;
            primaryLen = (int)pReg.length;
        }

        int previewStart = 0, previewLen = 0;
        bool hasPreview = false;
        if (_previewRig != null && !RuntimeCompat.Same(_previewRig, _cachedRig) &&
            rigManager.TryGetMemoryRegionFor(_previewRig, out var pvReg))
        {
            hasPreview = true;
            previewStart = (int)pvReg.start;
            previewLen = (int)pvReg.length;
        }
        if (!hasPrimary && !hasPreview) return;

#if IL2CPP
        // Interop exposes RigManager's private fields as properties
        uint inFlight = rigManager._bonesInFlight;
        if (inFlight == 0u) return;

        var handle = rigManager._readTransform;
        handle.Complete();

        var arr = rigManager._inputBonesArray;
#else
        if (!_rigRefsResolved)
        {
            _rigRefsResolved = true;
            try
            {
                _refBonesInFlight = AccessTools.FieldRefAccess<RigManager, uint>("_bonesInFlight");
                _refReadTransform = AccessTools.FieldRefAccess<RigManager, JobHandle>("_readTransform");
                _refInputBonesArray = AccessTools.FieldRefAccess<RigManager, NativeArray<Bone>>("_inputBonesArray");
            }
            catch { }
        }
        if (_refBonesInFlight == null || _refReadTransform == null || _refInputBonesArray == null) return;

        uint inFlight = _refBonesInFlight(rigManager);
        if (inFlight == 0u) return;

        ref JobHandle handle = ref _refReadTransform(rigManager);
        handle.Complete();

        var arr = _refInputBonesArray(rigManager);
#endif
        if (!arr.IsCreated) return;
        int limit = Mathf.Min(arr.Length, (int)inFlight);

        // Compose on top of what Kandra collected (plus anything other mods added to the buffer after the collection)
        // instead of re-reading every Transform at render time and overwriting the buffer: re-reading wiped First Person
        // Arms Adjuster's late camera-space body offset (its weapons kept the offset -> weapons floating ahead of the
        // hands) and could render the body from a different pose snapshot than the weapons / cloth / culling.
        if (hasPrimary && _cachedRig.bones != null)
        {
            if (_cachedRig.bones.Length != _boneMeta.Length && Plugin.Target.Rig == _cachedRig)
                RefreshRig(Plugin.Target, force: true);
            if (_boneMeta.Length == _cachedRig.bones.Length)
            {
                int len = Mathf.Min(_cachedRig.bones.Length, primaryLen);
                ComputeRigMatrices(_cachedRig, _boneMeta, _forwardSign, ref _injectWorldPos, ref _injectMatrices,
                    arr, primaryStart, Mathf.Min(limit, primaryStart + len), true, IsFirstPersonGameplayRig(_cachedRig));
                WriteRigMatrices(arr, limit, _cachedRig.bones, _injectMatrices, primaryStart, primaryLen);
            }
        }

        if (hasPreview && _previewRig.bones != null)
        {
            if (_previewBoneMeta.Length != _previewRig.bones.Length)
            {
                BuildRigMeta(_previewRig, out _previewBoneMeta, out _previewForwardSign, out _, null, null);
                int pvCount = _previewBoneMeta.Length;
                _previewWorldPos = new Vector3[pvCount];
                _previewMatrices = new float3x4[pvCount];
            }
            int pvLen = Mathf.Min(_previewRig.bones.Length, previewLen);
            ComputeRigMatrices(_previewRig, _previewBoneMeta, _previewForwardSign, ref _previewWorldPos, ref _previewMatrices,
                arr, previewStart, Mathf.Min(limit, previewStart + pvLen), true, false);
            WriteRigMatrices(arr, limit, _previewRig.bones, _previewMatrices, previewStart, previewLen);
        }
    }

    /// <summary>
    /// Keeps the hero's weapon sockets (HeroBodyData.mainHand / offHand) in the hand the player sees, and the spell VFX
    /// attached to the wrist sockets (HeroBodyData.mainHandWrist / offHandWrist = the RightWrist / LeftWrist skinning
    /// bones) on the wrist the player sees, plus Visible Sheath Gear's hip / back sockets when that mod is installed (TPP
    /// sheathed shields, bows, quivers and weapons). Runs in RigManager.CollectBoneMatrices' prefix: after animation, before Kandra
    /// reads the bones (so a Kandra-skinned bow under the socket follows in the same frame) and before the Drake weapon
    /// render entities are synced from their Transforms. Only POSITIONS move (by exactly how far RaceMenu's bone edits move
    /// the skinned point the attachment sits on); rotation and scale are untouched, so weapons keep their size. Every
    /// shift is released as soon as nothing moves that point (all sliders at default = 100% vanilla Transforms).
    /// </summary>
    public void UpdateHeldItemAnchors()
    {
        _anchorCandidates.Clear();
        _anchorCandidatePreview.Clear();
        _liveAnchorIds.Clear();

        try
        {
            if (HasActiveOverrides && _cachedRig != null && _cachedRig.bones != null && _boneMeta.Length == _cachedRig.bones.Length)
            {
                var ctx = Plugin.Target;
                if (ctx != null && ctx.IsValid && !ctx.IsCharacterCreator && !ctx.IsNpc && RuntimeCompat.Same(ctx.Rig, _cachedRig))
                {
                    var hero = Hero.Current;
                    var controller = hero != null && !hero.HasBeenDiscarded ? hero.VHeroController : null;
                    var body = controller != null && !controller.InBodyLoading ? controller.BodyData : null;
                    if (body != null)
                    {
                        // Weapons / shields / bows / held magic: HeroBodyData.mainHand / offHand (ItemEquip.GetItemSocket).
                        AddAnchorSocket(body.mainHand, false);
                        AddAnchorSocket(body.offHand, false);
                        // Arm-centred spell VFX: VCCharacterMagicVFX (VFXParent.CharacterWrist) parents to
                        // VHeroController.MainHandWrist / OffHandWrist = HeroBodyData.mainHandWrist / offHandWrist.
                        AddAnchorSocket(body.mainHandWrist, false, body.mainHand, body.offHand);
                        AddAnchorSocket(body.offHandWrist, false, body.mainHand, body.offHand);
                        // Visible Sheath Gear: sheathed / reserve weapons, shields, bows on its hip and back sockets.
                        AddVsgSockets(body);
                    }
                }
            }
        }
        catch { }

        // Inventory / Character Sheet preview: the HeroRenderer body carries its own tagged sockets
        // (VHeroRendererBase.MainHandSocket / OffHandSocket / MainHandWristSocket / OffHandWristSocket), separate from the
        // world hero's HeroBodyData. CharacterMagic parents the preview's magic VFX to them (CustomHeroClothes path).
        try
        {
            if (HasActiveOverrides && _previewRig != null && !RuntimeCompat.Same(_previewRig, _cachedRig) &&
                _previewRig.bones != null && _previewBoneMeta.Length == _previewRig.bones.Length)
            {
                if (_previewBoneIndexByInstanceId.Count == 0) BuildPreviewBoneLookup();
                var view = _previewRig.GetComponentInParent<Awaken.TG.Main.UI.HeroRendering.VHeroRendererBase>();
                if (view != null)
                {
                    AddAnchorSocket(view.MainHandSocket, true);
                    AddAnchorSocket(view.OffHandSocket, true);
                    AddAnchorSocket(view.MainHandWristSocket, true, view.MainHandSocket, view.OffHandSocket);
                    AddAnchorSocket(view.OffHandWristSocket, true, view.MainHandSocket, view.OffHandSocket);
                }
            }
        }
        catch { }

        for (int i = _heldAnchors.Count - 1; i >= 0; i--)
        {
            var a = _heldAnchors[i];
            if (a.Socket == null)
            {
                _heldAnchors.RemoveAt(i);
                continue;
            }
            if (a.SocketId != 0 && _liveAnchorIds.Contains(a.SocketId)) continue;
            ReleaseAnchor(a);
            _heldAnchors.RemoveAt(i);
        }

        if (_anchorCandidates.Count == 0) return;

        // Ensure Kandra's AnimationPostProcessingJob (scheduled right before CollectBoneMatrices) has finished writing
        // bone Transforms before we read bone localToWorldMatrix or update any socket / attachment localPosition.
        try { AnimationPostProcessingService.JobHandle.Complete(); } catch { }

        for (int i = 0; i < _anchorCandidates.Count; i++)
        {
            var t = _anchorCandidates[i];
            if (t == null) continue;
            try { DriveAnchor(t, t.GetInstanceID(), _anchorCandidatePreview[i]); } catch { }
        }
    }

    /// <summary>
    /// Queues what has to be shifted for <paramref name="socket"/> this frame.
    /// A plain socket (MainHand / OffHand, child of the HandSlot) is shifted itself. A socket that is a SKINNING BONE of
    /// the rig (the wrist sockets ARE the LeftWrist / RightWrist bones in both FppArms and HeroMale/Female_TPP) must never
    /// move - Kandra would read it and our GPU edits would apply on top a second time - so the attachments parented
    /// under it (spell VFX) are shifted instead. Anything that has a skinning bone below it is never moved.
    /// </summary>
    private void AddAnchorSocket(Transform socket, bool preview, Transform excludeBranchA = null, Transform excludeBranchB = null)
    {
        if (socket == null) return;
        var lookup = preview ? _previewBoneIndexByInstanceId : _boneIndexByInstanceId;
        var ancestors = preview ? _previewRigAncestorIds : _rigAncestorIds;
        int id = socket.GetInstanceID();
        if (!lookup.ContainsKey(id))
        {
            if (!ancestors.Contains(id)) AddAnchorCandidate(socket, id, preview);
            return;
        }

        int n = socket.childCount;
        for (int c = 0; c < n; c++)
        {
            var child = socket.GetChild(c);
            if (child == null) continue;
            int cid = child.GetInstanceID();
            if (lookup.ContainsKey(cid) || ancestors.Contains(cid)) continue; // merged / copied skinning bones
            // Never shift a branch that already holds a separately anchored hand socket (prevents double-shifting).
            if ((excludeBranchA != null && excludeBranchA.IsChildOf(child)) ||
                (excludeBranchB != null && excludeBranchB.IsChildOf(child)))
                continue;
            AddAnchorCandidate(child, cid, preview);
        }
    }

    /// <summary>
    /// Queues Visible Sheath Gear's 4 root sockets (world hero only; VSG never touches the Inventory / Character Sheet
    /// preview and only shows gear in TPP). Only the roots are shifted: their template positions sit on the body surface
    /// (hip sides, upper back), so moving them by the skin displacement of their owning bone (hips / torso) keeps the
    /// item's contact point on the edited body while the whole subtree (VSG offset + reserve sockets, the item, its
    /// placement-slider offset) stays rigid. Never a child as well, so nothing is shifted twice.
    /// The sockets are looked up by name only when the body or a parent's child count changes (VSG creates them lazily
    /// on the first sheath), so this costs two childCount reads per frame when VSG is not installed.
    /// </summary>
    private void AddVsgSockets(Awaken.TG.Main.Heroes.Combat.HeroBodyData body)
    {
        // Same parent choice as VSG's GetOrCreateHeroSockets.
        Transform hipParent = body.hips != null ? body.hips : body.transform;
        Transform backParent = body.torso != null ? body.torso
            : (body.spine2 != null ? body.spine2 : (body.spine != null ? body.spine : hipParent));
        if (hipParent == null || backParent == null) return;

        int bodyId = body.GetInstanceID();
        int hipId = hipParent.GetInstanceID();
        int backId = backParent.GetInstanceID();
        int hipCount = hipParent.childCount;
        int backCount = backParent.childCount;
        bool rescan = bodyId != _vsgBodyId || hipId != _vsgHipParentId || backId != _vsgBackParentId ||
                      hipCount != _vsgHipChildCount || backCount != _vsgBackChildCount;
        if (!rescan)
        {
            for (int i = 0; i < _vsgSockets.Length; i++)
            {
                if (_vsgFound[i] && _vsgSockets[i] == null) { rescan = true; break; }
            }
        }

        if (rescan)
        {
            for (int i = 0; i < _vsgSockets.Length; i++) { _vsgSockets[i] = null; _vsgFound[i] = false; }
            ScanVsgSockets(hipParent, 0, 2);
            ScanVsgSockets(backParent, 2, 4);
            _vsgBodyId = bodyId;
            _vsgHipParentId = hipId;
            _vsgBackParentId = backId;
            _vsgHipChildCount = hipCount;
            _vsgBackChildCount = backCount;
        }

        for (int i = 0; i < _vsgSockets.Length; i++)
        {
            if (_vsgFound[i]) AddAnchorSocket(_vsgSockets[i], false);
        }
    }

    private void ScanVsgSockets(Transform parent, int from, int to)
    {
        int n = parent.childCount;
        for (int c = 0; c < n; c++)
        {
            var child = parent.GetChild(c);
            if (child == null) continue;
            string name = child.name;
            if (name == null || !name.StartsWith("VSG_", StringComparison.Ordinal)) continue;
            for (int i = from; i < to; i++)
            {
                // VSG reuses the first direct child with the name, so we anchor that one too.
                if (!_vsgFound[i] && string.Equals(name, VsgRootSocketNames[i], StringComparison.Ordinal))
                {
                    _vsgSockets[i] = child;
                    _vsgFound[i] = true;
                    break;
                }
            }
        }
    }

    private void AddAnchorCandidate(Transform t, int id, bool preview)
    {
        if (id == 0 || !_liveAnchorIds.Add(id)) return;
        _anchorCandidates.Add(t);
        _anchorCandidatePreview.Add(preview);
    }

    /// <summary>Puts every shifted socket back (rig rebind, mod shutdown).</summary>
    public void ReleaseHeldItemAnchors()
    {
        for (int i = 0; i < _heldAnchors.Count; i++)
        {
            try { ReleaseAnchor(_heldAnchors[i]); } catch { }
        }
        _heldAnchors.Clear();
        _vsgBodyId = 0; // re-find the VSG sockets on the next rig
        for (int i = 0; i < _vsgSockets.Length; i++) { _vsgSockets[i] = null; _vsgFound[i] = false; }
    }

    private static void ReleaseAnchor(HeldItemAnchor a)
    {
        var s = a.Socket;
        if (s == null) return;
        Vector3 cur = s.localPosition;
        // Only undo our own shift: if something else rewrote the socket since, its value wins.
        if ((cur - a.Written).sqrMagnitude < AnchorMatchSqrEps)
            s.localPosition = a.BaseLocal;
    }

    private void DriveAnchor(Transform socket, int socketId, bool preview)
    {
        HeldItemAnchor a = null;
        for (int i = 0; i < _heldAnchors.Count; i++)
        {
            if (_heldAnchors[i].SocketId == socketId) { a = _heldAnchors[i]; break; }
        }

        Vector3 cur = socket.localPosition;
        Vector3 baseLocal = cur;
        if (a != null && (cur - a.Written).sqrMagnitude < AnchorMatchSqrEps)
            baseLocal = a.BaseLocal;

        Vector3 applied = Vector3.zero;
        int ownerBone = -1;
        var parent = socket.parent;
        bool parentValid = parent == null || Mathf.Abs(parent.localToWorldMatrix.determinant) >= 1e-12f;
        if (parentValid && TryComputeAnchorShift(socket, baseLocal, preview, out Vector3 worldShift, out ownerBone))
        {
            applied = parent != null ? parent.InverseTransformVector(worldShift) : worldShift;
            if (float.IsNaN(applied.x) || float.IsNaN(applied.y) || float.IsNaN(applied.z) ||
                float.IsInfinity(applied.x) || float.IsInfinity(applied.y) || float.IsInfinity(applied.z))
                applied = Vector3.zero;
        }
        else
        {
            worldShift = Vector3.zero;
        }

        if (applied.sqrMagnitude < 1e-12f)
        {
            if (a != null)
            {
                if ((cur - baseLocal).sqrMagnitude > 0f) socket.localPosition = baseLocal;
                _heldAnchors.Remove(a);
            }
            return;
        }

        Vector3 next = baseLocal + applied;
        if ((next - cur).sqrMagnitude > 1e-14f) socket.localPosition = next;
        if (a == null)
        {
            a = new HeldItemAnchor { Socket = socket, SocketId = socketId, Preview = preview };
            _heldAnchors.Add(a);
        }
        a.BaseLocal = baseLocal;
        a.Applied = applied;
        a.Written = socket.localPosition;
        LogAnchorOnce(socket, socketId, ownerBone, preview, worldShift);
    }

    private static readonly HashSet<long> _loggedAnchorKeys = new HashSet<long>();

    /// <summary>Field diagnostics: what got anchored to which bone and by how much (once per socket/mode, capped).</summary>
    private void LogAnchorOnce(Transform socket, int socketId, int ownerBone, bool preview, Vector3 worldShift)
    {
        if (_loggedAnchorKeys.Count >= 32) return;
        bool tpp = false;
        try { tpp = Hero.TppActive; } catch { }
        int mode = preview ? 2 : (tpp ? 1 : 0);
        long key = ((long)socketId << 2) | (uint)mode;
        if (!_loggedAnchorKeys.Add(key)) return;
        try
        {
            var rig = preview ? _previewRig : _cachedRig;
            string bone = rig != null && rig.bones != null && ownerBone >= 0 && ownerBone < rig.bones.Length && rig.bones[ownerBone] != null
                ? rig.bones[ownerBone].name : "?";
            string parent = socket.parent != null ? socket.parent.name : "-";
            Plugin.Log.LogInfo($"[Bones] Anchored '{parent}/{socket.name}' to bone '{bone}' (shift {worldShift.magnitude:0.000} m, " +
                               $"{(preview ? "preview" : (tpp ? "TPP" : "FPP"))}).");
        }
        catch { }
    }

    /// <summary>
    /// World-space distance RaceMenu's bone edits move the skinned hand point under <paramref name="socket"/>: the
    /// socket's un-shifted position expressed in its owning rig bone's frame, re-evaluated through that bone's FINAL
    /// (edited) matrix. Exactly the displacement a vertex fully weighted to that bone at the socket's position gets.
    /// </summary>
    private bool TryComputeAnchorShift(Transform socket, Vector3 baseLocal, bool preview, out Vector3 worldShift, out int bone)
    {
        worldShift = Vector3.zero;
        bone = -1;
        var rig = preview ? _previewRig : _cachedRig;
        var lookup = preview ? _previewBoneIndexByInstanceId : _boneIndexByInstanceId;
        if (rig == null || rig.bones == null) return false;
        // A skinning bone (or anything with one below it) is never moved: Kandra reads it and the GPU edit would apply twice.
        // Attachments under such a bone are anchored individually (see AddAnchorSocket).
        if (lookup.ContainsKey(socket.GetInstanceID())) return false;

        for (var p = socket.parent; p != null; p = p.parent)
        {
            if (lookup.TryGetValue(p.GetInstanceID(), out int idx)) { bone = idx; break; }
        }
        if (bone < 0 || bone >= rig.bones.Length || rig.bones[bone] == null) return false;

        float3x4[] finals;
        if (preview)
        {
            if (_previewBoneMeta.Length != rig.bones.Length) return false;
            if (_previewAnchorFrame != Time.frameCount || _previewAnchorMatrices.Length < rig.bones.Length)
            {
                ComputeRigMatrices(rig, _previewBoneMeta, _previewForwardSign, ref _previewAnchorPos, ref _previewAnchorMatrices,
                    default, 0, 0, false, false);
                _previewAnchorFrame = Time.frameCount;
            }
            finals = _previewAnchorMatrices;
        }
        else
        {
            PrepareFrameMatrices(rig);
            finals = _scratchMatrices;
        }
        if (bone >= finals.Length) return false;

        Matrix4x4 pristine = rig.bones[bone].localToWorldMatrix;
        if (Mathf.Abs(pristine.determinant) < 1e-12f) return false; // e.g. hidden FPP legs (zero scale)
        var parent = socket.parent;
        Vector3 world = parent != null ? parent.TransformPoint(baseLocal) : baseLocal;
        Vector3 local = pristine.inverse.MultiplyPoint3x4(world);
        Vector3 moved = Affine.ToMatrix(in finals[bone]).MultiplyPoint3x4(local);
        worldShift = moved - world;
        return worldShift.sqrMagnitude > 1e-12f;
    }

    private static void WriteRigMatrices(NativeArray<Bone> arr, int limit, Transform[] bones, float3x4[] matrices, int start, int regionLen)
    {
        int count = Mathf.Min(bones.Length, regionLen);
        for (int i = 0; i < count; i++)
        {
            int idx = start + i;
            if (idx < 0 || idx >= limit) break;
            if (bones[i] == null) continue;
            Bone bone = default;
            bone.boneTransform = matrices[i];
            arr[idx] = bone;
        }
    }

    private static float GetAxis(Vector3 v, int axis) => axis == 0 ? v.x : (axis == 1 ? v.y : v.z);

    private static Vector3 MakeAnatomicalScale(BoneMeta meta, float width, float depth, float height)
    {
        float x = 1f, y = 1f, z = 1f;
        SetAxis(ref x, ref y, ref z, meta.WidthAxis, Mathf.Clamp(width, 0.35f, 2.5f));
        SetAxis(ref x, ref y, ref z, meta.DepthAxis, Mathf.Clamp(depth, 0.35f, 2.5f));
        SetAxis(ref x, ref y, ref z, meta.HeightAxis, Mathf.Clamp(height, 0.35f, 2.5f));
        return new Vector3(x, y, z);
    }

    private static Vector3 MakeLimbGirthScale(BoneMeta meta, float girth)
    {
        float g = Mathf.Clamp(girth, 0.35f, 2.5f);
        float x = meta.LengthAxis == 0 ? 1f : g;
        float y = meta.LengthAxis == 1 ? 1f : g;
        float z = meta.LengthAxis == 2 ? 1f : g;
        return new Vector3(x, y, z);
    }

    private static void SetAxis(ref float x, ref float y, ref float z, int axis, float val)
    {
        if (axis == 0) x = val;
        else if (axis == 1) y = val;
        else z = val;
    }
}
