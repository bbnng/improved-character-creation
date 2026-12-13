using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.Utility.Maths;
using HarmonyLib;
using RacemenuAvalon.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public sealed class MuscleRegionDef
{
    public string Id;
    public string DisplayName;
    public string Category;
    public string MirrorId;
}

/// <summary>
/// Precision parametric 3D body-mesh vertex morphing engine for Kandra meshes (v1.16.0).
/// Deforms BOTH high-level proportion regions (Boulder Deltoids, Front Upper Torso, Front Chest/Bust, Rear Glutes)
/// AND 47 granular anatomical muscle regions across the entire realistic human body (Body + fitted clothing/loincloth).
/// v1.16.0: every region is evaluated in a mirror-symmetric canonical BIND-POSE space (built from the meshes' own
/// bind poses, not the idle-animation frame), placed from proportional rig landmarks + measured skin surfaces, and
/// faded to exactly zero on the Head/Body neck seam so the seam can never tear.
/// </summary>
public sealed unsafe class BodyMorphEngine
{
    public static readonly MuscleRegionDef[] MuscleCatalog =
    {
        // 1. Neck & Traps
        new MuscleRegionDef { Id = "neck_muscles", DisplayName = "Neck Muscles (SCM)", Category = "Neck & Traps" },
        new MuscleRegionDef { Id = "trap_l", DisplayName = "Trapezius (Left)", Category = "Neck & Traps", MirrorId = "trap_r" },
        new MuscleRegionDef { Id = "trap_r", DisplayName = "Trapezius (Right)", Category = "Neck & Traps", MirrorId = "trap_l" },
        new MuscleRegionDef { Id = "clavicle", DisplayName = "Collarbone / Upper Chest", Category = "Neck & Traps" },

        // 2. Shoulders (3 isolated deltoid heads L/R)
        new MuscleRegionDef { Id = "delt_front_l", DisplayName = "Front Deltoid (Left)", Category = "Shoulders", MirrorId = "delt_front_r" },
        new MuscleRegionDef { Id = "delt_front_r", DisplayName = "Front Deltoid (Right)", Category = "Shoulders", MirrorId = "delt_front_l" },
        new MuscleRegionDef { Id = "delt_side_l", DisplayName = "Side Deltoid (Left)", Category = "Shoulders", MirrorId = "delt_side_r" },
        new MuscleRegionDef { Id = "delt_side_r", DisplayName = "Side Deltoid (Right)", Category = "Shoulders", MirrorId = "delt_side_l" },
        new MuscleRegionDef { Id = "delt_rear_l", DisplayName = "Rear Deltoid (Left)", Category = "Shoulders", MirrorId = "delt_rear_r" },
        new MuscleRegionDef { Id = "delt_rear_r", DisplayName = "Rear Deltoid (Right)", Category = "Shoulders", MirrorId = "delt_rear_l" },

        // 3. Chest & Back
        new MuscleRegionDef { Id = "pec_upper_l", DisplayName = "Upper Pectoral (Left)", Category = "Chest & Back", MirrorId = "pec_upper_r" },
        new MuscleRegionDef { Id = "pec_upper_r", DisplayName = "Upper Pectoral (Right)", Category = "Chest & Back", MirrorId = "pec_upper_l" },
        new MuscleRegionDef { Id = "pec_lower_l", DisplayName = "Lower Chest / Bust (Left)", Category = "Chest & Back", MirrorId = "pec_lower_r" },
        new MuscleRegionDef { Id = "pec_lower_r", DisplayName = "Lower Chest / Bust (Right)", Category = "Chest & Back", MirrorId = "pec_lower_l" },
        new MuscleRegionDef { Id = "ribcage", DisplayName = "Ribcage / Sternum", Category = "Chest & Back" },
        new MuscleRegionDef { Id = "lats_l", DisplayName = "Lats / Upper Back (Left)", Category = "Chest & Back", MirrorId = "lats_r" },
        new MuscleRegionDef { Id = "lats_r", DisplayName = "Lats / Upper Back (Right)", Category = "Chest & Back", MirrorId = "lats_l" },
        new MuscleRegionDef { Id = "mid_back", DisplayName = "Mid Back / Rhomboids", Category = "Chest & Back" },
        new MuscleRegionDef { Id = "lower_back", DisplayName = "Lower Back / Erectors", Category = "Chest & Back" },

        // 4. Core & Waist
        new MuscleRegionDef { Id = "abs_upper", DisplayName = "Upper Abs", Category = "Core & Waist" },
        new MuscleRegionDef { Id = "abs_lower", DisplayName = "Lower Abs / Belly", Category = "Core & Waist" },
        new MuscleRegionDef { Id = "oblique_l", DisplayName = "Obliques / Side Waist (Left)", Category = "Core & Waist", MirrorId = "oblique_r" },
        new MuscleRegionDef { Id = "oblique_r", DisplayName = "Obliques / Side Waist (Right)", Category = "Core & Waist", MirrorId = "oblique_l" },

        // 5. Arms
        new MuscleRegionDef { Id = "bicep_l", DisplayName = "Bicep (Left)", Category = "Arms", MirrorId = "bicep_r" },
        new MuscleRegionDef { Id = "bicep_r", DisplayName = "Bicep (Right)", Category = "Arms", MirrorId = "bicep_l" },
        new MuscleRegionDef { Id = "tricep_l", DisplayName = "Tricep (Left)", Category = "Arms", MirrorId = "tricep_r" },
        new MuscleRegionDef { Id = "tricep_r", DisplayName = "Tricep (Right)", Category = "Arms", MirrorId = "tricep_l" },
        new MuscleRegionDef { Id = "forearm_outer_l", DisplayName = "Forearm Outer (Left)", Category = "Arms", MirrorId = "forearm_outer_r" },
        new MuscleRegionDef { Id = "forearm_outer_r", DisplayName = "Forearm Outer (Right)", Category = "Arms", MirrorId = "forearm_outer_l" },
        new MuscleRegionDef { Id = "forearm_inner_l", DisplayName = "Forearm Inner (Left)", Category = "Arms", MirrorId = "forearm_inner_r" },
        new MuscleRegionDef { Id = "forearm_inner_r", DisplayName = "Forearm Inner (Right)", Category = "Arms", MirrorId = "forearm_inner_l" },

        // 6. Hips & Glutes
        new MuscleRegionDef { Id = "hip_side_l", DisplayName = "Outer Hip / Glute Med (Left)", Category = "Hips & Glutes", MirrorId = "hip_side_r" },
        new MuscleRegionDef { Id = "hip_side_r", DisplayName = "Outer Hip / Glute Med (Right)", Category = "Hips & Glutes", MirrorId = "hip_side_l" },
        new MuscleRegionDef { Id = "glute_upper_l", DisplayName = "Upper Glute (Left)", Category = "Hips & Glutes", MirrorId = "glute_upper_r" },
        new MuscleRegionDef { Id = "glute_upper_r", DisplayName = "Upper Glute (Right)", Category = "Hips & Glutes", MirrorId = "glute_upper_l" },
        new MuscleRegionDef { Id = "glute_lower_l", DisplayName = "Lower Glute (Left)", Category = "Hips & Glutes", MirrorId = "glute_lower_r" },
        new MuscleRegionDef { Id = "glute_lower_r", DisplayName = "Lower Glute (Right)", Category = "Hips & Glutes", MirrorId = "glute_lower_l" },

        // 7. Legs
        new MuscleRegionDef { Id = "quad_l", DisplayName = "Quad / Front Thigh (Left)", Category = "Legs", MirrorId = "quad_r" },
        new MuscleRegionDef { Id = "quad_r", DisplayName = "Quad / Front Thigh (Right)", Category = "Legs", MirrorId = "quad_l" },
        new MuscleRegionDef { Id = "hamstring_l", DisplayName = "Hamstring / Back Thigh (Left)", Category = "Legs", MirrorId = "hamstring_r" },
        new MuscleRegionDef { Id = "hamstring_r", DisplayName = "Hamstring / Back Thigh (Right)", Category = "Legs", MirrorId = "hamstring_l" },
        new MuscleRegionDef { Id = "thigh_outer_l", DisplayName = "Outer Thigh / Sweep (Left)", Category = "Legs", MirrorId = "thigh_outer_r" },
        new MuscleRegionDef { Id = "thigh_outer_r", DisplayName = "Outer Thigh / Sweep (Right)", Category = "Legs", MirrorId = "thigh_outer_l" },
        new MuscleRegionDef { Id = "thigh_inner_l", DisplayName = "Inner Thigh / Adductor (Left)", Category = "Legs", MirrorId = "thigh_inner_r" },
        new MuscleRegionDef { Id = "thigh_inner_r", DisplayName = "Inner Thigh / Adductor (Right)", Category = "Legs", MirrorId = "thigh_inner_l" },
        new MuscleRegionDef { Id = "calf_l", DisplayName = "Calf / Gastrocnemius (Left)", Category = "Legs", MirrorId = "calf_r" },
        new MuscleRegionDef { Id = "calf_r", DisplayName = "Calf / Gastrocnemius (Right)", Category = "Legs", MirrorId = "calf_l" },
        new MuscleRegionDef { Id = "shin_l", DisplayName = "Shin / Tibialis (Left)", Category = "Legs", MirrorId = "shin_r" },
        new MuscleRegionDef { Id = "shin_r", DisplayName = "Shin / Tibialis (Right)", Category = "Legs", MirrorId = "shin_l" },
    };

    private enum RegionMaskKind
    {
        None,
        TorsoOnly,  // excludes arm-weighted skin
        TorsoCore,  // excludes arm- AND leg-weighted skin (lower abs / obliques never spill onto the thighs)
        ArmL,
        ArmR,
        LegL,
        LegR
    }

    private struct ActiveMuscleSpec
    {
        public Vector3 Center;
        public Vector3 AxisX;
        public Vector3 AxisY;
        public Vector3 AxisZ;
        public float Rx, Ry, Rz;
        public Vector3 MainDir;
        public Vector3 WidthDir;
        public Vector3 DepthDir;
        public Vector3 LiftDir;
        public float SizeG;
        public float WidthG;
        public float DepthG;
        public float Lift;
        public float Amp;
        public RegionMaskKind MaskKind;
        public int GuardMode; // 0=none, 1=in front of GuardPt (along +Z), 2=behind GuardPt
        public Vector3 GuardPt;
        public float GuardMin;
        public float GuardMax;
        public Vector3 NormalBiasDir; // if sqrMagnitude > 0, smoothstep on Dot(wn, NormalBiasDir)
    }

    private sealed class MorphableMesh
    {
        public KandraRenderer Renderer;
        public KandraMesh Mesh;
        public int VertCount;
        public Vector3[] BasePositions;
        public Vector3[] BaseNormals;
        public Vector3[] BaseTangents;
        public Vector3[] MorphDeltas;
        // Part of MorphDeltas that only pre-compensates GPU bone scaling (taper corrections). It is real geometry but
        // must be IGNORED for normals: measured in bind space (before the bone scale) it looks like a groove and
        // drew a dark fold, while the final skinned surface is a smooth taper of the authored shape.
        public Vector3[] NormalNeutral;
        public bool HasNormalNeutral;
        public Vector3[] FinalPositions;
        public Vector3[] FinalNormals;
        public ushort[] Indices;
        public PackedBonesWeights[] BoneWeights;
        public float3x4[] BindPoses;
        public ushort[] UsedBones;      // slot -> rig bone index
        public int BoneCount;
        public float[] SlotWeight;      // total skin weight per slot (picks the most reliable shared bone)

        // Canonical symmetric bind-pose space: X = character right, Y = up, Z = anatomical front, metres,
        // origin on the mid-sagittal plane. Built from the mesh's own bind poses, so it is IDENTICAL for left and
        // right regardless of the idle animation frame the hero happens to be in.
        public Vector3[] CanonPositions;
        public Vector3[] CanonNormals;
        public Matrix4x4 MeshToRef;     // mesh space -> reference (body) mesh space
        public Matrix4x4 CanonToMesh;   // canonical vector -> mesh-local vector (MultiplyVector)

        public float[] SeamProtect;     // 0 on the Head/Body neck seam -> 1 a few cm away (never tears the seam)
        public int[] WeldId;            // position-welded vertex id (UV / hard-edge splits share normals)
        public Vector3[] BaseWeldAccum; // area-weighted base face normal per weld id
        public int WeldCount;

        public float[] ArmBoneWeight;
        public float[] ArmWeightL;
        public float[] ArmWeightR;
        public float[] LegWeightL;
        public float[] LegWeightR;
        public float[] WaistWeightLo;   // skin weight on the lower waist bone (Spine)
        public float[] WaistWeightMid;  // skin weight on the mid waist bone (Spine1)
        public float[] UpperArmWeightL; // skin weight on the left upper-arm bone (LeftArm) only
        public float[] UpperArmWeightR;
        public float[] ForearmWeightL;  // skin weight on the left forearm bone (LeftForeArm) only
        public float[] ForearmWeightR;
        public float[] ThighWeightL;    // skin weight on the left thigh bone (LeftUpLeg) only
        public float[] ThighWeightR;
        public float[] CalfWeightL;     // skin weight on the left calf / shin bone (LeftLeg) only
        public float[] CalfWeightR;
        public bool[] VertDirty;
        public bool HasUploadedNonZero;
        public bool BodyHasMorph;       // body sliders produced a non-zero MorphDeltas on the last ApplyAll

        // Face-slider deltas on the body mesh's own skull (in TG the back / top of the head is BODY geometry; the head mesh
        // is only the face + front of the skull). Mesh-local, owned and kept current by FaceMorphEngine; null = none.
        public Vector3[] HeadDeltas;
    }

    private readonly List<MorphableMesh> _meshes = new List<MorphableMesh>();
    private readonly Dictionary<string, MorphableMesh> _byName = new Dictionary<string, MorphableMesh>(StringComparer.Ordinal);
    // Persists across gender swaps / character switches so outgoing GPU vertex buffers are ALWAYS cleanly restorable!
    // Keyed by KandraMesh instance id so Hero and Inventory/CC Preview clones (same Mesh.Name) never overwrite each other.
    private readonly Dictionary<int, MorphableMesh> _sessionTouched = new Dictionary<int, MorphableMesh>();
    private GameObject _boundRoot;
    private KandraRig _boundRig;
    private int _boundSignature;
    private MorphableMesh _refMesh;
    private Matrix4x4 _refToCanon = Matrix4x4.identity;
    private Dictionary<int, int> _refSlots;
    private float _canonScale = 1f;

    // Canonical frame constants (all evaluation happens in canonical bind space)
    private Vector3 _rigRight = Vector3.right;
    private Vector3 _rigUp = Vector3.up;
    private Vector3 _rigForward = Vector3.forward;

    // Anatomical bone anchors in canonical, mirror-symmetrized bind space
    private bool _hasArmL, _hasArmR;
    private Vector3 _armPosL, _elbowPosL, _handPosL, _armPosR, _elbowPosR, _handPosR;
    private bool _hasElbowL, _hasElbowR;
    private bool _hasHandL, _hasHandR;
    private bool _hasClavL, _hasClavR;
    private Vector3 _clavPosL, _clavPosR;

    private bool _hasSpine, _hasSpine1, _hasSpine2;
    private Vector3 _spinePos, _spine1Pos, _spine2Pos;
    private bool _hasNeck, _hasHead;
    private Vector3 _neckPos, _headPos;
    private bool _hasBreastL, _hasBreastR;
    private Vector3 _breastPosL, _breastPosR;

    private bool _hasHips;
    private Vector3 _hipsPos, _upLegPosL, _upLegPosR, _kneePosL, _kneePosR, _footPosL, _footPosR;
    private bool _hasUpLegs, _hasKnees, _hasFeet;

    // Seam (Head <-> Body neck ring) points in canonical space
    private Vector3[] _seamPoints = Array.Empty<Vector3>();
    private const float SeamInner = 0.008f;  // fully pinned within 8 mm of the seam
    private const float SeamOuter = 0.060f;  // full displacement 6 cm away from the seam

    // Torso surface probe grid over the reference (body) mesh
    private readonly Dictionary<long, List<int>> _probeGrid = new Dictionary<long, List<int>>();
    private readonly Dictionary<long, float> _probeCache = new Dictionary<long, float>();
    private const float ProbeCell = 0.04f;

    private readonly List<ActiveMuscleSpec> _activeMusclesScratch = new List<ActiveMuscleSpec>(16);

    public void ResetSessionState()
    {
        // Restore GPU buffers for EVERY mesh touched in this session (both Male & Female!) back to pristine base vertices!
        foreach (var mm in _sessionTouched.Values)
        {
            if (mm.Mesh != null && mm.BasePositions != null)
            {
                KandraGpu.Upload(mm.Mesh, mm.BasePositions, mm.BaseNormals, mm.BaseTangents, mm.VertCount, true, "BodyMorph");
                mm.HasUploadedNonZero = false;
            }
        }
        foreach (var mm in _meshes)
        {
            if (mm.HasUploadedNonZero && mm.Mesh != null)
            {
                KandraGpu.Upload(mm.Mesh, mm.BasePositions, mm.BaseNormals, mm.BaseTangents, mm.VertCount, true, "BodyMorph");
                mm.HasUploadedNonZero = false;
            }
        }
        _sessionTouched.Clear();
        _meshes.Clear();
        _byName.Clear();
        _boundRoot = null;
        _boundRig = null;
        _boundSignature = 0;
        _refMesh = null;
    }

    /// <summary>
    /// Clears every body morph after a Reset click. Meshes from the other gender are restored to vanilla; the
    /// current body is re-uploaded through ApplyAll so any companion neck/body SCULPT deltas are preserved.
    /// </summary>
    public void ForceRestoreBase(TargetContext ctx)
    {
        foreach (var mm in _sessionTouched.Values)
        {
            if (mm.Mesh == null || mm.BasePositions == null || _meshes.Contains(mm)) continue;
            Array.Clear(mm.MorphDeltas, 0, mm.VertCount);
            KandraGpu.Upload(mm.Mesh, mm.BasePositions, mm.BaseNormals, mm.BaseTangents, mm.VertCount, true, "BodyMorph");
            mm.HasUploadedNonZero = false;
        }
        _sessionTouched.Clear();

        if (ctx != null && ctx.IsValid && EnsureBound(ctx))
        {
            foreach (var mm in _meshes)
            {
                Array.Clear(mm.MorphDeltas, 0, mm.VertCount);
                mm.HasUploadedNonZero = true; // force one re-upload (base + any sculpt) below
            }
            ApplyAll(ctx, Plugin.ActiveState ?? new RaceMenuState());
        }
    }

    public Vector3 GetMorphDelta(string meshName, int vertIdx)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var mm))
            return Vector3.zero;
        if (mm.MorphDeltas == null || vertIdx < 0 || vertIdx >= mm.VertCount)
            return Vector3.zero;
        Vector3 d = mm.MorphDeltas[vertIdx];
        if (mm.HeadDeltas != null && mm.HeadDeltas.Length == mm.VertCount) d += mm.HeadDeltas[vertIdx];
        return d;
    }

    /// <summary>
    /// The body skin mesh that carries the back / top of the skull, in its own bind space, so FaceMorphEngine can evaluate
    /// the face sliders' skull fields on it (otherwise Cranium / Forehead / Temple split the head along the face/body seam).
    /// </summary>
    public bool TryGetSkullHost(TargetContext ctx, out string meshName, out Vector3[] basePositions, out Vector3[] baseNormals,
        out float3x4[] bindPoses, out ushort[] usedBones, out int boneCount)
    {
        meshName = null; basePositions = null; baseNormals = null; bindPoses = null; usedBones = null; boneCount = 0;
        if (ctx == null || !ctx.IsValid || !EnsureBound(ctx)) return false;
        var mm = _refMesh;
        if (mm == null || mm.Mesh == null || mm.BasePositions == null || mm.BindPoses == null || mm.UsedBones == null) return false;
        meshName = mm.Mesh.Name;
        basePositions = mm.BasePositions;
        baseNormals = mm.BaseNormals;
        bindPoses = mm.BindPoses;
        usedBones = mm.UsedBones;
        boneCount = Mathf.Min(mm.BoneCount, Mathf.Min(mm.BindPoses.Length, mm.UsedBones.Length));
        return true;
    }

    /// <summary>
    /// Sets the face-slider skull deltas (mesh-local, one per vertex, null = none) of a body mesh and re-uploads it composed
    /// with the current body-slider morph and any body sculpt. The array is kept by reference: the caller updates it in place
    /// and calls this again whenever it changed.
    /// </summary>
    public void SetHeadDeltas(string meshName, Vector3[] deltas)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var mm) || mm.Mesh == null) return;
        if (deltas != null && deltas.Length != mm.VertCount) deltas = null;
        if (deltas == null && mm.HeadDeltas == null) return;
        mm.HeadDeltas = deltas;
        ComposeAndUpload(mm, mm.BodyHasMorph);
    }

    /// <summary>Final = base + body-slider morph + face skull deltas + body sculpt; normals rebuilt around moved vertices.</summary>
    private void ComposeAndUpload(MorphableMesh mm, bool bodyHasMorph)
    {
        int vc = mm.VertCount;
        Vector3[] sculptDeltas = Plugin.Sculpt?.GetBodySculptDeltas(mm.Mesh.Name);
        bool hasSculpt = sculptDeltas != null && sculptDeltas.Length == vc;
        Vector3[] head = mm.HeadDeltas;
        bool hasHead = head != null && head.Length == vc;

        bool sculptNonZero = false, headNonZero = false;
        for (int i = 0; i < vc; i++)
        {
            Vector3 d = mm.MorphDeltas[i];
            bool dirty = d.x != 0f || d.y != 0f || d.z != 0f;
            if (hasHead)
            {
                Vector3 hd = head[i];
                if (hd.sqrMagnitude > 1e-14f)
                {
                    d += hd;
                    dirty = true;
                    headNonZero = true;
                }
            }
            if (hasSculpt)
            {
                Vector3 sd = sculptDeltas[i];
                if (sd.sqrMagnitude > 1e-10f)
                {
                    d += sd;
                    dirty = true;
                    sculptNonZero = true;
                }
            }
            mm.VertDirty[i] = dirty;
            mm.FinalPositions[i] = mm.BasePositions[i] + d;
        }

        Array.Copy(mm.BaseNormals, mm.FinalNormals, vc);
        bool any = bodyHasMorph || headNonZero || sculptNonZero;
        if (any)
            RecalculateDirtyNormals(mm);

        KandraGpu.Upload(mm.Mesh, mm.FinalPositions, mm.FinalNormals, mm.BaseTangents, vc, !any, "BodyMorph");
        mm.BodyHasMorph = bodyHasMorph;
        mm.HasUploadedNonZero = bodyHasMorph || headNonZero;
        if (mm.HasUploadedNonZero && mm.Mesh != null)
            _sessionTouched[mm.Mesh.GetInstanceID()] = mm;
    }

    /// <summary>True when ANY body-morph slider, granular muscle, or bone-girth taper compensation will deform body/armor meshes.</summary>
    public static bool IsAnyMorphActive(RaceMenuState state)
    {
        if (state == null) return false;
        if (Mathf.Abs(Mathf.Clamp(state.DeltoidSize, 0.50f, 1.75f) - 1f) > 0.002f ||
            Mathf.Abs(Mathf.Clamp(state.UpperTorsoSize, 0.50f, 1.75f) - 1f) > 0.002f ||
            Mathf.Abs(Mathf.Clamp(state.ChestBustSize, 0.50f, 1.75f) - 1f) > 0.002f ||
            Mathf.Abs(Mathf.Clamp(state.GlutesSize, 0.50f, 1.75f) - 1f) > 0.002f)
            return true;
        if (state.MuscleMorphs != null && state.MuscleMorphs.Count > 0)
        {
            foreach (var kv in state.MuscleMorphs)
                if (kv.Value != null && !kv.Value.IsIdentity) return true;
        }
        var bones = Plugin.Bones;
        if (bones != null)
        {
            bones.GetWaistScales(state, out var wLo, out var wMid);
            if ((wLo - Vector3.one).sqrMagnitude > 4e-6f || (wMid - Vector3.one).sqrMagnitude > 4e-6f) return true;
            if (Mathf.Abs(bones.GetUpperArmGirth(state, true) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetUpperArmGirth(state, false) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetForearmGirth(state, true) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetForearmGirth(state, false) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetThighGirth(state, true) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetThighGirth(state, false) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetCalfGirth(state, true) - 1f) > 0.002f ||
                Mathf.Abs(bones.GetCalfGirth(state, false) - 1f) > 0.002f)
                return true;
        }
        return false;
    }

    public void ApplyAll(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;

        float deltG = Mathf.Clamp(state.DeltoidSize, 0.50f, 1.75f) - 1.0f;
        float torsoG = Mathf.Clamp(state.UpperTorsoSize, 0.50f, 1.75f) - 1.0f;
        float chestG = Mathf.Clamp(state.ChestBustSize, 0.50f, 1.75f) - 1.0f;
        float gluteG = Mathf.Clamp(state.GlutesSize, 0.50f, 1.75f) - 1.0f;
        Vector3 waistLo = Vector3.one, waistMid = Vector3.one;
        Plugin.Bones?.GetWaistScales(state, out waistLo, out waistMid);
        bool waistActive = (waistLo - Vector3.one).sqrMagnitude > 4e-6f || (waistMid - Vector3.one).sqrMagnitude > 4e-6f;
        float uArmGL = Plugin.Bones != null ? Plugin.Bones.GetUpperArmGirth(state, true) : 1f;
        float uArmGR = Plugin.Bones != null ? Plugin.Bones.GetUpperArmGirth(state, false) : 1f;
        bool uArmActive = Mathf.Abs(uArmGL - 1f) > 0.002f || Mathf.Abs(uArmGR - 1f) > 0.002f;
        float fArmGL = Plugin.Bones != null ? Plugin.Bones.GetForearmGirth(state, true) : 1f;
        float fArmGR = Plugin.Bones != null ? Plugin.Bones.GetForearmGirth(state, false) : 1f;
        bool fArmActive = Mathf.Abs(fArmGL - 1f) > 0.002f || Mathf.Abs(fArmGR - 1f) > 0.002f;
        float thGL = Plugin.Bones != null ? Plugin.Bones.GetThighGirth(state, true) : 1f;
        float thGR = Plugin.Bones != null ? Plugin.Bones.GetThighGirth(state, false) : 1f;
        float cfGL = Plugin.Bones != null ? Plugin.Bones.GetCalfGirth(state, true) : 1f;
        float cfGR = Plugin.Bones != null ? Plugin.Bones.GetCalfGirth(state, false) : 1f;
        bool legActive = Mathf.Abs(thGL - 1f) > 0.002f || Mathf.Abs(thGR - 1f) > 0.002f ||
                         Mathf.Abs(cfGL - 1f) > 0.002f || Mathf.Abs(cfGR - 1f) > 0.002f;
        _fillActive = false;

        bool hasCustomMuscles = false;
        if (state.MuscleMorphs != null && state.MuscleMorphs.Count > 0)
        {
            foreach (var kv in state.MuscleMorphs)
            {
                if (kv.Value != null && !kv.Value.IsIdentity) { hasCustomMuscles = true; break; }
            }
        }

        bool anyActive = Mathf.Abs(deltG) > 0.002f || Mathf.Abs(torsoG) > 0.002f || Mathf.Abs(chestG) > 0.002f || Mathf.Abs(gluteG) > 0.002f || hasCustomMuscles || waistActive || uArmActive || fArmActive || legActive;

        if (!anyActive && _meshes.Count == 0)
            return;

        if (!EnsureBound(ctx))
            return;
        if (waistActive) BuildWaistFill(waistLo, waistMid);

        bool isFemale = ctx.CurrentGender == Gender.Female;

        _activeMusclesScratch.Clear();
        if (hasCustomMuscles)
            BuildActiveMuscleSpecs(state.MuscleMorphs, isFemale, _activeMusclesScratch);
        int activeMuscleCount = _activeMusclesScratch.Count;

        for (int mIdx = 0; mIdx < _meshes.Count; mIdx++)
        {
            var mm = _meshes[mIdx];
            if (mm.Mesh == null || mm.VertCount <= 0) continue;

            if (!anyActive && !mm.HasUploadedNonZero)
                continue;

            int vc = mm.VertCount;
            Array.Clear(mm.MorphDeltas, 0, vc);
            if (mm.HasNormalNeutral) Array.Clear(mm.NormalNeutral, 0, vc);
            mm.HasNormalNeutral = false;
            Array.Clear(mm.VertDirty, 0, vc);

            bool meshHasMorph = false;
            if (anyActive)
            {
                for (int i = 0; i < vc; i++)
                {
                    float protect = mm.SeamProtect[i];
                    if (protect <= 0.0005f) continue;

                    Vector3 wp = mm.CanonPositions[i];
                    Vector3 wn = mm.CanonNormals[i];
                    float armW = mm.ArmBoneWeight[i];
                    Vector3 disp = Vector3.zero;

                    // 1. PURE BOULDER DELTOIDS (strictly outer shoulder cap)
                    if (Mathf.Abs(deltG) > 0.002f)
                    {
                        if (_hasArmL) disp += EvalDeltoid(wp, wn, _armPosL, _elbowPosL, -1f, deltG);
                        if (_hasArmR) disp += EvalDeltoid(wp, wn, _armPosR, _elbowPosR, 1f, deltG);
                    }

                    // 2. FRONT & LATERAL UPPER TORSO / RIBCAGE (strictly front-of-spine)
                    if (Mathf.Abs(torsoG) > 0.002f && _hasSpine2)
                        disp += EvalUpperTorso(wp, wn, armW, torsoG);

                    // 3. FRONT CHEST / PECS / BUST (strictly front-facing)
                    if (Mathf.Abs(chestG) > 0.002f && _hasSpine2)
                        disp += EvalChestBust(wp, wn, armW, chestG, isFemale);

                    // 4. REAR GLUTES (strictly rear-facing behind hips)
                    if (Mathf.Abs(gluteG) > 0.002f && _hasHips)
                        disp += EvalGlutes(wp, wn, gluteG);

                    // 4b. WAIST -> PELVIS TAPER (Waist / Mid Spine bone scale blended down into the top of the hips)
                    Vector3 neutral = Vector3.zero;
                    if (waistActive && _waistBandValid)
                    {
                        disp += EvalWaistTaper(mm, i, wp, wn, waistLo, waistMid, out Vector3 waistCore);
                        neutral += waistCore;
                    }

                    // 4c. ARM GIRTH PROFILE (upper arm + forearm solved together, elbow-aware)
                    if (uArmActive || fArmActive)
                    {
                        Vector3 armD = EvalArmProfile(mm, i, wp, uArmGL, uArmGR, fArmGL, fArmGR);
                        disp += armD;
                        neutral += armD;
                    }

                    // 4d. LEG GIRTH PROFILE (thigh + calf solved together, knee- and ankle-aware)
                    if (legActive)
                    {
                        Vector3 legD = EvalLegProfile(mm, i, wp, thGL, thGR, cfGL, cfGR);
                        disp += legD;
                        neutral += legD;
                    }

                    // 5. GRANULAR ANATOMICAL MUSCLE REGIONS (47 isolated muscle groups)
                    if (activeMuscleCount > 0)
                    {
                        float aL = mm.ArmWeightL[i];
                        float aR = mm.ArmWeightR[i];
                        float lL = mm.LegWeightL[i];
                        float lR = mm.LegWeightR[i];
                        for (int k = 0; k < activeMuscleCount; k++)
                            disp += EvalMuscleSpec(_activeMusclesScratch[k], wp, wn, armW, aL, aR, lL, lR);
                    }

                    if (disp.sqrMagnitude > 1e-12f)
                    {
                        // Canonical metres -> mesh-local bind space (skinning then carries it through any pose)
                        mm.MorphDeltas[i] = mm.CanonToMesh.MultiplyVector(disp * protect);
                        mm.VertDirty[i] = true;
                        meshHasMorph = true;
                        if (neutral.sqrMagnitude > 1e-12f)
                        {
                            mm.NormalNeutral[i] = mm.CanonToMesh.MultiplyVector(neutral * protect);
                            mm.HasNormalNeutral = true;
                        }
                    }
                }
            }

            // Compose with the face sliders' skull deltas and any SculptEngine body/neck deltas so everything coexists cleanly
            ComposeAndUpload(mm, meshHasMorph);
        }
    }

    // =====================================================================
    // Limb frames (work for T-pose, A-pose or hanging bind poses alike)
    // =====================================================================

    /// <summary>
    /// Orthonormal frame for a limb segment: <paramref name="along"/> (proximal -> distal), <paramref name="front"/>
    /// (anatomical anterior) and <paramref name="lateral"/> (the surface that faces OUTWARD when the limb hangs and
    /// UP when it is abducted into a T-pose). Mirror-exact for left/right.
    /// </summary>
    private static void LimbFrame(Vector3 along, Vector3 outSide, out Vector3 lateral, out Vector3 front)
    {
        front = Vector3.forward - along * Vector3.Dot(Vector3.forward, along);
        if (front.sqrMagnitude < 1e-6f) front = Vector3.up - along * Vector3.Dot(Vector3.up, along);
        front.Normalize();
        lateral = Vector3.Cross(front, along);
        if (lateral.sqrMagnitude < 1e-8f) lateral = outSide;
        lateral.Normalize();
        if (Vector3.Dot(lateral, outSide + Vector3.up) < 0f) lateral = -lateral;
    }

    private Vector3 EvalDeltoid(Vector3 wp, Vector3 wn, Vector3 armPos, Vector3 elbowPos, float side, float g)
    {
        // True 3D "boulder shoulder" cannonball dome around the shoulder joint, expressed in the upper-arm frame so it
        // behaves identically whether the bind pose is a T-pose, an A-pose or arms-down.
        Vector3 outSide = new Vector3(side, 0f, 0f);
        Vector3 armVec = elbowPos - armPos;
        float armLen = Mathf.Max(0.18f, armVec.magnitude);
        Vector3 armDir = armVec / armLen;
        LimbFrame(armDir, outSide, out Vector3 lateral, out Vector3 front);

        // Along-arm span: from above the acromion down to the deltoid insertion (stops above the triceps belly)
        float alongArm = Vector3.Dot(wp - armPos, armDir);
        if (alongArm < -0.095f || alongArm > armLen * 0.50f) return Vector3.zero;

        // Medial span (toward the neck): stops at the acromioclavicular line (zero trapezius / neck slope inflation)
        float inward = Vector3.Dot(wp - armPos, -outSide);
        if (inward > 0.056f) return Vector3.zero;

        Vector3 domeCenter = armPos + armDir * (armLen * 0.13f) + lateral * 0.008f;
        Vector3 rel = wp - domeCenter;

        float lx = Vector3.Dot(rel, lateral) / 0.108f;
        float ly = Vector3.Dot(rel, armDir) / (armLen * 0.39f);
        float lz = Vector3.Dot(rel, front) / 0.105f;

        float e = Mathf.Sqrt(lx * lx + ly * ly + lz * lz);
        if (e >= 1f) return Vector3.zero;

        float w = SmoothStep(1.0f, 0.16f, e);
        w *= SmoothStep(0.056f, 0.004f, inward);
        w *= SmoothStep(armLen * 0.50f, armLen * 0.28f, alongArm);

        Vector3 radial = rel.sqrMagnitude > 1e-6f ? rel.normalized : lateral;
        float topBoost = SmoothStep(-0.02f, 0.05f, Vector3.Dot(wp - armPos, _rigUp));
        Vector3 dir = (radial * 0.65f + wn * 0.35f + _rigUp * (0.18f * topBoost)).normalized;

        return dir * (w * g * 0.056f);
    }

    // ---- Thorax (rib cage) cross-section table, sampled from the real body surface ----
    // Spine2 sits around the costal margin on this rig (~0.26 m above the hip joints, i.e. navel / lower-rib height),
    // so anything anchored to it lands on the belly. The rib cage is instead located proportionally between the
    // hip-joint line and the shoulder-joint line (same landmarks as the granular muscle catalog).
    private const int ThxSlices = 24;
    private const float ThxULo = 0.28f, ThxUHi = 1.04f;   // torso fraction (0 = hip joints, 1 = shoulder joints)
    private readonly float[] _thxZc = new float[ThxSlices];
    private readonly float[] _thxHw = new float[ThxSlices];
    private readonly float[] _thxHd = new float[ThxSlices];
    private float _thxYHJ, _thxT;
    private bool _thxValid;

    private void BuildThoraxTable()
    {
        _thxValid = false;
        if (!_hasArmL || !_hasArmR) return;
        float yArm = (_armPosL.y + _armPosR.y) * 0.5f;
        float yHJ = _hasUpLegs ? (_upLegPosL.y + _upLegPosR.y) * 0.5f : (_hasHips ? _hipsPos.y - 0.06f : yArm - 0.50f);
        float T = yArm - yHJ;
        if (T < 0.30f || T > 0.80f) return;
        float hs = Mathf.Clamp(Mathf.Abs(_armPosR.x - _armPosL.x) * 0.5f, 0.12f, 0.26f);
        float spineZ = _hasSpine2 ? _spine2Pos.z : 0f;

        for (int s = 0; s < ThxSlices; s++)
        {
            float u = Mathf.Lerp(ThxULo, ThxUHi, s / (float)(ThxSlices - 1));
            float y = yHJ + u * T;
            float zf = ProbeSurfaceZ(0f, y, 0, spineZ + 0.10f);
            float zb = ProbeSurfaceZ(0f, y, 1, spineZ - 0.08f);
            if (zf - zb < 0.08f) { zf = spineZ + 0.10f; zb = spineZ - 0.08f; }
            float zc = (zf + zb) * 0.5f;
            float xR = Mathf.Abs(ProbeSurfaceX(y, zc, 1f, hs * 0.80f));
            float xL = Mathf.Abs(ProbeSurfaceX(y, zc, -1f, -hs * 0.80f));
            float hw = Mathf.Clamp((xR + xL) * 0.5f, 0.08f, 0.30f);
            _thxZc[s] = zc;
            _thxHd[s] = (zf - zb) * 0.5f;
            _thxHw[s] = hw;
        }
        _thxYHJ = yHJ;
        _thxT = T;
        _thxValid = true;
    }

    private Vector3 EvalUpperTorso(Vector3 wp, Vector3 wn, float armW, float g)
    {
        // Rib-cage "barrel" expansion: the chest grows outward all the way round (front, sides and - a bit less -
        // the back), bounded below by the costal arch so the belly and the lower abdomen never move.
        if (!_thxValid) return Vector3.zero;
        float torsoMask = 1f - Mathf.Clamp01(armW * 1.35f);
        if (torsoMask <= 0.001f) return Vector3.zero;

        float u = (wp.y - _thxYHJ) / _thxT;
        if (u <= 0.34f || u >= 1.02f) return Vector3.zero;

        float fs = (u - ThxULo) / (ThxUHi - ThxULo) * (ThxSlices - 1);
        int s0 = Mathf.Clamp(Mathf.FloorToInt(fs), 0, ThxSlices - 2);
        float t = Mathf.Clamp01(fs - s0);
        float zc = Mathf.Lerp(_thxZc[s0], _thxZc[s0 + 1], t);
        float hw = Mathf.Lerp(_thxHw[s0], _thxHw[s0 + 1], t);
        float hd = Mathf.Lerp(_thxHd[s0], _thxHd[s0 + 1], t);

        float ex = wp.x / hw;
        float ez = (wp.z - zc) / hd;
        float r = Mathf.Sqrt(ex * ex + ez * ez);
        if (r < 0.45f) return Vector3.zero;          // interior geometry (mouth bag etc. never lives here, but be safe)
        float ax = ex / r, az = ez / r;               // angular position round the cage: az = +1 front, -1 back

        // Costal arch: the cage ends highest at the sternum (xiphoid) and drops toward the sides and back
        float front = Mathf.Max(0f, az);
        float bottomU = 0.40f + 0.16f * front * front;
        float bottomMask = SmoothStep(bottomU - 0.02f, bottomU + 0.10f, u);
        if (bottomMask <= 0.0001f) return Vector3.zero;
        float topMask = SmoothStep(1.02f, 0.86f, u); // fade out under the collarbones (no trap / neck inflation)

        // Near the armpits the cage is narrow: keep upper expansion mostly frontal so it never pushes into the deltoids
        float sideTop = 1f - 0.65f * Mathf.Abs(ax) * SmoothStep(0.74f, 0.94f, u);
        float backScale = az < 0f ? Mathf.Lerp(1f, 0.60f, -az) : 1f;

        float w = torsoMask * bottomMask * topMask * sideTop * backScale;
        if (w <= 0.0001f) return Vector3.zero;

        // Outward = ellipse normal of the cross-section, blended with the surface normal's horizontal part
        Vector3 en = new Vector3(ex / hw, 0f, ez / hd);
        en = en.sqrMagnitude > 1e-8f ? en.normalized : _rigForward;
        Vector3 hn = new Vector3(wn.x, 0f, wn.z);
        Vector3 dir = hn.sqrMagnitude > 1e-6f ? (en * 0.55f + hn.normalized * 0.45f) : en;
        if (Vector3.Dot(dir, en) < 0.25f) dir = en;
        dir.Normalize();

        return dir * (w * g * 0.048f);
    }

    // ---- Waist -> pelvis taper ----
    // The Waist slider scales the Spine / Spine1 bones but not Hips, so the skin's hand-over from spine to pelvis
    // weights (right at the belt line) becomes a hard notch: everything above grows, everything below stays put.
    // This adds a bind-space correction so the effective waist influence ramps smoothly over ~16 cm instead.
    private float _waistY0;
    private bool _waistBandValid;

    private void BuildWaistBand()
    {
        _waistBandValid = false;
        var mm = _refMesh;
        if (mm == null || mm.WaistWeightLo == null || !_hasSpine) return;
        float yLo = (_hasUpLegs ? (_upLegPosL.y + _upLegPosR.y) * 0.5f : _hipsPos.y) - 0.06f;
        float yHi = _hasSpine1 ? _spine1Pos.y : _spinePos.y + 0.15f;
        if (yHi - yLo < 0.10f) return;
        const float bin = 0.01f;
        int nb = Mathf.Clamp(Mathf.CeilToInt((yHi - yLo) / bin), 2, 200);
        var sum = new float[nb];
        var cnt = new int[nb];
        for (int i = 0; i < mm.VertCount; i++)
        {
            if (mm.ArmBoneWeight[i] > 0.2f || mm.LegWeightL[i] + mm.LegWeightR[i] > 0.2f) continue;
            float y = mm.CanonPositions[i].y;
            int b = Mathf.FloorToInt((y - yLo) / bin);
            if (b < 0 || b >= nb) continue;
            sum[b] += mm.WaistWeightLo[i] + mm.WaistWeightMid[i];
            cnt[b]++;
        }
        // Lowest height where the torso ring is (on average) at least half waist-weighted = the hand-over line
        for (int b = 0; b < nb; b++)
        {
            if (cnt[b] < 4) continue;
            if (sum[b] / cnt[b] >= 0.5f)
            {
                _waistY0 = yLo + (b + 0.5f) * bin;
                _waistBandValid = true;
                break;
            }
        }
        if (_waistBandValid)
        {
            float yc = _waistY0 + 0.03f;
            float zf = ProbeSurfaceZ(0f, yc, 0, _spinePos.z + 0.10f);
            float zb = ProbeSurfaceZ(0f, yc, 1, _spinePos.z - 0.08f);
            _flankZ = (zf + zb) * 0.5f;
        }
        _fillActive = false;
        Plugin.Log.LogInfo($"[BodyMorph] Waist band: valid={_waistBandValid}, handover={(_waistBandValid ? (_waistY0 - yLo - 0.06f).ToString("F3") : "n/a")} m above hip joints.");
    }

    private static Vector3 ScaleAbout(Vector3 rel, Vector3 whd)
        => new Vector3((whd.x - 1f) * rel.x, (whd.y - 1f) * rel.y, (whd.z - 1f) * rel.z);

    /// <summary>Taper correction only (no flank fill). <paramref name="actual"/> = what the waist bones do to this vertex.</summary>
    private Vector3 WaistTaperCore(MorphableMesh mm, int i, Vector3 wp, Vector3 lo, Vector3 mid, out Vector3 actual, out float mask)
    {
        float y = wp.y;
        Vector3 relLo = wp - new Vector3(0f, _spinePos.y, _spinePos.z);
        Vector3 relMid = _hasSpine1 ? wp - new Vector3(0f, _spine1Pos.y, _spine1Pos.z) : relLo;
        actual = ScaleAbout(relLo, lo) * mm.WaistWeightLo[i] + ScaleAbout(relMid, mid) * mm.WaistWeightMid[i];
        mask = 0f;
        if (y > _waistY0 + 0.30f) return Vector3.zero;   // above the blend zone the bones already do the right thing
        float legMask = 1f - Mathf.Clamp01((mm.LegWeightL[i] + mm.LegWeightR[i]) * 1.5f);
        float armMask = 1f - Mathf.Clamp01(mm.ArmBoneWeight[i] * 1.5f);
        mask = legMask * armMask;
        if (mask <= 0.0001f) return Vector3.zero;

        // WIDER waist: a soft belly / waist band that peaks at navel height (~9-11 cm above the hand-over) and eases
        // out both ways - down to nothing at the belt line (the pelvis never grows) and up to nothing by the lower
        // chest (the rib cage belongs to Chest / Upper Torso), instead of the bones' diamond peaking on the ribs.
        float grow = SmoothStep(_waistY0 - 0.01f, _waistY0 + 0.09f, y) * SmoothStep(_waistY0 + 0.24f, _waistY0 + 0.11f, y);
        Vector3 growDelta = actual * (grow - 1f);

        // THINNER waist: carry the narrowing a little way down into the top of the pelvis (no ledge over the hips).
        float band = y > _waistY0 + 0.12f ? 0f : SmoothStep(_waistY0 + 0.12f, _waistY0 + 0.06f, y);
        float f = SmoothStep(_waistY0 - 0.11f, _waistY0 + 0.05f, y);
        Vector3 shrinkDelta = (ScaleAbout(relLo, lo) * f - actual) * band;

        Vector3 d = new Vector3(
            lo.x >= 1f ? growDelta.x : shrinkDelta.x,
            0f,                                          // never shift heights, only girth
            lo.z >= 1f ? growDelta.z : shrinkDelta.z);
        return d * mask;
    }

    private Vector3 EvalWaistTaper(MorphableMesh mm, int i, Vector3 wp, Vector3 wn, Vector3 lo, Vector3 mid, out Vector3 core)
    {
        Vector3 d = WaistTaperCore(mm, i, wp, lo, mid, out _, out float mask);
        core = d;
        if (!_fillActive || mask <= 0.0001f) return d;

        // Flank fill from the measured side silhouette (see BuildWaistFill)
        float fb = (wp.y - (_waistY0 + FillLo)) / FillBin;
        if (fb < 0f || fb > FillN - 1) return d;
        float side = wp.x >= 0f ? 1f : -1f;
        float nOut = wn.x * side;
        if (nOut <= 0.1f) return d;
        int b0 = Mathf.Min(Mathf.FloorToInt(fb), FillN - 2);
        float amt = Mathf.Lerp(_fillAmt[b0], _fillAmt[b0 + 1], fb - b0);
        if (amt <= 1e-5f) return d;
        float w = SmoothStep(0.10f, 0.60f, nOut) * SmoothStep(0.14f, 0.05f, Mathf.Abs(wp.z - _flankZ));
        w *= SmoothStep(_waistY0 + FillLo, _waistY0 + 0.03f, wp.y);   // zero at the belt line, so the hips never grow
        d.x += side * amt * w * _fillStrength * mask;
        return d;
    }

    // ---- Flank fill: measured, not guessed ----
    // A lean body curves inward at the sides just above the hip bone. Scaling the waist keeps that curve, so a wider
    // waist never becomes oval. We predict the side silhouette the sliders will produce, take its upper concave
    // envelope (a rubber band stretched over the hip and the belly) and push the side skin out to that envelope.
    private const float FillLo = -0.02f, FillBin = 0.01f;
    private const int FillN = 19;                      // belt line (y0-2 cm) .. y0+16 cm - the pelvis below is never touched
    private readonly float[] _fillAmt = new float[FillN];
    private float _fillStrength;
    private bool _fillActive;
    private float _flankZ;                             // torso mid-depth at the waist (side silhouette line)

    private void BuildWaistFill(Vector3 lo, Vector3 mid)
    {
        _fillActive = false;
        var mm = _refMesh;
        float gw = Mathf.Max(lo.x, mid.x) - 1f;
        if (gw <= 0.002f || !_waistBandValid || mm == null || mm.WaistWeightLo == null) return;

        var S = new float[FillN];
        for (int b = 0; b < FillN; b++) S[b] = -1f;
        float yBase = _waistY0 + FillLo;
        for (int i = 0; i < mm.VertCount; i++)
        {
            if (mm.ArmBoneWeight[i] > 0.2f) continue;
            Vector3 wp = mm.CanonPositions[i];
            int b = Mathf.RoundToInt((wp.y - yBase) / FillBin);
            if (b < 0 || b >= FillN) continue;
            Vector3 n = mm.CanonNormals[i];
            if (Mathf.Abs(n.x) < 0.5f || Mathf.Abs(wp.z - _flankZ) > 0.07f) continue;
            Vector3 core = WaistTaperCore(mm, i, wp, lo, mid, out Vector3 actual, out _);
            float px = Mathf.Abs(wp.x + actual.x + core.x);
            if (px > S[b]) S[b] = px;
        }

        int valid = 0;
        for (int b = 0; b < FillN; b++) if (S[b] > 0f) valid++;
        if (valid < FillN * 0.6f) return;
        // Fill gaps by linear interpolation (edges extend)
        for (int b = 0; b < FillN; b++)
        {
            if (S[b] > 0f) continue;
            int a = b - 1; while (a >= 0 && S[a] <= 0f) a--;
            int c = b + 1; while (c < FillN && S[c] <= 0f) c++;
            if (a < 0 && c >= FillN) return;
            S[b] = a < 0 ? S[c] : (c >= FillN ? S[a] : Mathf.Lerp(S[a], S[c], (b - a) / (float)(c - a)));
        }

        // Upper concave envelope over the slice profile
        for (int b = 0; b < FillN; b++)
        {
            float env = S[b];
            for (int a = 0; a < b; a++)
            for (int c = b + 1; c < FillN; c++)
            {
                float v = Mathf.Lerp(S[a], S[c], (b - a) / (float)(c - a));
                if (v > env) env = v;
            }
            _fillAmt[b] = Mathf.Min(env - S[b], 0.06f);
        }
        _fillStrength = SmoothStep(0f, 0.45f, gw) * 0.9f;
        _fillActive = true;
    }

    // ---- Arm girth profile (upper arm + forearm, elbow-aware) ----
    // Upper Arms / Forearms scale each bone's girth uniformly, so the shoulder cap inflated and the skin snapped back to
    // normal at the elbow and wrist (hard creases). This bind-space correction reshapes the girth along the whole arm:
    //   upper arm: ~30% on the shoulder cap, full over the biceps / triceps, long eased taper toward the elbow;
    //   forearm:   eases in from the elbow, full over the upper third, long eased taper into the wrist;
    //   elbow:     small when only one segment grew, but ~75% of the smaller growth when BOTH did (a big arm is thick
    //              across the elbow - the forearm muscles start above it).
    // Both segments are solved together as one exact pre-skinning inverse: final = (r + d) * (1 + wU kU + wF kF).
    private Vector3 EvalArmProfile(MorphableMesh mm, int i, Vector3 wp, float gUL, float gUR, float gFL, float gFR)
    {
        bool left = wp.x < 0f;
        if (left ? !(_hasArmL && _hasElbowL) : !(_hasArmR && _hasElbowR)) return Vector3.zero;
        return EvalLimbChain(wp,
            left ? _armPosL : _armPosR, left ? _elbowPosL : _elbowPosR,
            left ? _hasHandL : _hasHandR, left ? _handPosL : _handPosR,
            (left ? gUL : gUR) - 1f, (left ? gFL : gFR) - 1f,
            left ? mm.UpperArmWeightL[i] : mm.UpperArmWeightR[i],
            left ? mm.ForearmWeightL[i] : mm.ForearmWeightR[i],
            left ? mm.ArmWeightL[i] : mm.ArmWeightR[i],
            ArmChain);
    }

    // ---- Leg girth profile (thigh + calf, knee- and ankle-aware) ----
    // Same treatment as the arms. Thigh: soft where it meets the pelvis / glutes, full over the quads and hamstrings
    // (which stay bulky down to just above the knee), eased into the knee. Calf: eases in below the knee, full over
    // the gastrocnemius belly in the upper third, then a long taper down the Achilles into the ankle (no ring at the
    // foot). Knee thickens only when BOTH segments grew.
    private Vector3 EvalLegProfile(MorphableMesh mm, int i, Vector3 wp, float gTL, float gTR, float gCL, float gCR)
    {
        bool left = wp.x < 0f;
        if (!_hasUpLegs || !_hasKnees) return Vector3.zero;
        return EvalLimbChain(wp,
            left ? _upLegPosL : _upLegPosR, left ? _kneePosL : _kneePosR,
            _hasFeet, left ? _footPosL : _footPosR,
            (left ? gTL : gTR) - 1f, (left ? gCL : gCR) - 1f,
            left ? mm.ThighWeightL[i] : mm.ThighWeightR[i],
            left ? mm.CalfWeightL[i] : mm.CalfWeightR[i],
            left ? mm.LegWeightL[i] : mm.LegWeightR[i],
            LegChain);
    }

    private struct LimbChainProfile
    {
        public float RootFloor, RootRiseA, RootRiseB;  // share at the root joint and where the upper segment reaches full
        public float UpperFallStart, UpperFloor;      // where the upper segment starts tapering, share left at the mid joint
        public float LowerFloor, LowerRiseB;          // share of the lower segment at the mid joint, where it reaches full
        public float LowerFallStart, EndFloor;        // where the lower segment tapers, share left at the end joint
        public float JointShare;                      // mid joint = JointShare x the smaller growth when both segments grow
    }

    private static readonly LimbChainProfile ArmChain = new LimbChainProfile
    {
        RootFloor = 0.30f, RootRiseA = -0.05f, RootRiseB = 0.33f,
        UpperFallStart = 0.42f, UpperFloor = 0.04f,
        LowerFloor = 0.25f, LowerRiseB = 0.30f,
        LowerFallStart = 0.40f, EndFloor = 0.06f,
        JointShare = 0.75f
    };

    private static readonly LimbChainProfile LegChain = new LimbChainProfile
    {
        RootFloor = 0.40f, RootRiseA = -0.05f, RootRiseB = 0.30f,
        UpperFallStart = 0.55f, UpperFloor = 0.06f,
        LowerFloor = 0.30f, LowerRiseB = 0.28f,
        LowerFallStart = 0.64f, EndFloor = 0.22f,   // shin stays full well past mid-calf; ankle keeps ~22% (no chicken legs)
        JointShare = 0.70f
    };

    // Generic two-segment limb girth profile, solved as one exact pre-skinning inverse:
    // final = (r + d) * (1 + wU kU + wF kF)  ->  d = r * ((1 + K) / (1 + wU kU + wF kF) - 1)
    private static Vector3 EvalLimbChain(Vector3 wp, Vector3 rootP, Vector3 midP, bool hasEnd, Vector3 endP,
        float kU, float kF, float wU, float wF, float sideW, in LimbChainProfile pr)
    {
        if (Mathf.Abs(kU) <= 0.002f && Mathf.Abs(kF) <= 0.002f) return Vector3.zero;
        if (sideW <= 0.02f && wU <= 0.02f && wF <= 0.02f) return Vector3.zero;

        Vector3 axU = midP - rootP;
        float lenU = axU.magnitude;
        if (lenU < 0.10f) return Vector3.zero;
        axU /= lenU;
        Vector3 relU = wp - rootP;
        float alU = Vector3.Dot(relU, axU);
        float tU = alU / lenU;                                     // 0 = root joint, 1 = mid joint
        Vector3 radU = relU - axU * alU;

        float tF = -1f;
        Vector3 radF = radU;
        if (hasEnd)
        {
            Vector3 axF = endP - midP;
            float lenF = axF.magnitude;
            if (lenF >= 0.10f)
            {
                axF /= lenF;
                Vector3 relF = wp - midP;
                float alF = Vector3.Dot(relF, axF);
                tF = alF / lenF;                                   // 0 = mid joint, 1 = end joint
                radF = relF - axF * alF;
            }
        }
        if (tU < -0.40f || tF > 1.30f) return Vector3.zero;

        // Mid-joint floors, raised when both segments grow
        float floorU = pr.UpperFloor, floorF = pr.LowerFloor;
        if (kU > 0.002f && kF > 0.002f)
        {
            float jointTotal = pr.JointShare * Mathf.Min(kU, kF);
            float natural = floorU * kU + floorF * kF;
            if (natural < jointTotal)
            {
                float extra = (jointTotal - natural) * 0.5f;
                floorU = (floorU * kU + extra) / kU;
                floorF = (floorF * kF + extra) / kF;
            }
        }

        float K = 0f;
        if (Mathf.Abs(kU) > 0.002f)
        {
            float p = Mathf.Lerp(pr.RootFloor, 1f, SmoothStep(pr.RootRiseA, pr.RootRiseB, tU));
            float fall = SmoothStep(1.00f, pr.UpperFallStart, tU);
            p *= Mathf.Lerp(floorU, 1f, fall * fall * (2f - fall));
            p *= SmoothStep(1.22f, 0.98f, tU);
            K += p * kU;
        }
        if (Mathf.Abs(kF) > 0.002f && tF > -0.99f)
        {
            float p = Mathf.Lerp(floorF, 1f, SmoothStep(0.00f, pr.LowerRiseB, tF));
            float fall = SmoothStep(1.00f, pr.LowerFallStart, tF);
            p *= Mathf.Lerp(pr.EndFloor, 1f, fall * fall * (2f - fall));
            p *= SmoothStep(-0.25f, -0.02f, tF);
            p *= SmoothStep(1.18f, 0.98f, tF);
            K += p * kF;
        }
        // Only skin that belongs to this limb (never the torso / pelvis beside it)
        K *= SmoothStep(0.05f, 0.50f, Mathf.Max(sideW, Mathf.Max(wU, wF)));

        Vector3 radial = tF > -0.99f ? Vector3.Lerp(radU, radF, SmoothStep(-0.08f, 0.08f, tF)) : radU;
        float actualF = 1f + wU * kU + wF * kF;
        if (actualF < 0.05f) return Vector3.zero;
        return radial * ((1f + K) / actualF - 1f);
    }

    private Vector3 EvalChestBust(Vector3 wp, Vector3 wn, float armW, float g, bool isFemale)
    {
        float torsoMask = 1f - Mathf.Clamp01(armW * 1.35f);
        if (torsoMask <= 0.001f) return Vector3.zero;

        float frontOfSpine = Vector3.Dot(wp - _spine2Pos, _rigForward);
        if (frontOfSpine <= 0.025f) return Vector3.zero;
        float frontMask = SmoothStep(0.025f, 0.075f, frontOfSpine);

        float normalMask = SmoothStep(-0.05f, 0.25f, Vector3.Dot(wn, _rigForward));
        if (normalMask <= 0.001f) return Vector3.zero;

        Vector3 cL = _hasBreastL ? (_breastPosL + _rigForward * 0.012f) : (_spine2Pos + _rigForward * 0.10f - _rigRight * 0.085f);
        Vector3 cR = _hasBreastR ? (_breastPosR + _rigForward * 0.012f) : (_spine2Pos + _rigForward * 0.10f + _rigRight * 0.085f);

        float rx = isFemale ? 0.105f : 0.118f;
        float ry = isFemale ? 0.105f : 0.088f;
        float rz = isFemale ? 0.120f : 0.105f;

        float wL = EvalEllipsoid(wp - cL, _rigRight, _rigUp, _rigForward, rx, ry, rz);
        float wR = EvalEllipsoid(wp - cR, _rigRight, _rigUp, _rigForward, rx, ry, rz);
        float w = Mathf.Max(wL, wR) * torsoMask * frontMask * normalMask;
        if (w <= 0.0001f) return Vector3.zero;

        Vector3 dir = isFemale
            ? (wn * 0.55f + _rigForward * 0.45f - _rigUp * 0.06f).normalized
            : (wn * 0.42f + _rigForward * 0.58f).normalized;
        float amp = isFemale ? 0.060f : 0.042f;
        return dir * (w * g * amp);
    }

    private Vector3 EvalGlutes(Vector3 wp, Vector3 wn, float g)
    {
        Vector3 hipCenter = _hasUpLegs ? (_upLegPosL + _upLegPosR) * 0.5f : _hipsPos;

        float behindHip = Vector3.Dot(wp - hipCenter, -_rigForward);
        if (behindHip <= 0.012f) return Vector3.zero;
        float rearMask = SmoothStep(0.012f, 0.065f, behindHip);

        float relY = Vector3.Dot(wp - hipCenter, _rigUp);
        if (relY < -0.14f || relY > 0.15f) return Vector3.zero;
        float vertMask = SmoothStep(-0.14f, -0.055f, relY) * SmoothStep(0.15f, 0.065f, relY);

        float normalMask = SmoothStep(-0.15f, 0.25f, Vector3.Dot(wn, -_rigForward));
        if (normalMask <= 0.001f) return Vector3.zero;

        Vector3 cL = (_hasUpLegs ? _upLegPosL : (_hipsPos - _rigRight * 0.085f)) - _rigForward * 0.082f + _rigUp * 0.015f;
        Vector3 cR = (_hasUpLegs ? _upLegPosR : (_hipsPos + _rigRight * 0.085f)) - _rigForward * 0.082f + _rigUp * 0.015f;

        float wL = EvalEllipsoid(wp - cL, _rigRight, _rigUp, _rigForward, 0.118f, 0.125f, 0.138f);
        float wR = EvalEllipsoid(wp - cR, _rigRight, _rigUp, _rigForward, 0.118f, 0.125f, 0.138f);
        float w = Mathf.Max(wL, wR) * rearMask * vertMask * normalMask;
        if (w <= 0.0001f) return Vector3.zero;

        Vector3 dir = (wn * 0.48f - _rigForward * 0.52f + _rigUp * 0.04f).normalized;
        return dir * (w * g * 0.066f);
    }

    private static float EvalEllipsoid(Vector3 rel, Vector3 ax, Vector3 ay, Vector3 az, float rx, float ry, float rz)
    {
        float x = Vector3.Dot(rel, ax) / rx;
        float y = Vector3.Dot(rel, ay) / ry;
        float z = Vector3.Dot(rel, az) / rz;
        float e2 = x * x + y * y + z * z;
        if (e2 >= 1f) return 0f;
        float t = 1f - e2;
        return t * t;
    }

    private Vector3 EvalMuscleSpec(in ActiveMuscleSpec s, Vector3 wp, Vector3 wn, float armW, float aL, float aR, float lL, float lR)
    {
        float regionMask = 1f;
        switch (s.MaskKind)
        {
            case RegionMaskKind.TorsoOnly:
                regionMask = 1f - Mathf.Clamp01(armW * 1.35f);
                break;
            case RegionMaskKind.TorsoCore:
                regionMask = (1f - Mathf.Clamp01(armW * 1.35f)) * (1f - Mathf.Clamp01((lL + lR) * 1.25f));
                break;
            case RegionMaskKind.ArmL:
                regionMask = SmoothStep(0.08f, 0.45f, aL);
                break;
            case RegionMaskKind.ArmR:
                regionMask = SmoothStep(0.08f, 0.45f, aR);
                break;
            case RegionMaskKind.LegL:
                regionMask = SmoothStep(0.10f, 0.50f, lL);
                break;
            case RegionMaskKind.LegR:
                regionMask = SmoothStep(0.10f, 0.50f, lR);
                break;
        }
        if (regionMask <= 0.001f) return Vector3.zero;

        Vector3 rel = wp - s.Center;
        float w = EvalEllipsoid(rel, s.AxisX, s.AxisY, s.AxisZ, s.Rx, s.Ry, s.Rz);
        if (w <= 0.0001f) return Vector3.zero;

        float guardMask = 1f;
        if (s.GuardMode == 1)
        {
            float d = Vector3.Dot(wp - s.GuardPt, _rigForward);
            if (d <= s.GuardMin) return Vector3.zero;
            guardMask = SmoothStep(s.GuardMin, s.GuardMax, d);
        }
        else if (s.GuardMode == 2)
        {
            float d = Vector3.Dot(wp - s.GuardPt, -_rigForward);
            if (d <= s.GuardMin) return Vector3.zero;
            guardMask = SmoothStep(s.GuardMin, s.GuardMax, d);
        }

        float normMask = 1f;
        if (s.NormalBiasDir.sqrMagnitude > 0.01f)
        {
            normMask = SmoothStep(-0.18f, 0.25f, Vector3.Dot(wn, s.NormalBiasDir));
            if (normMask <= 0.001f) return Vector3.zero;
        }

        w *= regionMask * guardMask * normMask;
        if (w <= 0.0001f) return Vector3.zero;

        Vector3 disp = Vector3.zero;
        if (Mathf.Abs(s.SizeG) > 0.001f)
        {
            Vector3 radial = rel.sqrMagnitude > 1e-6f ? rel.normalized : s.MainDir;
            Vector3 dir = (s.MainDir * 0.52f + wn * 0.30f + radial * 0.18f);
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : s.MainDir;
            disp += dir * (s.SizeG * s.Amp);
        }
        if (Mathf.Abs(s.WidthG) > 0.001f)
        {
            Vector3 latDir = s.WidthDir;
            if (latDir.sqrMagnitude < 0.01f)
                latDir = _rigRight * (Vector3.Dot(rel, _rigRight) >= 0f ? 1f : -1f);
            disp += latDir * (s.WidthG * s.Amp * 0.85f);
        }
        if (Mathf.Abs(s.DepthG) > 0.001f)
            disp += s.DepthDir * (s.DepthG * s.Amp * 0.85f);
        if (Mathf.Abs(s.Lift) > 0.0005f)
            disp += (s.LiftDir.sqrMagnitude > 0.01f ? s.LiftDir : _rigUp) * s.Lift;

        return disp * w;
    }

    // =====================================================================
    // Torso surface probes (reference body mesh, canonical space)
    // =====================================================================

    private static long ProbeKey(int a, int b) => ((long)a << 32) ^ (uint)b;

    private void BuildProbeGrid()
    {
        _probeGrid.Clear();
        _probeCache.Clear();
        var mm = _refMesh;
        if (mm == null) return;
        for (int i = 0; i < mm.VertCount; i++)
        {
            if (mm.ArmBoneWeight[i] > 0.25f || (mm.LegWeightL[i] + mm.LegWeightR[i]) > 0.60f) continue;
            Vector3 p = mm.CanonPositions[i];
            long key = ProbeKey(Mathf.FloorToInt(p.x / ProbeCell), Mathf.FloorToInt(p.y / ProbeCell));
            if (!_probeGrid.TryGetValue(key, out var list))
            {
                list = new List<int>(32);
                _probeGrid[key] = list;
            }
            list.Add(i);
        }
    }

    /// <summary>mode 0 = front surface Z (max), 1 = back surface Z (min) at canonical (x, y).</summary>
    private float ProbeSurfaceZ(float x, float y, int mode, float fallback)
    {
        var mm = _refMesh;
        if (mm == null || _probeGrid.Count == 0) return fallback;
        long ck = ProbeKey(Mathf.RoundToInt(x * 500f) * 4 + mode, Mathf.RoundToInt(y * 500f));
        if (_probeCache.TryGetValue(ck, out float cached)) return cached;

        const float tol = 0.022f;
        int cx = Mathf.FloorToInt(x / ProbeCell), cy = Mathf.FloorToInt(y / ProbeCell);
        float best = mode == 0 ? float.MinValue : float.MaxValue;
        bool found = false;
        for (int gx = cx - 1; gx <= cx + 1; gx++)
        for (int gy = cy - 1; gy <= cy + 1; gy++)
        {
            if (!_probeGrid.TryGetValue(ProbeKey(gx, gy), out var list)) continue;
            foreach (int i in list)
            {
                Vector3 p = mm.CanonPositions[i];
                if (Mathf.Abs(p.x - x) > tol || Mathf.Abs(p.y - y) > tol) continue;
                if (mode == 0 ? p.z > best : p.z < best) { best = p.z; found = true; }
            }
        }
        float result = found ? best : fallback;
        _probeCache[ck] = result;
        return result;
    }

    /// <summary>Outer lateral torso surface X (signed by <paramref name="side"/>) at canonical (y, z).</summary>
    private float ProbeSurfaceX(float y, float z, float side, float fallback)
    {
        var mm = _refMesh;
        if (mm == null || _probeGrid.Count == 0) return fallback;
        long ck = ProbeKey(Mathf.RoundToInt(y * 500f) * 4 + (side > 0f ? 2 : 3), Mathf.RoundToInt(z * 500f));
        if (_probeCache.TryGetValue(ck, out float cached)) return cached;

        const float tolY = 0.022f, tolZ = 0.035f;
        int cy = Mathf.FloorToInt(y / ProbeCell);
        float best = 0f;
        bool found = false;
        foreach (var kv in _probeGrid)
        {
            // keys are (gx << 32) ^ (uint)gy -> gy lives in the low word
            int gy = (int)(uint)(kv.Key & 0xFFFFFFFF);
            if (gy < cy - 1 || gy > cy + 1) continue;
            foreach (int i in kv.Value)
            {
                Vector3 p = mm.CanonPositions[i];
                if (Mathf.Abs(p.y - y) > tolY || Mathf.Abs(p.z - z) > tolZ) continue;
                float sx = p.x * side;
                if (sx > best) { best = sx; found = true; }
            }
        }
        float result = found ? best * side : fallback;
        _probeCache[ck] = result;
        return result;
    }

    // =====================================================================
    // Granular muscle catalog -> concrete ellipsoids (canonical, landmark-proportional)
    // =====================================================================

    private void BuildActiveMuscleSpecs(Dictionary<string, MuscleMorphEntry> map, bool isFemale, List<ActiveMuscleSpec> outList)
    {
        Vector3 hips = _hasHips ? _hipsPos : Vector3.zero;
        Vector3 sp2 = _hasSpine2 ? _spine2Pos : (hips + _rigUp * 0.36f);
        Vector3 neck = _hasNeck ? _neckPos : (sp2 + _rigUp * 0.20f);
        Vector3 head = _hasHead ? _headPos : (neck + _rigUp * 0.10f);

        Vector3 armL = _hasArmL ? _armPosL : (sp2 + _rigUp * 0.12f - _rigRight * 0.18f);
        Vector3 armR = _hasArmR ? _armPosR : (sp2 + _rigUp * 0.12f + _rigRight * 0.18f);
        Vector3 elbL = _hasElbowL ? _elbowPosL : (armL - _rigRight * 0.27f);
        Vector3 elbR = _hasElbowR ? _elbowPosR : (armR + _rigRight * 0.27f);
        Vector3 hndL = _hasHandL ? _handPosL : (elbL + (elbL - armL).normalized * 0.25f);
        Vector3 hndR = _hasHandR ? _handPosR : (elbR + (elbR - armR).normalized * 0.25f);

        Vector3 upL = _hasUpLegs ? _upLegPosL : (hips - _rigRight * 0.09f - _rigUp * 0.04f);
        Vector3 upR = _hasUpLegs ? _upLegPosR : (hips + _rigRight * 0.09f - _rigUp * 0.04f);
        Vector3 knL = _hasKnees ? _kneePosL : (upL - _rigUp * 0.42f);
        Vector3 knR = _hasKnees ? _kneePosR : (upR - _rigUp * 0.42f);
        Vector3 ftL = _hasFeet ? _footPosL : (knL - _rigUp * 0.41f);
        Vector3 ftR = _hasFeet ? _footPosR : (knR - _rigUp * 0.41f);

        // ---- Proportional anatomical landmarks (derived from the real rig, NOT fixed offsets from spine2) ----
        float yArm = (armL.y + armR.y) * 0.5f;                 // gleno-humeral (shoulder joint) line
        float yHJ = (upL.y + upR.y) * 0.5f;                    // hip-joint line
        float T = Mathf.Clamp(yArm - yHJ, 0.30f, 0.75f);       // hip-joint -> shoulder-joint torso length (~0.50 m male)
        float k = Mathf.Clamp(T / 0.50f, 0.78f, 1.25f);        // body-size factor for radii
        float hs = Mathf.Clamp(Mathf.Abs(armR.x - armL.x) * 0.5f, 0.12f, 0.26f); // half shoulder span
        float spineZ = sp2.z;
        float yClav = (_hasClavL && _hasClavR) ? Mathf.Max((_clavPosL.y + _clavPosR.y) * 0.5f, yArm - 0.02f) : yArm + 0.01f;

        float SymProbeZ(float absX, float y, int mode, float fallback)
        {
            float zL = ProbeSurfaceZ(-absX, y, mode, fallback);
            float zR = ProbeSurfaceZ(absX, y, mode, fallback);
            return (zL + zR) * 0.5f;
        }

        float SymProbeX(float y, float z, float side, float absFallback)
        {
            float xL = Mathf.Abs(ProbeSurfaceX(y, z, -1f, -absFallback));
            float xR = Mathf.Abs(ProbeSurfaceX(y, z, 1f, absFallback));
            return side * (xL + xR) * 0.5f;
        }

        float zMidAt(float y, float absX)
        {
            float f = SymProbeZ(absX, y, 0, spineZ + 0.10f);
            float b = SymProbeZ(absX, y, 1, spineZ - 0.08f);
            return (f + b) * 0.5f;
        }

        foreach (var kv in map)
        {
            var e = kv.Value;
            if (e == null || e.IsIdentity) continue;
            string id = kv.Key;

            var s = new ActiveMuscleSpec
            {
                AxisX = _rigRight,
                AxisY = _rigUp,
                AxisZ = _rigForward,
                SizeG = Mathf.Clamp(e.Size, 0.50f, 1.75f) - 1.0f,
                WidthG = Mathf.Clamp(e.Width, 0.50f, 1.75f) - 1.0f,
                DepthG = Mathf.Clamp(e.Depth, 0.50f, 1.75f) - 1.0f,
                Lift = Mathf.Clamp(e.Lift, -0.04f, 0.04f),
                Amp = 0.042f,
                DepthDir = _rigForward,
                LiftDir = _rigUp,
                MaskKind = RegionMaskKind.None
            };

            bool isLeft = id.EndsWith("_l", StringComparison.Ordinal);
            float sx = isLeft ? -1f : 1f;          // canonical +X is the character's RIGHT
            Vector3 outV = new Vector3(sx, 0f, 0f);
            Vector3 armP = isLeft ? armL : armR;
            Vector3 elbP = isLeft ? elbL : elbR;
            Vector3 hndP = isLeft ? hndL : hndR;
            Vector3 upP = isLeft ? upL : upR;
            Vector3 knP = isLeft ? knL : knR;
            Vector3 ftP = isLeft ? ftL : ftR;
            RegionMaskKind armMask = isLeft ? RegionMaskKind.ArmL : RegionMaskKind.ArmR;
            RegionMaskKind legMask = isLeft ? RegionMaskKind.LegL : RegionMaskKind.LegR;

            Vector3 uArmVec = elbP - armP;
            float uArmLen = Mathf.Max(0.18f, uArmVec.magnitude);
            Vector3 uArmDir = uArmVec / uArmLen;
            LimbFrame(uArmDir, outV, out Vector3 latU, out Vector3 frontU);
            Vector3 fArmVec = hndP - elbP;
            float fArmLen = Mathf.Max(0.18f, fArmVec.magnitude);
            Vector3 fArmDir = fArmVec / fArmLen;
            LimbFrame(fArmDir, outV, out Vector3 latF, out Vector3 frontF);
            Vector3 thighVec = knP - upP;
            float thighLen = Mathf.Max(0.28f, thighVec.magnitude);
            Vector3 thighDir = thighVec / thighLen;
            LimbFrame(thighDir, outV, out Vector3 latT, out Vector3 frontT);
            Vector3 shinVec = ftP - knP;
            float shinLen = Mathf.Max(0.28f, shinVec.magnitude);
            Vector3 shinDir = shinVec / shinLen;
            LimbFrame(shinDir, outV, out Vector3 latS, out Vector3 frontS);

            bool matched = true;
            switch (id)
            {
                // ---------------- NECK & TRAPS ----------------
                case "neck_muscles":
                {
                    // Sternocleidomastoid / lower-neck column. Sits on the LOWER neck (the Head mesh owns the jaw line):
                    // the seam-protect field fades it to exactly zero on the Head<->Body ring, so no gap can open.
                    float y = Mathf.Lerp(neck.y, head.y, 0.18f);
                    float zf = ProbeSurfaceZ(0f, y, 0, neck.z + 0.05f);
                    s.Center = new Vector3(0f, y, Mathf.Lerp(neck.z, zf, 0.45f));
                    s.Rx = 0.070f * k; s.Ry = 0.065f * k; s.Rz = 0.070f * k;
                    s.MainDir = _rigForward;
                    s.WidthDir = Vector3.zero;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.Amp = 0.026f;
                    break;
                }

                case "trap_l":
                case "trap_r":
                {
                    // Upper trapezius: neck base -> acromion slope, sitting on top/back of the shoulder line
                    Vector3 c = Vector3.Lerp(neck, armP, 0.42f);
                    c.y = Mathf.Max(c.y, yArm) + 0.030f * k;
                    c.z = neck.z - 0.020f * k;
                    s.Center = c;
                    s.Rx = 0.090f * k; s.Ry = 0.075f * k; s.Rz = 0.085f * k;
                    s.MainDir = (_rigUp * 0.72f + outV * 0.25f - _rigForward * 0.18f).normalized;
                    s.WidthDir = outV;
                    s.DepthDir = -_rigForward;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.Amp = 0.044f;
                    break;
                }

                case "clavicle":
                {
                    // Collarbone ridge + clavicular upper chest, straddling the clavicle line from sternum to shoulder
                    float y = yClav + 0.004f;
                    float zf = ProbeSurfaceZ(hs * 0.35f, y, 0, spineZ + 0.10f);
                    s.Center = new Vector3(0f, y, zf - 0.030f * k);
                    s.Rx = 0.165f * k; s.Ry = 0.048f * k; s.Rz = 0.070f * k;
                    s.MainDir = (_rigForward * 0.78f + _rigUp * 0.22f).normalized;
                    s.WidthDir = Vector3.zero;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 1; s.GuardPt = new Vector3(0f, y, spineZ); s.GuardMin = 0.015f; s.GuardMax = 0.060f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = 0.030f;
                    break;
                }

                // ---------------- SHOULDERS (upper-arm frame: pose independent) ----------------
                case "delt_front_l":
                case "delt_front_r":
                    s.Center = armP + uArmDir * (uArmLen * 0.16f) + frontU * 0.042f + latU * 0.028f;
                    s.AxisX = latU; s.AxisY = uArmDir; s.AxisZ = frontU;
                    s.Rx = 0.078f * k; s.Ry = uArmLen * 0.28f; s.Rz = 0.075f * k;
                    s.MainDir = (frontU * 0.66f + latU * 0.35f + _rigUp * 0.10f).normalized;
                    s.WidthDir = latU;
                    s.DepthDir = frontU;
                    s.LiftDir = -uArmDir;
                    s.NormalBiasDir = (frontU * 0.7f + latU * 0.3f).normalized;
                    s.Amp = 0.046f;
                    break;

                case "delt_side_l":
                case "delt_side_r":
                    s.Center = armP + uArmDir * (uArmLen * 0.18f) + latU * 0.045f;
                    s.AxisX = latU; s.AxisY = uArmDir; s.AxisZ = frontU;
                    s.Rx = 0.082f * k; s.Ry = uArmLen * 0.30f; s.Rz = 0.078f * k;
                    s.MainDir = (latU * 0.85f + _rigUp * 0.20f).normalized;
                    s.WidthDir = latU;
                    s.DepthDir = frontU;
                    s.LiftDir = -uArmDir;
                    s.NormalBiasDir = latU;
                    s.Amp = 0.050f;
                    break;

                case "delt_rear_l":
                case "delt_rear_r":
                    s.Center = armP + uArmDir * (uArmLen * 0.16f) - frontU * 0.042f + latU * 0.028f;
                    s.AxisX = latU; s.AxisY = uArmDir; s.AxisZ = frontU;
                    s.Rx = 0.078f * k; s.Ry = uArmLen * 0.28f; s.Rz = 0.075f * k;
                    s.MainDir = (-frontU * 0.66f + latU * 0.35f + _rigUp * 0.08f).normalized;
                    s.WidthDir = latU;
                    s.DepthDir = -frontU;
                    s.LiftDir = -uArmDir;
                    s.NormalBiasDir = (-frontU * 0.7f + latU * 0.3f).normalized;
                    s.Amp = 0.046f;
                    break;

                // ---------------- CHEST & BACK ----------------
                case "pec_upper_l":
                case "pec_upper_r":
                {
                    // Clavicular head of pectoralis major: directly under the collarbone, ABOVE the nipple line
                    float y = yArm - 0.09f * T;
                    float x = sx * hs * 0.42f;
                    float zf = SymProbeZ(hs * 0.42f, y, 0, spineZ + 0.11f);
                    s.Center = new Vector3(x, y, zf - 0.030f * k);
                    s.Rx = 0.088f * k; s.Ry = 0.060f * k; s.Rz = 0.080f * k;
                    s.MainDir = (_rigForward * 0.80f + _rigUp * 0.20f).normalized;
                    s.WidthDir = outV;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 1; s.GuardPt = new Vector3(x, y, spineZ); s.GuardMin = 0.022f; s.GuardMax = 0.068f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = 0.042f;
                    break;
                }

                case "pec_lower_l":
                case "pec_lower_r":
                {
                    // Sternal/abdominal pec head (male) or bust (female), centred on the real breast bone when present
                    Vector3 bBase;
                    if (isLeft ? _hasBreastL : _hasBreastR)
                    {
                        bBase = isLeft ? _breastPosL : _breastPosR;
                    }
                    else
                    {
                        float y0 = yArm - 0.24f * T;
                        float x0 = sx * hs * 0.52f;
                        bBase = new Vector3(x0, y0, SymProbeZ(hs * 0.52f, y0, 0, spineZ + 0.11f) - 0.035f);
                    }
                    s.Center = bBase - _rigUp * 0.015f + _rigForward * 0.012f;
                    s.Rx = (isFemale ? 0.100f : 0.108f) * k;
                    s.Ry = (isFemale ? 0.095f : 0.075f) * k;
                    s.Rz = (isFemale ? 0.115f : 0.098f) * k;
                    s.MainDir = (_rigForward * 0.80f - _rigUp * (isFemale ? 0.10f : 0.04f)).normalized;
                    s.WidthDir = outV;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 1; s.GuardPt = new Vector3(bBase.x, bBase.y, spineZ); s.GuardMin = 0.025f; s.GuardMax = 0.072f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = isFemale ? 0.056f : 0.042f;
                    break;
                }

                case "ribcage":
                {
                    // Lower sternum / front rib cage between the pecs and the costal arch
                    float y = yArm - 0.36f * T;
                    float zf = ProbeSurfaceZ(0f, y, 0, spineZ + 0.10f);
                    s.Center = new Vector3(0f, y, zf - 0.055f * k);
                    s.Rx = 0.165f * k; s.Ry = 0.110f * k; s.Rz = 0.105f * k;
                    s.MainDir = _rigForward;
                    s.WidthDir = Vector3.zero;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 1; s.GuardPt = new Vector3(0f, y, spineZ); s.GuardMin = 0.008f; s.GuardMax = 0.062f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = 0.040f;
                    break;
                }

                case "lats_l":
                case "lats_r":
                {
                    // Latissimus "wings": widest just BELOW the armpit on the postero-lateral rib cage
                    // (previously anchored to spine2 and landed on the waist/lower obliques).
                    float y = yArm - 0.26f * T;
                    float zm = zMidAt(y, hs * 0.55f);
                    float sideX = SymProbeX(y, zm - 0.02f, sx, hs * 0.85f);
                    s.Center = new Vector3(sideX - sx * 0.032f * k, y, zm - 0.030f * k);
                    s.Rx = 0.080f * k; s.Ry = 0.125f * k; s.Rz = 0.095f * k;
                    s.MainDir = (outV * 0.80f - _rigForward * 0.36f).normalized;
                    s.WidthDir = outV;
                    s.DepthDir = -_rigForward;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 2; s.GuardPt = new Vector3(0f, y, zm + 0.035f); s.GuardMin = -0.01f; s.GuardMax = 0.050f;
                    s.NormalBiasDir = (outV * 0.75f - _rigForward * 0.45f).normalized;
                    s.Amp = 0.046f;
                    break;
                }

                case "mid_back":
                {
                    // Rhomboids / mid traps between the shoulder blades
                    float y = yArm - 0.20f * T;
                    float zb = ProbeSurfaceZ(0f, y, 1, spineZ - 0.08f);
                    s.Center = new Vector3(0f, y, zb + 0.045f * k);
                    s.Rx = 0.130f * k; s.Ry = 0.115f * k; s.Rz = 0.090f * k;
                    s.MainDir = -_rigForward;
                    s.WidthDir = Vector3.zero;
                    s.DepthDir = -_rigForward;
                    s.MaskKind = RegionMaskKind.TorsoOnly;
                    s.GuardMode = 2; s.GuardPt = new Vector3(0f, y, zb + 0.07f); s.GuardMin = 0.0f; s.GuardMax = 0.045f;
                    s.NormalBiasDir = -_rigForward;
                    s.Amp = 0.042f;
                    break;
                }

                case "lower_back":
                {
                    // Lumbar erector spinae columns
                    float y = yHJ + 0.26f * T;
                    float zb = ProbeSurfaceZ(0.04f, y, 1, hips.z - 0.08f);
                    s.Center = new Vector3(0f, y, zb + 0.040f * k);
                    s.Rx = 0.115f * k; s.Ry = 0.110f * k; s.Rz = 0.085f * k;
                    s.MainDir = -_rigForward;
                    s.WidthDir = Vector3.zero;
                    s.DepthDir = -_rigForward;
                    s.MaskKind = RegionMaskKind.TorsoCore;
                    s.GuardMode = 2; s.GuardPt = new Vector3(0f, y, zb + 0.07f); s.GuardMin = 0.0f; s.GuardMax = 0.045f;
                    s.NormalBiasDir = -_rigForward;
                    s.Amp = 0.042f;
                    break;
                }

                // ---------------- CORE & WAIST ----------------
                case "abs_upper":
                {
                    // Upper rectus rows: right under the sternum / costal arch, well above the navel
                    float y = yHJ + 0.50f * T;
                    float zf = ProbeSurfaceZ(0.03f, y, 0, spineZ + 0.10f);
                    s.Center = new Vector3(0f, y, zf - 0.040f * k);
                    s.Rx = 0.100f * k; s.Ry = 0.072f * k; s.Rz = 0.085f * k;
                    s.MainDir = _rigForward;
                    s.WidthDir = Vector3.zero;
                    s.MaskKind = RegionMaskKind.TorsoCore;
                    s.GuardMode = 1; s.GuardPt = new Vector3(0f, y, zf - 0.09f); s.GuardMin = 0.0f; s.GuardMax = 0.045f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = 0.042f;
                    break;
                }

                case "abs_lower":
                {
                    // Lower rectus / belly below the navel
                    float y = yHJ + 0.16f * T;
                    float zf = ProbeSurfaceZ(0.03f, y, 0, hips.z + 0.10f);
                    s.Center = new Vector3(0f, y, zf - 0.045f * k);
                    s.Rx = 0.110f * k; s.Ry = 0.085f * k; s.Rz = 0.095f * k;
                    s.MainDir = _rigForward;
                    s.WidthDir = Vector3.zero;
                    s.MaskKind = RegionMaskKind.TorsoCore;
                    s.GuardMode = 1; s.GuardPt = new Vector3(0f, y, zf - 0.09f); s.GuardMin = 0.0f; s.GuardMax = 0.045f;
                    s.NormalBiasDir = _rigForward;
                    s.Amp = 0.050f;
                    break;
                }

                case "oblique_l":
                case "oblique_r":
                {
                    // External obliques / side waist between the lower ribs and the iliac crest
                    float y = yHJ + 0.30f * T;
                    float zm = zMidAt(y, 0.08f);
                    float sideX = SymProbeX(y, zm, sx, 0.14f);
                    s.Center = new Vector3(sideX - sx * 0.035f * k, y, zm + 0.008f);
                    s.Rx = 0.080f * k; s.Ry = 0.100f * k; s.Rz = 0.100f * k;
                    s.MainDir = outV;
                    s.WidthDir = outV;
                    s.MaskKind = RegionMaskKind.TorsoCore;
                    s.NormalBiasDir = outV;
                    s.Amp = 0.044f;
                    break;
                }

                // ---------------- ARMS (limb frames) ----------------
                case "bicep_l":
                case "bicep_r":
                    s.Center = Vector3.Lerp(armP, elbP, 0.55f) + frontU * 0.032f;
                    s.AxisX = latU; s.AxisY = uArmDir; s.AxisZ = frontU;
                    s.Rx = 0.070f * k; s.Ry = uArmLen * 0.38f; s.Rz = 0.072f * k;
                    s.MainDir = frontU;
                    s.WidthDir = latU;
                    s.DepthDir = frontU;
                    s.LiftDir = -uArmDir;
                    s.MaskKind = armMask;
                    s.NormalBiasDir = frontU;
                    s.Amp = 0.040f;
                    break;

                case "tricep_l":
                case "tricep_r":
                    s.Center = Vector3.Lerp(armP, elbP, 0.48f) - frontU * 0.034f + latU * 0.010f;
                    s.AxisX = latU; s.AxisY = uArmDir; s.AxisZ = frontU;
                    s.Rx = 0.072f * k; s.Ry = uArmLen * 0.40f; s.Rz = 0.074f * k;
                    s.MainDir = (-frontU * 0.82f + latU * 0.18f).normalized;
                    s.WidthDir = latU;
                    s.DepthDir = -frontU;
                    s.LiftDir = -uArmDir;
                    s.MaskKind = armMask;
                    s.NormalBiasDir = -frontU;
                    s.Amp = 0.042f;
                    break;

                case "forearm_outer_l":
                case "forearm_outer_r":
                    // Brachioradialis / extensor mass on the radial (lateral) upper forearm
                    s.Center = Vector3.Lerp(elbP, hndP, 0.30f) + latF * 0.022f + frontF * 0.010f;
                    s.AxisX = latF; s.AxisY = fArmDir; s.AxisZ = frontF;
                    s.Rx = 0.060f * k; s.Ry = fArmLen * 0.40f; s.Rz = 0.062f * k;
                    s.MainDir = (latF * 0.72f + frontF * 0.32f).normalized;
                    s.WidthDir = latF;
                    s.DepthDir = frontF;
                    s.LiftDir = -fArmDir;
                    s.MaskKind = armMask;
                    s.Amp = 0.034f;
                    break;

                case "forearm_inner_l":
                case "forearm_inner_r":
                    // Flexor mass on the ulnar (medial) upper forearm
                    s.Center = Vector3.Lerp(elbP, hndP, 0.33f) - latF * 0.018f - frontF * 0.010f;
                    s.AxisX = latF; s.AxisY = fArmDir; s.AxisZ = frontF;
                    s.Rx = 0.060f * k; s.Ry = fArmLen * 0.40f; s.Rz = 0.062f * k;
                    s.MainDir = (-latF * 0.65f - frontF * 0.38f).normalized;
                    s.WidthDir = -latF;
                    s.DepthDir = -frontF;
                    s.LiftDir = -fArmDir;
                    s.MaskKind = armMask;
                    s.Amp = 0.034f;
                    break;

                // ---------------- HIPS & GLUTES ----------------
                case "hip_side_l":
                case "hip_side_r":
                    // Gluteus medius: above and lateral to the hip joint, below the iliac crest
                    s.Center = upP + outV * (0.068f * k) + _rigUp * (0.040f * k) - _rigForward * 0.010f;
                    s.Rx = 0.090f * k; s.Ry = 0.110f * k; s.Rz = 0.110f * k;
                    s.MainDir = outV;
                    s.WidthDir = outV;
                    s.NormalBiasDir = outV;
                    s.Amp = 0.048f;
                    break;

                case "glute_upper_l":
                case "glute_upper_r":
                    s.Center = upP - _rigForward * (0.082f * k) + _rigUp * (0.060f * k);
                    s.Rx = 0.110f * k; s.Ry = 0.090f * k; s.Rz = 0.115f * k;
                    s.MainDir = (-_rigForward * 0.78f + _rigUp * 0.24f).normalized;
                    s.WidthDir = outV;
                    s.DepthDir = -_rigForward;
                    s.GuardMode = 2; s.GuardPt = new Vector3(0f, upP.y, upP.z); s.GuardMin = 0.014f; s.GuardMax = 0.065f;
                    s.NormalBiasDir = -_rigForward;
                    s.Amp = 0.056f;
                    break;

                case "glute_lower_l":
                case "glute_lower_r":
                    s.Center = upP - _rigForward * (0.086f * k) - _rigUp * (0.042f * k);
                    s.Rx = 0.110f * k; s.Ry = 0.090f * k; s.Rz = 0.120f * k;
                    s.MainDir = (-_rigForward * 0.82f - _rigUp * 0.12f).normalized;
                    s.WidthDir = outV;
                    s.DepthDir = -_rigForward;
                    s.GuardMode = 2; s.GuardPt = new Vector3(0f, upP.y, upP.z); s.GuardMin = 0.014f; s.GuardMax = 0.065f;
                    s.NormalBiasDir = -_rigForward;
                    s.Amp = 0.058f;
                    break;

                // ---------------- LEGS (limb frames) ----------------
                case "quad_l":
                case "quad_r":
                    s.Center = Vector3.Lerp(upP, knP, 0.52f) + frontT * 0.058f;
                    s.AxisX = latT; s.AxisY = thighDir; s.AxisZ = frontT;
                    s.Rx = 0.095f * k; s.Ry = thighLen * 0.44f; s.Rz = 0.095f * k;
                    s.MainDir = frontT;
                    s.WidthDir = latT;
                    s.DepthDir = frontT;
                    s.LiftDir = -thighDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = frontT;
                    s.Amp = 0.048f;
                    break;

                case "hamstring_l":
                case "hamstring_r":
                    s.Center = Vector3.Lerp(upP, knP, 0.50f) - frontT * 0.058f;
                    s.AxisX = latT; s.AxisY = thighDir; s.AxisZ = frontT;
                    s.Rx = 0.095f * k; s.Ry = thighLen * 0.42f; s.Rz = 0.095f * k;
                    s.MainDir = -frontT;
                    s.WidthDir = latT;
                    s.DepthDir = -frontT;
                    s.LiftDir = -thighDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = -frontT;
                    s.Amp = 0.048f;
                    break;

                case "thigh_outer_l":
                case "thigh_outer_r":
                    s.Center = Vector3.Lerp(upP, knP, 0.44f) + latT * 0.060f;
                    s.AxisX = latT; s.AxisY = thighDir; s.AxisZ = frontT;
                    s.Rx = 0.090f * k; s.Ry = thighLen * 0.46f; s.Rz = 0.100f * k;
                    s.MainDir = latT;
                    s.WidthDir = latT;
                    s.DepthDir = frontT;
                    s.LiftDir = -thighDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = latT;
                    s.Amp = 0.048f;
                    break;

                case "thigh_inner_l":
                case "thigh_inner_r":
                    // Adductors: upper inner thigh
                    s.Center = Vector3.Lerp(upP, knP, 0.34f) - latT * 0.052f;
                    s.AxisX = latT; s.AxisY = thighDir; s.AxisZ = frontT;
                    s.Rx = 0.085f * k; s.Ry = thighLen * 0.40f; s.Rz = 0.095f * k;
                    s.MainDir = -latT;
                    s.WidthDir = -latT;
                    s.DepthDir = frontT;
                    s.LiftDir = -thighDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = -latT;
                    s.Amp = 0.042f;
                    break;

                case "calf_l":
                case "calf_r":
                    // Gastrocnemius belly peaks ~30 % down the shin
                    s.Center = Vector3.Lerp(knP, ftP, 0.30f) - frontS * 0.046f;
                    s.AxisX = latS; s.AxisY = shinDir; s.AxisZ = frontS;
                    s.Rx = 0.075f * k; s.Ry = shinLen * 0.36f; s.Rz = 0.080f * k;
                    s.MainDir = -frontS;
                    s.WidthDir = latS;
                    s.DepthDir = -frontS;
                    s.LiftDir = -shinDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = -frontS;
                    s.Amp = 0.042f;
                    break;

                case "shin_l":
                case "shin_r":
                    // Tibialis anterior: antero-lateral to the shin bone
                    s.Center = Vector3.Lerp(knP, ftP, 0.40f) + frontS * 0.034f + latS * 0.014f;
                    s.AxisX = latS; s.AxisY = shinDir; s.AxisZ = frontS;
                    s.Rx = 0.068f * k; s.Ry = shinLen * 0.36f; s.Rz = 0.070f * k;
                    s.MainDir = (frontS * 0.80f + latS * 0.25f).normalized;
                    s.WidthDir = latS;
                    s.DepthDir = frontS;
                    s.LiftDir = -shinDir;
                    s.MaskKind = legMask;
                    s.NormalBiasDir = frontS;
                    s.Amp = 0.032f;
                    break;

                default:
                    matched = false;
                    break;
            }

            if (matched) outList.Add(s);
        }
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Welded, delta-rotation normal update: every position-welded vertex (UV / hard-edge splits) gets the SAME
    /// accumulated face normal, and the authored normal is rotated by how much that face normal turned. No shading
    /// seams on split vertices and untouched areas keep their authored normals exactly.
    /// </summary>
    private static void RecalculateDirtyNormals(MorphableMesh mm)
    {
        int vc = mm.VertCount;
        int wc = mm.WeldCount;
        int triCount = mm.Indices.Length / 3;
        var affected = new bool[wc];
        var accum = new Vector3[wc];

        // Pass 1: welded ids of every triangle touching a displaced vertex (1-ring dilation)
        for (int t = 0; t < triCount; t++)
        {
            int a = mm.Indices[t * 3], b = mm.Indices[t * 3 + 1], c = mm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            if (!mm.VertDirty[a] && !mm.VertDirty[b] && !mm.VertDirty[c]) continue;
            affected[mm.WeldId[a]] = true;
            affected[mm.WeldId[b]] = true;
            affected[mm.WeldId[c]] = true;
        }

        // Pass 2: full fan accumulation for affected welded ids
        for (int t = 0; t < triCount; t++)
        {
            int a = mm.Indices[t * 3], b = mm.Indices[t * 3 + 1], c = mm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            int wa = mm.WeldId[a], wb = mm.WeldId[b], wcI = mm.WeldId[c];
            if (!affected[wa] && !affected[wb] && !affected[wcI]) continue;
            Vector3 pa = mm.FinalPositions[a], pb = mm.FinalPositions[b], pc = mm.FinalPositions[c];
            if (mm.HasNormalNeutral)
            {
                pa -= mm.NormalNeutral[a]; pb -= mm.NormalNeutral[b]; pc -= mm.NormalNeutral[c];
            }
            Vector3 fn = Vector3.Cross(pb - pa, pc - pa);
            if (affected[wa]) accum[wa] += fn;
            if (affected[wb] && wb != wa) accum[wb] += fn;
            if (affected[wcI] && wcI != wa && wcI != wb) accum[wcI] += fn;
        }

        // Pass 3: rotate authored normals by the face-normal change
        for (int i = 0; i < vc; i++)
        {
            int w = mm.WeldId[i];
            if (!affected[w]) continue;
            Vector3 bAcc = mm.BaseWeldAccum[w];
            Vector3 nAcc = accum[w];
            if (bAcc.sqrMagnitude < 1e-14f || nAcc.sqrMagnitude < 1e-14f) continue;
            Quaternion rot = Quaternion.FromToRotation(bAcc.normalized, nAcc.normalized);
            mm.FinalNormals[i] = (rot * mm.BaseNormals[i]).normalized;
        }
    }

    // =====================================================================
    // Binding: bind-pose canonical frame, seam detection, masks
    // =====================================================================

    private static int ComputeRendererSignature(TargetContext ctx)
    {
        unchecked
        {
            int h = 17;
            var head = ctx.FindHeadRenderer();
            var headMesh = head?.rendererData.mesh;
            foreach (var r in ctx.Renderers)
            {
                if (r == null || r == head || r.rendererData.mesh == null) continue;
                var m = r.rendererData.mesh;
                if (m == headMesh || IsExcludedMeshName(m.Name)) continue;
                h = h * 31 + r.GetInstanceID();
                h = h * 31 + m.GetInstanceID();
            }
            return h;
        }
    }

    private static bool IsExcludedMeshName(string meshName)
    {
        if (TargetContext.IsVfxMannequinMeshName(meshName)) return true;
        string ml = (meshName ?? "").ToLowerInvariant();
        return ml.Contains("head") || ml.Contains("face") || ml.Contains("hair") || ml.Contains("beard") ||
               ml.Contains("eye") || ml.Contains("brow") || ml.Contains("lash") || ml.Contains("teeth");
    }

    /// <summary>
    /// True when the primary body skin mesh on <paramref name="ctx"/> is not yet cached in KandraGpu.
    /// Ignores excluded head/hair/eye meshes and unmorphed accessories so preview/world watchers never spin.
    /// </summary>
    public static bool IsPrimaryBodyMeshUncached(TargetContext ctx, KandraRenderer head)
    {
        if (ctx?.Renderers == null) return false;
        KandraMesh bodyMesh = null;
        KandraRenderer bodyRenderer = null;
        int bestScore = -1;
        var headMesh = head?.rendererData.mesh;
        foreach (var r in ctx.Renderers)
        {
            if (r == null || r == head || r.rendererData.mesh == null) continue;
            var m = r.rendererData.mesh;
            if (m == headMesh || IsExcludedMeshName(m.Name)) continue;
            string ml = (m.Name ?? "").ToLowerInvariant();
            int score = (ml.Contains("body") ? 1000000 : 0) + Mathf.Min(m.vertexCount, 999999);
            if (score > bestScore)
            {
                bestScore = score;
                bodyMesh = m;
                bodyRenderer = r;
            }
        }
        // A mesh whose isolation was refused is never written, so it can never become cached: do not keep asking
        return bodyMesh != null && !KandraGpu.IsCached(bodyMesh) && !MeshIsolation.IsRefused(bodyRenderer);
    }

    private bool EnsureBound(TargetContext ctx)
    {
        if (ctx.RootObject == null || ctx.Rig == null) return false;
        int sig = ComputeRendererSignature(ctx);
        if (_boundRoot == ctx.RootObject && _boundRig == ctx.Rig && _boundSignature == sig && _meshes.Count > 0)
            return true;

        // Give this character private mesh copies before binding, so our GPU writes never reach NPCs sharing the assets.
        // While Kandra releases a registered renderer this returns false; MeshIsolation.IsolationCompleted re-applies.
        if (!MeshIsolation.EnsureIsolated(ctx))
            return false;
        sig = ComputeRendererSignature(ctx); // renderers may have just switched to their copies

        var prevRoot = _boundRoot;
        var prevRig = _boundRig;
        var prevRefMesh = _refMesh;
        bool sameRoot = prevRoot != null && RuntimeCompat.Same(prevRoot, ctx.RootObject);
        bool sameRig = sameRoot && prevRig != null && RuntimeCompat.Same(prevRig, ctx.Rig);

        var previous = new List<MorphableMesh>(_meshes);
        Dictionary<int, MorphableMesh> prevByMeshId = null;
        if (sameRig && previous.Count > 0)
        {
            prevByMeshId = new Dictionary<int, MorphableMesh>(previous.Count);
            for (int i = 0; i < previous.Count; i++)
            {
                var pm = previous[i];
                if (pm?.Mesh != null) prevByMeshId[pm.Mesh.GetInstanceID()] = pm;
            }
        }

        _meshes.Clear();
        _byName.Clear();
        _boundRoot = ctx.RootObject;
        _boundRig = ctx.Rig;
        _boundSignature = sig;

        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.StreamingManager == null) return false;

        var rig = ctx.Rig;
        if (rig.bones == null || rig.bones.Length == 0) return false;

        var headRenderer = ctx.FindHeadRenderer();
        var headMesh = headRenderer != null ? headRenderer.rendererData.mesh : null;
        var boundMeshIds = new HashSet<int>();
        List<MorphableMesh> newlyLoaded = null;
        bool keptRefMesh = false;

        foreach (var r in ctx.Renderers)
        {
            if (r == null || r == headRenderer || r.rendererData.mesh == null) continue;
            var mesh = r.rendererData.mesh;
            if (mesh == headMesh || IsExcludedMeshName(mesh.Name)) continue;
            int meshId = mesh.GetInstanceID();
            if (!boundMeshIds.Add(meshId)) continue;

            // Incremental reuse on the same (RootObject, Rig): keep already-bound body & clothing meshes (and their
            // canonical positions, welds, and seam protection) so equipping a single item never re-reads every mesh!
            if (prevByMeshId != null && prevByMeshId.TryGetValue(meshId, out var reused) && reused.Mesh != null)
            {
                reused.Renderer = r;
                _meshes.Add(reused);
                if (!_byName.ContainsKey(mesh.Name))
                    _byName[mesh.Name] = reused;
                if (ReferenceEquals(reused, prevRefMesh))
                    keptRefMesh = true;
                continue;
            }

            var mm = LoadMorphableMesh(mgr, r, mesh);
            if (mm != null)
            {
                _meshes.Add(mm);
                if (!_byName.ContainsKey(mesh.Name))
                    _byName[mesh.Name] = mm;
                (newlyLoaded ??= new List<MorphableMesh>()).Add(mm);
            }
        }

        // Meshes dropped by a rebind on the SAME character (e.g. unequipped clothing) go back to vanilla so nothing stays
        // deformed. When switching between DIFFERENT roots (e.g. in-world Hero <-> Inventory/Character Sheet HeroRenderer
        // preview, which use distinct KandraMesh assets), keep the other character's GPU morphs intact!
        if (sameRoot)
        {
            foreach (var old in previous)
            {
                if (old.Mesh == null || !old.HasUploadedNonZero) continue;
                int oldId = old.Mesh.GetInstanceID();
                if (boundMeshIds.Contains(oldId)) continue;
                KandraGpu.Upload(old.Mesh, old.BasePositions, old.BaseNormals, old.BaseTangents, old.VertCount, true, "BodyMorph");
                old.HasUploadedNonZero = false;
                _sessionTouched.Remove(oldId);
            }
        }

        // Carry HasUploadedNonZero over when re-binding a mesh already touched this session so resetting sliders to 0 still
        // restores vanilla vertices cleanly.
        foreach (var mm in _meshes)
        {
            if (mm.Mesh == null) continue;
            int id = mm.Mesh.GetInstanceID();
            if (_sessionTouched.TryGetValue(id, out var touched) && touched.HasUploadedNonZero)
            {
                mm.HasUploadedNonZero = true;
                _sessionTouched[id] = mm;
            }
        }

        if (_meshes.Count == 0)
        {
            _refMesh = null;
            _boundSignature = 0;
            return false;
        }

        // Fast incremental path: same rig and same reference body mesh -> canonical frame, probe grid, thorax table, and
        // waist band are still valid! Only map the newly added mesh(es) into canonical space.
        if (sameRig && keptRefMesh && _refMesh != null && _refSlots != null)
        {
            if (newlyLoaded != null)
            {
                Transform[] bones = rig.bones;
                for (int i = 0; i < newlyLoaded.Count; i++)
                {
                    var mm = newlyLoaded[i];
                    PrepareMeshCanonical(mm, _refMesh, _refSlots, _refToCanon, bones, _canonScale);
                    ComputeSeamProtect(mm);
                }
            }
            return true;
        }

        _refMesh = null;
        _refSlots = null;
        _seamPoints = Array.Empty<Vector3>();
        _probeGrid.Clear();
        _probeCache.Clear();
        _thxValid = false;
        _waistBandValid = false;

        if (!BuildCanonicalSpace(ctx, rig, headRenderer))
        {
            Plugin.Log.LogWarning($"[BodyMorph] Could not derive a bind-pose anatomical frame; body morphs disabled for this rig ({_canonDiag}).");
            _meshes.Clear();
            _byName.Clear();
            _boundSignature = 0;
            return false;
        }

        BuildProbeGrid();
        BuildThoraxTable();
        BuildWaistBand();
        return true;
    }

    private static Matrix4x4 ToMatrix(in float3x4 m)
    {
        var r = Matrix4x4.identity;
        r.SetColumn(0, new Vector4(m.c0.x, m.c0.y, m.c0.z, 0f));
        r.SetColumn(1, new Vector4(m.c1.x, m.c1.y, m.c1.z, 0f));
        r.SetColumn(2, new Vector4(m.c2.x, m.c2.y, m.c2.z, 0f));
        r.SetColumn(3, new Vector4(m.c3.x, m.c3.y, m.c3.z, 1f));
        return r;
    }

    private enum Anchor
    {
        Hips, Spine, Spine1, Spine2, Neck, Head,
        ClavL, ClavR, ArmL, ArmR, ElbowL, ElbowR, HandL, HandR,
        BreastL, BreastR, UpLegL, UpLegR, KneeL, KneeR, FootL, FootR, ToeL, ToeR,
        Count
    }

    private static Anchor ClassifyAnchor(string l)
    {
        if (l.Contains("fix") || l.Contains("twist") || l.Contains("ik") || l.Contains("socket") || l.Contains("end")) return Anchor.Count;
        if (l == "leftshoulder" || l.EndsWith("clavicle_l")) return Anchor.ClavL;
        if (l == "rightshoulder" || l.EndsWith("clavicle_r")) return Anchor.ClavR;
        if (l == "leftforearm" || l.EndsWith("lowerarm_l") || l.EndsWith("forearm_l")) return Anchor.ElbowL;
        if (l == "rightforearm" || l.EndsWith("lowerarm_r") || l.EndsWith("forearm_r")) return Anchor.ElbowR;
        if (l == "leftarm" || l.EndsWith("upperarm_l") || l.EndsWith("arm_l")) return Anchor.ArmL;
        if (l == "rightarm" || l.EndsWith("upperarm_r") || l.EndsWith("arm_r")) return Anchor.ArmR;
        if (l == "lefthand" || l.EndsWith("hand_l")) return Anchor.HandL;
        if (l == "righthand" || l.EndsWith("hand_r")) return Anchor.HandR;
        if (l == "spine" || l == "spine_01" || l.EndsWith(":spine")) return Anchor.Spine;
        if (l == "spine1" || l == "spine_02" || l.Contains("waist")) return Anchor.Spine1;
        if (l == "spine2" || l == "spine_03" || l.Contains("chest")) return Anchor.Spine2;
        if (l == "neck" || l == "neck_01" || l.EndsWith(":neck")) return Anchor.Neck;
        if (l == "head" || l.EndsWith(":head") || l.EndsWith("_head")) return Anchor.Head;
        if (l.Contains("leftbreast") || l.EndsWith("breast_l")) return Anchor.BreastL;
        if (l.Contains("rightbreast") || l.EndsWith("breast_r")) return Anchor.BreastR;
        if (l == "hips" || l == "pelvis" || l.EndsWith(":hips")) return Anchor.Hips;
        if (l.Contains("leftupleg") || l.Contains("thigh_l")) return Anchor.UpLegL;
        if (l.Contains("rightupleg") || l.Contains("thigh_r")) return Anchor.UpLegR;
        if (l.Contains("lefttoe") || l.Contains("toe_l")) return Anchor.ToeL;
        if (l.Contains("righttoe") || l.Contains("toe_r")) return Anchor.ToeR;
        if (l == "leftleg" || l.Contains("calf_l") || l.Contains("shin_l") || l.EndsWith("leg_l")) return Anchor.KneeL;
        if (l == "rightleg" || l.Contains("calf_r") || l.Contains("shin_r") || l.EndsWith("leg_r")) return Anchor.KneeR;
        if (l == "leftfoot" || l.EndsWith("foot_l")) return Anchor.FootL;
        if (l == "rightfoot" || l.EndsWith("foot_r")) return Anchor.FootR;
        return Anchor.Count;
    }

    private static Dictionary<int, int> SlotMap(MorphableMesh mm)
    {
        var map = new Dictionary<int, int>(mm.BoneCount);
        for (int s = 0; s < mm.BoneCount; s++)
        {
            int ri = mm.UsedBones[s];
            if (!map.ContainsKey(ri)) map[ri] = s;
        }
        return map;
    }

    private string _canonDiag = "";

    private bool BuildCanonicalSpace(TargetContext ctx, KandraRig rig, KandraRenderer headRenderer)
    {
        _canonDiag = "no rig";
        Transform[] bones = rig.bones;
        var tfToIdx = new Dictionary<Transform, int>(bones.Length);
        var anchorIdx = new int[(int)Anchor.Count];
        for (int a = 0; a < anchorIdx.Length; a++) anchorIdx[a] = -1;
        for (int i = 0; i < bones.Length; i++)
        {
            var t = bones[i];
            if (t == null) continue;
            if (!tfToIdx.ContainsKey(t)) tfToIdx[t] = i;
            string name = (rig.boneNames != null && i < rig.boneNames.Length) ? rig.boneNames[i].ToString() : t.name;
            if (string.IsNullOrEmpty(name)) name = t.name;
            var an = ClassifyAnchor(name.ToLowerInvariant());
            if (an != Anchor.Count && anchorIdx[(int)an] < 0) anchorIdx[(int)an] = i;
        }

        // 1. Reference mesh = the body: the mesh skinned to the most anatomical anchor bones (ties -> most vertices)
        MorphableMesh refMesh = null;
        int bestScore = -1;
        foreach (var mm in _meshes)
        {
            var sm = SlotMap(mm);
            int score = 0;
            for (int a = 0; a < anchorIdx.Length; a++)
                if (anchorIdx[a] >= 0 && sm.ContainsKey(anchorIdx[a])) score++;
            score = score * 1000000 + Mathf.Min(mm.VertCount, 999999);
            if (score > bestScore) { bestScore = score; refMesh = mm; }
        }
        if (refMesh == null) return false;
        _refMesh = refMesh;
        var refSlots = SlotMap(refMesh);

        // 2. Anchor positions in the reference mesh's BIND space (exact rest pose, independent of the idle animation)
        var bindPos = new Vector3[(int)Anchor.Count];
        var hasPos = new bool[(int)Anchor.Count];
        for (int a = 0; a < anchorIdx.Length; a++)
        {
            int ri = anchorIdx[a];
            if (ri < 0) continue;
            if (TryBindPosition(refMesh, refSlots, tfToIdx, bones, ri, out Vector3 p))
            {
                bindPos[a] = p;
                hasPos[a] = true;
            }
        }

        bool Has(Anchor a) => hasPos[(int)a];
        Vector3 P(Anchor a) => bindPos[(int)a];
        {
            int nA = 0, nP = 0;
            for (int a = 0; a < anchorIdx.Length; a++) { if (anchorIdx[a] >= 0) nA++; if (hasPos[a]) nP++; }
            _canonDiag = $"ref='{refMesh.Mesh?.Name}', anchors={nA}/{anchorIdx.Length}, bindPositions={nP}, bones={bones.Length}";
        }

        // 3. Anatomical axes in bind space
        Vector3 rightRaw = Vector3.zero;
        if (Has(Anchor.ArmL) && Has(Anchor.ArmR)) rightRaw += (P(Anchor.ArmR) - P(Anchor.ArmL)).normalized;
        if (Has(Anchor.UpLegL) && Has(Anchor.UpLegR)) rightRaw += (P(Anchor.UpLegR) - P(Anchor.UpLegL)).normalized;
        if (Has(Anchor.ClavL) && Has(Anchor.ClavR)) rightRaw += (P(Anchor.ClavR) - P(Anchor.ClavL)).normalized;
        if (rightRaw.sqrMagnitude < 1e-8f) return false;
        Vector3 right = rightRaw.normalized;

        Vector3 lowC = Has(Anchor.Hips) ? P(Anchor.Hips) : (Has(Anchor.Spine) ? P(Anchor.Spine) : Vector3.zero);
        Vector3 highC = Has(Anchor.Neck) ? P(Anchor.Neck) : (Has(Anchor.Head) ? P(Anchor.Head) : (Has(Anchor.Spine2) ? P(Anchor.Spine2) : lowC));
        if (!(Has(Anchor.Hips) || Has(Anchor.Spine)) || (highC - lowC).sqrMagnitude < 1e-8f) return false;
        Vector3 upRaw = highC - lowC;
        Vector3 up = (upRaw - right * Vector3.Dot(upRaw, right)).normalized;
        Vector3 fwd = Vector3.Cross(right, up).normalized;

        // Anatomical front check: toes point forward; breasts sit in front of the chest spine
        float frontVote = 0f;
        if (Has(Anchor.FootL) && Has(Anchor.ToeL)) frontVote += Vector3.Dot(P(Anchor.ToeL) - P(Anchor.FootL), fwd);
        if (Has(Anchor.FootR) && Has(Anchor.ToeR)) frontVote += Vector3.Dot(P(Anchor.ToeR) - P(Anchor.FootR), fwd);
        if (Mathf.Abs(frontVote) < 1e-5f && Has(Anchor.Spine2))
        {
            if (Has(Anchor.BreastL)) frontVote += Vector3.Dot(P(Anchor.BreastL) - P(Anchor.Spine2), fwd);
            if (Has(Anchor.BreastR)) frontVote += Vector3.Dot(P(Anchor.BreastR) - P(Anchor.Spine2), fwd);
        }
        if (frontVote < 0f) fwd = -fwd;

        // Mid-sagittal origin
        Vector3 midSum = Vector3.zero;
        int midCount = 0;
        void AddMid(Anchor l, Anchor r) { if (Has(l) && Has(r)) { midSum += (P(l) + P(r)) * 0.5f; midCount++; } }
        AddMid(Anchor.ArmL, Anchor.ArmR);
        AddMid(Anchor.UpLegL, Anchor.UpLegR);
        AddMid(Anchor.ClavL, Anchor.ClavR);
        Vector3 origin = lowC;
        if (midCount > 0)
            origin += right * Vector3.Dot(midSum / midCount - lowC, right);

        // 4. Metres per bind unit (bind poses are pristine; BoneTransformEngine never mutates Transforms)
        float scale = 1f;
        {
            int bestSlot = 0;
            float bestW = -1f;
            for (int s2 = 0; s2 < refMesh.BoneCount; s2++)
                if (refMesh.SlotWeight[s2] > bestW) { bestW = refMesh.SlotWeight[s2]; bestSlot = s2; }
            int ri = refMesh.UsedBones[bestSlot];
            if (ri < bones.Length && bones[ri] != null)
            {
                Matrix4x4 skin = bones[ri].localToWorldMatrix * ToMatrix(in refMesh.BindPoses[bestSlot]);
                float det = Mathf.Abs(skin.determinant);
                if (det > 1e-12f && !float.IsNaN(det) && !float.IsInfinity(det))
                    scale = Mathf.Pow(det, 1f / 3f);
            }
            if (scale < 1e-4f || scale > 1e4f) scale = 1f;
        }

        var rot = Matrix4x4.identity;
        rot.SetRow(0, new Vector4(right.x, right.y, right.z, 0f));
        rot.SetRow(1, new Vector4(up.x, up.y, up.z, 0f));
        rot.SetRow(2, new Vector4(fwd.x, fwd.y, fwd.z, 0f));
        Matrix4x4 refToCanon = Matrix4x4.Scale(new Vector3(scale, scale, scale)) * rot * Matrix4x4.Translate(-origin);

        // 5. Canonical anchors, mirror-symmetrized (left == mirror(right) EXACTLY)
        var canon = new Vector3[(int)Anchor.Count];
        for (int a = 0; a < canon.Length; a++)
            if (hasPos[a]) canon[a] = refToCanon.MultiplyPoint3x4(bindPos[a]);

        float asym = 0f;
        void SymPair(Anchor l, Anchor r)
        {
            if (!(Has(l) && Has(r))) return;
            Vector3 L = canon[(int)l], R = canon[(int)r];
            Vector3 mirL = new Vector3(-L.x, L.y, L.z);
            asym = Mathf.Max(asym, (mirL - R).magnitude);
            Vector3 avgR = (R + mirL) * 0.5f;
            if (avgR.x < 0f) avgR.x = -avgR.x;
            canon[(int)r] = avgR;
            canon[(int)l] = new Vector3(-avgR.x, avgR.y, avgR.z);
        }
        SymPair(Anchor.ClavL, Anchor.ClavR);
        SymPair(Anchor.ArmL, Anchor.ArmR);
        SymPair(Anchor.ElbowL, Anchor.ElbowR);
        SymPair(Anchor.HandL, Anchor.HandR);
        SymPair(Anchor.BreastL, Anchor.BreastR);
        SymPair(Anchor.UpLegL, Anchor.UpLegR);
        SymPair(Anchor.KneeL, Anchor.KneeR);
        SymPair(Anchor.FootL, Anchor.FootR);
        SymPair(Anchor.ToeL, Anchor.ToeR);
        foreach (var c in new[] { Anchor.Hips, Anchor.Spine, Anchor.Spine1, Anchor.Spine2, Anchor.Neck, Anchor.Head })
            if (Has(c)) canon[(int)c].x = 0f;

        _hasHips = Has(Anchor.Hips); _hipsPos = _hasHips ? canon[(int)Anchor.Hips] : (Has(Anchor.Spine) ? canon[(int)Anchor.Spine] - Vector3.up * 0.10f : Vector3.zero);
        if (!_hasHips && Has(Anchor.Spine)) _hasHips = true;
        _hasSpine = Has(Anchor.Spine); _spinePos = canon[(int)Anchor.Spine];
        _hasSpine1 = Has(Anchor.Spine1); _spine1Pos = canon[(int)Anchor.Spine1];
        _hasSpine2 = Has(Anchor.Spine2); _spine2Pos = canon[(int)Anchor.Spine2];
        _hasNeck = Has(Anchor.Neck); _neckPos = canon[(int)Anchor.Neck];
        _hasHead = Has(Anchor.Head); _headPos = canon[(int)Anchor.Head];
        _hasClavL = Has(Anchor.ClavL); _clavPosL = canon[(int)Anchor.ClavL];
        _hasClavR = Has(Anchor.ClavR); _clavPosR = canon[(int)Anchor.ClavR];
        _hasArmL = Has(Anchor.ArmL); _armPosL = canon[(int)Anchor.ArmL];
        _hasArmR = Has(Anchor.ArmR); _armPosR = canon[(int)Anchor.ArmR];
        _hasElbowL = Has(Anchor.ElbowL); _elbowPosL = _hasElbowL ? canon[(int)Anchor.ElbowL] : _armPosL - Vector3.right * 0.27f;
        _hasElbowR = Has(Anchor.ElbowR); _elbowPosR = _hasElbowR ? canon[(int)Anchor.ElbowR] : _armPosR + Vector3.right * 0.27f;
        _hasHandL = Has(Anchor.HandL); _handPosL = canon[(int)Anchor.HandL];
        _hasHandR = Has(Anchor.HandR); _handPosR = canon[(int)Anchor.HandR];
        _hasBreastL = Has(Anchor.BreastL); _breastPosL = canon[(int)Anchor.BreastL];
        _hasBreastR = Has(Anchor.BreastR); _breastPosR = canon[(int)Anchor.BreastR];
        _hasUpLegs = Has(Anchor.UpLegL) && Has(Anchor.UpLegR); _upLegPosL = canon[(int)Anchor.UpLegL]; _upLegPosR = canon[(int)Anchor.UpLegR];
        _hasKnees = Has(Anchor.KneeL) && Has(Anchor.KneeR); _kneePosL = canon[(int)Anchor.KneeL]; _kneePosR = canon[(int)Anchor.KneeR];
        _hasFeet = Has(Anchor.FootL) && Has(Anchor.FootR); _footPosL = canon[(int)Anchor.FootL]; _footPosR = canon[(int)Anchor.FootR];
        _rigRight = Vector3.right;
        _rigUp = Vector3.up;
        _rigForward = Vector3.forward;

        // 6. Canonical vertex data for every bound mesh (clothing mapped into the body's bind space via a shared bone)
        _refToCanon = refToCanon;
        _refSlots = refSlots;
        _canonScale = scale;
        foreach (var mm in _meshes)
            PrepareMeshCanonical(mm, refMesh, refSlots, refToCanon, bones, scale);

        // 7. Head <-> Body neck seam points, then per-vertex seam protection
        BuildSeamPoints(headRenderer, refMesh, refSlots, refToCanon, bones, scale);
        foreach (var mm in _meshes)
            ComputeSeamProtect(mm);

        float yArm = (_armPosL.y + _armPosR.y) * 0.5f;
        float yHJ = (_upLegPosL.y + _upLegPosR.y) * 0.5f;
        Plugin.Log.LogInfo(
            $"[BodyMorph] Bound {_meshes.Count} body/clothing mesh(es) in symmetric bind space (ref='{refMesh.Mesh.Name}', " +
            $"scale={scale:F4} m/unit, anchorAsym={asym * 1000f:F1} mm, seamPts={_seamPoints.Length}, " +
            $"hipJoint->shoulder={(yArm - yHJ):F3} m, spine2={(_hasSpine2 ? (_spine2Pos.y - yHJ).ToString("F3") : "n/a")} m, " +
            $"neck={(_hasNeck ? (_neckPos.y - yHJ).ToString("F3") : "n/a")} m, halfShoulder={Mathf.Abs(_armPosR.x):F3} m, " +
            $"arms={_hasArmL && _hasArmR}, breasts={_hasBreastL && _hasBreastR}, hips={_hasHips}).");
        return true;
    }

    private static void PrepareMeshCanonical(MorphableMesh mm, MorphableMesh refMesh, Dictionary<int, int> refSlots,
        Matrix4x4 refToCanon, Transform[] bones, float scale)
    {
        mm.MeshToRef = mm == refMesh ? Matrix4x4.identity : ComputeMeshToRef(mm, refMesh, refSlots, bones);
        Matrix4x4 toCanon = refToCanon * mm.MeshToRef;
        Matrix4x4 canonToMesh = toCanon.inverse;
        Matrix4x4 normalMat = canonToMesh.transpose;
        mm.CanonToMesh = canonToMesh;
        for (int i = 0; i < mm.VertCount; i++)
        {
            mm.CanonPositions[i] = toCanon.MultiplyPoint3x4(mm.BasePositions[i]);
            Vector3 n = normalMat.MultiplyVector(mm.BaseNormals[i]);
            mm.CanonNormals[i] = n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
        }
        float mmDet = Mathf.Abs(toCanon.determinant);
        float mmScale = (mmDet > 1e-12f && !float.IsNaN(mmDet) && !float.IsInfinity(mmDet)) ? Mathf.Pow(mmDet, 1f / 3f) : scale;
        BuildWelds(mm, 0.00002f / Mathf.Clamp(mmScale, 1e-4f, 1e4f));
    }

    private static bool TryBindPosition(MorphableMesh mesh, Dictionary<int, int> slots, Dictionary<Transform, int> tfToIdx, Transform[] bones, int rigIdx, out Vector3 pos)
    {
        pos = Vector3.zero;
        if (slots.TryGetValue(rigIdx, out int slot))
        {
            pos = ToMatrix(in mesh.BindPoses[slot]).inverse.MultiplyPoint3x4(Vector3.zero);
            return true;
        }

        // Bone not skinned by this mesh: express it relative to its nearest skinned ancestor (local offsets are rigid)
        var t = rigIdx < bones.Length ? bones[rigIdx] : null;
        if (t == null) return false;
        var a = t.parent;
        int guard = 0;
        while (a != null && guard++ < 64)
        {
            if (tfToIdx.TryGetValue(a, out int ai) && slots.TryGetValue(ai, out int aslot))
            {
                Vector3 local = a.InverseTransformPoint(t.position);
                pos = ToMatrix(in mesh.BindPoses[aslot]).inverse.MultiplyPoint3x4(local);
                return true;
            }
            a = a.parent;
        }
        return false;
    }

    private static Matrix4x4 ComputeMeshToRef(MorphableMesh mm, MorphableMesh refMesh, Dictionary<int, int> refSlots, Transform[] bones)
    {
        // Same skeleton, different mesh spaces: X = inv(BP_ref[b]) * BP_m[b] for any shared bone b
        int bestSlot = -1;
        float bestW = -1f;
        for (int s = 0; s < mm.BoneCount; s++)
        {
            if (!refSlots.ContainsKey(mm.UsedBones[s])) continue;
            if (mm.SlotWeight[s] > bestW) { bestW = mm.SlotWeight[s]; bestSlot = s; }
        }
        if (bestSlot >= 0)
        {
            int refSlot = refSlots[mm.UsedBones[bestSlot]];
            return ToMatrix(in refMesh.BindPoses[refSlot]).inverse * ToMatrix(in mm.BindPoses[bestSlot]);
        }

        // Fallback: go through the current world pose of each mesh's dominant bone
        int ms = 0; float mw = -1f;
        for (int s = 0; s < mm.BoneCount; s++) if (mm.SlotWeight[s] > mw) { mw = mm.SlotWeight[s]; ms = s; }
        int rs = 0; float rw = -1f;
        for (int s = 0; s < refMesh.BoneCount; s++) if (refMesh.SlotWeight[s] > rw) { rw = refMesh.SlotWeight[s]; rs = s; }
        var mb = mm.UsedBones[ms] < bones.Length ? bones[mm.UsedBones[ms]] : null;
        var rb = refMesh.UsedBones[rs] < bones.Length ? bones[refMesh.UsedBones[rs]] : null;
        if (mb == null || rb == null) return Matrix4x4.identity;
        Matrix4x4 mWorld = mb.localToWorldMatrix * ToMatrix(in mm.BindPoses[ms]);
        Matrix4x4 rWorld = rb.localToWorldMatrix * ToMatrix(in refMesh.BindPoses[rs]);
        return rWorld.inverse * mWorld;
    }

    private static void BuildWelds(MorphableMesh mm, float quant)
    {
        int vc = mm.VertCount;
        mm.WeldId = new int[vc];
        var map = new Dictionary<(int, int, int), int>(vc);
        float inv = 1f / Mathf.Max(quant, 1e-9f);
        int next = 0;
        for (int i = 0; i < vc; i++)
        {
            Vector3 p = mm.BasePositions[i];
            var key = (Mathf.RoundToInt(p.x * inv), Mathf.RoundToInt(p.y * inv), Mathf.RoundToInt(p.z * inv));
            if (!map.TryGetValue(key, out int id))
            {
                id = next++;
                map[key] = id;
            }
            mm.WeldId[i] = id;
        }
        mm.WeldCount = next;
        mm.BaseWeldAccum = new Vector3[next];
        int triCount = mm.Indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int a = mm.Indices[t * 3], b = mm.Indices[t * 3 + 1], c = mm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            Vector3 fn = Vector3.Cross(mm.BasePositions[b] - mm.BasePositions[a], mm.BasePositions[c] - mm.BasePositions[a]);
            int wa = mm.WeldId[a], wb = mm.WeldId[b], wc = mm.WeldId[c];
            mm.BaseWeldAccum[wa] += fn;
            if (wb != wa) mm.BaseWeldAccum[wb] += fn;
            if (wc != wa && wc != wb) mm.BaseWeldAccum[wc] += fn;
        }
    }

    private void BuildSeamPoints(KandraRenderer headRenderer, MorphableMesh refMesh, Dictionary<int, int> refSlots, Matrix4x4 refToCanon, Transform[] bones, float scale)
    {
        var seams = new List<Vector3>(256);

        // Spatial hash of the body's canonical vertices (2 cm cells)
        const float cell = 0.02f;
        var hash = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < refMesh.VertCount; i++)
        {
            Vector3 p = refMesh.CanonPositions[i];
            var key = (Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell));
            if (!hash.TryGetValue(key, out var list)) { list = new List<int>(8); hash[key] = list; }
            list.Add(i);
        }
        float NearestBody(Vector3 q)
        {
            int cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            float best = float.MaxValue;
            for (int x = cx - 1; x <= cx + 1; x++)
            for (int y = cy - 1; y <= cy + 1; y++)
            for (int z = cz - 1; z <= cz + 1; z++)
            {
                if (!hash.TryGetValue((x, y, z), out var list)) continue;
                foreach (int i in list)
                {
                    float d = (refMesh.CanonPositions[i] - q).sqrMagnitude;
                    if (d < best) best = d;
                }
            }
            return best == float.MaxValue ? float.MaxValue : Mathf.Sqrt(best);
        }

        // A. Exact seam: open-boundary vertices of the HEAD mesh that coincide with body vertices
        try
        {
            var mgr = KandraRendererManager.Instance;
            var headMesh = headRenderer != null ? headRenderer.rendererData.mesh : null;
            if (mgr != null && headMesh != null && headRenderer.rendererData.bones != null)
            {
                var head = LoadMorphableMesh(mgr, headRenderer, headMesh);
                if (head != null)
                {
                    head.MeshToRef = ComputeMeshToRef(head, refMesh, refSlots, bones);
                    Matrix4x4 headToCanon = refToCanon * head.MeshToRef;
                    float hDet = Mathf.Abs(headToCanon.determinant);
                    float hScale = (hDet > 1e-12f && !float.IsNaN(hDet) && !float.IsInfinity(hDet)) ? Mathf.Pow(hDet, 1f / 3f) : scale;
                    BuildWelds(head, 0.00002f / Mathf.Clamp(hScale, 1e-4f, 1e4f));
                    var edgeCount = new Dictionary<long, int>(head.Indices.Length);
                    int triCount = head.Indices.Length / 3;
                    for (int t = 0; t < triCount; t++)
                    {
                        int a = head.WeldId[head.Indices[t * 3]];
                        int b = head.WeldId[head.Indices[t * 3 + 1]];
                        int c = head.WeldId[head.Indices[t * 3 + 2]];
                        AddWeldEdge(edgeCount, a, b);
                        AddWeldEdge(edgeCount, b, c);
                        AddWeldEdge(edgeCount, c, a);
                    }
                    var boundaryWeld = new bool[head.WeldCount];
                    foreach (var kv in edgeCount)
                    {
                        if (kv.Value != 1) continue;
                        boundaryWeld[(int)(kv.Key >> 32)] = true;
                        boundaryWeld[(int)(kv.Key & 0xFFFFFFFF)] = true;
                    }
                    var seen = new bool[head.WeldCount];
                    for (int i = 0; i < head.VertCount; i++)
                    {
                        int w = head.WeldId[i];
                        if (!boundaryWeld[w] || seen[w]) continue;
                        seen[w] = true;
                        Vector3 q = headToCanon.MultiplyPoint3x4(head.BasePositions[i]);
                        if (NearestBody(q) <= 0.015f) seams.Add(q);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[BodyMorph] Head seam scan skipped: {ex.Message}");
        }

        // B. Fallback: the body's own open collar ring around the neck
        if (seams.Count < 8)
        {
            seams.Clear();
            var edgeCount = new Dictionary<long, int>(refMesh.Indices.Length);
            int triCount = refMesh.Indices.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                int a = refMesh.WeldId[refMesh.Indices[t * 3]];
                int b = refMesh.WeldId[refMesh.Indices[t * 3 + 1]];
                int c = refMesh.WeldId[refMesh.Indices[t * 3 + 2]];
                AddWeldEdge(edgeCount, a, b);
                AddWeldEdge(edgeCount, b, c);
                AddWeldEdge(edgeCount, c, a);
            }
            var boundaryWeld = new bool[refMesh.WeldCount];
            foreach (var kv in edgeCount)
            {
                if (kv.Value != 1) continue;
                boundaryWeld[(int)(kv.Key >> 32)] = true;
                boundaryWeld[(int)(kv.Key & 0xFFFFFFFF)] = true;
            }
            Vector3 neckRef = _hasNeck ? _neckPos : (_hasHead ? _headPos : _spine2Pos + Vector3.up * 0.2f);
            var seen = new bool[refMesh.WeldCount];
            for (int i = 0; i < refMesh.VertCount; i++)
            {
                int w = refMesh.WeldId[i];
                if (!boundaryWeld[w] || seen[w]) continue;
                seen[w] = true;
                Vector3 p = refMesh.CanonPositions[i];
                if (p.y > neckRef.y - 0.03f && (p - neckRef).magnitude < 0.18f)
                    seams.Add(p);
            }
        }

        _seamPoints = seams.ToArray();
    }

    private static void AddWeldEdge(Dictionary<long, int> map, int a, int b)
    {
        if (a == b) return;
        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        map[key] = map.TryGetValue(key, out int c) ? c + 1 : 1;
    }

    private void ComputeSeamProtect(MorphableMesh mm)
    {
        int vc = mm.VertCount;
        mm.SeamProtect = new float[vc];
        for (int i = 0; i < vc; i++) mm.SeamProtect[i] = 1f;
        if (_seamPoints.Length == 0) return;

        Vector3 min = _seamPoints[0], max = _seamPoints[0];
        foreach (var p in _seamPoints) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        Vector3 pad = new Vector3(SeamOuter, SeamOuter, SeamOuter);
        min -= pad; max += pad;

        float outerSq = SeamOuter * SeamOuter;
        for (int i = 0; i < vc; i++)
        {
            Vector3 p = mm.CanonPositions[i];
            if (p.x < min.x || p.y < min.y || p.z < min.z || p.x > max.x || p.y > max.y || p.z > max.z) continue;
            float best = outerSq;
            for (int s = 0; s < _seamPoints.Length; s++)
            {
                float d = (_seamPoints[s] - p).sqrMagnitude;
                if (d < best) best = d;
            }
            if (best < outerSq)
                mm.SeamProtect[i] = SmoothStep(SeamInner, SeamOuter, Mathf.Sqrt(best));
        }
    }

    private static MorphableMesh LoadMorphableMesh(KandraRendererManager mgr, KandraRenderer r, KandraMesh mesh)
    {
        try
        {
            r.EnsureInitialized();

            var rig = r.rendererData.rig;
            var usedBones = r.rendererData.bones;
            if (rig == null || rig.bones == null || usedBones == null) return null;

            var data = KandraMeshBlob.Load(mesh);
            if (data == null) return null;
            int vc = mesh.vertexCount;
            int bpCount = mesh.bindposesCount;
            int boneCount = Mathf.Min(bpCount, usedBones.Length);
            if (vc <= 0 || boneCount <= 0) return null;

            var mm = new MorphableMesh
            {
                Renderer = r,
                Mesh = mesh,
                VertCount = vc,
                BasePositions = new Vector3[vc],
                BaseNormals = new Vector3[vc],
                BaseTangents = new Vector3[vc],
                MorphDeltas = new Vector3[vc],
                NormalNeutral = new Vector3[vc],
                FinalPositions = new Vector3[vc],
                FinalNormals = new Vector3[vc],
                Indices = new ushort[data.Indices.Length],
                BoneWeights = new PackedBonesWeights[vc],
                BindPoses = new float3x4[bpCount],
                UsedBones = new ushort[boneCount],
                BoneCount = boneCount,
                SlotWeight = new float[boneCount],
                CanonPositions = new Vector3[vc],
                CanonNormals = new Vector3[vc],
                ArmBoneWeight = new float[vc],
                ArmWeightL = new float[vc],
                ArmWeightR = new float[vc],
                LegWeightL = new float[vc],
                LegWeightR = new float[vc],
                WaistWeightLo = new float[vc],
                WaistWeightMid = new float[vc],
                UpperArmWeightL = new float[vc],
                UpperArmWeightR = new float[vc],
                ForearmWeightL = new float[vc],
                ForearmWeightR = new float[vc],
                ThighWeightL = new float[vc],
                ThighWeightR = new float[vc],
                CalfWeightL = new float[vc],
                CalfWeightR = new float[vc],
                VertDirty = new bool[vc]
            };

            for (int i = 0; i < vc; i++)
            {
                CompressedVertex cv = data.Vertices[i];
                Vector3 p = cv.Pos();
                Vector3 n = cv.Nrm();
                Vector3 t = cv.Tan();
                mm.BasePositions[i] = new Vector3(p.x, p.y, p.z);
                mm.BaseNormals[i] = new Vector3(n.x, n.y, n.z).normalized;
                mm.BaseTangents[i] = new Vector3(t.x, t.y, t.z).normalized;
                mm.FinalPositions[i] = mm.BasePositions[i];
                mm.FinalNormals[i] = mm.BaseNormals[i];
                mm.BoneWeights[i] = data.BoneWeights[i];
            }

            for (int b = 0; b < bpCount; b++)
                mm.BindPoses[b] = data.BindPoses[b];
            for (uint i = 0; i < data.Indices.Length; i++)
                mm.Indices[i] = data.Indices[i];
            for (int b = 0; b < boneCount; b++)
                mm.UsedBones[b] = usedBones[b];

            var isArmL = new bool[boneCount];
            var isArmR = new bool[boneCount];
            var isLegL = new bool[boneCount];
            var isLegR = new bool[boneCount];
            var isWaistLo = new bool[boneCount];
            var isWaistMid = new bool[boneCount];
            var isUArmL = new bool[boneCount];
            var isUArmR = new bool[boneCount];
            var isFArmL = new bool[boneCount];
            var isFArmR = new bool[boneCount];
            var isThighL = new bool[boneCount];
            var isThighR = new bool[boneCount];
            var isCalfL = new bool[boneCount];
            var isCalfR = new bool[boneCount];
            for (int b = 0; b < boneCount; b++)
            {
                ushort rigIdx = usedBones[b];
                if (rigIdx >= rig.bones.Length || rig.bones[rigIdx] == null) continue;

                string bName = (rig.boneNames != null && rigIdx < rig.boneNames.Length)
                    ? rig.boneNames[rigIdx].ToString()
                    : rig.bones[rigIdx].name;
                string bl = (bName ?? "").ToLowerInvariant();
                bool sideL = bl.Contains("left") || bl.EndsWith("_l") || bl.Contains("_l_");
                bool sideR = bl.Contains("right") || bl.EndsWith("_r") || bl.Contains("_r_");
                if (BoneTransformEngine.IsUpperArmBoneName(bName, out bool uaLeft))
                {
                    if (uaLeft) isUArmL[b] = true; else isUArmR[b] = true;
                }
                if (BoneTransformEngine.IsForearmBoneName(bName, out bool faLeft))
                {
                    if (faLeft) isFArmL[b] = true; else isFArmR[b] = true;
                }
                if (BoneTransformEngine.IsThighBoneName(bName, out bool thLeft))
                {
                    if (thLeft) isThighL[b] = true; else isThighR[b] = true;
                }
                if (BoneTransformEngine.IsCalfBoneName(bName, out bool cfLeft))
                {
                    if (cfLeft) isCalfL[b] = true; else isCalfR[b] = true;
                }
                if (BoneTransformEngine.IsWaistBoneName(bName))
                {
                    if (bl == "spine1" || bl == "spine_02" || bl.Contains("waist")) isWaistMid[b] = true;
                    else isWaistLo[b] = true;
                }

                if (bl.Contains("upperarm") || bl.Contains("forearm") || bl.Contains("lowerarm") ||
                    bl.Contains("leftarm") || bl.Contains("rightarm") || bl.EndsWith("arm_l") || bl.EndsWith("arm_r") ||
                    bl.Contains("hand") || bl.Contains("elbow") || bl.Contains("wrist"))
                {
                    if (sideL) isArmL[b] = true;
                    else if (sideR) isArmR[b] = true;
                }
                else if (bl.Contains("upleg") || bl.Contains("thigh") || bl.Contains("calf") || bl.Contains("shin") ||
                         bl.Contains("leftleg") || bl.Contains("rightleg") || bl.EndsWith("leg_l") || bl.EndsWith("leg_r") ||
                         bl.Contains("knee") || bl.Contains("foot") || bl.Contains("toe"))
                {
                    if (sideL) isLegL[b] = true;
                    else if (sideR) isLegR[b] = true;
                }
            }

            for (int i = 0; i < vc; i++)
            {
                PackedBonesWeights bw = mm.BoneWeights[i];
                float aL = 0f, aR = 0f, lL = 0f, lR = 0f, wLo = 0f, wMid = 0f, uaL = 0f, uaR = 0f, faL = 0f, faR = 0f, thL = 0f, thR = 0f, cfL = 0f, cfR = 0f;
                void Accum(int idx, float wt)
                {
                    if (idx < 0 || idx >= boneCount || wt <= 0f) return;
                    mm.SlotWeight[idx] += wt;
                    if (isWaistLo[idx]) wLo += wt;
                    if (isWaistMid[idx]) wMid += wt;
                    if (isUArmL[idx]) uaL += wt;
                    if (isUArmR[idx]) uaR += wt;
                    if (isFArmL[idx]) faL += wt;
                    if (isFArmR[idx]) faR += wt;
                    if (isThighL[idx]) thL += wt;
                    if (isThighR[idx]) thR += wt;
                    if (isCalfL[idx]) cfL += wt;
                    if (isCalfR[idx]) cfR += wt;
                    if (isArmL[idx]) aL += wt;
                    if (isArmR[idx]) aR += wt;
                    if (isLegL[idx]) lL += wt;
                    if (isLegR[idx]) lR += wt;
                }
                Accum(bw.I0(), bw.W0());
                Accum(bw.I1(), bw.W1());
                Accum(bw.I2(), bw.W2());
                Accum(bw.I3(), bw.W3());
                mm.ArmWeightL[i] = aL;
                mm.ArmWeightR[i] = aR;
                mm.ArmBoneWeight[i] = aL + aR;
                mm.LegWeightL[i] = lL;
                mm.LegWeightR[i] = lR;
                mm.WaistWeightLo[i] = wLo;
                mm.WaistWeightMid[i] = wMid;
                mm.UpperArmWeightL[i] = uaL;
                mm.UpperArmWeightR[i] = uaR;
                mm.ForearmWeightL[i] = faL;
                mm.ForearmWeightR[i] = faR;
                mm.ThighWeightL[i] = thL;
                mm.ThighWeightR[i] = thR;
                mm.CalfWeightL[i] = cfL;
                mm.CalfWeightR[i] = cfR;
            }

            return mm;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[BodyMorph] Failed loading '{mesh?.Name}': {ex.Message}");
            return null;
        }
    }
}
