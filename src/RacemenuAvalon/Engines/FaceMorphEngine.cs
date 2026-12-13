using System;
using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Character.Features;
using Awaken.Utility.Maths;
using RacemenuAvalon.Core;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public enum FaceSliderCategory
{
    Face,
    Brow,
    Eyes,
    Nose,
    CheeksAndEars,
    Mouth,
    JawAndChin
}

public sealed class FaceSliderDef
{
    public string Id;
    public string DisplayName;
    public FaceSliderCategory Category;
    public float Min = -1.0f;
    public float Max = 1.0f;
}

/// <summary>
/// Precision parametric 3D facial vertex morphing engine for Kandra meshes (v1.18.0).
/// Deforms Head skin, Eyeballs, Eyebrows, Eyelashes, Teeth, Beard, and Hairline in a mirror-symmetric
/// canonical bind-pose space derived from the rig's own bind poses and measured directly from the character's
/// live eyeball, nose, lip, chin, cheekbone, jaw, and ear geometry.
/// Composes cleanly with SculptEngine head sculpts and locks the Head/Body neck seam so zero gap can form.
/// </summary>
public sealed unsafe class FaceMorphEngine
{
    public const string BrowSkinFollowId = "brow_skin_follow";

    /// <summary>Stored offset (-1..1, missing = 0) -> skin follow fraction 0..1 (default 50%).</summary>
    public static float BrowSkinFollowFromStored(float stored) => Mathf.Clamp01(0.5f + 0.5f * stored);
    public static float BrowSkinFollowToStored(float follow) => Mathf.Clamp(follow * 2f - 1f, -1f, 1f);

    public static readonly FaceSliderDef[] SliderCatalog =
    {
        // 1. Face & Head
        new FaceSliderDef { Id = "face_width", DisplayName = "Face Width", Category = FaceSliderCategory.Face },
        new FaceSliderDef { Id = "face_length", DisplayName = "Face Length", Category = FaceSliderCategory.Face },
        new FaceSliderDef { Id = "forehead_height", DisplayName = "Forehead Height", Category = FaceSliderCategory.Face },
        new FaceSliderDef { Id = "forehead_depth", DisplayName = "Forehead Depth", Category = FaceSliderCategory.Face },
        new FaceSliderDef { Id = "temple_width", DisplayName = "Temple Width", Category = FaceSliderCategory.Face },
        new FaceSliderDef { Id = "cranium_size", DisplayName = "Cranium / Skull Size", Category = FaceSliderCategory.Face },

        // 2. Brows
        new FaceSliderDef { Id = "brow_height", DisplayName = "Brow Height", Category = FaceSliderCategory.Brow },
        new FaceSliderDef { Id = "brow_depth", DisplayName = "Brow Ridge Depth", Category = FaceSliderCategory.Brow },
        new FaceSliderDef { Id = "brow_width", DisplayName = "Brow Spacing", Category = FaceSliderCategory.Brow },
        new FaceSliderDef { Id = "brow_arch", DisplayName = "Brow Arch", Category = FaceSliderCategory.Brow },
        new FaceSliderDef { Id = "brow_tilt", DisplayName = "Brow Angle / Furrow", Category = FaceSliderCategory.Brow },
        // Not a shape: how much of the brow's soft tissue moves with the eyebrow hair (stored as offset, 0 = 50%)
        new FaceSliderDef { Id = BrowSkinFollowId, DisplayName = "Brow Skin Follow", Category = FaceSliderCategory.Brow },

        // 3. Eyes
        new FaceSliderDef { Id = "eye_size", DisplayName = "Eye Size", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_width", DisplayName = "Eye Width", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_height", DisplayName = "Eye Opening / Height", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_spacing", DisplayName = "Eye Spacing", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_vert_pos", DisplayName = "Eye Vertical Position", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_depth", DisplayName = "Eye Depth", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_socket_depth", DisplayName = "Eye Socket Depth", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eye_tilt", DisplayName = "Eye Tilt (Canthal)", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eyelid_upper", DisplayName = "Upper Eyelid / Hood", Category = FaceSliderCategory.Eyes },
        new FaceSliderDef { Id = "eyelid_lower", DisplayName = "Lower Eyelid / Under-Eye", Category = FaceSliderCategory.Eyes },

        // 4. Nose
        new FaceSliderDef { Id = "nose_length", DisplayName = "Nose Length", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_height", DisplayName = "Nose Vertical Position", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_depth", DisplayName = "Nose Projection / Depth", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_width", DisplayName = "Nose Width", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_bridge_width", DisplayName = "Nose Bridge Width", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_bridge_depth", DisplayName = "Nose Bridge Depth", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_ridge_curve", DisplayName = "Nose Bridge Curve (Hump)", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_tip_height", DisplayName = "Nose Tip Upturn", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_tip_size", DisplayName = "Nose Tip Size", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nose_tip_depth", DisplayName = "Nose Tip Projection", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nostril_width", DisplayName = "Nostril Width", Category = FaceSliderCategory.Nose },
        new FaceSliderDef { Id = "nostril_height", DisplayName = "Nostril Height", Category = FaceSliderCategory.Nose },

        // 5. Cheeks & Ears
        new FaceSliderDef { Id = "cheekbone_height", DisplayName = "Cheekbone Height", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "cheekbone_width", DisplayName = "Cheekbone Width", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "cheekbone_depth", DisplayName = "Cheekbone Prominence", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "cheek_fullness", DisplayName = "Cheek Fullness / Hollow", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "ear_size", DisplayName = "Ear Size", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "ear_protrusion", DisplayName = "Ear Outward Angle", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "ear_height", DisplayName = "Ear Vertical Position", Category = FaceSliderCategory.CheeksAndEars },
        new FaceSliderDef { Id = "ear_point", DisplayName = "Ear Tip Point (Elven)", Category = FaceSliderCategory.CheeksAndEars },

        // 6. Mouth & Lips
        new FaceSliderDef { Id = "mouth_height", DisplayName = "Mouth Vertical Position", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "mouth_width", DisplayName = "Mouth Width", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "mouth_depth", DisplayName = "Mouth Projection / Depth", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "mouth_corner_height", DisplayName = "Mouth Corner Tilt", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "lip_upper_fullness", DisplayName = "Upper Lip Fullness", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "lip_lower_fullness", DisplayName = "Lower Lip Fullness", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "lip_thickness", DisplayName = "Lip Thickness", Category = FaceSliderCategory.Mouth },
        new FaceSliderDef { Id = "mouth_pout", DisplayName = "Lip Pout / Protrusion", Category = FaceSliderCategory.Mouth },

        // 7. Jaw & Chin
        new FaceSliderDef { Id = "jaw_width", DisplayName = "Jaw Width", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "jaw_height", DisplayName = "Jaw Angle Drop", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "jaw_depth", DisplayName = "Jaw Depth", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "jaw_definition", DisplayName = "Jawline Sharpness", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "chin_height", DisplayName = "Chin Length", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "chin_width", DisplayName = "Chin Width", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "chin_depth", DisplayName = "Chin Projection", Category = FaceSliderCategory.JawAndChin },
        new FaceSliderDef { Id = "chin_cleft", DisplayName = "Chin Cleft", Category = FaceSliderCategory.JawAndChin },
    };

    private enum VertKind : byte
    {
        Skin = 0,
        Eye = 1,
        Eyebrow = 2,
        Eyelash = 3,
        Teeth = 4,
        Beard = 5,
        Hair = 6
    }

    private sealed class FaceMeshData
    {
        public KandraRenderer Renderer;
        public KandraMesh Mesh;
        public int VertCount;
        public bool IsPrimaryHead;
        public Vector3[] BasePositions;
        public Vector3[] BaseNormals;
        public Vector3[] BaseTangents;
        public Vector3[] MorphDeltas;
        public Vector3[] FinalPositions;
        public Vector3[] FinalNormals;
        public Vector3[] FinalTangents;    // tangents rotated with the normals (HDRP normal maps stay orthogonal to the bent surface)
        public ushort[] Indices;
        public float3x4[] BindPoses;
        public ushort[] UsedBones;
        public int BoneCount;
        public float[] SlotWeight;
        public PackedBonesWeights[] Weights;   // per vertex (companion meshes only)
        // Hair / beard on their own (physics) strand bones: canonical displacement -> bind-space displacement through the
        // vertex's CURRENT skinning, so its on-screen motion matches the skin's (null = plain CanonToMesh is exact)
        public Matrix4x4[] PoseFixSlot;        // per bone slot, single-bone fast path

        public Vector3[] CanonPositions;
        public Vector3[] CanonNormals;
        public Vector3[] MaskNormals;      // normals the slider masks read: head skin = welded + smoothed (never flip across creases)
        public Vector3[] CanonDisp;        // runtime scratch: canonical displacement before seam protection
        public int[] FollowIdx;            // lash / beard / hair vertex -> head skin vertex it rides on (-1 = none)
        public float[] FollowW;            // 0..1 blend towards that skin vertex's displacement
        // Hair resting on the skin (scalp caps, fringe roots): follow the skin TRIANGLE under it (barycentric) and keep
        // its bind clearance, so bulging skin never pokes through a cap between cap vertices. -1 = vertex follow only.
        public int[] FollowTri;            // first index into head Indices
        public Vector3[] FollowBary;
        public float[] FollowOff;          // bind clearance above that triangle (canonical metres, > 0)
        public Matrix4x4 CanonToMesh;

        public VertKind[] Kinds;
        public float[] SeamProtect;
        public int[] WeldId;
        public Vector3[] BaseWeldAccum;
        public int WeldCount;
        public bool[] VertDirty;
        public bool[] NormAffectedScratch;
        public Vector3[] NormAccumScratch;
        public bool HasUploadedNonZero;

        // Brow rig (bind-time, see BuildBrowRig). Null when the mesh has no vertex inside the brow footprint.
        public float[] BrowW;          // static in-plane weight: 1 over the whole eyebrow shell footprint, ramps on skin only
        public float[] BrowWD;         // static Brow Ridge Depth weight (softer lid hold; depth-only so the shell may bend in Z)
        public float[] BrowSlide;      // 0..1: how much the vertex is conformed to the front skin surface while it slides
        public float[] BrowCarry;      // skin only: 1 under the shell, fades up the forehead / sideways, 0 from the upper-lid crease down
        public float[] BrowLX, BrowLY; // runtime scratch: local in-plane displacement (x outward-positive), before fold scaling
        public Vector3[] BrowDisp;     // runtime scratch: final canonical brow displacement
        public bool BrowDispValid;
        // Eyebrow-shell -> skin attachment (same mesh only): clearance guard against any slider / sculpt sinking the shell
        public int[] BrowAttachTri;    // first index into Indices of the skin triangle under the shell vertex, -1 = none
        public Vector3[] BrowAttachBary;
        public float[] BrowAttachOff;  // signed bind-pose offset along that triangle's normal (mesh units)
    }

    private struct ActiveFaceParams
    {
        public float FaceWidth, FaceLength, ForeheadHeight, ForeheadDepth, TempleWidth, CraniumSize;
        public float BrowHeight, BrowDepth, BrowWidth, BrowArch, BrowTilt;
        public float BrowSkinFollow; // 0..1: share of the brow's in-plane motion carried by the skin under it
        public float EyeSize, EyeWidth, EyeHeight, EyeSpacing, EyeVertPos, EyeDepth, EyeSocketDepth, EyeTilt, EyelidUpper, EyelidLower;
        public float NoseLength, NoseHeight, NoseDepth, NoseWidth, NoseBridgeWidth, NoseBridgeDepth, NoseRidgeCurve, NoseTipHeight, NoseTipSize, NoseTipDepth, NostrilWidth, NostrilHeight;
        public float CheekboneHeight, CheekboneWidth, CheekboneDepth, CheekFullness;
        public float EarSize, EarProtrusion, EarHeight, EarPoint;
        public float MouthHeight, MouthWidth, MouthDepth, MouthCornerHeight, LipUpperFullness, LipLowerFullness, LipThickness, MouthPout;
        public float JawWidth, JawHeight, JawDepth, JawDefinition, ChinHeight, ChinWidth, ChinDepth, ChinCleft;
        public bool AnyActive;
        public bool AnyNonBrow;
        public bool AnyBrow;
    }

    /// <summary>
    /// Non-brow rigid reference for the eyebrow footprint: a clamped-stretch affine map in the local brow frame
    /// (x outward-positive, u = |x| - shell centre X, v = y - shell centre Y), shared by both sides (mirror-symmetric).
    /// </summary>
    private struct BrowRef
    {
        public Vector3 T, Au, Av;
    }

    private readonly List<FaceMeshData> _meshes = new List<FaceMeshData>();
    private readonly Dictionary<string, FaceMeshData> _byName = new Dictionary<string, FaceMeshData>(StringComparer.Ordinal);
    private readonly Dictionary<int, FaceMeshData> _sessionTouched = new Dictionary<int, FaceMeshData>();

    private GameObject _boundRoot;
    private KandraRig _boundRig;
    private int _boundSignature;
    private FaceMeshData _headMesh;

    // Measured canonical facial landmarks (metres, X = right, Y = up, Z = front, X=0 on mid-sagittal plane)
    private Vector3 _eyeL, _eyeR, _eyeMid;
    private float _eyeHalfSpan = 0.031f;
    private float _eyeRadius = 0.012f;

    private Vector3 _noseTip, _noseBridge, _noseBase;
    private Vector3 _mouthCenter;
    private float _upperLipY, _lowerLipY, _mouthHalfW = 0.025f;
    private Vector3 _chinTip;
    private float _chinBottomY;
    private float _browY, _browZ, _browMinY, _browMaxY, _browInnerX, _browOuterX, _browTopY;

    // ---- Brow rig (measured from the real eyebrow shell; built in BuildBrowRig after the landmarks) ----
    // Tainted Grail eyebrows are a hair-shader shell SUBMESH of the head (EyebrowFeature only swaps its _DiffuseMap): on the
    // male CC head it is 2 x 70 vertices, ~31mm tall x 60mm wide per side, floating 0.47mm above the skin, and the hair
    // alpha reaches the shell's bottom edge. So the whole shell must move rigidly; all stretching goes into the skin around it.
    private const int BrowBins = 32;
    private const float BrowBinW = 0.003f;
    private readonly float[] _browBot = new float[BrowBins];
    private readonly float[] _browTop = new float[BrowBins];
    private readonly float[] _browEEnd = new float[BrowBins];
    private readonly float[] _lidFisY = new float[BrowBins]; // lid fissure line (mid between upper / lower lash roots) per |x| bin
    private float _browShellInnerX = 0.004f, _browShellOuterX = 0.060f, _browShellCX = 0.032f, _browShellCY;
    private float _browHoldE0 = 1.03f;
    private float _browSideDown = 0.004f;
    // Head skin spatial lookup (bind canonical): vertex hash grid + vertex -> incident skin triangles (CSR)
    private const float SkinGridCell = 0.007f;
    private Transform[] _rigBones;
    private int _headDomSlot = -1;
    private const float HairGuardRange = 0.010f; // beard closer than this to the skin keeps its clearance above it
    // Hair within HairRideFull of the scalp moves exactly with the skin patch under it (fading out by HairRideMax), so all
    // hair layers move as one piece with the scalp: no parting opening up / scalp showing through when skull sliders
    // (Forehead Height, Cranium, Temple ...) move layers at different depths by different amounts.
    private const float HairRideFull = 0.025f;
    private const float HairRideMax = 0.035f;
    private Dictionary<long, List<int>> _skinGrid;
    private int[] _skinTriStart = Array.Empty<int>();
    private int[] _skinTriList = Array.Empty<int>();
    private Vector3[] _headCurCanon = Array.Empty<Vector3>(); // runtime scratch: head canonical positions after sliders
    private readonly float[] _browRoomBin = new float[BrowBins];
    private readonly float[] _lashUpY = new float[BrowBins];
    private readonly bool[] _lashUpReal = new bool[BrowBins];    // bin has measured upper lash roots (not extrapolated)
    private float _browDropCap = 0.004f; // Brow Height -1 drop of the shell: 55% of the smallest brow-bottom -> lash-line gap     // lowest upper-lash root y per |x| bin (lid margin) // per |x| bin room below the shell (furrow / worried drop cap)
    private Vector3[] _browShellPts = Array.Empty<Vector3>();
    private Vector3[] _browShellNrm = Array.Empty<Vector3>();
    private int _browShellCount;
    // Front-view height field Z(x,y) of skin + eyeballs (canonical metres), used to slide brow skin ALONG the skull
    private float[] _hf;
    private int _hfNx, _hfNy;
    private float _hfX0, _hfY0;
    private const float HfCell = 0.001f;
    // Projected fold check (head skin triangles inside the brow region)
    private int[] _browFoldTris = Array.Empty<int>();
    private float[] _browFoldArea0 = Array.Empty<float>();
    private sbyte[] _browFoldSide = Array.Empty<sbyte>();
    private const float BrowRoomK = 0.45f;
    // Upper-lash roots (lid margin): the brow rig's static weights are forced to 0 there so neither brow sliders nor the
    // rigid-brow blend of other sliders ever drag the lid skin away from the lashes (measured: up to 10mm at Brow Tilt -1).
    private Vector3[] _lashRootPts = Array.Empty<Vector3>();
    private float _lidHoldEnd = 0.006f;
    private Vector3[] _browShellDisp = Array.Empty<Vector3>(); // runtime scratch for the rigid reference fit
    // Lower-face front height field (nose base .. below chin): spatial "depth behind the front surface" for lip / chin masks
    private float[] _hfLo;
    private int _hfLoNx, _hfLoNy;
    private float _hfLoX0, _hfLoY0;
    // Teeth clearance: skin anchors in front of the front teeth + their bind gap (canonical metres)
    private int[] _teethAnc = Array.Empty<int>();
    private float[] _teethGap = Array.Empty<float>();
    private float[] _teethReq = Array.Empty<float>();
    private float _teethDzBound = float.MaxValue;
    private float _foreheadY, _foreheadZ;
    private float _headTopY, _headBackZ, _headHalfW = 0.078f;

    private Vector3 _cheekL, _cheekR;
    private Vector3 _buccalL, _buccalR;
    private Vector3 _jawL, _jawR;
    private Vector3 _earL, _earR;
    private float _earRootX = 0.072f;
    private float _earFrontZ = -0.025f;

    private Vector3[] _neckSeamPts = Array.Empty<Vector3>();
    private const float SeamInner = 0.008f;
    private const float SeamOuter = 0.036f;
    private float _neckBandY = float.MinValue;
    private Matrix4x4 _headToCanon = Matrix4x4.identity;

    // In TG the back / top of the skull is part of the BODY mesh (the head mesh is the face + front of the skull). The face
    // sliders' fields are evaluated on the body's skull vertices too (same canonical head space, same neck-seam protection)
    // and handed to BodyMorphEngine, so Cranium / Forehead / Temple never split the head along the face/body seam.
    private sealed class BodySkull
    {
        public Vector3[] KeyBase;      // body base-position array identity (new on every body rebind)
        public FaceMeshData KeyHead;   // head mesh identity (new on every face rebind)
        public string MeshName;
        public int[] Idx;              // body vertex indices on the skull
        public Vector3[] CanonPos;
        public Vector3[] CanonNrm;
        public float[] Protect;
        public Matrix4x4 CanonToMesh;
        public Vector3[] Dense;        // mesh-local deltas for every body vertex (zero off the skull), shared with BodyMorphEngine
        public bool Sent;              // BodyMorphEngine currently holds non-zero deltas from us
    }
    private BodySkull _bodySkull;
    private Vector3[] _bodySkullFailBase;
    private FaceMeshData _bodySkullFailHead;

    public void ResetSessionState()
    {
        foreach (var fm in _sessionTouched.Values)
        {
            if (fm.Mesh != null && fm.BasePositions != null)
            {
                KandraGpu.Upload(fm.Mesh, fm.BasePositions, fm.BaseNormals, fm.BaseTangents, fm.VertCount, true, "FaceMorph");
                fm.HasUploadedNonZero = false;
            }
        }
        foreach (var fm in _meshes)
        {
            if (fm.HasUploadedNonZero && fm.Mesh != null)
            {
                KandraGpu.Upload(fm.Mesh, fm.BasePositions, fm.BaseNormals, fm.BaseTangents, fm.VertCount, true, "FaceMorph");
                fm.HasUploadedNonZero = false;
            }
        }
        _sessionTouched.Clear();
        _meshes.Clear();
        _byName.Clear();
        _boundRoot = null;
        _boundRig = null;
        _boundSignature = 0;
        _headMesh = null;
        _bodySkull = null;
        _bodySkullFailBase = null;
        _bodySkullFailHead = null;
        _hf = null;
        _browShellCount = 0;
        _browShellPts = Array.Empty<Vector3>();
        _browShellNrm = Array.Empty<Vector3>();
        _browFoldTris = Array.Empty<int>();
        _browFoldArea0 = Array.Empty<float>();
        _browFoldSide = Array.Empty<sbyte>();
        _lashRootPts = Array.Empty<Vector3>();
        _browShellDisp = Array.Empty<Vector3>();
        _hfLo = null;
        _teethAnc = Array.Empty<int>();
        _teethGap = Array.Empty<float>();
        _teethReq = Array.Empty<float>();
    }

    public void ForceRestoreBase(TargetContext ctx, RaceMenuState state)
    {
        foreach (var fm in _sessionTouched.Values)
        {
            if (fm.Mesh == null || fm.BasePositions == null || _meshes.Contains(fm)) continue;
            Array.Clear(fm.MorphDeltas, 0, fm.VertCount);
            KandraGpu.Upload(fm.Mesh, fm.BasePositions, fm.BaseNormals, fm.BaseTangents, fm.VertCount, true, "FaceMorph");
            fm.HasUploadedNonZero = false;
        }
        _sessionTouched.Clear();

        if (ctx != null && ctx.IsValid && EnsureBound(ctx))
        {
            foreach (var fm in _meshes)
            {
                Array.Clear(fm.MorphDeltas, 0, fm.VertCount);
                fm.HasUploadedNonZero = true;
            }
            ApplyAll(ctx, state ?? Plugin.ActiveState ?? new RaceMenuState());
        }
    }

    public void ForceRestoreBase(TargetContext ctx) => ForceRestoreBase(ctx, null);

    /// <summary>
    /// Recomputes normals for <paramref name="positions"/> with the same welded delta-rotation scheme FaceMorphEngine
    /// uses, so SculptEngine and FaceMorphEngine produce IDENTICAL shading for the same composed head (no UV-seam cracks,
    /// no authored-normal loss when entering Sculpt mode). <paramref name="normals"/> must hold the base normals on entry.
    /// </summary>
    public bool TryRecomputeWeldedNormals(string meshName, Vector3[] positions, bool[] dirty, Vector3[] normals, int vertCount)
        => TryRecomputeWeldedNormals(meshName, positions, dirty, normals, null, vertCount);

    /// <summary>
    /// Same as above, and also rotates <paramref name="tangents"/> (base tangents on entry) with each vertex's normal so the
    /// tangent frame stays orthonormal on bent skin (identical to what FaceMorphEngine uploads). Null tangents = normals only.
    /// </summary>
    public bool TryRecomputeWeldedNormals(string meshName, Vector3[] positions, bool[] dirty, Vector3[] normals, Vector3[] tangents, int vertCount)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var fm)) return false;
        if (fm.VertCount != vertCount || fm.WeldId == null || fm.BaseWeldAccum == null) return false;
        if (positions == null || dirty == null || normals == null) return false;
        if (positions.Length < vertCount || dirty.Length < vertCount || normals.Length < vertCount) return false;
        if (tangents != null && tangents.Length < vertCount) tangents = null;
        RecalculateDirtyNormals(fm, positions, dirty, normals, tangents);
        return true;
    }

    public Vector3 GetMorphDelta(string meshName, int vertIdx)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var fm))
            return Vector3.zero;
        if (fm.MorphDeltas == null || vertIdx < 0 || vertIdx >= fm.VertCount)
            return Vector3.zero;
        return fm.MorphDeltas[vertIdx];
    }

    /// <summary>Live per-vertex face slider displacement of a mesh (bind space), or null when it carries none.</summary>
    public Vector3[] GetMorphDeltas(string meshName)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var fm)) return null;
        return fm.MorphDeltas;
    }

    public bool HasActiveDeltas(string meshName)
    {
        if (string.IsNullOrEmpty(meshName) || !_byName.TryGetValue(meshName, out var fm))
            return false;
        return fm.HasUploadedNonZero;
    }

    public float GetSlider(RaceMenuState state, string id)
    {
        if (state?.FaceMorphs != null && state.FaceMorphs.TryGetValue(id, out float v))
            return v;
        return 0f;
    }

    public void SetSlider(TargetContext ctx, RaceMenuState state, string id, float value)
    {
        if (state == null || string.IsNullOrEmpty(id)) return;
        state.FaceMorphs ??= new Dictionary<string, float>(StringComparer.Ordinal);
        if (Mathf.Abs(value) < 0.002f)
            state.FaceMorphs.Remove(id);
        else
            state.FaceMorphs[id] = value;

        ApplyAll(ctx, state);
    }

    public void ResetCategory(TargetContext ctx, RaceMenuState state, FaceSliderCategory category)
    {
        if (state?.FaceMorphs == null) return;
        for (int i = 0; i < SliderCatalog.Length; i++)
        {
            if (SliderCatalog[i].Category == category)
                state.FaceMorphs.Remove(SliderCatalog[i].Id);
        }
        ApplyAll(ctx, state);
    }

    public void ResetAll(TargetContext ctx, RaceMenuState state)
    {
        state?.FaceMorphs?.Clear();
        ForceRestoreBase(ctx, state);
    }

    public void RandomizeCategory(TargetContext ctx, RaceMenuState state, FaceSliderCategory category, float intensity = 0.45f)
    {
        if (state == null) return;
        state.FaceMorphs ??= new Dictionary<string, float>(StringComparer.Ordinal);
        for (int i = 0; i < SliderCatalog.Length; i++)
        {
            var def = SliderCatalog[i];
            if (def.Category != category || def.Id == BrowSkinFollowId) continue;
            // Keep ear point / chin cleft modest during randomizing so results stay natural
            float cap = (def.Id == "ear_point" || def.Id == "chin_cleft") ? intensity * 0.35f : intensity;
            float v = UnityEngine.Random.Range(-cap, cap);
            if (Mathf.Abs(v) < 0.02f) state.FaceMorphs.Remove(def.Id);
            else state.FaceMorphs[def.Id] = v;
        }
        ApplyAll(ctx, state);
    }

    public void ApplyAll(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;

        ActiveFaceParams p = ReadParams(state.FaceMorphs);

        if (!p.AnyActive && _meshes.Count == 0)
            return;

        if (!EnsureBound(ctx))
            return;

        // Precompute rigid eyeball offsets (shared by eyeballs + eyelid socket plateau). Computed AFTER binding so the
        // landmarks are the ones of the head actually being deformed (first call / rebind after a head swap).
        // Face Width moves the eyeballs by exactly the skin field value at the eye centre, and the lids are blended to
        // that same rigid shift inside the orbit, so the eye opening never stretches away from the eyeball.
        float eyeFaceWidthDx = FaceWidthFieldX(in p, _eyeR, Mathf.Abs(_eyeR.x));
        float eyeDx = p.EyeSpacing * 0.0095f;
        float eyeDy = p.EyeVertPos * 0.0110f;
        float eyeDz = p.EyeDepth * 0.0110f;
        float eyeScaleG = p.EyeSize * 0.24f;

        // Precompute face length downward shift below the eye plane (so chin/mouth/jaw follow smoothly)
        float faceLenShiftY = -p.FaceLength * 0.014f;

        // Precompute rigid mouth translation (shared by lips + teeth so teeth stay centered behind lips).
        // Uses the exact Face Length field value at the mouth centre (not a hard-coded 0.52 guess).
        float mouthDy = p.MouthHeight * 0.011f + faceLenShiftY * FaceLengthField(_mouthCenter);
        float mouthDz = p.MouthDepth * 0.011f;

        // Brows: one rigid, surface-sliding displacement per side for the eyebrow shell + the skin under it.
        ComputeBrowDisplacements(in p);

        // Every OTHER slider (forehead, eyes, face width ...) is made rigid over the eyebrow footprint as well: the shell
        // follows a clamped-stretch affine fit of the displacement those sliders give it (pure translation when the field is
        // uniform), so the brow hair never stretches more than ~25% and the skin around it never shears against a single
        // translation (which tore the inner canthus / temples for Face Width, Temple Width, Eye Spacing ...).
        BrowRef rigidRef = default;
        if (p.AnyNonBrow && _browShellCount > 0)
            ComputeBrowRigidRefs(in p, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG, faceLenShiftY, mouthDy, mouthDz, out rigidRef);

        _teethDzBound = float.MaxValue;
        bool headCanonValid = false;
        for (int mIdx = 0; mIdx < _meshes.Count; mIdx++)
        {
            var fm = _meshes[mIdx];
            if (fm.Mesh == null || fm.VertCount <= 0) continue;

            Vector3[] sculptDeltas = fm.IsPrimaryHead ? Plugin.Sculpt?.GetHeadSculptDeltas(fm.Mesh.Name) : null;
            bool hasSculpt = sculptDeltas != null && sculptDeltas.Length == fm.VertCount;

            if (!p.AnyActive && !fm.HasUploadedNonZero)
                continue;

            int vc = fm.VertCount;
            Array.Clear(fm.MorphDeltas, 0, vc);
            Array.Clear(fm.VertDirty, 0, vc);

            bool meshHasMorph = false;
            if (p.AnyActive)
            {
                bool hasBrowRig = fm.BrowW != null;
                bool hasBrowDisp = hasBrowRig && fm.BrowDispValid;
                bool isHead = fm == _headMesh;
                bool poseFix = !isHead && PreparePoseFix(fm);
                // Lashes / beard / hair ride on the head skin they sit on (bind-time anchors): requires the head's canonical
                // displacement of THIS evaluation (the head is always _meshes[0]; its own lashes are resolved in pass 2).
                bool follow = fm.FollowIdx != null && (isHead || headCanonValid);
                var cd = fm.CanonDisp;
                var mn = fm.MaskNormals ?? fm.CanonNormals;

                // Pass 1: raw slider fields (followers skip the corneal guard; it runs after they are blended in pass 2)
                for (int i = 0; i < vc; i++)
                {
                    float protect = fm.SeamProtect[i];
                    if (protect <= 0.0005f) { cd[i] = Vector3.zero; continue; }

                    Vector3 wp = fm.CanonPositions[i];
                    VertKind kind = fm.Kinds[i];

                    Vector3 browDisp = hasBrowDisp ? fm.BrowDisp[i] : Vector3.zero;
                    float rigidW = hasBrowRig && p.AnyNonBrow ? fm.BrowW[i] : 0f;
                    bool isFollower = follow && fm.FollowW[i] > 0f;

                    cd[i] = EvaluateVertex(in p, wp, mn[i], kind, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG, faceLenShiftY, mouthDy, mouthDz,
                        browDisp, rigidW, in rigidRef, applyGuard: !isFollower);
                }

                // Pass 2: followers take the displacement of the skin under them (no lash detachment, no beard / hairline
                // sinking into or floating off the skin when the skin gets brow-rigid / eye / temple / mouth fields they lack)
                if (isHead) UpdateHeadCurrentCanon();
                if (follow)
                {
                    var src = _headMesh.CanonDisp;
                    var hIdx = _headMesh.Indices;
                    for (int i = 0; i < vc; i++)
                    {
                        float w = fm.FollowW[i];
                        int ft = fm.FollowTri != null ? fm.FollowTri[i] : -1;
                        if ((w <= 0f && ft < 0) || fm.SeamProtect[i] <= 0.0005f) continue;
                        int j = fm.FollowIdx[i];
                        Vector3 skinD;
                        if (ft >= 0)
                        {
                            Vector3 fb = fm.FollowBary[i];
                            skinD = src[hIdx[ft]] * fb.x + src[hIdx[ft + 1]] * fb.y + src[hIdx[ft + 2]] * fb.z;
                        }
                        else skinD = src[j];
                        // Lash roots sit on the lid margin, below the crease where the brow's skin carry is zero, but long lash
                        // tips are nearest to lid skin higher up that DOES carry brow motion -> tips pulled up = stretched lashes.
                        // Lashes never take brow-slider motion from the skin they copy (every other field still applies).
                        if (fm.Kinds[i] == VertKind.Eyelash && _headMesh.BrowDispValid && _headMesh.BrowDisp != null)
                            skinD -= _headMesh.BrowDisp[j];
                        Vector3 d = cd[i] + (skinD - cd[i]) * w;
                        if (ft >= 0)
                            d = KeepAboveSkinTriangle(ft, fm.FollowBary[i], fm.CanonPositions[i], d,
                                fm.FollowOff[i] * 0.85f + Mathf.Min(0.0008f, skinD.magnitude * 0.08f));
                        if (fm.Kinds[i] == VertKind.Eyelash)
                        {
                            Vector3 wp = fm.CanonPositions[i];
                            float side = wp.x >= 0f ? 1f : -1f;
                            d = ApplyCornealGuard(wp, d, VertKind.Eyelash, side, wp.x >= 0f ? _eyeR : _eyeL,
                                eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG);
                        }
                        cd[i] = d;
                    }
                }

                // Teeth never poke through lips that moved back (Pout -, Chin Depth -, Lower Lip -, Jaw Depth ...): the rigid
                // oral block may not move further forward than the skin anchors in front of it allow.
                if (isHead && _teethAnc.Length > 0)
                {
                    float bound = float.MaxValue;
                    for (int k = 0; k < _teethAnc.Length; k++)
                    {
                        float b = cd[_teethAnc[k]].z + _teethGap[k] - _teethReq[k];
                        if (b < bound) bound = b;
                    }
                    _teethDzBound = bound;
                }
                if (_teethDzBound < float.MaxValue * 0.5f)
                {
                    for (int i = 0; i < vc; i++)
                        if (fm.Kinds[i] == VertKind.Teeth && cd[i].z > _teethDzBound) cd[i].z = _teethDzBound;
                }
                // Eyebrow shell vertices that slid over the skull (brow sliders): keep them above the REAL skin triangle at
                // their destination (the front height field is too coarse on the curved brow ridge / temples).
                if (isHead && hasBrowDisp && fm.BrowAttachOff != null)
                {
                    UpdateHeadCurrentCanon();
                    GuardSlidBrowShell(fm, cd);
                }
                if (isHead) headCanonValid = true;

                for (int i = 0; i < vc; i++)
                {
                    float protect = fm.SeamProtect[i];
                    if (protect <= 0.0005f) continue;
                    Vector3 disp = cd[i];
                    if (disp.sqrMagnitude > 1e-12f)
                    {
                        fm.MorphDeltas[i] = poseFix
                            ? PoseFixedDelta(fm, i, disp * protect)
                            : fm.CanonToMesh.MultiplyVector(disp * protect);
                        fm.VertDirty[i] = true;
                        meshHasMorph = true;
                    }
                }
            }

            bool sculptNonZero = false;
            for (int i = 0; i < vc; i++)
            {
                Vector3 d = fm.MorphDeltas[i];
                if (hasSculpt)
                {
                    Vector3 sd = sculptDeltas[i];
                    if (sd.sqrMagnitude > 1e-10f)
                    {
                        d += sd;
                        fm.VertDirty[i] = true;
                        sculptNonZero = true;
                    }
                }
                fm.FinalPositions[i] = fm.BasePositions[i] + d;
            }

            // Eyebrow shell clearance guard: whatever moved (any slider, sculpt strokes), a shell vertex may never end up
            // closer to the skin triangle it floats over than 85% of its authored offset (~0.47mm) -> no skin poke-through.
            if ((meshHasMorph || sculptNonZero) && fm.BrowAttachTri != null)
                ApplyBrowShellClearance(fm);

            Array.Copy(fm.BaseNormals, fm.FinalNormals, vc);
            Array.Copy(fm.BaseTangents, fm.FinalTangents, vc);
            if (meshHasMorph || sculptNonZero)
                RecalculateDirtyNormals(fm, fm.FinalPositions, fm.VertDirty, fm.FinalNormals, fm.FinalTangents);

            bool pristine = !meshHasMorph && !sculptNonZero;
            KandraGpu.Upload(fm.Mesh, fm.FinalPositions, fm.FinalNormals, fm.FinalTangents, vc, pristine, "FaceMorph");
            fm.HasUploadedNonZero = meshHasMorph;
            if (meshHasMorph && fm.Mesh != null)
                _sessionTouched[fm.Mesh.GetInstanceID()] = fm;
        }

        // The body mesh's half of the skull takes the same skull fields (no split along the face/body seam)
        UpdateBodySkull(ctx, in p, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG, faceLenShiftY, mouthDy, mouthDz, in rigidRef);

        // Keep the sculptor's CPU copy of the composed head (raycast / brush preview / OBJ export) in sync.
        if (_headMesh != null && _headMesh.Mesh != null && Plugin.Sculpt?.GetHeadSculptDeltas(_headMesh.Mesh.Name) != null)
            Plugin.Sculpt.RefreshMorphComposition();
    }

    private static ActiveFaceParams ReadParams(Dictionary<string, float> map)
    {
        ActiveFaceParams p = default;
        if (map == null || map.Count == 0) return p;

        float Get(string key)
        {
            if (map.TryGetValue(key, out float v) && Mathf.Abs(v) > 0.002f)
            {
                p.AnyActive = true;
                return Mathf.Clamp(v, -1.5f, 1.5f);
            }
            return 0f;
        }

        p.FaceWidth = Get("face_width");
        p.FaceLength = Get("face_length");
        p.ForeheadHeight = Get("forehead_height");
        p.ForeheadDepth = Get("forehead_depth");
        p.TempleWidth = Get("temple_width");
        p.CraniumSize = Get("cranium_size");

        p.EyeSize = Get("eye_size");
        p.EyeWidth = Get("eye_width");
        p.EyeHeight = Get("eye_height");
        p.EyeSpacing = Get("eye_spacing");
        p.EyeVertPos = Get("eye_vert_pos");
        p.EyeDepth = Get("eye_depth");
        p.EyeSocketDepth = Get("eye_socket_depth");
        p.EyeTilt = Get("eye_tilt");
        p.EyelidUpper = Get("eyelid_upper");
        p.EyelidLower = Get("eyelid_lower");

        p.NoseLength = Get("nose_length");
        p.NoseHeight = Get("nose_height");
        p.NoseDepth = Get("nose_depth");
        p.NoseWidth = Get("nose_width");
        p.NoseBridgeWidth = Get("nose_bridge_width");
        p.NoseBridgeDepth = Get("nose_bridge_depth");
        p.NoseRidgeCurve = Get("nose_ridge_curve");
        p.NoseTipHeight = Get("nose_tip_height");
        p.NoseTipSize = Get("nose_tip_size");
        p.NoseTipDepth = Get("nose_tip_depth");
        p.NostrilWidth = Get("nostril_width");
        p.NostrilHeight = Get("nostril_height");

        p.CheekboneHeight = Get("cheekbone_height");
        p.CheekboneWidth = Get("cheekbone_width");
        p.CheekboneDepth = Get("cheekbone_depth");
        p.CheekFullness = Get("cheek_fullness");
        p.EarSize = Get("ear_size");
        p.EarProtrusion = Get("ear_protrusion");
        p.EarHeight = Get("ear_height");
        p.EarPoint = Get("ear_point");

        p.MouthHeight = Get("mouth_height");
        p.MouthWidth = Get("mouth_width");
        p.MouthDepth = Get("mouth_depth");
        p.MouthCornerHeight = Get("mouth_corner_height");
        p.LipUpperFullness = Get("lip_upper_fullness");
        p.LipLowerFullness = Get("lip_lower_fullness");
        p.LipThickness = Get("lip_thickness");
        p.MouthPout = Get("mouth_pout");

        p.JawWidth = Get("jaw_width");
        p.JawHeight = Get("jaw_height");
        p.JawDepth = Get("jaw_depth");
        p.JawDefinition = Get("jaw_definition");
        p.ChinHeight = Get("chin_height");
        p.ChinWidth = Get("chin_width");
        p.ChinDepth = Get("chin_depth");
        p.ChinCleft = Get("chin_cleft");

        // Brows last so AnyNonBrow knows whether any other slider is active
        p.AnyNonBrow = p.AnyActive;
        p.BrowHeight = Get("brow_height");
        p.BrowDepth = Get("brow_depth");
        p.BrowWidth = Get("brow_width");
        p.BrowArch = Get("brow_arch");
        p.BrowTilt = Get("brow_tilt");
        p.BrowSkinFollow = BrowSkinFollowFromStored(map.TryGetValue(BrowSkinFollowId, out float bsf) ? bsf : 0f); // no AnyActive
        p.AnyBrow = p.BrowHeight != 0f || p.BrowDepth != 0f || p.BrowWidth != 0f || p.BrowArch != 0f || p.BrowTilt != 0f;

        return p;
    }

    // =========================================================================
    // Core Vertex Evaluator (canonical mirror-symmetric bind space, metres)
    // =========================================================================
    private Vector3 EvaluateVertex(
        in ActiveFaceParams p, Vector3 wp, Vector3 wn, VertKind kind,
        float eyeDx, float eyeFaceWidthDx, float eyeDy, float eyeDz, float eyeScaleG,
        float faceLenShiftY, float mouthDy, float mouthDz,
        Vector3 browDisp, float rigidW, in BrowRef rigidRef, bool applyGuard)
    {
        float side = wp.x >= 0f ? 1f : -1f;
        float absX = Mathf.Abs(wp.x);
        Vector3 eyeC = wp.x >= 0f ? _eyeR : _eyeL;

        // ---------------------------------------------------------------------
        // EYEBALLS: strictly rigid translation + uniform sphere scale around eye center
        // so eyeballs NEVER squash into ovals or clip out of sockets!
        // ---------------------------------------------------------------------
        if (kind == VertKind.Eye)
        {
            Vector3 d = Vector3.zero;
            d.x += side * (eyeDx + eyeFaceWidthDx);
            d.y += eyeDy;
            d.z += eyeDz;
            if (Mathf.Abs(eyeScaleG) > 1e-4f)
                d += (wp - eyeC) * eyeScaleG;
            return d;
        }

        // ---------------------------------------------------------------------
        // TEETH / ORAL INTERIOR: rigid follow with mouth/jaw/face-length so teeth never poke through lips
        // ---------------------------------------------------------------------
        if (kind == VertKind.Teeth)
        {
            Vector3 d = Vector3.zero;
            d.y += mouthDy;
            d.z += mouthDz + p.JawDepth * 0.006f;
            return d;
        }

        // ---------------------------------------------------------------------
        // HAIR: ONLY responds to cranium/forehead/temple/face-width/ear clearance
        // (prevents forehead/skull from clipping through hairline while leaving dangling strands clean!)
        // ---------------------------------------------------------------------
        if (kind == VertKind.Hair)
        {
            Vector3 hd = Vector3.zero;
            hd += EvalForeheadAndCranium(in p, wp, wn, side, absX, isHair: true);
            // Hair uses the SAME Face Width field as the skin beneath it (the old absX-proportional formula moved hair
            // ~5mm less than the temples/cheeks at +1, so skin poked through hair framing the face).
            if (Mathf.Abs(p.FaceWidth) > 1e-4f)
                hd.x += side * EvalFaceWidthX(in p, wp, absX, eyeC, eyeFaceWidthDx);
            return hd;
        }

        // The Eyebrows renderer is a fixed shell whose look is swapped by texture (EyebrowFeature only sets _DiffuseMap),
        // so its vertices MUST deform exactly like the brow skin under them or the brows float above / sink into the skin.
        if (kind == VertKind.Eyebrow)
            kind = VertKind.Skin;

        Vector3 disp = Vector3.zero;

        // 1. FACE & HEAD STRUCTURE
        disp += EvalForeheadAndCranium(in p, wp, wn, side, absX, isHair: false);

        if (Mathf.Abs(p.FaceWidth) > 1e-4f)
            disp.x += side * EvalFaceWidthX(in p, wp, absX, eyeC, eyeFaceWidthDx);

        if (Mathf.Abs(p.FaceLength) > 1e-4f)
        {
            // Smoothly elongates lower face below the eyes down to chin (neck seam protected by SeamProtect!)
            disp.y += faceLenShiftY * FaceLengthField(wp);
        }

        // 2. BROWS: precomputed per vertex by ComputeBrowDisplacements (added below, after the rigid blend)

        // 3. EYES & EYELIDS
        disp += EvalEyes(in p, wp, wn, eyeC, side, absX, kind, eyeDx, eyeDy, eyeDz, eyeScaleG);

        // 4. NOSE (Skin + Beard: a moustache must follow the philtrum / alar base it sits on)
        if (kind == VertKind.Skin || kind == VertKind.Beard)
            disp += EvalNose(in p, wp, wn, side, absX);

        // 5. CHEEKS & EARS
        disp += EvalCheeksAndEars(in p, wp, side, absX, kind);

        // 6. MOUTH & LIPS
        disp += EvalMouth(in p, wp, wn, side, absX, kind);

        // 7. JAW & CHIN
        disp += EvalJawAndChin(in p, wp, wn, side, absX, kind);

        // Rigid eyebrow footprint: blend every non-brow field to the shell's (clamped-stretch affine) reference motion
        if (rigidW > 1e-5f)
        {
            float rw = Mathf.Min(rigidW, 1f);
            float u = absX - _browShellCX, v = wp.y - _browShellCY;
            Vector3 rl = rigidRef.T + rigidRef.Au * u + rigidRef.Av * v; // local frame: x outward-positive
            // X fades out towards the midline: left/right refs have opposite X, the glabella between the shells must not tear
            float rwX = rw * SmoothStep(0f, Mathf.Max(_browShellInnerX, 0.002f), absX);
            disp.x = Mathf.Lerp(disp.x, side * rl.x, rwX);
            disp.y = Mathf.Lerp(disp.y, rl.y, rw);
            disp.z = Mathf.Lerp(disp.z, rl.z, rw);
        }

        disp += browDisp;

        if (!applyGuard)
            return disp;

        return ApplyCornealGuard(wp, disp, kind, side, eyeC, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG);
    }

    /// <summary>
    /// CORNEAL COLLISION GUARD for Skin & Eyelashes around the eyeballs. Clearance-preserving: a vertex may never get closer
    /// to the (moved, scaled) eyeball centre than it was in the bind pose, capped at a small margin. The band starts at 0.70R:
    /// the CC lid margins and canthi sit INSIDE the 0.92R the old band started at (eyeball r~16.4mm, lid corners at ~14mm), so
    /// Eye Width -, Eye Opening - and Eye Size + slid them 3.5-5.4mm into the eyeball unguarded.
    /// </summary>
    private Vector3 ApplyCornealGuard(Vector3 wp, Vector3 disp, VertKind kind, float side, Vector3 eyeC,
        float eyeDx, float eyeFaceWidthDx, float eyeDy, float eyeDz, float eyeScaleG)
    {
        if (kind != VertKind.Skin && kind != VertKind.Eyelash && kind != VertKind.Eyebrow) return disp;
        float baseDist = (wp - eyeC).magnitude;
        if (baseDist < _eyeRadius * 0.70f || baseDist >= _eyeRadius * 1.9f) return disp;
        Vector3 movedEyeC = eyeC + new Vector3(side * (eyeDx + eyeFaceWidthDx), eyeDy, eyeDz);
        float margin = kind == VertKind.Eyelash ? 0.0032f : 0.0020f;
        float required = _eyeRadius * (1f + eyeScaleG) + Mathf.Min(baseDist - _eyeRadius, margin);
        Vector3 fromEye = (wp + disp) - movedEyeC;
        float dist = fromEye.magnitude;
        if (dist < required && dist > 1e-5f && fromEye.z > -0.003f)
            disp += (fromEye / dist) * (required - dist);
        return disp;
    }

    /// <summary>Unsigned outward Face Width displacement (metres) of the raw skin field at a canonical position.</summary>
    private float FaceWidthFieldX(in ActiveFaceParams p, Vector3 wp, float absX)
    {
        if (Mathf.Abs(p.FaceWidth) < 1e-4f) return 0f;
        // Widens cheeks, temples, jaw and the lateral mid-face. The lateral ramp starts outside the nose and is still low at
        // the eye centre, so the orbit only translates a few mm (rigidly, see EvalFaceWidthX) instead of stretching.
        float yMask = SmoothStep(_chinBottomY - 0.025f, _chinTip.y + 0.010f, wp.y) *
                      SmoothStep(_headTopY - 0.01f, _browY + 0.03f, wp.y);
        float zMask = SmoothStep(_earFrontZ - 0.035f, _eyeMid.z - 0.01f, wp.z);
        float latMask = SmoothStep(0.018f, 0.058f, absX);
        // Ears are NOT excluded any more: latMask is saturated at the ear root, so ears now ride along rigidly with the
        // side of the head instead of being left behind (which tore the ear root apart).
        return p.FaceWidth * 0.0145f * yMask * zMask * latMask;
    }

    /// <summary>
    /// Face Width for skin / brows / lashes / beard / hair: the raw field blended to the eyeball's rigid shift inside the
    /// orbit so the lids keep their exact shape around the eyeball (previously the field's steep lateral ramp across the
    /// eye stretched the opening ~12mm wider at +1 while the eyeball only moved 2.8mm, exposing the socket).
    /// </summary>
    private float EvalFaceWidthX(in ActiveFaceParams p, Vector3 wp, float absX, Vector3 eyeC, float eyeFaceWidthDx)
    {
        float field = FaceWidthFieldX(in p, wp, absX);
        float wOrb = OrbitalPlateau(wp, eyeC, absX) * SmoothStep(0.008f, 0.016f, absX);
        return Mathf.Lerp(field, eyeFaceWidthDx, wOrb);
    }

    /// <summary>1 across the whole eyelid / orbit region of the eye on this side, smoothly 0 at the orbital rim.</summary>
    private float OrbitalPlateau(Vector3 wp, Vector3 eyeC, float absX)
    {
        Vector3 rel = wp - eyeC;
        float ex = (absX - _eyeHalfSpan) / (_eyeRadius * 2.55f);
        float ey = rel.y / (_eyeRadius * 2.05f);
        float ez = rel.z / (_eyeRadius * 2.50f);
        float eDist = Mathf.Sqrt(ex * ex + ey * ey + ez * ez);
        return SmoothStep(1.05f, 0.42f, eDist);
    }

    /// <summary>0..1 weight of the Face Length downward shift (0 at the eyes, 1 below the chin, front of face only).</summary>
    private float FaceLengthField(Vector3 wp)
    {
        float belowEyes = SmoothStep(_eyeMid.y - 0.005f, _chinTip.y - 0.015f, wp.y);
        float frontMask = SmoothStep(_earFrontZ - 0.03f, _chinTip.z - 0.03f, wp.z);
        return belowEyes * frontMask;
    }

    private Vector3 EvalForeheadAndCranium(in ActiveFaceParams p, Vector3 wp, Vector3 wn, float side, float absX, bool isHair)
    {
        Vector3 d = Vector3.zero;
        float hairAtten = isHair ? SmoothStep(_eyeMid.y - 0.02f, _browY + 0.015f, wp.y) : 1f;
        if (hairAtten <= 0.001f) return d;

        if (Mathf.Abs(p.ForeheadHeight) > 1e-4f)
        {
            // Starts above the TOP of the eyebrow shell (it used to start at mean brow height + 5mm, i.e. inside the brow
            // hair, so Forehead Height stretched the upper half of the eyebrows).
            float yMask = SmoothStep(_browTopY + 0.001f, Mathf.Max(_foreheadY + 0.020f, _browTopY + 0.024f), wp.y);
            float zMask = SmoothStep(_earFrontZ - 0.01f, _foreheadZ - 0.03f, wp.z);
            // Moves the forehead / hairline, not the whole front of the cranium: fade out towards the top of the head
            // (sinking the crown 16mm split the hair along the parting).
            float topFade = SmoothStep(_headTopY - 0.004f, Mathf.Min(_foreheadY + 0.045f, _headTopY - 0.02f), wp.y);
            d.y += p.ForeheadHeight * 0.016f * yMask * zMask * topFade * hairAtten;
        }

        if (Mathf.Abs(p.ForeheadDepth) > 1e-4f)
        {
            float w = EvalEllipsoid(wp - new Vector3(0f, _foreheadY + 0.008f, _foreheadZ), 0.068f, 0.044f, 0.055f);
            float frontMask = SmoothStep(-0.10f, 0.35f, wn.z);
            d.z += p.ForeheadDepth * 0.014f * w * (isHair ? 1f : frontMask) * hairAtten;
        }

        if (Mathf.Abs(p.TempleWidth) > 1e-4f)
        {
            Vector3 tc = new Vector3(side * (_headHalfW * 0.88f), _browY + 0.016f, _eyeMid.z - 0.012f);
            float w = EvalEllipsoid(wp - tc, 0.038f, 0.036f, 0.044f);
            d.x += side * (p.TempleWidth * 0.013f * w * hairAtten);
        }

        if (Mathf.Abs(p.CraniumSize) > 1e-4f)
        {
            Vector3 skullCenter = new Vector3(0f, _browY + 0.035f, (_headBackZ + _foreheadZ) * 0.45f);
            float aboveMask = SmoothStep(_browY - 0.005f, _browY + 0.038f, wp.y);
            float notFace = 1f - SmoothStep(_eyeMid.z - 0.010f, _foreheadZ - 0.005f, wp.z) * SmoothStep(_foreheadY + 0.035f, _browY, wp.y);
            Vector3 radial = wp - skullCenter;
            float rLen = radial.magnitude;
            if (rLen > 0.01f && aboveMask * notFace > 0.001f)
                d += (radial / rLen) * (p.CraniumSize * 0.018f * aboveMask * notFace * hairAtten);
        }

        return d;
    }

    // =========================================================================
    // BROWS (runtime): rigid eyebrow shell + skin sliding along the skull
    // =========================================================================
    //
    // Why the old band field failed (measured offline on Mesh_MaleHead_CharacterCreator_*_HeadRandom_Full):
    //  * The eyebrow is a 31mm-tall hair-card shell whose alpha reaches its bottom row. The old plateau started 13.6mm above
    //    the eye while the shell starts 3.4mm above it, so the lower brow rows sat in a 4.5mm ramp that had to absorb 11.5mm:
    //    shell triangles stretched 3.6x vertically (screenshot 1).
    //  * Pure +Y translation of the brow band on a skull that curves backwards pushed the moved skin up to 4.7mm OUT of the
    //    forehead surface and 3.7mm into it at the band's top/outer edge -> the hard shading ledge across the forehead
    //    exactly at the moved shell's top edge (screenshot 2).
    // Now: (1) in-plane motion (x/y) is weighted by a static footprint weight that is exactly 1 on every shell vertex (and the
    // skin under it), (2) Z is re-derived from the ORIGINAL front surface at the destination (the brow slides over the bone,
    // so no ledge/bulge and the shell keeps its offset), (3) a projected fold check scales the move down per side when the
    // skin between brow and eyelid has no room left, (4) the shell is attached to its skin triangle and pushed out if any
    // slider/sculpt would let the skin poke through it.

    private void ComputeBrowDisplacements(in ActiveFaceParams p)
    {
        bool inPlane = p.BrowHeight != 0f || p.BrowArch != 0f || p.BrowTilt != 0f || p.BrowWidth != 0f;
        bool depth = p.BrowDepth != 0f;
        for (int m = 0; m < _meshes.Count; m++) _meshes[m].BrowDispValid = false;
        if ((!inPlane && !depth) || _hf == null) return;

        float capDown = BrowRoomK * _browSideDown;
        float inner = _browShellInnerX, outer = _browShellOuterX;

        // Height: up to 11.5mm up; down scales linearly up to the room above the upper lid (zero dead zone on negative half).
        float h = p.BrowHeight > 0f ? p.BrowHeight * 0.0115f
            : p.BrowHeight * (_browShellCount > 0 ? _browDropCap : Mathf.Min(0.0115f, capDown));

        // Arch: bell over the brow; a NEGATIVE arch flattens by lifting the ends instead of sinking the peak into the lid.
        float archA = p.BrowArch * 0.0105f;
        float archLift = Mathf.Max(0f, -archA - capDown);
        float archPk = Mathf.Lerp(inner, outer, 0.58f);
        float archHw = Mathf.Max(0.014f, (outer - inner) * 0.5f * 1.15f);

        // Angle / Furrow (+): inner brow heads pull DOWN and IN towards the nose, tails lift a little (scowl).
        // (-): inner heads rise, tails drop a little (worried). Drops are capped per column by the room above the lid.
        float tilt = p.BrowTilt;
        float span = Mathf.Max(0.004f, outer - inner);
        float furrowIn = Mathf.Min(0.003f, 0.40f * inner);

        // With an eyebrow shell, Height / Arch / Spacing / Furrow move the shell fully (it slides over the skull) and the skin
        // under it by "Brow Skin Follow" (BrowCarry: zero from the upper-lid crease down, so the lid and lashes never stretch).
        // Heads without a shell (brows painted into the skin) keep the full skin-moving fallback.
        bool shellOnly = _browShellCount > 0;
        float skinFollow = shellOnly ? p.BrowSkinFollow : 1f;

        // Spacing: rigid sideways shift; inwards limited by the gap between the two shells (they must never overlap).
        // Inwards (with a shell): the whole brow moves up to 7.5mm; only the heads are eased towards a limit just short of
        // the midline below (they start ~4mm from it), so the brows come visibly closer without ever crossing.
        float widthA = p.BrowWidth > 0f ? p.BrowWidth * 0.0105f
            : p.BrowWidth * (_browShellCount > 0 ? 0.0075f : Mathf.Min(0.0105f, BrowRoomK * inner));
        float midFadeEnd = Mathf.Max(inner, 0.002f);

        float depthA = p.BrowDepth > 0f ? p.BrowDepth * 0.0115f : p.BrowDepth * 0.0060f;

        // 1. Local in-plane displacement field (lx outward-positive, ly up) * static footprint weight
        for (int m = 0; m < _meshes.Count; m++)
        {
            var fm = _meshes[m];
            if (fm.BrowW == null) continue;
            for (int i = 0; i < fm.VertCount; i++)
            {
                float w = fm.BrowW[i];
                bool isShell = fm.Kinds[i] == VertKind.Eyebrow;
                // Shell mode: the hair moves 100%; the skin under it carries "Brow Skin Follow" of the motion
                if (shellOnly && !isShell)
                    w = fm.BrowCarry != null ? fm.BrowCarry[i] * skinFollow : 0f;
                if (w <= 1e-5f || !inPlane)
                {
                    fm.BrowLX[i] = 0f; fm.BrowLY[i] = 0f;
                    continue;
                }
                Vector3 wp = fm.CanonPositions[i];
                float absX = Mathf.Abs(wp.x);
                float lx = 0f, ly = h;
                if (archA != 0f)
                {
                    float dx = (absX - archPk) / archHw;
                    float bell = 0f;
                    if (dx > -1f && dx < 1f) { float t = 1f - dx * dx; bell = t * t; }
                    ly += archA * bell + archLift;
                }
                float midF = SmoothStep(0f, midFadeEnd, absX);
                if (tilt != 0f)
                {
                    float t = Mathf.Clamp01((absX - inner) / span);
                    float innerK = 1f - SmoothStep(0f, 0.65f, t);
                    float outerK = SmoothStep(0.45f, 1f, t);
                    float room = BinCurve(_browRoomBin, absX);
                    if (tilt > 0f)
                    {
                        ly += tilt * (outerK * 0.0025f - innerK * Mathf.Min(0.006f, 0.70f * room));
                        lx -= tilt * innerK * furrowIn * midF;
                    }
                    else
                    {
                        float g = -tilt;
                        ly += g * (innerK * 0.007f - outerK * Mathf.Min(0.003f, 0.60f * room));
                    }
                }
                if (widthA != 0f) lx += widthA * midF;
                // Spacing + furrow inwards together may never push the heads across the midline: soft-saturate the inward
                // shift towards a limit that is 85% of the head's distance to the midline and grows further out the brow.
                if (shellOnly && lx < 0f)
                {
                    float lim = 0.85f * inner + 0.5f * Mathf.Max(0f, absX - inner);
                    float a = -lx / Mathf.Max(lim, 1e-5f);
                    float th2 = a > 9f ? 1f : (1f - Mathf.Exp(-2f * a)) / (1f + Mathf.Exp(-2f * a)); // tanh
                    lx = -lim * th2;
                }
                fm.BrowLX[i] = lx * w;
                fm.BrowLY[i] = ly * w;
            }
        }

        // 2. Symmetric fold guard (vertical first, then sideways): take the conservative min across both sides so minor
        //    mesh triangulation asymmetry never makes one eyebrow move farther than the other.
        float sx = 1f, sy = 1f;
        if (inPlane && (!shellOnly || skinFollow > 0f) && _headMesh != null && _headMesh.BrowLX != null && _browFoldTris.Length > 0)
        {
            float syR = BrowFoldBisect(+1, 0f, 1f, true);
            float syL = BrowFoldBisect(-1, 0f, 1f, true);
            sy = Mathf.Min(syR, syL);
            float sxR = BrowFoldBisect(+1, sy, 1f, false);
            float sxL = BrowFoldBisect(-1, sy, 1f, false);
            sx = Mathf.Min(sxR, sxL);
        }

        // 3. Slide along the front surface (x step arc-length corrected) and re-derive Z from the bind-pose surface
        for (int m = 0; m < _meshes.Count; m++)
        {
            var fm = _meshes[m];
            if (fm.BrowW == null) continue;
            for (int i = 0; i < fm.VertCount; i++)
            {
                Vector3 wp = fm.CanonPositions[i];
                float side = wp.x >= 0f ? 1f : -1f;
                bool fullShell = shellOnly && fm.Kinds[i] == VertKind.Eyebrow;
                float lx = fm.BrowLX[i] * (fullShell ? 1f : sx);
                float ly = fm.BrowLY[i] * (fullShell ? 1f : sy);
                Vector3 d = Vector3.zero;
                if (lx != 0f || ly != 0f)
                {
                    float slide = fm.BrowSlide[i];
                    float len = Mathf.Sqrt(lx * lx + ly * ly);
                    int steps = Mathf.Clamp(Mathf.CeilToInt(len / 0.0015f), 1, 8);
                    float stx = side * lx / steps, sty = ly / steps;
                    float px = wp.x, py = wp.y;
                    for (int k = 0; k < steps; k++)
                    {
                        float mx = stx;
                        if (slide > 0f)
                        {
                            float gx = HfGradX(px, py);
                            mx = Mathf.Lerp(stx, stx / Mathf.Sqrt(1f + gx * gx), slide);
                        }
                        px += mx;
                        py += sty;
                    }
                    d.x = px - wp.x;
                    d.y = py - wp.y;
                    if (slide > 0f)
                    {
                        float z0 = HfSample(wp.x, wp.y), z1 = HfSample(px, py);
                        if (!float.IsNaN(z0) && !float.IsNaN(z1))
                            d.z = Mathf.Clamp(z1 - z0, -0.02f, 0.02f) * slide;
                    }
                }
                if (depthA != 0f)
                    d.z += depthA * fm.BrowWD[i];
                fm.BrowDisp[i] = d;
            }
            fm.BrowDispValid = true;
        }
    }

    /// <summary>Largest scale in [0,1] (7 bisection steps) at which no head-skin triangle of this side folds in front view.</summary>
    private float BrowFoldBisect(int side, float fixedYScale, float hi, bool vertical)
    {
        if (BrowFoldOk(side, vertical ? 0f : hi, vertical ? hi : fixedYScale)) return hi;
        float lo = 0f;
        for (int it = 0; it < 7; it++)
        {
            float mid = (lo + hi) * 0.5f;
            if (BrowFoldOk(side, vertical ? 0f : mid, vertical ? mid : fixedYScale)) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    private bool BrowFoldOk(int side, float sx, float sy)
    {
        var hm = _headMesh;
        var cp = hm.CanonPositions;
        var lxs = hm.BrowLX;
        var lys = hm.BrowLY;
        int n = _browFoldArea0.Length;
        for (int t = 0; t < n; t++)
        {
            if (_browFoldSide[t] != side) continue;
            int a = _browFoldTris[t * 3], b = _browFoldTris[t * 3 + 1], c = _browFoldTris[t * 3 + 2];
            float ax = cp[a].x + (cp[a].x >= 0f ? 1f : -1f) * lxs[a] * sx, ay = cp[a].y + lys[a] * sy;
            float bx = cp[b].x + (cp[b].x >= 0f ? 1f : -1f) * lxs[b] * sx, by = cp[b].y + lys[b] * sy;
            float cx = cp[c].x + (cp[c].x >= 0f ? 1f : -1f) * lxs[c] * sx, cy = cp[c].y + lys[c] * sy;
            float area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (area / _browFoldArea0[t] < 0.12f) return false;
        }
        return true;
    }

    // Hair-card stretch limits for the non-brow rigid reference (singular values of I + in-plane Jacobian) and Z tilt slope
    private const float BrowRefStretchMin = 0.80f;
    private const float BrowRefStretchMax = 1.25f;
    private const float BrowRefZSlope = 0.5f;

    /// <summary>
    /// Non-brow reference motion of the eyebrow shell (pre-guard), shared by both sides. Per side: least-squares affine fit
    /// of the shell's displacement in the local brow frame, in-plane stretch clamped to [0.80, 1.25], then (as before) pushed
    /// 75% towards the max residual for components whose mean is positive (up / forward / outward = towards the brow from the
    /// eye) so eye-centred sliders never drive the lid harder than the shell and fold the crease between. A uniform field gives
    /// exactly the old rigid translation; a graded one (Face Width, Temple Width, Eye Spacing ...) no longer shears the skin.
    /// </summary>
    private void ComputeBrowRigidRefs(
        in ActiveFaceParams p, float eyeDx, float eyeFaceWidthDx, float eyeDy, float eyeDz, float eyeScaleG,
        float faceLenShiftY, float mouthDy, float mouthDz, out BrowRef rigid)
    {
        rigid = default;
        if (_browShellDisp.Length < _browShellCount) return;
        BrowRef none = default;
        for (int k = 0; k < _browShellCount; k++)
        {
            Vector3 sp = _browShellPts[k];
            Vector3 d = EvaluateVertex(in p, sp, _browShellNrm[k], VertKind.Skin, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz, eyeScaleG,
                faceLenShiftY, mouthDy, mouthDz, Vector3.zero, 0f, in none, applyGuard: false);
            if (sp.x < 0f) d.x = -d.x;
            _browShellDisp[k] = d;
        }
        bool okR = FitBrowSide(+1, out BrowRef r);
        bool okL = FitBrowSide(-1, out BrowRef l);
        if (okR && okL)
        {
            // Symmetrize both sides so minor vertex asymmetry never creates a step across the glabella midline (x == 0).
            rigid.T = (r.T + l.T) * 0.5f;
            rigid.Au = (r.Au + l.Au) * 0.5f;
            rigid.Av = (r.Av + l.Av) * 0.5f;
        }
        else if (okR) rigid = r;
        else if (okL) rigid = l;
    }

    private bool FitBrowSide(int side, out BrowRef r)
    {
        r = default;
        int n = 0;
        float su = 0f, sv = 0f;
        Vector3 sd = Vector3.zero;
        for (int k = 0; k < _browShellCount; k++)
        {
            Vector3 sp = _browShellPts[k];
            if ((sp.x >= 0f ? 1 : -1) != side) continue;
            su += Mathf.Abs(sp.x) - _browShellCX;
            sv += sp.y - _browShellCY;
            sd += _browShellDisp[k];
            n++;
        }
        if (n == 0) return false;
        float mu = su / n, mv = sv / n;
        Vector3 md = sd / n;

        float suu = 0f, suv = 0f, svv = 0f;
        Vector3 sud = Vector3.zero, svd = Vector3.zero;
        for (int k = 0; k < _browShellCount; k++)
        {
            Vector3 sp = _browShellPts[k];
            if ((sp.x >= 0f ? 1 : -1) != side) continue;
            float u = Mathf.Abs(sp.x) - _browShellCX - mu, v = sp.y - _browShellCY - mv;
            Vector3 d = _browShellDisp[k] - md;
            suu += u * u; suv += u * v; svv += v * v;
            sud += d * u; svd += d * v;
        }
        Vector3 au = Vector3.zero, av = Vector3.zero;
        float det = suu * svv - suv * suv;
        if (det > 1e-14f)
        {
            au = (sud * svv - svd * suv) / det;
            av = (svd * suu - sud * suv) / det;
            // In-plane Jacobian J = [[du_x, dv_x], [du_y, dv_y]]: clamp the singular values of (I + J)
            float m00 = 1f + au.x, m01 = av.x, m10 = au.y, m11 = 1f + av.y;
            if (!ClampStretch2x2(ref m00, ref m01, ref m10, ref m11, BrowRefStretchMin, BrowRefStretchMax))
            {
                m00 = 1f; m01 = 0f; m10 = 0f; m11 = 1f;
            }
            au.x = m00 - 1f; av.x = m01; au.y = m10; av.y = m11 - 1f;
            au.z = Mathf.Clamp(au.z, -BrowRefZSlope, BrowRefZSlope);
            av.z = Mathf.Clamp(av.z, -BrowRefZSlope, BrowRefZSlope);
        }
        Vector3 t = md - au * mu - av * mv;

        // Push towards the max residual for positive-mean components (old rigid rule; identical when the slopes are 0)
        Vector3 maxRes = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int k = 0; k < _browShellCount; k++)
        {
            Vector3 sp = _browShellPts[k];
            if ((sp.x >= 0f ? 1 : -1) != side) continue;
            float u = Mathf.Abs(sp.x) - _browShellCX, v = sp.y - _browShellCY;
            maxRes = Vector3.Max(maxRes, _browShellDisp[k] - (t + au * u + av * v));
        }
        if (md.x > 0f) t.x += 0.75f * maxRes.x;
        if (md.y > 0f) t.y += 0.75f * maxRes.y;
        if (md.z > 0f) t.z += 0.75f * maxRes.z;

        // The two shells must never be pushed into each other: limit the inward motion of the inner shell end
        float lim = -BrowRoomK * _browShellInnerX;
        float innerMin = float.MaxValue;
        for (int k = 0; k < _browShellCount; k++)
        {
            Vector3 sp = _browShellPts[k];
            if ((sp.x >= 0f ? 1 : -1) != side) continue;
            float ax = Mathf.Abs(sp.x);
            if (ax > _browShellInnerX + 0.004f) continue;
            float px = t.x + au.x * (ax - _browShellCX) + av.x * (sp.y - _browShellCY);
            if (px < innerMin) innerMin = px;
        }
        if (innerMin < lim) t.x += lim - innerMin;

        r.T = t; r.Au = au; r.Av = av;
        return true;
    }

    /// <summary>Clamps the singular values of the 2x2 matrix [[a,b],[c,d]] to [smin, smax] (closed-form SVD). False if det <= 0.</summary>
    private static bool ClampStretch2x2(ref float a, ref float b, ref float c, ref float d, float smin, float smax)
    {
        float e = (a + d) * 0.5f, f = (a - d) * 0.5f, g = (c + b) * 0.5f, h = (c - b) * 0.5f;
        float q = Mathf.Sqrt(e * e + h * h), r = Mathf.Sqrt(f * f + g * g);
        float sx = q + r, sy = q - r;
        if (sy <= 1e-6f) return false;
        float a1 = Mathf.Atan2(g, f), a2 = Mathf.Atan2(h, e);
        float th = (a2 - a1) * 0.5f, ph = (a2 + a1) * 0.5f;
        sx = Mathf.Clamp(sx, smin, smax);
        sy = Mathf.Clamp(sy, smin, smax);
        float cp = Mathf.Cos(ph), sp = Mathf.Sin(ph), ct = Mathf.Cos(th), st = Mathf.Sin(th);
        a = cp * sx * ct - sp * sy * st;
        b = -cp * sx * st - sp * sy * ct;
        c = sp * sx * ct + cp * sy * st;
        d = -sp * sx * st + cp * sy * ct;
        return true;
    }

    /// <summary>
    /// Hair / beard meshes are often skinned to their own strand bones (MagicaCloth), whose CURRENT pose differs from the
    /// bind pose relative to the head. A displacement written in bind space is rotated by each vertex's skinning before it
    /// shows, so a single bind-time canon->mesh matrix made strands move in the wrong direction (scalp showing through,
    /// the hair splitting at the parting). Per bone slot: C = inv(boneSkin) * headSkin * canonToHead (linear parts).
    /// Returns false (plain CanonToMesh) when every bone is within ~0.5 deg / 0.5% of the bind relation.
    /// </summary>
    private bool PreparePoseFix(FaceMeshData fm)
    {
        fm.PoseFixSlot = null;
        if (fm.Weights == null || fm.BoneCount == 0 || _rigBones == null || _headDomSlot < 0) return false;
        int hRig = _headMesh.UsedBones[_headDomSlot];
        if (hRig >= _rigBones.Length || _rigBones[hRig] == null) return false;
        Matrix4x4 headSkin = _rigBones[hRig].localToWorldMatrix * ToMatrix(in _headMesh.BindPoses[_headDomSlot]);
        Matrix4x4 world = Linear(headSkin * _headMesh.CanonToMesh); // canonical vector -> world vector (as the skin moves)

        var fix = new Matrix4x4[fm.BoneCount];
        bool any = false;
        Matrix4x4 plain = Linear(fm.CanonToMesh);
        for (int b = 0; b < fm.BoneCount; b++)
        {
            int ri = fm.UsedBones[b];
            Transform t = ri < _rigBones.Length ? _rigBones[ri] : null;
            if (t == null) { fix[b] = plain; continue; }
            Matrix4x4 boneSkin = Linear(t.localToWorldMatrix * ToMatrix(in fm.BindPoses[b]));
            if (Mathf.Abs(boneSkin.determinant) < 1e-12f) { fix[b] = plain; continue; }
            fix[b] = boneSkin.inverse * world;
            if (!any && fm.SlotWeight[b] > 0f)
            {
                for (int c = 0; c < 3 && !any; c++)
                {
                    Vector3 e = c == 0 ? Vector3.right : c == 1 ? Vector3.up : Vector3.forward;
                    Vector3 a = fix[b].MultiplyVector(e), q = plain.MultiplyVector(e);
                    if ((a - q).sqrMagnitude > 1e-4f * Mathf.Max(q.sqrMagnitude, 1e-12f)) any = true;
                }
            }
        }
        if (!any) return false;
        fm.PoseFixSlot = fix;
        return true;
    }

    private static Matrix4x4 Linear(Matrix4x4 m)
    {
        m.m03 = 0f; m.m13 = 0f; m.m23 = 0f;
        m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
        return m;
    }

    private static Vector3 PoseFixedDelta(FaceMeshData fm, int i, Vector3 canonDelta)
    {
        VertKind k = fm.Kinds[i];
        if (k != VertKind.Hair && k != VertKind.Beard) return fm.CanonToMesh.MultiplyVector(canonDelta);
        var fix = fm.PoseFixSlot;
        PackedBonesWeights bw = fm.Weights[i];
        int bc = fix.Length;
        if (bw.W1() <= 0.0001f)
            return bw.I0() < bc ? fix[bw.I0()].MultiplyVector(canonDelta) : fm.CanonToMesh.MultiplyVector(canonDelta);
        // Blended skinning: the exact inverse of the blended matrix is approximated by blending the per-bone fixes
        // (exact for a single bone; strand weights are near-rigid, so the error is negligible).
        Vector3 r = Vector3.zero;
        float wsum = 0f;
        if (bw.I0() < bc) { r += fix[bw.I0()].MultiplyVector(canonDelta) * bw.W0(); wsum += bw.W0(); }
        if (bw.I1() < bc) { r += fix[bw.I1()].MultiplyVector(canonDelta) * bw.W1(); wsum += bw.W1(); }
        if (bw.I2() < bc && bw.W2() > 0f) { r += fix[bw.I2()].MultiplyVector(canonDelta) * bw.W2(); wsum += bw.W2(); }
        if (bw.I3() < bc && bw.W3() > 0f) { r += fix[bw.I3()].MultiplyVector(canonDelta) * bw.W3(); wsum += bw.W3(); }
        return wsum > 1e-4f ? r / wsum : fm.CanonToMesh.MultiplyVector(canonDelta);
    }

    private void UpdateHeadCurrentCanon()
    {
        var hm = _headMesh;
        if (hm == null) return;
        if (_headCurCanon.Length != hm.VertCount) _headCurCanon = new Vector3[hm.VertCount];
        var cp = hm.CanonPositions;
        var cd = hm.CanonDisp;
        for (int v = 0; v < hm.VertCount; v++) _headCurCanon[v] = cp[v] + cd[v];
    }

    /// <summary>Pushes a follower out along its skin triangle's (current) normal until it has at least `required` clearance.</summary>
    private Vector3 KeepAboveSkinTriangle(int triBase, Vector3 bary, Vector3 bindPos, Vector3 disp, float required)
    {
        var idx = _headMesh.Indices;
        var cur = _headCurCanon;
        int a = idx[triBase], b = idx[triBase + 1], c = idx[triBase + 2];
        if (a >= cur.Length || b >= cur.Length || c >= cur.Length) return disp;
        Vector3 n = OutwardTriNormal(a, b, c, cur);
        if (n == Vector3.zero) return disp;
        Vector3 foot = cur[a] * bary.x + cur[b] * bary.y + cur[c] * bary.z;
        float clearance = Vector3.Dot(bindPos + disp - foot, n);
        return clearance >= required ? disp : disp + n * (required - clearance);
    }

    /// <summary>Unit triangle normal from `pos`, oriented like the bind skin normals (outwards).</summary>
    private Vector3 OutwardTriNormal(int a, int b, int c, Vector3[] pos)
    {
        Vector3 n = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
        float nl = n.magnitude;
        if (nl < 1e-12f) return Vector3.zero;
        var bn = _headMesh.CanonNormals;
        if (Vector3.Dot(n, bn[a] + bn[b] + bn[c]) < 0f) n = -n;
        return n / nl;
    }

    private static long SkinKey(int x, int y, int z) =>
        ((long)(x + 1048576) << 42) | ((long)(y + 1048576) << 21) | (long)(z + 1048576);

    private int NearestSkinVertex(Vector3 p, float maxD)
    {
        if (_skinGrid == null) return -1;
        var cp = _headMesh.CanonPositions;
        float inv = 1f / SkinGridCell;
        int cx = Mathf.FloorToInt(p.x * inv), cy = Mathf.FloorToInt(p.y * inv), cz = Mathf.FloorToInt(p.z * inv);
        int r = Mathf.CeilToInt(maxD * inv);
        float best = maxD * maxD; int bestV = -1;
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (!_skinGrid.TryGetValue(SkinKey(cx + dx, cy + dy, cz + dz), out var list)) continue;
                    for (int q = 0; q < list.Count; q++)
                    {
                        float d2 = (cp[list[q]] - p).sqrMagnitude;
                        if (d2 < best) { best = d2; bestV = list[q]; }
                    }
                }
        return bestV;
    }

    /// <summary>Closest skin triangle (among those around `nearV`) to p, using positions `pos`. False if none.</summary>
    private bool ClosestSkinTriangle(Vector3 p, int nearV, Vector3[] pos, out int triBase, out Vector3 bary, out float dist)
    {
        triBase = -1; bary = default; dist = float.MaxValue;
        if (nearV < 0 || nearV + 1 >= _skinTriStart.Length) return false;
        var idx = _headMesh.Indices;
        for (int k = _skinTriStart[nearV]; k < _skinTriStart[nearV + 1]; k++)
        {
            int t = _skinTriList[k];
            Vector3 a = pos[idx[t]], b = pos[idx[t + 1]], c = pos[idx[t + 2]];
            Vector3 bc = ClosestPointBary(p, a, b, c);
            Vector3 q = a * bc.x + b * bc.y + c * bc.z;
            float d = (p - q).sqrMagnitude;
            if (d < dist) { dist = d; triBase = t; bary = bc; }
        }
        if (triBase < 0) return false;
        dist = Mathf.Sqrt(dist);
        return true;
    }

    /// <summary>Barycentric coordinates of the closest point on triangle abc to p (Ericson, Real-Time Collision Detection).</summary>
    private static Vector3 ClosestPointBary(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return new Vector3(1f, 0f, 0f);
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return new Vector3(0f, 1f, 0f);
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) { float v = d1 / (d1 - d3); return new Vector3(1f - v, v, 0f); }
        Vector3 cpv = p - c;
        float d5 = Vector3.Dot(ab, cpv), d6 = Vector3.Dot(ac, cpv);
        if (d6 >= 0f && d5 <= d6) return new Vector3(0f, 0f, 1f);
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) { float w = d2 / (d2 - d6); return new Vector3(1f - w, 0f, w); }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return new Vector3(0f, 1f - w, w);
        }
        float denom = 1f / (va + vb + vc);
        float vv = vb * denom, ww = vc * denom;
        return new Vector3(1f - vv - ww, vv, ww);
    }

    /// <summary>
    /// Slid eyebrow-shell vertices: find the skin triangle under the destination and push the vertex out to its authored
    /// clearance (+0.15mm) if the skin would poke through. Canonical space, before seam protection / mesh conversion.
    /// </summary>
    private void GuardSlidBrowShell(FaceMeshData fm, Vector3[] cd)
    {
        if (_skinGrid == null || _headCurCanon.Length != fm.VertCount) return;
        var cp = fm.CanonPositions;
        float unitsPerM = Mathf.Clamp(fm.CanonToMesh.MultiplyVector(Vector3.up).magnitude, 1e-4f, 1e4f);
        for (int i = 0; i < fm.VertCount; i++)
        {
            if (fm.Kinds[i] != VertKind.Eyebrow) continue;
            Vector3 bd = fm.BrowDisp[i];
            float slid = Mathf.Sqrt(bd.x * bd.x + bd.y * bd.y);
            float fade = SmoothStep(0.0005f, 0.002f, slid);
            if (fade <= 0f) continue;
            int nv = NearestSkinVertex(cp[i] + bd, 0.012f);
            if (nv < 0) continue;
            Vector3 p = cp[i] + cd[i];
            if (!ClosestSkinTriangle(p, nv, _headCurCanon, out int t, out Vector3 bc, out _)) continue;
            var idx = _headMesh.Indices;
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            Vector3 n = OutwardTriNormal(a, b, c, _headCurCanon);
            if (n == Vector3.zero) continue;
            Vector3 foot = _headCurCanon[a] * bc.x + _headCurCanon[b] * bc.y + _headCurCanon[c] * bc.z;
            float clearance = Vector3.Dot(p - foot, n);
            float off = fm.BrowAttachTri[i] >= 0 ? Mathf.Abs(fm.BrowAttachOff[i]) / unitsPerM : 0.0005f;
            // Extra margin grows with the slide: shell triangles that moved onto more curved skin (temples, brow ridge) must
            // also clear skin bulging up BETWEEN their vertices. <= 0.8mm, invisible under brow hair.
            float required = Mathf.Clamp(off, 0.0003f, 0.003f) * 0.9f + 0.00015f + Mathf.Min(0.0008f, slid * 0.10f);
            if (clearance < required)
                cd[i] += n * ((required - clearance) * fade);
        }
    }

    private static void ApplyBrowShellClearance(FaceMeshData fm)
    {
        var pos = fm.FinalPositions;
        var idx = fm.Indices;
        for (int i = 0; i < fm.VertCount; i++)
        {
            int t = fm.BrowAttachTri[i];
            if (t < 0) continue;
            Vector3 pa = pos[idx[t]], pb = pos[idx[t + 1]], pc = pos[idx[t + 2]];
            Vector3 n = Vector3.Cross(pb - pa, pc - pa);
            float nl = n.magnitude;
            if (nl < 1e-12f) continue;
            float off0 = fm.BrowAttachOff[i];
            n *= (off0 >= 0f ? 1f : -1f) / nl;
            Vector3 bc = fm.BrowAttachBary[i];
            Vector3 foot = pa * bc.x + pb * bc.y + pc * bc.z;
            float clearance = Vector3.Dot(pos[i] - foot, n);
            float required = Mathf.Abs(off0) * 0.85f;
            if (clearance >= required) continue;
            Vector3 push = n * (required - clearance);
            // A shell vertex that slid over the skull (brow sliders) no longer floats over its bind-time triangle; its height
            // is already re-derived from the skin surface at the destination, so the old plane must not push it off the skin.
            if (fm.BrowDispValid && fm.BrowDisp != null)
            {
                Vector3 bd = fm.BrowDisp[i];
                float slid = Mathf.Sqrt(bd.x * bd.x + bd.y * bd.y);
                push *= 1f - SmoothStep(0.0005f, 0.002f, slid);
                if (push.sqrMagnitude < 1e-14f) continue;
            }
            pos[i] += push;
            fm.MorphDeltas[i] += push;
            fm.VertDirty[i] = true;
        }
    }

    // ---- Height field helpers (canonical metres; NaN outside / unfilled) ----
    private float HfSample(float x, float y)
    {
        if (_hf == null) return float.NaN;
        float fx = (x - _hfX0) / HfCell, fy = (y - _hfY0) / HfCell;
        int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fy);
        if (i < 0 || j < 0 || i >= _hfNx - 1 || j >= _hfNy - 1) return float.NaN;
        float tx = fx - i, ty = fy - j;
        int o = j * _hfNx + i;
        float h00 = _hf[o], h10 = _hf[o + 1], h01 = _hf[o + _hfNx], h11 = _hf[o + _hfNx + 1];
        if (float.IsNegativeInfinity(h00) || float.IsNegativeInfinity(h10) || float.IsNegativeInfinity(h01) || float.IsNegativeInfinity(h11))
            return float.NaN;
        return (h00 * (1f - tx) + h10 * tx) * (1f - ty) + (h01 * (1f - tx) + h11 * tx) * ty;
    }

    private float HfGradX(float x, float y)
    {
        float a = HfSample(x + HfCell, y), b = HfSample(x - HfCell, y);
        if (float.IsNaN(a) || float.IsNaN(b)) return 0f;
        return (a - b) / (2f * HfCell);
    }

    private static float BinCurve(float[] arr, float absX)
    {
        float f = absX / BrowBinW - 0.5f;
        int i = Mathf.Clamp(Mathf.FloorToInt(f), 0, BrowBins - 2);
        float t = Mathf.Clamp01(f - i);
        return arr[i] * (1f - t) + arr[i + 1] * t;
    }

    /// <summary>Static brow weights at a canonical point: in-plane footprint weight and Brow Ridge Depth weight.</summary>
    private float BrowStaticWeight(Vector3 wp, out float wDepth)
    {
        wDepth = 0f;
        float absX = Mathf.Abs(wp.x);
        float yb = BinCurve(_browBot, absX) - 0.0005f;
        float yt = BinCurve(_browTop, absX) + 0.0008f;

        float wT = SmoothStep(yt + 0.024f, yt, wp.y);
        if (wT <= 0f) return 0f;
        float wO = SmoothStep(_browShellOuterX + 0.020f, _browShellOuterX + 0.0015f, absX);
        if (wO <= 0f) return 0f;
        float zs = HfSample(wp.x, wp.y);
        if (float.IsNaN(zs)) return 0f;
        float front = SmoothStep(0.012f, 0.004f, zs - wp.z);  // 0 for vertices hidden behind the face (socket interior, back)
        if (front <= 0f) return 0f;
        float wYB = SmoothStep(yb - 0.012f, yb, wp.y);
        if (wYB <= 0f) return 0f;

        // Upper-lid hold: anisotropic distance from this side's eyeball centre. 0 at the lid margin, 1 at the shell's bottom
        // edge (per-x ramp end measured from the shell), so the lid/lashes never move and the shell never gets a partial weight.
        Vector3 eyeC = wp.x >= 0f ? _eyeR : _eyeL;
        float R = Mathf.Max(_eyeRadius, 0.006f);
        float relX = absX - Mathf.Abs(eyeC.x), relY = wp.y - eyeC.y, relZ = wp.z - eyeC.z;
        float ex = relX / (R * 1.35f), ey = relY / R, ez = relZ / R;
        float e = Mathf.Sqrt(ex * ex + ey * ey + ez * ez);
        float eEnd = BinCurve(_browEEnd, absX);
        float lateralFree = SmoothStep(R * 1.45f, R * 1.75f, Mathf.Abs(relX));
        float lowG = Mathf.Max(SmoothStep(eyeC.y, eyeC.y + 0.003f, wp.y), lateralFree);
        float hold = SmoothStep(_browHoldE0, Mathf.Max(_browHoldE0 + 0.07f, eEnd), e) * lowG;

        float lowGD = Mathf.Max(SmoothStep(eyeC.y - 0.004f, eyeC.y + 0.006f, wp.y), lateralFree);
        float holdD = SmoothStep(_browHoldE0, eEnd + 0.25f, e) * lowGD;

        // Lid margin: the eye-ellipsoid hold above leaves the medial upper lid (where the lid projects far in front of the
        // eyeball) at ~0.5 weight right on the lash roots. Ramp from 0 on the upper-lash roots to 1 before the shell's edge.
        if (_lashRootPts.Length > 0 && (hold > 0f || holdD > 0f))
        {
            float lf = LidHoldFactor(wp);
            hold *= lf;
            holdD *= lf;
        }

        float common = wT * wO * front * wYB;
        wDepth = common * holdD;
        return common * hold;
    }

    private float LidHoldFactor(Vector3 wp)
    {
        float best = float.MaxValue;
        var pts = _lashRootPts;
        for (int k = 0; k < pts.Length; k++)
        {
            float d2 = (pts[k] - wp).sqrMagnitude;
            if (d2 < best) best = d2;
        }
        return SmoothStep(0f, _lidHoldEnd, Mathf.Sqrt(best));
    }

    private Vector3 EvalEyes(
        in ActiveFaceParams p, Vector3 wp, Vector3 wn, Vector3 eyeC, float side, float absX, VertKind kind,
        float eyeDx, float eyeDy, float eyeDz, float eyeScaleG)
    {
        if (Mathf.Abs(p.EyeSize) < 1e-4f && Mathf.Abs(p.EyeWidth) < 1e-4f &&
            Mathf.Abs(p.EyeHeight) < 1e-4f && Mathf.Abs(p.EyeSpacing) < 1e-4f &&
            Mathf.Abs(p.EyeVertPos) < 1e-4f && Mathf.Abs(p.EyeDepth) < 1e-4f &&
            Mathf.Abs(p.EyeSocketDepth) < 1e-4f && Mathf.Abs(p.EyeTilt) < 1e-4f &&
            Mathf.Abs(p.EyelidUpper) < 1e-4f && Mathf.Abs(p.EyelidLower) < 1e-4f)
            return Vector3.zero;

        Vector3 rel = wp - eyeC;
        // Local horizontal coordinate along eye: -1 = inner corner (medial), +1 = outer corner (lateral)
        float localX = (absX - _eyeHalfSpan);
        float localY = rel.y;

        // Plateau orbital weight: 1.0 across the entire eyelid rim, smoothly falling to 0 outside the orbital rim
        // so eyelids move 1:1 with the rigid eyeball!
        float ex = localX / (_eyeRadius * 2.55f);
        float ey = localY / (_eyeRadius * 2.05f);
        float ez = rel.z / (_eyeRadius * 2.50f);
        float eDist = Mathf.Sqrt(ex * ex + ey * ey + ez * ez);
        if (eDist >= 1.35f) return Vector3.zero;

        float wPlateau = SmoothStep(1.05f, 0.42f, eDist);
        // Protect midline nose bridge so inner orbital moves never kink the nose centerline. Starts AT the midline (zero slope
        // there, so still no kink) and spans 18mm: the old 4..15mm ramp sheared the inner canthus 50-60 degrees at Eye Depth /
        // Eye Spacing +-1.
        float midGuard = SmoothStep(0f, 0.018f, absX);

        Vector3 d = Vector3.zero;

        // 1. Rigid socket translations matching the eyeballs (Eye Spacing, Eye Vertical Position, Eye Depth)
        if (Mathf.Abs(eyeDx) > 1e-5f)
            d.x += side * eyeDx * wPlateau * midGuard;
        if (Mathf.Abs(eyeDy) > 1e-5f)
            d.y += eyeDy * wPlateau;
        if (Mathf.Abs(eyeDz) > 1e-5f)
            d.z += eyeDz * wPlateau * midGuard;

        // 2. Eye Size (radial scale around eye center matching eyeball scale)
        if (Mathf.Abs(eyeScaleG) > 1e-4f)
        {
            float wSize = SmoothStep(1.12f, 0.35f, eDist) * midGuard;
            d += rel * (eyeScaleG * wSize);
        }

        // Tighter lid-only envelope for aperture / eyelid / tilt sliders (falls to 0 well below the brows)

        float lidX = localX / (_eyeRadius * 1.95f);
        float lidY = localY / (_eyeRadius * 1.48f);
        float lidZ = (rel.z - _eyeRadius * 0.45f) / (_eyeRadius * 1.75f);
        float lidR = Mathf.Sqrt(lidX * lidX + lidY * lidY + lidZ * lidZ);
        float wLid = SmoothStep(1.05f, 0.25f, lidR) * midGuard;

        // 3. Eye Width (stretches inner/outer eye corners horizontally)
        if (Mathf.Abs(p.EyeWidth) > 1e-4f && wLid > 0.001f)
        {
            float signFromCenter = Mathf.Clamp(localX / (_eyeRadius * 0.95f), -1f, 1f);
            d.x += side * (signFromCenter * p.EyeWidth * 0.0052f * wLid);
        }

        // 4. Eye Opening / Height (opens upper lid up and lower lid down, or squints them closed). The upper / lower split
        // follows the measured lid fissure (mid-line between the upper and lower lash roots, ~2.5mm below the eye centre on
        // the CC heads) instead of the eye centre, so no lid margin straddles the ramp (5 inverted triangles at -1).
        if (Mathf.Abs(p.EyeHeight) > 1e-4f && wLid > 0.001f)
        {
            float fy = BinCurve(_lidFisY, absX) - _eyeMid.y;
            float upFrac = SmoothStep(fy - 0.0005f, fy + 0.004f, localY);
            float loFrac = SmoothStep(fy + 0.0005f, fy - 0.004f, localY);
            float horizPeak = SmoothStep(1.0f, 0.15f, Mathf.Abs(localX) / (_eyeRadius * 1.45f));
            d.y += p.EyeHeight * 0.0046f * (upFrac - loFrac) * horizPeak * wLid;
        }

        // 5. Eye Tilt / Canthal Tilt (outer corner up + inner corner down for positive tilt)
        if (Mathf.Abs(p.EyeTilt) > 1e-4f && wLid > 0.001f)
        {
            float cornerFactor = Mathf.Clamp(localX / (_eyeRadius * 1.05f), -1f, 1f);
            d.y += p.EyeTilt * 0.0058f * cornerFactor * wLid;
        }

        // 6. Upper Eyelid / Hood (+1 = heavier lower hooded fold; -1 = lifted open crease)
        if (Mathf.Abs(p.EyelidUpper) > 1e-4f)
        {
            float wUp = EvalEllipsoid(rel - new Vector3(0f, _eyeRadius * 0.62f, _eyeRadius * 0.55f),
                _eyeRadius * 1.75f, _eyeRadius * 0.85f, _eyeRadius * 1.45f) * midGuard;
            float upperOnly = SmoothStep(0.001f, 0.005f, localY);
            d.y -= p.EyelidUpper * 0.0048f * wUp * upperOnly;
            d.z += p.EyelidUpper * 0.0036f * wUp * upperOnly;
        }

        // 7. Lower Eyelid / Under-Eye (+1 = tighter/higher lower lid; -1 = fuller/lower under-eye)
        if (Mathf.Abs(p.EyelidLower) > 1e-4f)
        {
            float wLo = EvalEllipsoid(rel - new Vector3(0f, -_eyeRadius * 0.68f, _eyeRadius * 0.55f),
                _eyeRadius * 1.75f, _eyeRadius * 0.90f, _eyeRadius * 1.45f) * midGuard;
            float lowerOnly = SmoothStep(-0.001f, -0.005f, localY);
            d.y += p.EyelidLower * 0.0044f * wLo * lowerOnly;
            d.z -= p.EyelidLower * 0.0032f * wLo * lowerOnly;
        }

        // 8. Eye Socket Depth (recesses/fills orbital hollow around eye without moving eyeball!)
        // Spatial masks only: the hollow is the skin OUTSIDE the eyeball's front-view silhouette (x-squashed so both canthi
        // stay protected), weighted by depth behind the front surface. The old ring reached the lid margins (pushing them 7mm
        // into the eyeball, then the corneal guard shoved them sideways) and its normal mask flipped every crevice wall:
        // 85-104 folded triangles at +1.
        if (Mathf.Abs(p.EyeSocketDepth) > 1e-4f)
        {
            float R = _eyeRadius;
            float fdx = localX * 0.6f;
            float frontDist = Mathf.Sqrt(fdx * fdx + localY * localY);
            float wRing = SmoothStep(1.25f, 0.55f, eDist) * SmoothStep(R * 0.8f, R * 1.5f, frontDist) * midGuard;
            if (wRing > 1e-5f)
            {
                float zs = HfSample(wp.x, wp.y);
                float frontMask = float.IsNaN(zs) ? 0f : SmoothStep(0.010f, 0.003f, zs - wp.z);
                d.z -= p.EyeSocketDepth * 0.0095f * wRing * frontMask;
            }
        }

        return d;
    }

    private Vector3 EvalNose(in ActiveFaceParams p, Vector3 wp, Vector3 wn, float side, float absX)
    {
        if (Mathf.Abs(p.NoseLength) < 1e-4f && Mathf.Abs(p.NoseHeight) < 1e-4f &&
            Mathf.Abs(p.NoseDepth) < 1e-4f && Mathf.Abs(p.NoseWidth) < 1e-4f &&
            Mathf.Abs(p.NoseBridgeWidth) < 1e-4f && Mathf.Abs(p.NoseBridgeDepth) < 1e-4f &&
            Mathf.Abs(p.NoseRidgeCurve) < 1e-4f && Mathf.Abs(p.NoseTipHeight) < 1e-4f &&
            Mathf.Abs(p.NoseTipSize) < 1e-4f && Mathf.Abs(p.NoseTipDepth) < 1e-4f &&
            Mathf.Abs(p.NostrilWidth) < 1e-4f && Mathf.Abs(p.NostrilHeight) < 1e-4f)
            return Vector3.zero;

        // Fast bounding reject outside nose region
        if (absX > _eyeHalfSpan * 1.25f || wp.y > _browY + 0.010f || wp.y < _mouthCenter.y - 0.005f || wp.z < _eyeMid.z - 0.015f)
            return Vector3.zero;

        Vector3 d = Vector3.zero;
        Vector3 noseMid = (_noseBridge + _noseTip) * 0.5f;
        float noseSpanY = Mathf.Max(0.025f, _noseBridge.y - _noseTip.y);

        // Keep eyes & upper lip cleanly isolated from nose edits
        float notEye = SmoothStep(_eyeHalfSpan - _eyeRadius * 0.55f, _eyeHalfSpan - _eyeRadius * 1.15f, absX);
        float aboveMouth = SmoothStep(_mouthCenter.y + 0.004f, _noseBase.y - 0.002f, wp.y);

        // Overall nose envelope
        float wNose = EvalEllipsoid(wp - new Vector3(0f, noseMid.y - 0.003f, _noseTip.z - 0.014f),
            _eyeHalfSpan * 0.88f, noseSpanY * 0.92f, 0.040f) * aboveMouth;

        // 1. Nose Height (moves entire nose vertically)
        if (Mathf.Abs(p.NoseHeight) > 1e-4f && wNose > 0.001f)
            d.y += p.NoseHeight * 0.0115f * wNose * notEye;

        // 2. Nose Length (+1 elongates the nose forward & slightly along the bridge axis from a fixed nasion;
        // -1 shortens into a shorter nose without sliding the whole nose up/down or crashing nostrils into the upper lip)
        if (Mathf.Abs(p.NoseLength) > 1e-4f)
        {
            // 0 at nasion (fixed root), ramping linearly to 1 at the nose tip
            float alongBridge = Mathf.Clamp01((_noseBridge.y - wp.y) / noseSpanY);
            float wLen = EvalEllipsoid(wp - new Vector3(0f, Mathf.Lerp(_noseBridge.y, _noseTip.y, 0.72f), _noseTip.z - 0.010f),
                _eyeHalfSpan * 0.86f, noseSpanY * 0.92f, 0.042f) * aboveMouth * notEye;
            float lenWeight = wLen * SmoothStep(0.05f, 0.95f, alongBridge);
            if (lenWeight > 0.0005f)
            {
                d.z += p.NoseLength * 0.0135f * lenWeight;
                d.y -= p.NoseLength * 0.0042f * lenWeight;
            }
        }

        // 3. Nose Depth / Projection (+1 projects entire nose forward +Z). The whole nose volume moves (spatial weight only):
        // a normal mask left the down/back-facing nostril walls behind while the forward-facing ones inside the same nostril
        // moved 5mm through them (12-15 inverted triangles at +-1).
        if (Mathf.Abs(p.NoseDepth) > 1e-4f && wNose > 0.001f)
            d.z += p.NoseDepth * 0.0135f * wNose * notEye;

        // 4. Nose Width (+1 widens nose body & wings laterally)
        if (Mathf.Abs(p.NoseWidth) > 1e-4f && wNose > 0.001f)
        {
            float latFactor = SmoothStep(0.001f, 0.014f, absX);
            d.x += side * (p.NoseWidth * 0.0095f * wNose * notEye * latFactor);
        }

        // 5. Nose Bridge Width (upper bridge between eyes)
        if (Mathf.Abs(p.NoseBridgeWidth) > 1e-4f)
        {
            float wBr = EvalEllipsoid(wp - new Vector3(0f, _noseBridge.y - noseSpanY * 0.18f, _noseBridge.z - 0.005f),
                _eyeHalfSpan * 0.62f, noseSpanY * 0.52f, 0.028f) * notEye;
            float latFactor = SmoothStep(0.001f, 0.010f, absX);
            d.x += side * (p.NoseBridgeWidth * 0.0068f * wBr * latFactor);
        }

        // 6. Nose Bridge Depth (raises/lowers bridge between eyes)
        if (Mathf.Abs(p.NoseBridgeDepth) > 1e-4f)
        {
            float wBr = EvalEllipsoid(wp - new Vector3(0f, _noseBridge.y - noseSpanY * 0.15f, _noseBridge.z),
                _eyeHalfSpan * 0.52f, noseSpanY * 0.55f, 0.028f) * notEye;
            d.z += p.NoseBridgeDepth * 0.0105f * wBr;
        }

        // 7. Nose Bridge Curve / Dorsal Hump (+1 convex Roman hump, -1 concave upturned bridge)
        if (Mathf.Abs(p.NoseRidgeCurve) > 1e-4f)
        {
            Vector3 humpC = Vector3.Lerp(_noseBridge, _noseTip, 0.48f);
            float wHump = EvalEllipsoid(wp - humpC, 0.015f, noseSpanY * 0.36f, 0.022f);
            d.z += p.NoseRidgeCurve * 0.0095f * wHump;
        }

        // 8. Nose Tip Upturn (+1 tilts tip up, -1 droops tip down)
        if (Mathf.Abs(p.NoseTipHeight) > 1e-4f)
        {
            float wTip = EvalEllipsoid(wp - _noseTip, 0.020f, 0.018f, 0.024f) * aboveMouth;
            d.y += p.NoseTipHeight * 0.0105f * wTip;
        }

        // 9. Nose Tip Size / Bulb (+1 fuller/wider bulb, -1 sharper/pointed)
        if (Mathf.Abs(p.NoseTipSize) > 1e-4f)
        {
            Vector3 tipCore = _noseTip - new Vector3(0f, 0.001f, 0.008f);
            float wTip = EvalEllipsoid(wp - tipCore, 0.021f, 0.018f, 0.022f) * aboveMouth;
            Vector3 radial = wp - tipCore;
            if (radial.sqrMagnitude > 1e-7f && wTip > 0.001f)
                d += radial.normalized * (p.NoseTipSize * 0.0068f * wTip);
        }

        // 10. Nose Tip Projection (+1 pushes tip forward +Z, -1 retracts)
        if (Mathf.Abs(p.NoseTipDepth) > 1e-4f)
        {
            float wTip = EvalEllipsoid(wp - _noseTip, 0.020f, 0.018f, 0.026f) * aboveMouth;
            d.z += p.NoseTipDepth * 0.0115f * wTip;
        }

        // 11. Nostril Width (flares alar wings outward)
        if (Mathf.Abs(p.NostrilWidth) > 1e-4f)
        {
            Vector3 alarC = new Vector3(side * 0.0145f, _noseTip.y - 0.0035f, _noseTip.z - 0.013f);
            float wAlar = EvalEllipsoid(wp - alarC, 0.015f, 0.014f, 0.018f) * aboveMouth;
            // 16mm ramp: the old 7mm one moved the alar rim faster than its own width (slope > 1), so -1 inverted the nostrils
            float latFactor = SmoothStep(0.002f, 0.018f, absX);
            d.x += side * (p.NostrilWidth * 0.0082f * wAlar * latFactor);
        }

        // 12. Nostril Height (raises/lowers alar wings)
        if (Mathf.Abs(p.NostrilHeight) > 1e-4f)
        {
            Vector3 alarC = new Vector3(side * 0.0145f, _noseTip.y - 0.0035f, _noseTip.z - 0.013f);
            float wAlar = EvalEllipsoid(wp - alarC, 0.015f, 0.014f, 0.018f) * aboveMouth;
            float latFactor = SmoothStep(0.003f, 0.018f, absX);
            d.y += p.NostrilHeight * 0.0075f * wAlar * latFactor;
        }

        return d;
    }

    private Vector3 EvalCheeksAndEars(in ActiveFaceParams p, Vector3 wp, float side, float absX, VertKind kind)
    {
        Vector3 d = Vector3.zero;
        Vector3 cheekC = wp.x >= 0f ? _cheekR : _cheekL;
        Vector3 buccalC = wp.x >= 0f ? _buccalR : _buccalL;

        // 1. Cheekbones (Zygomatic Arch)
        if (Mathf.Abs(p.CheekboneHeight) > 1e-4f || Mathf.Abs(p.CheekboneWidth) > 1e-4f || Mathf.Abs(p.CheekboneDepth) > 1e-4f)
        {
            // Keep lower eyelid cleanly protected from cheekbone moves. The guard ramp is 25mm tall (was 14mm, which squeezed an
            // 11mm lift into the skin under the lower lid: 8-10 inverted triangles at Cheekbone Height +1) and the lateral escape
            // uses the front-view distance from the eye axis, so it cannot reopen a steep band in front of the eyeball.
            float belowEye = SmoothStep(_eyeMid.y - _eyeRadius * 0.35f, _eyeMid.y - _eyeRadius * 1.9f, wp.y);
            float lxE = absX - _eyeHalfSpan, lyE = wp.y - _eyeMid.y;
            float outsideEye = SmoothStep(_eyeRadius * 1.25f, _eyeRadius * 2.15f, Mathf.Sqrt(lxE * lxE + lyE * lyE));
            float eyeGuard = Mathf.Max(belowEye, outsideEye);

            float wCheek = EvalEllipsoid(wp - cheekC, 0.044f, 0.032f, 0.044f) * eyeGuard;
            if (wCheek > 0.0005f)
            {
                if (Mathf.Abs(p.CheekboneHeight) > 1e-4f)
                    d.y += p.CheekboneHeight * 0.011f * wCheek;
                if (Mathf.Abs(p.CheekboneWidth) > 1e-4f)
                    d.x += side * (p.CheekboneWidth * 0.0135f * wCheek);
                if (Mathf.Abs(p.CheekboneDepth) > 1e-4f)
                {
                    Vector3 promDir = new Vector3(side * 0.45f, 0.12f, 0.88f);
                    d += promDir * (p.CheekboneDepth * 0.0125f * wCheek);
                }
            }
        }

        // 2. Cheek Fullness / Hollow (Buccal area between cheekbone and jawline)
        if (Mathf.Abs(p.CheekFullness) > 1e-4f)
        {
            float wBuc = EvalEllipsoid(wp - buccalC, 0.038f, 0.034f, 0.042f);
            float notMouth = SmoothStep(_mouthHalfW * 0.95f, _mouthHalfW * 1.50f, absX);
            float w = wBuc * notMouth;
            if (w > 0.0005f)
            {
                Vector3 outDir = new Vector3(side * 0.72f, -0.05f, 0.68f);
                d += outDir * (p.CheekFullness * 0.0125f * w);
            }
        }

        // 3. Ears (Skin only — strictly gated by lateral protrusion beyond ear root so cheek/skull stay untouched!)
        if (kind == VertKind.Skin &&
            (Mathf.Abs(p.EarSize) > 1e-4f || Mathf.Abs(p.EarProtrusion) > 1e-4f ||
             Mathf.Abs(p.EarHeight) > 1e-4f || Mathf.Abs(p.EarPoint) > 1e-4f))
        {
            Vector3 earC = wp.x >= 0f ? _earR : _earL;
            Vector3 earRoot = new Vector3(side * _earRootX, earC.y, _earFrontZ);

            // 18mm lateral ramp (was 11mm): spreads the ear-root shear of Ear Height / Size over the side of the head
            float latMask = SmoothStep(_earRootX - 0.012f, _earRootX + 0.006f, absX);
            float rearMask = SmoothStep(_earFrontZ + 0.016f, _earFrontZ - 0.005f, wp.z);
            // Plateau (not peaked) weight: the whole ear blade gets ~the same weight, so Ear Size is a uniform scale about
            // the root, Ear Height a rigid lift and Ear Outward Angle a true hinge. The old (1-e^2)^2 falloff gave the
            // ear's top/lobe only ~35% of the centre's weight, so ears bent / ballooned instead of rotating / scaling.
            float wEar = SmoothStep(1.0f, 0.5f, EllipsoidDist(wp - earC, 0.034f, 0.048f, 0.042f)) * latMask * rearMask;

            if (wEar > 0.0005f)
            {
                if (Mathf.Abs(p.EarSize) > 1e-4f)
                    d += (wp - earRoot) * (p.EarSize * 0.34f * wEar);

                if (Mathf.Abs(p.EarProtrusion) > 1e-4f)
                {
                    // True hinge rotation around the vertical ear attachment axis (earRoot.x, earRoot.z): +24 deg outward,
                    // -12 deg inward (the ear back sits close to the scalp; -24 folded 31 triangles of the ear into the head)
                    float prot = p.EarProtrusion < 0f ? p.EarProtrusion * 0.5f : p.EarProtrusion;
                    float angleRad = prot * 0.42f * wEar;
                    float dx = (wp.x - earRoot.x) * side; // positive outward
                    float dz = wp.z - earRoot.z;          // negative toward back of ear
                    float c = Mathf.Cos(angleRad);
                    float s = Mathf.Sin(angleRad);
                    // Rotating the rear edge (dz < 0) outward (+dx)
                    float newDx = dx * c - dz * s;
                    float newDz = dx * s + dz * c;
                    d.x += (newDx - dx) * side;
                    d.z += (newDz - dz);
                }

                if (Mathf.Abs(p.EarHeight) > 1e-4f)
                    d.y += p.EarHeight * 0.014f * wEar;

                if (Mathf.Abs(p.EarPoint) > 1e-4f)
                {
                    // Upper-posterior helix tip pulls smoothly into a sharp fantasy/elven point!
                    float topMask = SmoothStep(earC.y + 0.002f, earC.y + 0.022f, wp.y);
                    float backMask = SmoothStep(earC.z + 0.012f, earC.z - 0.014f, wp.z);
                    float tipW = wEar * topMask * backMask;
                    if (tipW > 0.0005f)
                    {
                        if (p.EarPoint >= 0f)
                        {
                            Vector3 pointDir = new Vector3(side * 0.48f, 0.72f, -0.50f);
                            d += pointDir * (p.EarPoint * 0.024f * tipW);
                        }
                        else
                        {
                            // Rounder / smaller helix top: contract it towards the ear centre (the reversed point direction
                            // drove the helix 24mm down/in through the skull: 72-86 inverted triangles at -1)
                            d += (earC - wp) * (-p.EarPoint * 0.35f * tipW);
                        }
                    }
                }
            }
        }

        return d;
    }

    private Vector3 EvalMouth(in ActiveFaceParams p, Vector3 wp, Vector3 wn, float side, float absX, VertKind kind)
    {
        if (Mathf.Abs(p.MouthHeight) < 1e-4f && Mathf.Abs(p.MouthWidth) < 1e-4f &&
            Mathf.Abs(p.MouthDepth) < 1e-4f && Mathf.Abs(p.MouthCornerHeight) < 1e-4f &&
            Mathf.Abs(p.LipUpperFullness) < 1e-4f && Mathf.Abs(p.LipLowerFullness) < 1e-4f &&
            Mathf.Abs(p.LipThickness) < 1e-4f && Mathf.Abs(p.MouthPout) < 1e-4f)
            return Vector3.zero;

        // Fast bounding reject outside mouth region
        if (absX > _mouthHalfW * 2.2f || wp.y > _noseTip.y + 0.005f || wp.y < _chinBottomY - 0.005f || wp.z < _mouthCenter.z - 0.045f)
            return Vector3.zero;

        Vector3 d = Vector3.zero;
        // Keep nose base above mouth clean
        float belowNose = SmoothStep(_noseBase.y + 0.002f, _upperLipY + 0.006f, wp.y);
        float wMouth = EvalEllipsoid(wp - _mouthCenter, _mouthHalfW * 1.65f, 0.028f, 0.036f) * belowNose;

        // 1. Mouth Height & Depth (note: faceLenShiftY was already applied to skin/beard in FaceLength!)
        // Raising the mouth compresses philtrum + upper lip together (ramp nose base -> mouth line): the philtrum alone is only
        // ~9mm tall on the female CC head, which folded 8 triangles at +1.
        if (Mathf.Abs(p.MouthHeight) > 1e-4f)
        {
            if (p.MouthHeight > 0f)
            {
                float bnU = SmoothStep(_noseBase.y + 0.002f, _mouthCenter.y, wp.y);
                d.y += p.MouthHeight * 0.011f * EvalEllipsoid(wp - _mouthCenter, _mouthHalfW * 1.65f, 0.028f, 0.036f) * bnU;
            }
            else
                d.y += p.MouthHeight * 0.011f * wMouth;
        }
        if (Mathf.Abs(p.MouthDepth) > 1e-4f)
            d.z += p.MouthDepth * 0.011f * wMouth;

        // 2. Mouth Width: a true horizontal stretch. Displacement grows linearly from the midline to the corners (which move
        // the most) and fades out over one more half-width into the cheeks. The old peaked ellipsoid moved the mid-lip
        // MORE than the corners, so +width bunched the lips toward the corners instead of widening the mouth.
        if (Mathf.Abs(p.MouthWidth) > 1e-4f)
        {
            Vector3 rel = wp - _mouthCenter;
            float stretch = Mathf.Clamp01(absX / _mouthHalfW);
            float outer = SmoothStep(_mouthHalfW * 2.0f, _mouthHalfW, absX);
            float wYZ = EvalEllipsoid(new Vector3(0f, rel.y, rel.z), 1f, 0.022f, 0.034f) * belowNose;
            d.x += side * (p.MouthWidth * 0.0075f * stretch * outer * wYZ);
        }

        // 3. Mouth Corner Tilt (+1 subtle smile lift, -1 stern frown drop)
        if (Mathf.Abs(p.MouthCornerHeight) > 1e-4f)
        {
            Vector3 cornerC = new Vector3(side * (_mouthHalfW * 0.98f), _mouthCenter.y, _mouthCenter.z - 0.008f);
            float wCor = EvalEllipsoid(wp - cornerC, 0.018f, 0.016f, 0.024f);
            d.y += p.MouthCornerHeight * 0.0085f * wCor;
        }

        // Outer-lip guard so the inner mouth never inverts: a SPATIAL depth-behind-the-lip-front weight (lower-face height
        // field). The old normal mask left the inward-facing inner lip behind while the vermilion moved up to 8mm through it
        // (Pout -1: 40-46 inverted triangles + teeth poking out).
        float frontLip = kind == VertKind.Beard ? 0.55f : HfLoFront(wp, 0.002f, 0.016f);
        if (frontLip <= 0.001f) return d;

        float horizLip = SmoothStep(_mouthHalfW * 1.25f, _mouthHalfW * 0.25f, absX);

        // 4. Upper Lip Fullness (vertical part anchored at the lip seam: only the upper contour moves up / down)
        if (Mathf.Abs(p.LipUpperFullness) > 1e-4f)
        {
            float wUp = EvalEllipsoid(wp - new Vector3(0f, _upperLipY, _mouthCenter.z + 0.002f),
                _mouthHalfW * 1.15f, 0.0115f, 0.020f) * belowNose;
            float aboveSeam = SmoothStep(_mouthCenter.y - 0.0015f, _mouthCenter.y + 0.0025f, wp.y);
            float w = wUp * aboveSeam * frontLip;
            float wy = w * SmoothStep(_mouthCenter.y + 0.0005f, _upperLipY + 0.003f, wp.y);
            d.z += p.LipUpperFullness * 0.0068f * w;
            d.y += p.LipUpperFullness * 0.0032f * wy * horizLip;
        }

        // 5. Lower Lip Fullness (vertical part anchored at the lip seam: only the lower contour moves)
        if (Mathf.Abs(p.LipLowerFullness) > 1e-4f)
        {
            float wLo = EvalEllipsoid(wp - new Vector3(0f, _lowerLipY, _mouthCenter.z + 0.001f),
                _mouthHalfW * 1.12f, 0.0125f, 0.020f);
            float belowSeam = SmoothStep(_mouthCenter.y + 0.0015f, _mouthCenter.y - 0.0025f, wp.y);
            float w = wLo * belowSeam * frontLip;
            float wy = w * SmoothStep(_mouthCenter.y - 0.0005f, _lowerLipY - 0.004f, wp.y);
            d.z += p.LipLowerFullness * 0.0072f * w;
            d.y -= p.LipLowerFullness * 0.0036f * wy * horizLip;
        }

        // 6. Lip Thickness (vermilion height): the seam stays closed, the outer contours move apart / together. The old
        // +-4mm step at the seam pulled the lips apart (+) or rammed them into each other (-) right at the mouth line.
        if (Mathf.Abs(p.LipThickness) > 1e-4f)
        {
            float wLip = EvalEllipsoid(wp - _mouthCenter, _mouthHalfW * 1.15f, 0.017f, 0.022f) * belowNose * frontLip;
            float rel = wp.y - _mouthCenter.y;
            float upS = SmoothStep(0.0005f, _upperLipY - _mouthCenter.y + 0.003f, rel);
            float loS = SmoothStep(-0.0005f, _lowerLipY - _mouthCenter.y - 0.004f, rel);
            d.y += p.LipThickness * 0.0052f * (upS - loS) * wLip;
            d.z += p.LipThickness * 0.0025f * wLip;
        }

        // 7. Lip Pout / Protrusion
        if (Mathf.Abs(p.MouthPout) > 1e-4f)
        {
            float wPout = EvalEllipsoid(wp - new Vector3(0f, _mouthCenter.y, _mouthCenter.z + 0.002f),
                _mouthHalfW * 1.18f, 0.018f, 0.024f) * belowNose * frontLip;
            d.z += p.MouthPout * 0.0095f * wPout;
        }

        return d;
    }

    private Vector3 EvalJawAndChin(in ActiveFaceParams p, Vector3 wp, Vector3 wn, float side, float absX, VertKind kind)
    {
        if (Mathf.Abs(p.JawWidth) < 1e-4f && Mathf.Abs(p.JawHeight) < 1e-4f &&
            Mathf.Abs(p.JawDepth) < 1e-4f && Mathf.Abs(p.JawDefinition) < 1e-4f &&
            Mathf.Abs(p.ChinHeight) < 1e-4f && Mathf.Abs(p.ChinWidth) < 1e-4f &&
            Mathf.Abs(p.ChinDepth) < 1e-4f && Mathf.Abs(p.ChinCleft) < 1e-4f)
            return Vector3.zero;

        // Fast reject above nose level
        if (wp.y > _noseTip.y + 0.005f) return Vector3.zero;

        Vector3 d = Vector3.zero;
        Vector3 jawC = wp.x >= 0f ? _jawR : _jawL;

        // 1. Jaw Width & Angle Height & Jaw Depth (Mandible)
        if (Mathf.Abs(p.JawWidth) > 1e-4f || Mathf.Abs(p.JawHeight) > 1e-4f || Mathf.Abs(p.JawDepth) > 1e-4f)
        {
            float wJaw = EvalEllipsoid(wp - jawC, 0.044f, 0.042f, 0.056f);
            float belowMouth = SmoothStep(_mouthCenter.y + 0.018f, _jawL.y + 0.005f, wp.y);
            float latMask = SmoothStep(0.018f, 0.042f, absX);
            float w = wJaw * belowMouth;

            if (w > 0.0005f)
            {
                if (Mathf.Abs(p.JawWidth) > 1e-4f)
                    d.x += side * (p.JawWidth * 0.0155f * w * latMask);
                if (Mathf.Abs(p.JawHeight) > 1e-4f)
                    d.y -= p.JawHeight * 0.0135f * w * latMask; // +1 drops jaw angle lower/squarer
            }

            if (Mathf.Abs(p.JawDepth) > 1e-4f)
            {
                float wLowerJaw = EvalEllipsoid(wp - new Vector3(0f, _chinTip.y + 0.010f, (_chinTip.z + _jawL.z) * 0.5f),
                    0.072f, 0.042f, 0.068f) * SmoothStep(_mouthCenter.y + 0.006f, _chinTip.y + 0.015f, wp.y);
                d.z += p.JawDepth * 0.0125f * wLowerJaw;
            }
        }

        // 2. Jawline Sharpness / Under-Jaw Definition (+1 tightens under-jaw upward; -1 fuller under-chin)
        if (Mathf.Abs(p.JawDefinition) > 1e-4f)
        {
            float wUnder = EvalEllipsoid(wp - new Vector3(0f, _chinBottomY + 0.004f, (_chinTip.z + _jawL.z) * 0.45f),
                0.068f, 0.032f, 0.064f);
            float underNorm = SmoothStep(0.05f, -0.45f, wn.y);
            d.y += p.JawDefinition * 0.0125f * wUnder * underNorm;
            // Subtle crisp lateral ridge along jaw edge
            float edgeW = EvalEllipsoid(wp - jawC, 0.032f, 0.022f, 0.044f) * SmoothStep(0.025f, 0.048f, absX);
            d.x += side * (p.JawDefinition * 0.0038f * edgeW);
        }

        // 3. Chin Length, Width, Depth, Cleft
        if (Mathf.Abs(p.ChinHeight) > 1e-4f || Mathf.Abs(p.ChinWidth) > 1e-4f ||
            Mathf.Abs(p.ChinDepth) > 1e-4f || Mathf.Abs(p.ChinCleft) > 1e-4f)
        {
            float belowLip = SmoothStep(_lowerLipY + 0.002f, _chinTip.y + 0.012f, wp.y);
            float wChin = EvalEllipsoid(wp - _chinTip, 0.038f, 0.034f, 0.040f) * belowLip;

            // Chin Length: its own vertical weight that ramps over the WHOLE lower-lip -> chin-tip span (the shared 14mm
            // belowLip ramp crammed up to 14.5mm of lift into the mentolabial fold: 6 inverted triangles at -1). Shortening is
            // capped at 10.5mm, the most that span can absorb without folding.
            if (Mathf.Abs(p.ChinHeight) > 1e-4f)
            {
                float wCH = EvalEllipsoid(wp - _chinTip, 0.038f, 0.050f, 0.040f) *
                            SmoothStep(_lowerLipY, _chinTip.y - 0.004f, wp.y);
                d.y -= p.ChinHeight * (p.ChinHeight > 0f ? 0.0145f : 0.0105f) * wCH;
            }

            if (wChin > 0.0005f)
            {

                if (Mathf.Abs(p.ChinWidth) > 1e-4f)
                {
                    float lat = SmoothStep(0.004f, 0.022f, absX);
                    d.x += side * (p.ChinWidth * 0.0125f * wChin * lat);
                }

                if (Mathf.Abs(p.ChinDepth) > 1e-4f)
                {
                    float front = kind == VertKind.Beard ? 1f : HfLoFront(wp, 0.002f, 0.016f);
                    d.z += p.ChinDepth * 0.0155f * wChin * front;
                }

                if (Mathf.Abs(p.ChinCleft) > 1e-4f && kind == VertKind.Skin)
                {
                    float front = HfLoFront(wp, 0.0015f, 0.006f);
                    float midGauss = Mathf.Exp(-(absX * absX) / (0.0048f * 0.0048f));
                    float yGauss = Mathf.Exp(-((wp.y - _chinTip.y) * (wp.y - _chinTip.y)) / (0.011f * 0.011f));
                    d.z -= p.ChinCleft * 0.0062f * midGauss * yGauss * front;
                }
            }
        }

        return d;
    }

    private static float EvalEllipsoid(Vector3 rel, float rx, float ry, float rz)
    {
        float x = rel.x / rx;
        float y = rel.y / ry;
        float z = rel.z / rz;
        float e2 = x * x + y * y + z * z;
        if (e2 >= 1f) return 0f;
        float t = 1f - e2;
        return t * t;
    }

    private static float EllipsoidDist(Vector3 rel, float rx, float ry, float rz)
    {
        float x = rel.x / rx;
        float y = rel.y / ry;
        float z = rel.z / rz;
        return Mathf.Sqrt(x * x + y * y + z * z);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        // Measured landmarks can collapse two edges onto each other on unusual heads: never divide by zero (a NaN here
        // would propagate into the vertex buffer and blow the whole head up).
        float span = edge1 - edge0;
        if (Mathf.Abs(span) < 1e-7f) return x >= edge0 ? 1f : 0f;
        float t = Mathf.Clamp01((x - edge0) / span);
        return t * t * (3f - 2f * t);
    }

    // =========================================================================
    // Welded Delta-Rotation Normal Recalculation (zero UV seam cracking!)
    // =========================================================================
    /// <param name="outTangents">Base tangents on entry (or null): rotated with the same per-weld rotation as the normal and
    /// re-orthogonalized against it. Uploading the unrotated base tangents left the HDRP tangent frame skewed by up to
    /// 55-87 degrees on bent skin, which distorts / shears the normal-map detail ("shading clipping").</param>
    private static void RecalculateDirtyNormals(FaceMeshData fm, Vector3[] positions, bool[] dirty, Vector3[] outNormals, Vector3[] outTangents)
    {
        int vc = fm.VertCount;
        int wc = fm.WeldCount;
        if (fm.Indices == null || fm.Indices.Length < 3 || wc <= 0) return;

        int triCount = fm.Indices.Length / 3;
        if (fm.NormAffectedScratch == null || fm.NormAffectedScratch.Length != wc)
            fm.NormAffectedScratch = new bool[wc];
        else
            Array.Clear(fm.NormAffectedScratch, 0, wc);

        if (fm.NormAccumScratch == null || fm.NormAccumScratch.Length != wc)
            fm.NormAccumScratch = new Vector3[wc];
        else
            Array.Clear(fm.NormAccumScratch, 0, wc);

        var affected = fm.NormAffectedScratch;
        var accum = fm.NormAccumScratch;

        for (int t = 0; t < triCount; t++)
        {
            int a = fm.Indices[t * 3], b = fm.Indices[t * 3 + 1], c = fm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            if (!dirty[a] && !dirty[b] && !dirty[c]) continue;
            affected[fm.WeldId[a]] = true;
            affected[fm.WeldId[b]] = true;
            affected[fm.WeldId[c]] = true;
        }

        for (int t = 0; t < triCount; t++)
        {
            int a = fm.Indices[t * 3], b = fm.Indices[t * 3 + 1], c = fm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            int wa = fm.WeldId[a], wb = fm.WeldId[b], wcI = fm.WeldId[c];
            if (!affected[wa] && !affected[wb] && !affected[wcI]) continue;
            Vector3 fn = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            if (affected[wa]) accum[wa] += fn;
            if (affected[wb] && wb != wa) accum[wb] += fn;
            if (affected[wcI] && wcI != wa && wcI != wb) accum[wcI] += fn;
        }

        for (int i = 0; i < vc; i++)
        {
            // Keep eyeball normals pristine (spherical cornea/iris lighting never distorts)
            if (fm.Kinds[i] == VertKind.Eye) continue;
            int w = fm.WeldId[i];
            if (!affected[w]) continue;
            Vector3 bAcc = fm.BaseWeldAccum[w];
            Vector3 nAcc = accum[w];
            if (bAcc.sqrMagnitude < 1e-14f || nAcc.sqrMagnitude < 1e-14f) continue;
            Quaternion rot = Quaternion.FromToRotation(bAcc.normalized, nAcc.normalized);
            Vector3 n = (rot * fm.BaseNormals[i]).normalized;
            outNormals[i] = n;
            if (outTangents != null)
            {
                Vector3 t = rot * fm.BaseTangents[i];
                t -= n * Vector3.Dot(t, n);
                float tl = t.magnitude;
                if (tl > 1e-6f) outTangents[i] = t / tl;
            }
        }
    }

    // =========================================================================
    // Binding: Head + Eye + Eyebrow + Eyelash + Beard + Hair -> Canonical Space
    // =========================================================================
    private static int ComputeHeadSignature(TargetContext ctx)
    {
        unchecked
        {
            int h = 23;
            var head = ctx.FindHeadRenderer();
            if (head != null && head.rendererData.mesh != null)
            {
                h = h * 31 + head.GetInstanceID();
                h = h * 31 + head.rendererData.mesh.GetInstanceID();
            }
            // Only hash head-companion renderers (eyes, brows, lashes, teeth, hair, beard) so equipping/unequipping
            // weapons, armor, gloves, boots, or hand meshes NEVER invalidates FaceMorphEngine or re-runs K-NN hair anchoring!
            var markers = ctx.Markers?.KandraMarkers;
            foreach (var r in ctx.Renderers)
            {
                if (r == null || r == head || r.rendererData.mesh == null) continue;
                var mesh = r.rendererData.mesh;
                bool isCompanion = TargetContext.IsHeadCompanionMeshName(mesh.Name) || r.GetComponentInParent<HairController>() != null;
                if (!isCompanion && markers != null)
                {
                    for (int i = 0; i < markers.Length; i++)
                    {
                        var mk = markers[i];
                        if (mk.Renderer != r) continue;
                        if ((mk.MaterialType & (RendererMarkerMaterialType.Head | RendererMarkerMaterialType.Face |
                                                RendererMarkerMaterialType.Eyes | RendererMarkerMaterialType.Eyebrows)) != 0)
                        {
                            isCompanion = true;
                            break;
                        }
                    }
                }
                if (!isCompanion) continue;
                h = h * 31 + r.GetInstanceID();
                h = h * 31 + mesh.GetInstanceID();
            }
            return h;
        }
    }

    private bool EnsureBound(TargetContext ctx)
    {
        if (ctx.RootObject == null || ctx.Rig == null) return false;
        int sig = ComputeHeadSignature(ctx);
        if (_boundRoot == ctx.RootObject && _boundRig == ctx.Rig && _boundSignature == sig && _headMesh != null)
            return true;

        // Private mesh copies first (see BodyMorphEngine.EnsureBound): never deform a mesh NPCs share.
        if (!MeshIsolation.EnsureIsolated(ctx))
            return false;
        sig = ComputeHeadSignature(ctx); // renderers may have just switched to their copies

        var prevRoot = _boundRoot;
        bool sameRoot = prevRoot != null && RuntimeCompat.Same(prevRoot, ctx.RootObject);

        var previous = new List<FaceMeshData>(_meshes);
        _meshes.Clear();
        _byName.Clear();
        _headMesh = null;
        _neckSeamPts = Array.Empty<Vector3>();
        _boundRoot = ctx.RootObject;
        _boundRig = ctx.Rig;
        _boundSignature = sig;

        var mgr = KandraRendererManager.Instance;
        if (mgr == null || mgr.StreamingManager == null) return false;

        var headRenderer = ctx.FindHeadRenderer();
        if (headRenderer == null || headRenderer.rendererData.mesh == null)
        {
            _boundSignature = 0;
            return false;
        }

        var headData = LoadFaceMesh(mgr, ctx, headRenderer, isPrimaryHead: true, defaultKind: VertKind.Skin);
        if (headData == null)
        {
            _boundSignature = 0;
            return false;
        }
        _headMesh = headData;
        _meshes.Add(headData);
        _byName[headData.Mesh.Name] = headData;

        // Bind companion head-mounted meshes: separate Eyes, Eyebrows, Eyelashes, Beards, Hair
        var markerByRenderer = new Dictionary<KandraRenderer, RendererMarkerMaterialType>();
        if (ctx.Markers != null && ctx.Markers.KandraMarkers != null)
        {
            foreach (var mk in ctx.Markers.KandraMarkers)
            {
                if (mk.Renderer == null) continue;
                if (markerByRenderer.TryGetValue(mk.Renderer, out var existing))
                    markerByRenderer[mk.Renderer] = existing | mk.MaterialType;
                else
                    markerByRenderer[mk.Renderer] = mk.MaterialType;
            }
        }

        var boundMeshIds = new HashSet<int> { headData.Mesh.GetInstanceID() };
        foreach (var r in ctx.Renderers)
        {
            if (r == null || r == headRenderer || r.rendererData.mesh == null) continue;
            var mesh = r.rendererData.mesh;
            if (!boundMeshIds.Add(mesh.GetInstanceID())) continue;

            if (!TryClassifyCompanionMesh(r, mesh, markerByRenderer, out VertKind compKind))
                continue;

            var fm = LoadFaceMesh(mgr, ctx, r, isPrimaryHead: false, defaultKind: compKind);
            if (fm != null)
            {
                _meshes.Add(fm);
                if (!_byName.ContainsKey(fm.Mesh.Name))
                    _byName[fm.Mesh.Name] = fm;
            }
        }

        // Restore any dropped meshes on the SAME character (e.g. unequipped hair/beard/eyebrow) back to vanilla.
        // Switching between different character roots (world Hero <-> Inventory preview) must leave the other root's GPU morphs intact.
        if (sameRoot)
        {
            foreach (var old in previous)
            {
                if (old.Mesh == null || !old.HasUploadedNonZero) continue;
                int oldId = old.Mesh.GetInstanceID();
                bool stillBound = false;
                for (int i = 0; i < _meshes.Count; i++)
                {
                    if (_meshes[i].Mesh != null && _meshes[i].Mesh.GetInstanceID() == oldId)
                    {
                        stillBound = true;
                        break;
                    }
                }
                if (stillBound) continue;
                KandraGpu.Upload(old.Mesh, old.BasePositions, old.BaseNormals, old.BaseTangents, old.VertCount, true, "FaceMorph");
                old.HasUploadedNonZero = false;
                _sessionTouched.Remove(oldId);
            }
        }

        if (!BuildCanonicalHeadSpace(ctx, ctx.Rig))
        {
            Plugin.Log.LogWarning("[FaceMorph] Could not derive bind-pose canonical head space; face sliders disabled for this rig.");
            _meshes.Clear();
            _byName.Clear();
            _headMesh = null;
            _boundSignature = 0;
            return false;
        }

        // A re-bind (hair/beard/gear swap, new session or game load reusing the SAME KandraMesh) creates fresh FaceMeshData
        // with HasUploadedNonZero=false. If the GPU still holds our previous deltas for that mesh, ApplyAll would then skip it
        // as "already pristine" once all sliders are 0 and the old morph stayed stuck on screen. Carry the dirty flag over.
        foreach (var fm in _meshes)
        {
            if (fm.Mesh == null) continue;
            int id = fm.Mesh.GetInstanceID();
            bool wasDirty = _sessionTouched.TryGetValue(id, out var touched) && touched.HasUploadedNonZero;
            if (!wasDirty)
            {
                foreach (var old in previous)
                {
                    if (old.Mesh != null && old.HasUploadedNonZero && old.Mesh.GetInstanceID() == id)
                    {
                        wasDirty = true;
                        break;
                    }
                }
            }
            if (wasDirty)
            {
                fm.HasUploadedNonZero = true;
                _sessionTouched[id] = fm;
            }
        }

        DetectNeckSeamAndProtect();
        MeasureFacialLandmarks();
        BuildBrowRig();
        BuildMaskNormals();
        BuildLowerFaceField();
        BuildFollowers();
        BuildTeethAnchors();
        return true;
    }

    private static bool TryClassifyCompanionMesh(
        KandraRenderer r, KandraMesh mesh,
        Dictionary<KandraRenderer, RendererMarkerMaterialType> markerMap,
        out VertKind kind)
    {
        kind = VertKind.Skin;
        string ml = (mesh.Name ?? "").ToLowerInvariant();
        string goL = (r.gameObject.name ?? "").ToLowerInvariant();

        // Never bind body/armor/clothing meshes!
        if (ml.Contains("body") || ml.Contains("torso") || ml.Contains("armor") ||
            ml.Contains("cloth") || ml.Contains("loin") || ml.Contains("glove") ||
            ml.Contains("boot") || ml.Contains("pant") || ml.Contains("shirt"))
            return false;

        if (markerMap.TryGetValue(r, out var mtype))
        {
            if ((mtype & RendererMarkerMaterialType.Eyes) != 0) { kind = VertKind.Eye; return true; }
            if ((mtype & RendererMarkerMaterialType.Eyebrows) != 0) { kind = VertKind.Eyebrow; return true; }
            if ((mtype & RendererMarkerMaterialType.Body) != 0) return false;
        }

        var hc = r.GetComponentInParent<HairController>();
        if (hc != null)
        {
            kind = hc.IsBeard ? VertKind.Beard : VertKind.Hair;
            return true;
        }

        if (ml.Contains("lash") || goL.Contains("lash")) { kind = VertKind.Eyelash; return true; }
        // Eye occlusion / tear-line shells sit ON the lid margins: they must follow the lids, never the rigid eyeball
        if (IsLidShellName(ml) || IsLidShellName(goL)) { kind = VertKind.Eyelash; return true; }
        if (ml.Contains("brow") || goL.Contains("brow")) { kind = VertKind.Eyebrow; return true; }
        if ((ml.Contains("eye") || goL.Contains("eye")) && !ml.Contains("brow") && !ml.Contains("lash")) { kind = VertKind.Eye; return true; }
        if (ml.Contains("teeth") || ml.Contains("tooth") || ml.Contains("tongue")) { kind = VertKind.Teeth; return true; }
        if (ml.Contains("beard") || ml.Contains("mustache") || goL.Contains("beard")) { kind = VertKind.Beard; return true; }
        if (ml.Contains("hair") || ml.Contains("scalp") || goL.Contains("hair")) { kind = VertKind.Hair; return true; }

        return false;
    }

    private static bool IsLidShellName(string lower)
    {
        return lower.Contains("occlusion") || lower.Contains("tearline") || lower.Contains("tear_line") ||
               lower.Contains("tear line") || lower.Contains("eyeao") || lower.Contains("eye_ao");
    }

    private static FaceMeshData LoadFaceMesh(
        KandraRendererManager mgr, TargetContext ctx, KandraRenderer r, bool isPrimaryHead, VertKind defaultKind)
    {
        try
        {
            var mesh = r.rendererData.mesh;
            var data = KandraMeshBlob.Load(mesh);
            if (data == null) return null;
            int vc = mesh.vertexCount;
            if (vc <= 0) return null;

            var fm = new FaceMeshData
            {
                Renderer = r,
                Mesh = mesh,
                VertCount = vc,
                IsPrimaryHead = isPrimaryHead,
                BasePositions = new Vector3[vc],
                BaseNormals = new Vector3[vc],
                BaseTangents = new Vector3[vc],
                MorphDeltas = new Vector3[vc],
                FinalPositions = new Vector3[vc],
                FinalNormals = new Vector3[vc],
                FinalTangents = new Vector3[vc],
                CanonPositions = new Vector3[vc],
                CanonNormals = new Vector3[vc],
                MaskNormals = new Vector3[vc],
                CanonDisp = new Vector3[vc],
                Kinds = new VertKind[vc],
                SeamProtect = new float[vc],
                VertDirty = new bool[vc]
            };

            int bpCount = mesh.bindposesCount;
            var used = r.rendererData.bones;
            int bc = used != null ? Mathf.Min(bpCount, used.Length) : 0;
            fm.BoneCount = bc;
            fm.BindPoses = new float3x4[bc];
            fm.UsedBones = new ushort[bc];
            fm.SlotWeight = new float[bc];
            for (int b = 0; b < bc; b++)
            {
                fm.BindPoses[b] = data.BindPoses[b];
                fm.UsedBones[b] = used[b];
            }

            for (int i = 0; i < vc; i++)
            {
                CompressedVertex cv = data.Vertices[i];
                Vector3 p = cv.Pos();
                Vector3 n = cv.Nrm();
                Vector3 t = cv.Tan();
                fm.BasePositions[i] = new Vector3(p.x, p.y, p.z);
                fm.BaseNormals[i] = new Vector3(n.x, n.y, n.z).normalized;
                fm.BaseTangents[i] = new Vector3(t.x, t.y, t.z).normalized;
                fm.Kinds[i] = defaultKind;
                fm.SeamProtect[i] = 1f;

                var bw = data.BoneWeights[i];
                if (!isPrimaryHead)
                {
                    fm.Weights ??= new PackedBonesWeights[vc];
                    fm.Weights[i] = bw;
                }
                if (bw.I0() < bc) fm.SlotWeight[bw.I0()] += bw.W0();
                if (bw.I1() < bc) fm.SlotWeight[bw.I1()] += bw.W1();
                if (bw.I2() < bc) fm.SlotWeight[bw.I2()] += bw.W2();
                if (bw.I3() < bc) fm.SlotWeight[bw.I3()] += bw.W3();
            }

            fm.Indices = new ushort[data.Indices.Length];
            for (uint i = 0; i < data.Indices.Length; i++)
                fm.Indices[i] = data.Indices[i];

            // Classify submesh vertices on primary Head mesh (Eyes, Eyebrows, Eyelashes, Teeth, Skin)
            if (isPrimaryHead && mesh.submeshes != null && mesh.submeshes.Length > 0)
            {
                var mats = r.rendererData.RenderingMaterials;
                var subKinds = new VertKind[mesh.submeshes.Length];
                for (int s = 0; s < subKinds.Length; s++)
                {
                    subKinds[s] = VertKind.Skin;
                    string matName = (mats != null && s < mats.Length && mats[s] != null) ? mats[s].name.ToLowerInvariant() : "";
                    if (matName.Contains("lash") || IsLidShellName(matName)) subKinds[s] = VertKind.Eyelash;
                    else if (matName.Contains("brow")) subKinds[s] = VertKind.Eyebrow;
                    else if (matName.Contains("eye") || matName.Contains("cornea") || matName.Contains("sclera")) subKinds[s] = VertKind.Eye;
                    else if (matName.Contains("teeth") || matName.Contains("tooth") || matName.Contains("tongue") || matName.Contains("mouth") || matName.Contains("oral")) subKinds[s] = VertKind.Teeth;
                }

                if (ctx.Markers != null && ctx.Markers.KandraMarkers != null)
                {
                    foreach (var mk in ctx.Markers.KandraMarkers)
                    {
                        if (mk.Renderer != r || mk.Index < 0 || mk.Index >= subKinds.Length) continue;
                        if ((mk.MaterialType & RendererMarkerMaterialType.Eyes) != 0) subKinds[mk.Index] = VertKind.Eye;
                        else if ((mk.MaterialType & RendererMarkerMaterialType.Eyebrows) != 0) subKinds[mk.Index] = VertKind.Eyebrow;
                    }
                }

                for (int s = 0; s < mesh.submeshes.Length; s++)
                {
                    VertKind sk = subKinds[s];
                    if (sk == VertKind.Skin) continue;
                    uint start = mesh.submeshes[s].indexStart;
                    uint end = Math.Min((uint)fm.Indices.Length, start + mesh.submeshes[s].indexCount);
                    for (uint idx = start; idx < end; idx++)
                    {
                        int vi = fm.Indices[idx];
                        if (vi < vc) fm.Kinds[vi] = sk;
                    }
                }
            }

            return fm;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[FaceMorph] LoadFaceMesh skipped '{r?.rendererData.mesh?.Name}': {ex.Message}");
            return null;
        }
    }

    // =========================================================================
    // BODY SKULL: the body mesh's back / top of the head follows the face sliders
    // =========================================================================

    private void UpdateBodySkull(TargetContext ctx, in ActiveFaceParams p, float eyeDx, float eyeFaceWidthDx, float eyeDy,
        float eyeDz, float eyeScaleG, float faceLenShiftY, float mouthDy, float mouthDz, in BrowRef rigidRef)
    {
        var bm = Plugin.BodyMorphs;
        if (bm == null) return;
        // Nothing to evaluate and nothing to clear: don't even touch the body
        if (!p.AnyActive && (_bodySkull == null || !_bodySkull.Sent)) return;
        var bs = EnsureBodySkull(ctx, bm);
        if (bs == null) return;

        var dense = bs.Dense;
        bool changed = false, any = false;
        if (p.AnyActive)
        {
            for (int k = 0; k < bs.Idx.Length; k++)
            {
                Vector3 d = EvaluateVertex(in p, bs.CanonPos[k], bs.CanonNrm[k], VertKind.Skin, eyeDx, eyeFaceWidthDx, eyeDy, eyeDz,
                    eyeScaleG, faceLenShiftY, mouthDy, mouthDz, Vector3.zero, 0f, in rigidRef, applyGuard: false);
                Vector3 md = d.sqrMagnitude > 1e-12f ? bs.CanonToMesh.MultiplyVector(d * bs.Protect[k]) : Vector3.zero;
                int vi = bs.Idx[k];
                if ((md - dense[vi]).sqrMagnitude > 1e-14f) changed = true;
                dense[vi] = md;
                if (md.sqrMagnitude > 1e-14f) any = true;
            }
        }
        else
        {
            Array.Clear(dense, 0, dense.Length);
            changed = true;
        }
        if (!changed && any == bs.Sent) return; // e.g. a nose / mouth slider: the skull did not move, no body re-upload

        bm.SetHeadDeltas(bs.MeshName, any ? dense : null);
        bs.Sent = any;
        Plugin.Sculpt?.RefreshMorphComposition(); // brush raycasts / OBJ export see the moved skull
    }

    private BodySkull EnsureBodySkull(TargetContext ctx, BodyMorphEngine bm)
    {
        if (_headMesh == null || _headMesh.BindPoses == null || _headMesh.SlotWeight == null || _neckBandY == float.MinValue)
            return null;
        if (!bm.TryGetSkullHost(ctx, out string name, out var pos, out var nrm, out var bps, out var used, out int bc))
            return null;
        if (_bodySkull != null && _bodySkull.KeyBase == pos && _bodySkull.KeyHead == _headMesh) return _bodySkull;
        if (_bodySkullFailBase == pos && _bodySkullFailHead == _headMesh) return null; // already known: no skull on this body
        _bodySkull = null;
        _bodySkullFailBase = pos;
        _bodySkullFailHead = _headMesh;

        // Bone shared by body and head that carries most of the head mesh's skin weight (the Head bone): maps the body's bind
        // space into the head's, exactly like the seam scan, so coincident seam vertices land on the same canonical point.
        var headSlots = SlotMap(_headMesh);
        int bSlot = -1, hSlot = -1;
        float bestW = -1f;
        for (int s = 0; s < bc; s++)
        {
            if (!headSlots.TryGetValue(used[s], out int hs) || hs >= _headMesh.BindPoses.Length || hs >= _headMesh.SlotWeight.Length)
                continue;
            if (_headMesh.SlotWeight[hs] > bestW) { bestW = _headMesh.SlotWeight[hs]; bSlot = s; hSlot = hs; }
        }
        if (bSlot < 0) return null;

        Matrix4x4 toCanon = _headToCanon * (ToMatrix(in _headMesh.BindPoses[hSlot]).inverse * ToMatrix(in bps[bSlot]));
        Matrix4x4 canonToMesh = toCanon.inverse;
        Matrix4x4 normalMat = canonToMesh.transpose;

        // Head + upper neck only (never the torso / arms); the neck seam is pinned exactly like the head mesh's own
        // (same formula, so the two meshes agree everywhere along their shared border).
        float yLo = _neckBandY - 0.03f, yHi = _headTopY + 0.12f;
        float outerSq = SeamOuter * SeamOuter;
        var idx = new List<int>(4096);
        var cp = new List<Vector3>(4096);
        var cn = new List<Vector3>(4096);
        var pr = new List<float>(4096);
        float topY = float.MinValue;
        for (int i = 0; i < pos.Length; i++)
        {
            Vector3 wp = toCanon.MultiplyPoint3x4(pos[i]);
            if (wp.y < yLo || wp.y > yHi || Mathf.Abs(wp.x) > 0.16f) continue;
            float protect = SmoothStep(yLo, _neckBandY, wp.y);
            if (wp.y <= _neckBandY + SeamOuter && _neckSeamPts.Length > 0)
            {
                float minD2 = outerSq;
                for (int s = 0; s < _neckSeamPts.Length; s++)
                {
                    float d2 = (wp - _neckSeamPts[s]).sqrMagnitude;
                    if (d2 < minD2) minD2 = d2;
                }
                if (minD2 < outerSq) protect *= SmoothStep(SeamInner, SeamOuter, Mathf.Sqrt(minD2));
            }
            if (protect <= 0.0005f) continue;
            Vector3 n = nrm != null && i < nrm.Length ? normalMat.MultiplyVector(nrm[i]) : Vector3.zero;
            idx.Add(i);
            cp.Add(wp);
            cn.Add(n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up);
            pr.Add(protect);
            if (wp.y > topY) topY = wp.y;
        }
        if (idx.Count == 0)
        {
            Plugin.Log.LogInfo($"[FaceMorph] Body skull: no head vertices on '{name}'.");
            return null;
        }

        _bodySkull = new BodySkull
        {
            KeyBase = pos,
            KeyHead = _headMesh,
            MeshName = name,
            Idx = idx.ToArray(),
            CanonPos = cp.ToArray(),
            CanonNrm = cn.ToArray(),
            Protect = pr.ToArray(),
            CanonToMesh = canonToMesh,
            Dense = new Vector3[pos.Length],
        };
        _bodySkullFailBase = null;
        _bodySkullFailHead = null;
        Plugin.Log.LogInfo($"[FaceMorph] Body skull: {idx.Count} vertices of '{name}' follow the face sliders " +
                           $"(neck band {_neckBandY * 1000f:F1}mm, body skull top {topY * 1000f:F1}mm, head mesh top {_headTopY * 1000f:F1}mm).");
        return _bodySkull;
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

    private static Dictionary<int, int> SlotMap(FaceMeshData fm)
    {
        var map = new Dictionary<int, int>(fm.BoneCount);
        for (int s = 0; s < fm.BoneCount; s++)
        {
            int ri = fm.UsedBones[s];
            if (!map.ContainsKey(ri)) map[ri] = s;
        }
        return map;
    }

    private static Matrix4x4 ComputeMeshToHead(FaceMeshData fm, FaceMeshData headMesh, Dictionary<int, int> headSlots, Transform[] bones)
    {
        int bestSlot = -1;
        float bestW = -1f;
        for (int s = 0; s < fm.BoneCount; s++)
        {
            if (!headSlots.ContainsKey(fm.UsedBones[s])) continue;
            if (fm.SlotWeight[s] > bestW) { bestW = fm.SlotWeight[s]; bestSlot = s; }
        }
        if (bestSlot >= 0)
        {
            int hSlot = headSlots[fm.UsedBones[bestSlot]];
            return ToMatrix(in headMesh.BindPoses[hSlot]).inverse * ToMatrix(in fm.BindPoses[bestSlot]);
        }

        // Fallback via dominant bone world pose
        if (fm.BoneCount == 0 || headMesh.BoneCount == 0) return Matrix4x4.identity;
        int ms = 0; float mw = -1f;
        for (int s = 0; s < fm.BoneCount; s++) if (fm.SlotWeight[s] > mw) { mw = fm.SlotWeight[s]; ms = s; }
        int hs = 0; float hw = -1f;
        for (int s = 0; s < headMesh.BoneCount; s++) if (headMesh.SlotWeight[s] > hw) { hw = headMesh.SlotWeight[s]; hs = s; }
        var mb = fm.UsedBones[ms] < bones.Length ? bones[fm.UsedBones[ms]] : null;
        var hb = headMesh.UsedBones[hs] < bones.Length ? bones[headMesh.UsedBones[hs]] : null;
        if (mb == null || hb == null) return Matrix4x4.identity;
        Matrix4x4 mWorld = mb.localToWorldMatrix * ToMatrix(in fm.BindPoses[ms]);
        Matrix4x4 hWorld = hb.localToWorldMatrix * ToMatrix(in headMesh.BindPoses[hs]);
        return hWorld.inverse * mWorld;
    }

    private bool BuildCanonicalHeadSpace(TargetContext ctx, KandraRig rig)
    {
        Transform[] bones = rig.bones;
        if (bones == null || bones.Length == 0 || _headMesh == null || _headMesh.BoneCount == 0)
            return false;

        var headSlots = SlotMap(_headMesh);

        // Dominant head bone on Head mesh (nearly always "Head")
        int headSlot = 0;
        float bestW = -1f;
        for (int s = 0; s < _headMesh.BoneCount; s++)
        {
            int ri = _headMesh.UsedBones[s];
            string bn = (rig.boneNames != null && ri < rig.boneNames.Length)
                ? rig.boneNames[ri].ToString().ToLowerInvariant()
                : (ri < bones.Length && bones[ri] != null ? bones[ri].name.ToLowerInvariant() : "");
            if (bn == "head" || bn.EndsWith(":head") || bn.EndsWith("_head"))
            {
                headSlot = s;
                bestW = float.MaxValue;
            }
            else if (bestW < float.MaxValue && _headMesh.SlotWeight[s] > bestW)
            {
                bestW = _headMesh.SlotWeight[s];
                headSlot = s;
            }
        }

        int headRigIdx = _headMesh.UsedBones[headSlot];
        Transform headTf = headRigIdx < bones.Length ? bones[headRigIdx] : null;
        if (headTf == null) return false;
        _rigBones = bones;
        _headDomSlot = headSlot;

        // Derive metres-per-bind-unit from Head bone skinning transform
        Matrix4x4 headBind = ToMatrix(in _headMesh.BindPoses[headSlot]);
        Matrix4x4 headSkin = headTf.localToWorldMatrix * headBind;
        float scale = 1f;
        float det = Mathf.Abs(headSkin.determinant);
        if (det > 1e-12f && !float.IsNaN(det) && !float.IsInfinity(det))
            scale = Mathf.Pow(det, 1f / 3f);
        if (scale < 1e-4f || scale > 1e4f) scale = 1f;

        // Primary axis derivation: map Head mesh into the Body mesh's bind-pose anatomical frame if available
        // (100% animation-independent!), else derive from Head bone + rig axes!
        Vector3 right = Vector3.zero, up = Vector3.zero, fwd = Vector3.zero;
        bool gotAxes = TryDeriveAxesFromBodyBind(ctx, rig, headSlots, out right, out up, out fwd);

        if (!gotAxes)
        {
            // Fallback: rig root anatomical directions mapped into Head bind space via the LIVE Head bone. The live pose
            // carries the idle animation's head pitch/yaw/roll, which would tilt the canonical frame (and break the
            // mid-sagittal symmetry). Kandra meshes are authored in model space, so snap each axis to the nearest bind-space
            // cardinal axis when it is within ~20 degrees: this removes the idle sway while still handling exotic exports.
            Transform rigTf = rig.transform != null ? rig.transform : ctx.RootObject.transform;
            Matrix4x4 worldToHeadBind = headSkin.inverse;
            Vector3 r = worldToHeadBind.MultiplyVector(rigTf.right);
            Vector3 u = worldToHeadBind.MultiplyVector(rigTf.up);
            Vector3 f = worldToHeadBind.MultiplyVector(rigTf.forward);
            if (r.sqrMagnitude < 1e-8f || u.sqrMagnitude < 1e-8f) return false;
            r = r.normalized;
            u = u.normalized;
            Vector3 rSnap = SnapToCardinal(r, 0.94f);
            Vector3 uSnap = SnapToCardinal(u, 0.94f);
            if (rSnap != Vector3.zero && uSnap != Vector3.zero && Mathf.Abs(Vector3.Dot(rSnap, uSnap)) < 0.5f)
            {
                r = rSnap;
                u = uSnap;
            }
            right = r;
            up = (u - right * Vector3.Dot(u, right)).normalized;
            fwd = Vector3.Cross(right, up).normalized;
            if (Vector3.Dot(fwd, f) < 0f) fwd = -fwd;
        }

        Vector3 headBindOrigin = headBind.inverse.MultiplyPoint3x4(Vector3.zero);

        // Initial transform into metres (origin near Head bone)
        Matrix4x4 BuildHeadToCanon(Vector3 rAx, Vector3 uAx, Vector3 fAx, Vector3 orig)
        {
            var rotM = Matrix4x4.identity;
            rotM.SetRow(0, new Vector4(rAx.x, rAx.y, rAx.z, 0f));
            rotM.SetRow(1, new Vector4(uAx.x, uAx.y, uAx.z, 0f));
            rotM.SetRow(2, new Vector4(fAx.x, fAx.y, fAx.z, 0f));
            return Matrix4x4.Scale(new Vector3(scale, scale, scale)) * rotM * Matrix4x4.Translate(-orig);
        }

        Matrix4x4 headToCanon = BuildHeadToCanon(right, up, fwd, headBindOrigin);

        // Transform all meshes temporarily to verify +Z points out of the face & center X=0 on exact eye midpoint!
        TransformAllToCanon(headToCanon, headSlots, bones, scale, buildWelds: false);

        // Verify +Z direction using Eye vertices (eyes always sit on the FRONT half of the head!)
        Vector3 skinCenter = ComputeCentroid(_headMesh, VertKind.Skin);
        Vector3 eyeAllCenter = ComputeEyeAllCentroid(out int eyeN);
        if (eyeN > 8 && eyeAllCenter.z < skinCenter.z)
        {
            fwd = -fwd;
            right = -right;
            headToCanon = BuildHeadToCanon(right, up, fwd, headBindOrigin);
            TransformAllToCanon(headToCanon, headSlots, bones, scale, buildWelds: false);
        }
        else if (eyeN <= 8)
        {
            // Fallback: nose tip protrudes further along +Z than back of skull around mid-height
            float maxPosZ = float.MinValue, maxNegZ = float.MaxValue;
            for (int i = 0; i < _headMesh.VertCount; i++)
            {
                float z = _headMesh.CanonPositions[i].z - skinCenter.z;
                if (z > maxPosZ) maxPosZ = z;
                if (z < maxNegZ) maxNegZ = z;
            }
            // Note: occiput extends slightly further back than nose in some meshes, so check front-facing normals instead
            float posNormalFront = 0f;
            for (int i = 0; i < _headMesh.VertCount; i++)
            {
                if (_headMesh.CanonPositions[i].z > skinCenter.z + 0.06f && _headMesh.CanonNormals[i].z > 0.5f)
                    posNormalFront += 1f;
            }
            if (posNormalFront < 5f && Mathf.Abs(maxNegZ) > maxPosZ)
            {
                fwd = -fwd;
                right = -right;
                headToCanon = BuildHeadToCanon(right, up, fwd, headBindOrigin);
                TransformAllToCanon(headToCanon, headSlots, bones, scale, buildWelds: false);
            }
        }

        // Exact mid-sagittal X=0 shift (from eyeball midpoint if available, else head skin X bounds midpoint)
        float midXShift = 0f;
        if (TryMeasureEyeMidX(out float eyeMidX))
        {
            midXShift = eyeMidX;
        }
        else
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < _headMesh.VertCount; i++)
            {
                if (_headMesh.Kinds[i] != VertKind.Skin) continue;
                float x = _headMesh.CanonPositions[i].x;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
            }
            if (minX < maxX) midXShift = (minX + maxX) * 0.5f;
        }

        if (Mathf.Abs(midXShift) > 1e-6f)
        {
            headBindOrigin += right * (midXShift / scale);
            headToCanon = BuildHeadToCanon(right, up, fwd, headBindOrigin);
        }

        _headToCanon = headToCanon;
        TransformAllToCanon(headToCanon, headSlots, bones, scale, buildWelds: true);
        return true;
    }

    private static Vector3 SnapToCardinal(Vector3 v, float minDot)
    {
        Vector3 best = Vector3.zero;
        float bestDot = minDot;
        Vector3[] axes = { Vector3.right, Vector3.up, Vector3.forward };
        foreach (var a in axes)
        {
            float d = Vector3.Dot(v, a);
            if (Mathf.Abs(d) > bestDot)
            {
                bestDot = Mathf.Abs(d);
                best = d > 0f ? a : -a;
            }
        }
        return best;
    }

    private bool TryDeriveAxesFromBodyBind(
        TargetContext ctx, KandraRig rig, Dictionary<int, int> headSlots,
        out Vector3 right, out Vector3 up, out Vector3 fwd)
    {
        right = up = fwd = Vector3.zero;
        var mgr = KandraRendererManager.Instance;
        if (mgr?.StreamingManager == null) return false;

        Transform[] bones = rig.bones;
        int armL = -1, armR = -1, hips = -1, neck = -1, head = -1, footL = -1, toeL = -1, footR = -1, toeR = -1;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] == null) continue;
            string l = ((rig.boneNames != null && i < rig.boneNames.Length) ? rig.boneNames[i].ToString() : bones[i].name).ToLowerInvariant();
            if (l.Contains("fix") || l.Contains("twist") || l.Contains("ik") || l.Contains("socket") || l.Contains("end")) continue;
            if (armL < 0 && (l == "leftarm" || l.EndsWith("upperarm_l") || l.EndsWith("arm_l"))) armL = i;
            else if (armR < 0 && (l == "rightarm" || l.EndsWith("upperarm_r") || l.EndsWith("arm_r"))) armR = i;
            else if (hips < 0 && (l == "hips" || l == "pelvis" || l.EndsWith(":hips"))) hips = i;
            else if (neck < 0 && (l == "neck" || l == "neck_01" || l.EndsWith(":neck"))) neck = i;
            else if (head < 0 && (l == "head" || l.EndsWith(":head") || l.EndsWith("_head"))) head = i;
            else if (footL < 0 && (l == "leftfoot" || l.EndsWith("foot_l"))) footL = i;
            else if (toeL < 0 && (l.Contains("lefttoe") || l.Contains("toe_l"))) toeL = i;
            else if (footR < 0 && (l == "rightfoot" || l.EndsWith("foot_r"))) footR = i;
            else if (toeR < 0 && (l.Contains("righttoe") || l.Contains("toe_r"))) toeR = i;
        }
        if (armL < 0 || armR < 0 || hips < 0 || (neck < 0 && head < 0)) return false;

        // Find body renderer that skins those rig bones AND shares a bone with Head mesh
        // (Do not require "body" in mesh name: body replacers like Nude Female Body use names such as "CC_Female_CC_Female".)
        foreach (var r in ctx.Renderers)
        {
            if (r == null || r == _headMesh.Renderer || r.rendererData.mesh == null) continue;
            var bMesh = r.rendererData.mesh;
            string ml = (bMesh.Name ?? "").ToLowerInvariant();
            if (ml.Contains("head") || ml.Contains("face") || ml.Contains("hair") ||
                ml.Contains("beard") || ml.Contains("eye") || ml.Contains("brow") || ml.Contains("lash"))
                continue;

            var bUsed = r.rendererData.bones;
            if (bUsed == null || bMesh.bindposesCount == 0) continue;

            var bSlots = new Dictionary<int, int>(bUsed.Length);
            int bc = Mathf.Min(bMesh.bindposesCount, bUsed.Length);
            for (int s = 0; s < bc; s++)
                if (!bSlots.ContainsKey(bUsed[s])) bSlots[bUsed[s]] = s;

            if (!bSlots.ContainsKey(armL) || !bSlots.ContainsKey(armR) || !bSlots.ContainsKey(hips)) continue;
            int topIdx = neck >= 0 && bSlots.ContainsKey(neck) ? neck : (head >= 0 && bSlots.ContainsKey(head) ? head : -1);
            if (topIdx < 0) continue;

            // Find a shared bone between Body and Head (prefer Head, else Neck)
            int sharedBone = -1;
            if (head >= 0 && bSlots.ContainsKey(head) && headSlots.ContainsKey(head)) sharedBone = head;
            else if (neck >= 0 && bSlots.ContainsKey(neck) && headSlots.ContainsKey(neck)) sharedBone = neck;
            else
            {
                foreach (var kv in headSlots)
                {
                    if (bSlots.ContainsKey(kv.Key)) { sharedBone = kv.Key; break; }
                }
            }
            if (sharedBone < 0) continue;

            var data = KandraMeshBlob.Load(bMesh);
            if (data == null) continue;

            Vector3 BPos(int ri)
            {
                float3x4 bp = data.BindPoses[bSlots[ri]];
                return ToMatrix(in bp).inverse.MultiplyPoint3x4(Vector3.zero);
            }

            Vector3 bRight = (BPos(armR) - BPos(armL)).normalized;
            Vector3 bUpRaw = BPos(topIdx) - BPos(hips);
            if (bRight.sqrMagnitude < 1e-6f || bUpRaw.sqrMagnitude < 1e-6f) continue;
            Vector3 bUp = (bUpRaw - bRight * Vector3.Dot(bUpRaw, bRight)).normalized;
            Vector3 bFwd = Vector3.Cross(bRight, bUp).normalized;

            float fVote = 0f;
            if (footL >= 0 && toeL >= 0 && bSlots.ContainsKey(footL) && bSlots.ContainsKey(toeL))
                fVote += Vector3.Dot(BPos(toeL) - BPos(footL), bFwd);
            if (footR >= 0 && toeR >= 0 && bSlots.ContainsKey(footR) && bSlots.ContainsKey(toeR))
                fVote += Vector3.Dot(BPos(toeR) - BPos(footR), bFwd);
            if (fVote < 0f) bFwd = -bFwd;

            // Transform Body-bind axes into Head-bind space via shared bone:
            // P_head = inv(BP_head[s]) * BP_body[s] * P_body
            float3x4 bodyBpShared = data.BindPoses[bSlots[sharedBone]];
            Matrix4x4 bodyToHead = ToMatrix(in _headMesh.BindPoses[headSlots[sharedBone]]).inverse * ToMatrix(in bodyBpShared);

            right = bodyToHead.MultiplyVector(bRight).normalized;
            Vector3 uH = bodyToHead.MultiplyVector(bUp);
            up = (uH - right * Vector3.Dot(uH, right)).normalized;
            fwd = Vector3.Cross(right, up).normalized;
            if (Vector3.Dot(fwd, bodyToHead.MultiplyVector(bFwd)) < 0f) fwd = -fwd;
            return true;
        }

        return false;
    }

    private void TransformAllToCanon(
        Matrix4x4 headToCanon, Dictionary<int, int> headSlots, Transform[] bones, float scale, bool buildWelds)
    {
        foreach (var fm in _meshes)
        {
            Matrix4x4 mToHead = fm == _headMesh ? Matrix4x4.identity : ComputeMeshToHead(fm, _headMesh, headSlots, bones);
            Matrix4x4 toCanon = headToCanon * mToHead;
            Matrix4x4 canonToMesh = toCanon.inverse;
            Matrix4x4 normalMat = canonToMesh.transpose;
            fm.CanonToMesh = canonToMesh;

            for (int i = 0; i < fm.VertCount; i++)
            {
                fm.CanonPositions[i] = toCanon.MultiplyPoint3x4(fm.BasePositions[i]);
                Vector3 n = normalMat.MultiplyVector(fm.BaseNormals[i]);
                fm.CanonNormals[i] = n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
            }

            if (buildWelds)
            {
                float det = Mathf.Abs(toCanon.determinant);
                float mmScale = (det > 1e-12f && !float.IsNaN(det) && !float.IsInfinity(det)) ? Mathf.Pow(det, 1f / 3f) : scale;
                BuildWelds(fm, 0.00002f / Mathf.Clamp(mmScale, 1e-4f, 1e4f));
            }
        }
    }

    private static void BuildWelds(FaceMeshData fm, float quant)
    {
        int vc = fm.VertCount;
        fm.WeldId = new int[vc];
        var map = new Dictionary<(int, int, int), int>(vc);
        float inv = 1f / Mathf.Max(quant, 1e-9f);
        int next = 0;
        for (int i = 0; i < vc; i++)
        {
            Vector3 p = fm.BasePositions[i];
            var key = (Mathf.RoundToInt(p.x * inv), Mathf.RoundToInt(p.y * inv), Mathf.RoundToInt(p.z * inv));
            if (!map.TryGetValue(key, out int id))
            {
                id = next++;
                map[key] = id;
            }
            fm.WeldId[i] = id;
        }
        fm.WeldCount = next;
        fm.BaseWeldAccum = new Vector3[next];
        if (fm.Indices == null) return;
        int triCount = fm.Indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int a = fm.Indices[t * 3], b = fm.Indices[t * 3 + 1], c = fm.Indices[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            Vector3 fn = Vector3.Cross(fm.BasePositions[b] - fm.BasePositions[a], fm.BasePositions[c] - fm.BasePositions[a]);
            int wa = fm.WeldId[a], wb = fm.WeldId[b], wcI = fm.WeldId[c];
            fm.BaseWeldAccum[wa] += fn;
            if (wb != wa) fm.BaseWeldAccum[wb] += fn;
            if (wcI != wa && wcI != wb) fm.BaseWeldAccum[wcI] += fn;
        }
    }

    private Vector3 ComputeCentroid(FaceMeshData fm, VertKind kind)
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        for (int i = 0; i < fm.VertCount; i++)
        {
            if (fm.Kinds[i] != kind) continue;
            sum += fm.CanonPositions[i];
            count++;
        }
        return count > 0 ? sum / count : Vector3.zero;
    }

    private Vector3 ComputeEyeAllCentroid(out int count)
    {
        Vector3 sum = Vector3.zero;
        count = 0;
        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Eye) continue;
                sum += fm.CanonPositions[i];
                count++;
            }
        }
        return count > 0 ? sum / count : Vector3.zero;
    }

    private bool TryMeasureEyeMidX(out float midX)
    {
        midX = 0f;
        float minX = float.MaxValue, maxX = float.MinValue;
        int cnt = 0;
        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Eye) continue;
                float x = fm.CanonPositions[i].x;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                cnt++;
            }
        }
        if (cnt < 8 || maxX - minX < 0.03f) return false;
        midX = (minX + maxX) * 0.5f;
        return true;
    }

    private void DetectNeckSeamAndProtect()
    {
        var hm = _headMesh;
        if (hm == null || hm.Indices == null) return;

        var edgeCounts = new Dictionary<ulong, int>(hm.Indices.Length);
        int triCount = hm.Indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
            if (a >= hm.VertCount || b >= hm.VertCount || c >= hm.VertCount) continue;
            AddEdge(edgeCounts, hm.WeldId[a], hm.WeldId[b]);
            AddEdge(edgeCounts, hm.WeldId[b], hm.WeldId[c]);
            AddEdge(edgeCounts, hm.WeldId[c], hm.WeldId[a]);
        }

        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            float y = hm.CanonPositions[i].y;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        float neckBandY = minY + (maxY - minY) * 0.24f;
        _neckBandY = neckBandY;

        var openWelds = new HashSet<int>();
        foreach (var kv in edgeCounts)
        {
            if (kv.Value != 1) continue;
            openWelds.Add((int)(kv.Key >> 32));
            openWelds.Add((int)(kv.Key & 0xFFFFFFFF));
        }

        var pts = new List<Vector3>(128);
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            if (!openWelds.Contains(hm.WeldId[i])) continue;
            if (hm.CanonPositions[i].y <= neckBandY)
                pts.Add(hm.CanonPositions[i]);
        }
        _neckSeamPts = pts.ToArray();

        if (_neckSeamPts.Length == 0) return;

        float outerSq = SeamOuter * SeamOuter;
        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] == VertKind.Eye || fm.Kinds[i] == VertKind.Eyebrow || fm.Kinds[i] == VertKind.Eyelash || fm.Kinds[i] == VertKind.Teeth)
                {
                    fm.SeamProtect[i] = 1f;
                    continue;
                }
                Vector3 wp = fm.CanonPositions[i];
                if (wp.y > neckBandY + SeamOuter)
                {
                    fm.SeamProtect[i] = 1f;
                    continue;
                }
                float minD2 = outerSq;
                for (int s = 0; s < _neckSeamPts.Length; s++)
                {
                    float d2 = (wp - _neckSeamPts[s]).sqrMagnitude;
                    if (d2 < minD2) minD2 = d2;
                }
                fm.SeamProtect[i] = minD2 >= outerSq ? 1f : SmoothStep(SeamInner, SeamOuter, Mathf.Sqrt(minD2));
            }
        }
    }

    private static void AddEdge(Dictionary<ulong, int> map, int a, int b)
    {
        ulong key = a < b ? ((ulong)(uint)a << 32) | (uint)b : ((ulong)(uint)b << 32) | (uint)a;
        map[key] = map.TryGetValue(key, out int c) ? c + 1 : 1;
    }

    // =========================================================================
    // Direct Geometric Facial Landmark Measurement (Male & Female agnostic!)
    // =========================================================================
    private void MeasureFacialLandmarks()
    {
        var hm = _headMesh;
        if (hm == null) return;

        // 1. Head Skin Bounds
        float minY = float.MaxValue, maxY = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        float maxAbsX = 0f;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (p.y < minY) minY = p.y;
            if (p.y > maxY) maxY = p.y;
            if (p.z < minZ) minZ = p.z;
            if (p.z > maxZ) maxZ = p.z;
            float ax = Mathf.Abs(p.x);
            if (ax > maxAbsX) maxAbsX = ax;
        }
        _headTopY = maxY;
        _headBackZ = minZ;
        _headHalfW = Mathf.Clamp(maxAbsX * 0.86f, 0.062f, 0.095f);

        // 2. Measure Left & Right Eyeballs directly from VertKind.Eye vertices
        Vector3 minEL = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 maxEL = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        Vector3 minER = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 maxER = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        int cntL = 0, cntR = 0;

        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Eye) continue;
                Vector3 p = fm.CanonPositions[i];
                if (p.x < 0f)
                {
                    minEL = Vector3.Min(minEL, p);
                    maxEL = Vector3.Max(maxEL, p);
                    cntL++;
                }
                else
                {
                    minER = Vector3.Min(minER, p);
                    maxER = Vector3.Max(maxER, p);
                    cntR++;
                }
            }
        }

        if (cntL >= 8 && cntR >= 8)
        {
            Vector3 cL = (minEL + maxEL) * 0.5f;
            Vector3 cR = (minER + maxER) * 0.5f;
            float halfX = Mathf.Clamp((Mathf.Abs(cL.x) + Mathf.Abs(cR.x)) * 0.5f, 0.022f, 0.042f);
            float eyeY = (cL.y + cR.y) * 0.5f;
            float eyeZ = (cL.z + cR.z) * 0.5f;
            _eyeL = new Vector3(-halfX, eyeY, eyeZ);
            _eyeR = new Vector3(halfX, eyeY, eyeZ);
            _eyeMid = new Vector3(0f, eyeY, eyeZ);
            _eyeHalfSpan = halfX;
            Vector3 szL = maxEL - minEL;
            Vector3 szR = maxER - minER;
            float avgDiam = (szL.x + szL.y + szR.x + szR.y) * 0.25f;
            _eyeRadius = Mathf.Clamp(avgDiam * 0.5f, 0.009f, 0.016f);
        }
        else
        {
            // Proportion fallback from Head bounds
            float eyeY = Mathf.Lerp(minY, maxY, 0.57f);
            float eyeZ = maxZ - 0.032f;
            _eyeHalfSpan = 0.031f;
            _eyeRadius = 0.012f;
            _eyeL = new Vector3(-_eyeHalfSpan, eyeY, eyeZ);
            _eyeR = new Vector3(_eyeHalfSpan, eyeY, eyeZ);
            _eyeMid = new Vector3(0f, eyeY, eyeZ);
        }

        // 3. Nose Tip: most forward (+Z) midline skin vertex below eye plane
        Vector3 bestNose = new Vector3(0f, _eyeMid.y - 0.036f, _eyeMid.z + 0.028f);
        float bestNoseZ = float.MinValue;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (Mathf.Abs(p.x) > 0.012f) continue;
            if (p.y > _eyeMid.y - 0.010f || p.y < _eyeMid.y - 0.068f) continue;
            if (p.z > bestNoseZ)
            {
                bestNoseZ = p.z;
                bestNose = new Vector3(0f, p.y, p.z);
            }
        }
        _noseTip = bestNose;

        // 4. Nose Bridge / Nasion: midline front surface at eye level
        float bridgeZ = ProbeFrontZ(hm, 0f, _eyeMid.y + 0.002f, 0.010f, 0.008f, _eyeMid.z + 0.010f);
        _noseBridge = new Vector3(0f, _eyeMid.y + 0.002f, bridgeZ);

        // 5. Nose Base / Subnasale
        float noseBaseY = _noseTip.y - 0.012f;
        float noseBaseZ = ProbeFrontZ(hm, 0f, noseBaseY, 0.010f, 0.006f, _noseTip.z - 0.014f);
        _noseBase = new Vector3(0f, noseBaseY, noseBaseZ);

        // 6. Chin Tip & Chin Bottom: scan midline below nose base to find chin peak & underside curve
        float chinTipY = _noseTip.y - 0.072f;
        float chinTipZ = _noseBase.z - 0.004f;
        float chinBotY = chinTipY - 0.016f;
        {
            float bestChinZ = float.MinValue;
            float lowestChinFrontY = float.MaxValue;
            for (int i = 0; i < hm.VertCount; i++)
            {
                if (hm.Kinds[i] != VertKind.Skin) continue;
                Vector3 p = hm.CanonPositions[i];
                Vector3 n = hm.CanonNormals[i];
                if (Mathf.Abs(p.x) > 0.014f) continue;
                if (p.y > _noseBase.y - 0.040f || p.y < _eyeMid.y - 0.150f) continue;
                if (p.z < _eyeMid.z - 0.025f) continue;
                if (n.z > 0.25f && p.z > bestChinZ)
                {
                    bestChinZ = p.z;
                    chinTipY = p.y;
                    chinTipZ = p.z;
                }
                if (n.y < -0.40f && p.z > _eyeMid.z - 0.018f && p.y < lowestChinFrontY)
                    lowestChinFrontY = p.y;
            }
            if (lowestChinFrontY < chinTipY && lowestChinFrontY > chinTipY - 0.032f)
                chinBotY = lowestChinFrontY;
            else
                chinBotY = chinTipY - 0.016f;
        }
        _chinTip = new Vector3(0f, chinTipY, chinTipZ);
        _chinBottomY = chinBotY;

        // 7. Mouth Center (stomion). The old search took the GLOBAL minimum front-Z inside 26%-56% of noseBase->chin with
        // 6mm-tall bins: the bins straddling the closed-lip crease are dominated by the protruding vermilion, so the deepest
        // bin was usually the bottom one sliding into the mentolabial (chin) fold -> mouth centre placed far too low.
        // Now: fine overlapping bins over a wider window, then take the interior local minimum with the greatest prominence
        // (lips on BOTH sides), falling back to the anthropometric 40% estimate.
        float estMouthY = Mathf.Lerp(_noseBase.y, _chinTip.y, 0.40f);
        float bestMouthY = estMouthY;
        float mouthZ = float.NaN;
        {
            float searchHi = Mathf.Lerp(_noseBase.y, _chinTip.y, 0.16f);
            float searchLo = Mathf.Lerp(_noseBase.y, _chinTip.y, 0.64f);
            const int bins = 28;
            float binH = Mathf.Abs(searchHi - searchLo) / bins;
            // Overlapping windows (max-Z dilation keeps the crease minimum in place and never leaves sparse bins empty)
            float halfH = Mathf.Max(0.0015f, binH * 0.75f);
            var zs = new float[bins];
            var ys = new float[bins];
            var ok = new bool[bins];
            for (int b = 0; b < bins; b++)
            {
                ys[b] = Mathf.Lerp(searchHi, searchLo, (b + 0.5f) / bins);
                zs[b] = ProbeFrontZ(hm, 0f, ys[b], 0.007f, halfH, float.NaN);
                ok[b] = !float.IsNaN(zs[b]);
            }

            // Most prominent interior local minimum (parted lips show the mouth bag, which is an even deeper minimum)
            {
                float bestProm = 0.0006f; // at least 0.6mm deep to count as a crease
                for (int b = 1; b < bins - 1; b++)
                {
                    if (!ok[b] || !ok[b - 1] || !ok[b + 1]) continue;
                    if (zs[b] > zs[b - 1] || zs[b] > zs[b + 1]) continue;
                    float maxAbove = float.MinValue, maxBelow = float.MinValue;
                    for (int k = 0; k < b; k++) if (ok[k] && zs[k] > maxAbove) maxAbove = zs[k];
                    for (int k = b + 1; k < bins; k++) if (ok[k] && zs[k] > maxBelow) maxBelow = zs[k];
                    float lipFrontZ = Mathf.Min(maxAbove, maxBelow);
                    float prom = lipFrontZ - zs[b];
                    // Mild preference for the anthropometric stomion height when two creases compete
                    float frac = Mathf.InverseLerp(_noseBase.y, _chinTip.y, ys[b]);
                    prom *= 1f - Mathf.Clamp01(Mathf.Abs(frac - 0.38f) / 0.40f) * 0.5f;
                    if (prom > bestProm)
                    {
                        bestProm = prom;
                        bestMouthY = ys[b];
                        // Parted lips expose the mouth bag (far behind the lips): keep the centre near the lip surface
                        mouthZ = Mathf.Max(zs[b], lipFrontZ - 0.004f);
                    }
                }
            }
        }
        if (float.IsNaN(mouthZ))
            mouthZ = ProbeFrontZ(hm, 0f, bestMouthY, 0.010f, 0.006f, _noseBase.z - 0.002f);
        _mouthCenter = new Vector3(0f, bestMouthY, mouthZ);
        _upperLipY = bestMouthY + 0.0068f;
        _lowerLipY = bestMouthY - 0.0075f;
        _mouthHalfW = Mathf.Clamp(_eyeHalfSpan * 0.80f, 0.020f, 0.031f);

        // 8. Brow Y/Z & exact height/horizontal bounds: measure directly from Eyebrow shell if present, else above eyes
        float browYSum = 0f, browZSum = 0f;
        float bMinY = float.MaxValue, bMaxY = float.MinValue;
        float bMinAbsX = float.MaxValue, bMaxAbsX = 0f;
        int browCnt = 0;
        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Eyebrow) continue;
                Vector3 bp = fm.CanonPositions[i];
                browYSum += bp.y;
                browZSum += bp.z;
                if (bp.y < bMinY) bMinY = bp.y;
                if (bp.y > bMaxY) bMaxY = bp.y;
                float ax = Mathf.Abs(bp.x);
                if (ax < bMinAbsX) bMinAbsX = ax;
                if (ax > bMaxAbsX) bMaxAbsX = ax;
                browCnt++;
            }
        }
        if (browCnt >= 6)
        {
            _browY = browYSum / browCnt;
            _browZ = browZSum / browCnt;
            _browMinY = Mathf.Clamp(bMinY, _eyeMid.y + _eyeRadius * 0.85f, _browY - 0.002f);
            _browMaxY = Mathf.Clamp(bMaxY, _browY + 0.002f, _browY + 0.014f);
            _browInnerX = Mathf.Clamp(bMinAbsX, 0.008f, _eyeHalfSpan * 0.65f);
            _browOuterX = Mathf.Clamp(bMaxAbsX, _eyeHalfSpan * 1.40f, _eyeHalfSpan * 2.15f);
        }
        else
        {
            _browY = _eyeMid.y + _eyeRadius * 1.65f;
            _browZ = ProbeFrontZ(hm, _eyeHalfSpan * 0.85f, _browY, 0.015f, 0.008f, _eyeMid.z + 0.012f);
            _browMinY = _browY - 0.006f;
            _browMaxY = _browY + 0.006f;
            _browInnerX = _eyeHalfSpan * 0.40f;
            _browOuterX = _eyeHalfSpan * 1.70f;
        }

        _browTopY = _browMaxY; // refined to the real shell top in BuildBrowRig

        // 9. Forehead
        _foreheadY = Mathf.Lerp(_browY, _headTopY, 0.36f);
        _foreheadZ = ProbeFrontZ(hm, 0f, _foreheadY, 0.015f, 0.010f, _browZ - 0.005f);

        // 10. Cheekbones & Buccal Cheeks (measured bilaterally on surface)
        float ckX = _eyeHalfSpan * 1.62f;
        float ckY = Mathf.Lerp(_eyeMid.y, _noseTip.y, 0.58f);
        float ckZ = ProbeFrontZ(hm, ckX, ckY, 0.016f, 0.012f, _eyeMid.z - 0.004f);
        _cheekL = new Vector3(-ckX, ckY, ckZ);
        _cheekR = new Vector3(ckX, ckY, ckZ);

        float bucX = _eyeHalfSpan * 1.48f;
        float bucY = _mouthCenter.y + 0.006f;
        float bucZ = ProbeFrontZ(hm, bucX, bucY, 0.016f, 0.012f, _mouthCenter.z - 0.022f);
        _buccalL = new Vector3(-bucX, bucY, bucZ);
        _buccalR = new Vector3(bucX, bucY, bucZ);

        // 11. Ears (lateral protrusions in ear vertical band behind cheekbones)
        float earMaxX = 0f;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (p.y < _eyeMid.y - 0.048f || p.y > _eyeMid.y + 0.022f) continue;
            if (p.z > _eyeMid.z - 0.020f) continue;
            float ax = Mathf.Abs(p.x);
            if (ax > earMaxX) earMaxX = ax;
        }
        Vector3 earSum = Vector3.zero;
        int earCnt = 0;
        float earMaxZ = float.MinValue;
        float earThreshold = earMaxX * 0.84f;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (p.y < _eyeMid.y - 0.048f || p.y > _eyeMid.y + 0.022f) continue;
            if (p.z > _eyeMid.z - 0.020f) continue;
            float ax = Mathf.Abs(p.x);
            if (ax >= earThreshold)
            {
                earSum += new Vector3(ax, p.y, p.z);
                if (p.z > earMaxZ) earMaxZ = p.z;
                earCnt++;
            }
        }
        if (earCnt >= 6 && earMaxX > 0.065f)
        {
            Vector3 ea = earSum / earCnt;
            _earR = new Vector3(ea.x, ea.y, ea.z);
            _earL = new Vector3(-ea.x, ea.y, ea.z);
            _earRootX = Mathf.Clamp(earMaxX - 0.017f, 0.058f, 0.088f);
            _earFrontZ = Mathf.Clamp(earMaxZ + 0.004f, _eyeMid.z - 0.085f, _eyeMid.z - 0.025f);
        }
        else
        {
            _earRootX = _headHalfW * 0.90f;
            _earFrontZ = _eyeMid.z - 0.048f;
            _earR = new Vector3(_earRootX + 0.014f, _eyeMid.y - 0.012f, _earFrontZ - 0.016f);
            _earL = new Vector3(-_earR.x, _earR.y, _earR.z);
        }

        // 12. Jaw Angles (Gonion)
        float jawY = Mathf.Lerp(_mouthCenter.y, _chinTip.y, 0.52f);
        float jawZ = Mathf.Lerp(_chinTip.z, _earFrontZ, 0.56f);
        float jawX = ProbeLateralX(hm, jawY, jawZ, 0.018f, 0.018f, _headHalfW * 0.72f);
        _jawL = new Vector3(-jawX, jawY, jawZ);
        _jawR = new Vector3(jawX, jawY, jawZ);

        Plugin.Log.LogInfo(
            $"[FaceMorph] Bound {_meshes.Count} head mesh(es) ('{hm.Mesh.Name}', seamPts={_neckSeamPts.Length}): " +
            $"eyes=+/-{_eyeHalfSpan * 1000f:F1}mm r={_eyeRadius * 1000f:F1}mm, " +
            $"noseTip=({_noseTip.y * 1000f:F1},{_noseTip.z * 1000f:F1})mm, " +
            $"mouth=({_mouthCenter.y * 1000f:F1},{_mouthCenter.z * 1000f:F1})mm, " +
            $"chin=({_chinTip.y * 1000f:F1},{_chinTip.z * 1000f:F1})mm, " +
            $"ears=+/-{_earR.x * 1000f:F1}mm.");
    }

    private static float ProbeFrontZ(FaceMeshData hm, float targetX, float targetY, float halfW, float halfH, float fallback)
    {
        float bestZ = float.MinValue;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (Mathf.Abs(Mathf.Abs(p.x) - Mathf.Abs(targetX)) > halfW) continue;
            if (Mathf.Abs(p.y - targetY) > halfH) continue;
            if (hm.CanonNormals[i].z < 0.10f) continue;
            if (p.z > bestZ) bestZ = p.z;
        }
        return bestZ > float.MinValue * 0.5f ? bestZ : fallback;
    }

    private static float ProbeLateralX(FaceMeshData hm, float targetY, float targetZ, float halfH, float halfD, float fallback)
    {
        float bestX = 0f;
        for (int i = 0; i < hm.VertCount; i++)
        {
            if (hm.Kinds[i] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[i];
            if (Mathf.Abs(p.y - targetY) > halfH) continue;
            if (Mathf.Abs(p.z - targetZ) > halfD) continue;
            float ax = Mathf.Abs(p.x);
            if (ax > bestX) bestX = ax;
        }
        return bestX > 0.025f ? bestX : fallback;
    }

    // =========================================================================
    // Brow rig (bind-time): eyebrow shell footprint, front height field, static weights, fold triangles, shell attachment
    // =========================================================================
    private void BuildBrowRig()
    {
        var hm = _headMesh;
        _hf = null;
        _browShellCount = 0;
        _browShellPts = Array.Empty<Vector3>();
        _browShellNrm = Array.Empty<Vector3>();
        _browFoldTris = Array.Empty<int>();
        _browFoldArea0 = Array.Empty<float>();
        _browFoldSide = Array.Empty<sbyte>();
        _lashRootPts = Array.Empty<Vector3>();
        _browShellDisp = Array.Empty<Vector3>();
        _lidHoldEnd = 0.006f;
        for (int b = 0; b < BrowBins; b++) { _lidFisY[b] = _eyeMid.y; _lashUpY[b] = float.NaN; _lashUpReal[b] = false; }
        foreach (var fm in _meshes)
        {
            fm.BrowW = null; fm.BrowWD = null; fm.BrowSlide = null; fm.BrowCarry = null; fm.BrowLX = null; fm.BrowLY = null;
            fm.BrowDisp = null; fm.BrowDispValid = false;
            fm.BrowAttachTri = null; fm.BrowAttachBary = null; fm.BrowAttachOff = null;
        }
        if (hm == null || hm.Indices == null) return;

        BuildFrontHeightField();
        if (_hf == null) return;

        // 0. Lash roots: lash vertices within 1.5mm of the head skin. Upper ones (above eye centre - 2mm) = the upper lid
        //    margin (brow-weight hold); upper + lower per |x| bin give the lid fissure line (Eye Opening split).
        {
            var roots = new List<Vector3>(256);
            float eyeYLo = _eyeMid.y - 0.002f;
            var upMin = new float[BrowBins];
            var loMax = new float[BrowBins];
            for (int b = 0; b < BrowBins; b++) { upMin[b] = float.NaN; loMax[b] = float.NaN; _lidFisY[b] = float.NaN; }
            foreach (var fm in _meshes)
            {
                for (int i = 0; i < fm.VertCount; i++)
                {
                    if (fm.Kinds[i] != VertKind.Eyelash) continue;
                    Vector3 lp = fm.CanonPositions[i];
                    float best = 0.0015f * 0.0015f;
                    bool near = false;
                    for (int v = 0; v < hm.VertCount; v++)
                    {
                        if (hm.Kinds[v] != VertKind.Skin) continue;
                        if ((hm.CanonPositions[v] - lp).sqrMagnitude < best) { near = true; break; }
                    }
                    if (!near) continue;
                    int bin = Mathf.Min(BrowBins - 1, (int)(Mathf.Abs(lp.x) / BrowBinW));
                    if (lp.y > eyeYLo)
                    {
                        roots.Add(lp);
                        if (float.IsNaN(upMin[bin]) || lp.y < upMin[bin]) upMin[bin] = lp.y;
                    }
                    else if (float.IsNaN(loMax[bin]) || lp.y > loMax[bin]) loMax[bin] = lp.y;
                }
            }
            _lashRootPts = roots.ToArray();
            for (int b = 0; b < BrowBins; b++) { _lashUpY[b] = upMin[b]; _lashUpReal[b] = !float.IsNaN(upMin[b]); }
            FillBinsLinear(_lashUpY);
            bool anyFis = false;
            for (int b = 0; b < BrowBins; b++)
            {
                if (float.IsNaN(upMin[b]) || float.IsNaN(loMax[b])) continue;
                _lidFisY[b] = (upMin[b] + loMax[b]) * 0.5f;
                anyFis = true;
            }
            if (anyFis) FillBinsLinear(_lidFisY);
            else for (int b = 0; b < BrowBins; b++) _lidFisY[b] = _eyeMid.y;
        }

        // 1. Shell -> skin attachment (same mesh) + normal override, so every wn-dependent field (Brow/Forehead/Socket depth
        //    front masks) gives the shell EXACTLY the weight of the skin it floats over.
        AttachBrowShells();

        // 2. Shell footprint per |x| bin
        var shell = new List<Vector3>(256);
        var shellN = new List<Vector3>(256);
        foreach (var fm in _meshes)
            for (int i = 0; i < fm.VertCount; i++)
                if (fm.Kinds[i] == VertKind.Eyebrow) { shell.Add(fm.CanonPositions[i]); shellN.Add(fm.CanonNormals[i]); }

        for (int b = 0; b < BrowBins; b++) { _browBot[b] = float.NaN; _browTop[b] = float.NaN; _browEEnd[b] = float.NaN; }
        float R = Mathf.Max(_eyeRadius, 0.006f);
        if (shell.Count >= 6)
        {
            float minAx = float.MaxValue, maxAx = 0f, sumY = 0f;
            foreach (var sp in shell)
            {
                float ax = Mathf.Abs(sp.x);
                int b = Mathf.Min(BrowBins - 1, (int)(ax / BrowBinW));
                if (float.IsNaN(_browBot[b]) || sp.y < _browBot[b]) _browBot[b] = sp.y;
                if (float.IsNaN(_browTop[b]) || sp.y > _browTop[b]) _browTop[b] = sp.y;
                float e = EyeEllipsoidDist(sp, R);
                if (float.IsNaN(_browEEnd[b]) || e < _browEEnd[b]) _browEEnd[b] = e;
                if (ax < minAx) minAx = ax;
                if (ax > maxAx) maxAx = ax;
                sumY += sp.y;
            }
            _browShellInnerX = minAx;
            _browShellOuterX = maxAx;
            _browShellCX = (minAx + maxAx) * 0.5f;
            _browShellCY = sumY / shell.Count;
            _browShellPts = shell.ToArray();
            _browShellNrm = shellN.ToArray();
            _browShellCount = _browShellPts.Length;
        }
        else
        {
            // No shell (eyebrows painted into the skin): synthesize a footprint from the measured brow line
            _browShellInnerX = Mathf.Max(0.004f, _browInnerX);
            _browShellOuterX = _browOuterX;
            _browShellCX = (_browShellInnerX + _browShellOuterX) * 0.5f;
            _browShellCY = _browY;
            for (int b = 0; b < BrowBins; b++)
            {
                float ax = (b + 0.5f) * BrowBinW;
                if (ax < _browShellInnerX - BrowBinW || ax > _browShellOuterX + BrowBinW) continue;
                _browBot[b] = _browY - 0.006f;
                _browTop[b] = _browY + 0.006f;
                _browEEnd[b] = EyeEllipsoidDist(new Vector3(ax, _browY - 0.006f, ProbeFrontZ(hm, ax, _browY - 0.006f, 0.004f, 0.003f, _browZ)), R);
            }
        }
        _browShellDisp = new Vector3[_browShellCount];

        // Lid-hold ramp length: up to 6mm, but always complete just before the shell's closest point to the lash roots
        if (_lashRootPts.Length > 0 && _browShellCount > 0)
        {
            float minD2 = float.MaxValue;
            for (int k = 0; k < _browShellCount; k++)
                for (int r = 0; r < _lashRootPts.Length; r++)
                {
                    float d2 = (_browShellPts[k] - _lashRootPts[r]).sqrMagnitude;
                    if (d2 < minD2) minD2 = d2;
                }
            _lidHoldEnd = Mathf.Clamp(Mathf.Sqrt(minD2) * 0.95f, 0.003f, 0.006f);
        }

        FillAndDilateBins(_browBot, -1);
        FillAndDilateBins(_browTop, +1);
        FillAndDilateBins(_browEEnd, -1);
        for (int b = 0; b < BrowBins; b++) _browEEnd[b] -= 0.04f; // skin under the shell sits ~0.03 closer

        // 3. Lid-hold start: just outside the upper lash roots (lid margin), measured from the lashes when present
        float eEndMin = float.MaxValue;
        for (int b = 0; b < BrowBins; b++) if (_browEEnd[b] < eEndMin) eEndMin = _browEEnd[b];
        float maxHold = Mathf.Min(1.15f, eEndMin - 0.08f);
        float minHold = Mathf.Min(0.95f, maxHold);
        _browHoldE0 = Mathf.Clamp(1.03f, minHold, maxHold);
        {
            var es = new List<float>(256);
            foreach (var fm in _meshes)
                for (int i = 0; i < fm.VertCount; i++)
                {
                    if (fm.Kinds[i] != VertKind.Eyelash) continue;
                    Vector3 lp = fm.CanonPositions[i];
                    Vector3 ec = lp.x >= 0f ? _eyeR : _eyeL;
                    if (lp.y <= ec.y) continue;
                    es.Add(EyeEllipsoidDist(lp, R));
                }
            if (es.Count >= 16)
            {
                es.Sort();
                float p10 = es[es.Count / 10];
                _browHoldE0 = Mathf.Clamp(p10 + 0.04f, minHold, maxHold);
            }
        }

        // 4. Static per-vertex weights (Skin + Eyebrow only; lashes, eyes, teeth, hair, beard never ride the brow field)
        int roiVerts = 0;
        foreach (var fm in _meshes)
        {
            float[] w = null, wd = null, sl = null;
            for (int i = 0; i < fm.VertCount; i++)
            {
                VertKind k = fm.Kinds[i];
                if (k != VertKind.Skin && k != VertKind.Eyebrow) continue;
                float wi = BrowStaticWeight(fm.CanonPositions[i], out float wdi);
                if (k == VertKind.Eyebrow) wi = 1f; // the shell itself is always fully rigid
                if (wi <= 1e-5f && wdi <= 1e-5f) continue;
                if (w == null) { w = new float[fm.VertCount]; wd = new float[fm.VertCount]; sl = new float[fm.VertCount]; }
                w[i] = wi;
                // Brow Ridge Depth pushes skin forward: fade it on sideways-facing skin and just past the brow tail, where
                // the temple hairline sits a few mm above the skin (pushing there made skin poke through the hair).
                {
                    Vector3 cpos = fm.CanonPositions[i];
                    float latD = SmoothStep(_browShellOuterX + 0.010f, _browShellOuterX - 0.002f, Mathf.Abs(cpos.x));
                    float faceD = SmoothStep(0.35f, 0.65f, fm.CanonNormals[i].z);
                    // The ridge is ~1.5cm tall: no forward bulge up the forehead where fringes / scalp caps lie on the skin
                    float ytop = BinCurve(_browTop, Mathf.Abs(cpos.x));
                    float upD = SmoothStep(ytop + 0.020f, ytop + 0.006f, cpos.y);
                    wd[i] = wdi * latD * faceD * upD;
                }
                float zs = HfSample(fm.CanonPositions[i].x, fm.CanonPositions[i].y);
                float front = float.IsNaN(zs) ? 0f : SmoothStep(0.012f, 0.004f, zs - fm.CanonPositions[i].z);
                sl[i] = front * SmoothStep(0.25f, 0.45f, fm.CanonNormals[i].z);
                roiVerts++;
            }
            if (w == null) continue;
            fm.BrowW = w; fm.BrowWD = wd; fm.BrowSlide = sl;

            // Skin carry: the footprint weight (1 under the shell, long fade up the forehead / sideways, lid-margin hold),
            // additionally zeroed from the upper-lid crease down (crease ~ halfway between lash roots and brow bottom), so
            // the lid, lashes and eye opening never change; only the skin between crease and brow absorbs the stretch.
            var carry = new float[fm.VertCount];
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Skin || w[i] <= 1e-5f) continue;
                Vector3 cpos = fm.CanonPositions[i];
                float ax = Mathf.Abs(cpos.x);
                float bot = BinCurve(_browBot, ax);
                float lash = BinCurve(_lashUpY, ax);
                if (float.IsNaN(lash)) lash = _eyeMid.y + R * 0.6f;
                float crease = lash + Mathf.Max(0.002f, (bot - lash) * 0.5f);
                carry[i] = w[i] * SmoothStep(crease, Mathf.Max(crease + 0.001f, bot - 0.001f), cpos.y);
            }
            fm.BrowCarry = carry;
            fm.BrowLX = new float[fm.VertCount]; fm.BrowLY = new float[fm.VertCount];
            fm.BrowDisp = new Vector3[fm.VertCount];
        }

        // 5. Room below the shell (rigid cap for every downward move): march down along the surface until the weight dies
        _browSideDown = 0.004f;
        for (int b = 0; b < BrowBins; b++) _browRoomBin[b] = float.NaN;
        if (_browShellCount > 0)
        {
            float minRoom = float.MaxValue;
            for (int k = 0; k < _browShellCount; k++)
            {
                Vector3 sp = _browShellPts[k];
                float z0 = HfSample(sp.x, sp.y);
                float off = float.IsNaN(z0) ? 0f : sp.z - z0;
                float room = 0.03f;
                for (int s = 1; s <= 60; s++)
                {
                    float yy = sp.y - s * 0.0005f;
                    float zz = HfSample(sp.x, yy);
                    if (float.IsNaN(zz)) { room = s * 0.0005f; break; }
                    if (BrowStaticWeight(new Vector3(sp.x, yy, zz + off), out _) < 0.002f) { room = s * 0.0005f; break; }
                }
                if (room < minRoom) minRoom = room;
                int rb = Mathf.Min(BrowBins - 1, (int)(Mathf.Abs(sp.x) / BrowBinW));
                if (float.IsNaN(_browRoomBin[rb]) || room < _browRoomBin[rb]) _browRoomBin[rb] = room;
            }
            _browSideDown = Mathf.Clamp(minRoom, 0.001f, 0.03f);
            FillBinsLinear(_browRoomBin);
        }
        for (int b = 0; b < BrowBins; b++)
            _browRoomBin[b] = float.IsNaN(_browRoomBin[b]) ? _browSideDown : Mathf.Clamp(_browRoomBin[b], 0.001f, 0.03f);

        // Lowering the brow: the shell slides over the lid skin (the crease and lashes are held), so its limit is the real gap
        // between the brow's bottom edge and the lash line, not the tiny "skin weight room" the old skin-moving rig needed.
        _browDropCap = _browSideDown * BrowRoomK;
        if (_browShellCount > 0)
        {
            float minGap = float.MaxValue;
            for (int k = 0; k < _browShellCount; k++)
            {
                float ax = Mathf.Abs(_browShellPts[k].x);
                int lb = Mathf.Min(BrowBins - 1, (int)(ax / BrowBinW));
                if (!_lashUpReal[lb]) continue; // brow tail past the eye corner: no lid below it to protect
                float lash = BinCurve(_lashUpY, ax);
                if (float.IsNaN(lash)) continue;
                float gap = BinCurve(_browBot, ax) - lash;
                if (gap > 0f && gap < minGap) minGap = gap;
            }
            if (minGap < float.MaxValue)
                _browDropCap = Mathf.Clamp(minGap * 0.55f, _browDropCap, 0.009f);
        }

        // 6. Fold-check triangles: front-facing head skin triangles touching the brow field
        if (hm.BrowW != null)
        {
            var tris = new List<int>(4096);
            var areas = new List<float>(1400);
            var sides = new List<sbyte>(1400);
            int triCount = hm.Indices.Length / 3;
            var cp = hm.CanonPositions;
            for (int t = 0; t < triCount; t++)
            {
                int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
                if (a >= hm.VertCount || b >= hm.VertCount || c >= hm.VertCount) continue;
                if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
                if (hm.BrowW[a] <= 1e-4f && hm.BrowW[b] <= 1e-4f && hm.BrowW[c] <= 1e-4f) continue;
                Vector3 n = Vector3.Cross(cp[b] - cp[a], cp[c] - cp[a]);
                float nl = n.magnitude;
                if (nl < 1e-10f || Mathf.Abs(n.z) / nl < 0.5f) continue;
                float area = (cp[b].x - cp[a].x) * (cp[c].y - cp[a].y) - (cp[c].x - cp[a].x) * (cp[b].y - cp[a].y);
                if (Mathf.Abs(area) < 1e-10f) continue;
                tris.Add(a); tris.Add(b); tris.Add(c);
                areas.Add(area);
                sides.Add((sbyte)((cp[a].x + cp[b].x + cp[c].x) >= 0f ? 1 : -1));
            }
            _browFoldTris = tris.ToArray();
            _browFoldArea0 = areas.ToArray();
            _browFoldSide = sides.ToArray();
        }

        float botMin = float.MaxValue, topMax = float.MinValue;
        for (int b = 0; b < BrowBins; b++) { if (_browBot[b] < botMin) botMin = _browBot[b]; if (_browTop[b] > topMax) topMax = _browTop[b]; }
        _browTopY = _browShellCount > 0 ? topMax : _browMaxY;
        Plugin.Log.LogInfo(
            $"[FaceMorph] Brow rig: shell verts={_browShellCount}, |x|={_browShellInnerX * 1000f:F1}..{_browShellOuterX * 1000f:F1}mm, " +
            $"y=eye{(botMin - _eyeMid.y) * 1000f:+0.0;-0.0}..{(topMax - _eyeMid.y) * 1000f:+0.0;-0.0}mm, roomDown={_browSideDown * 1000f:F1}mm, dropCap={_browDropCap * 1000f:F1}mm, " +
            $"lidHoldE0={_browHoldE0:F2}, roiVerts={roiVerts}, foldTris={_browFoldArea0.Length}, hf={_hfNx}x{_hfNy}, " +
            $"lashRoots={_lashRootPts.Length}, lidHold={_lidHoldEnd * 1000f:F1}mm.");
    }

    private float EyeEllipsoidDist(Vector3 p, float R)
    {
        Vector3 ec = p.x >= 0f ? _eyeR : _eyeL;
        float ex = (Mathf.Abs(p.x) - Mathf.Abs(ec.x)) / (R * 1.35f), ey = (p.y - ec.y) / R, ez = (p.z - ec.z) / R;
        return Mathf.Sqrt(ex * ex + ey * ey + ez * ez);
    }

    /// <summary>Linear gap fill with constant extrapolation (no dilation).</summary>
    private static void FillBinsLinear(float[] a)
    {
        int n = a.Length;
        int first = -1, last = -1;
        for (int i = 0; i < n; i++) if (!float.IsNaN(a[i])) { if (first < 0) first = i; last = i; }
        if (first < 0) return;
        for (int i = 0; i < first; i++) a[i] = a[first];
        for (int i = last + 1; i < n; i++) a[i] = a[last];
        int prev = first;
        for (int i = first + 1; i <= last; i++)
        {
            if (float.IsNaN(a[i])) continue;
            for (int k = prev + 1; k < i; k++) a[k] = Mathf.Lerp(a[prev], a[i], (k - prev) / (float)(i - prev));
            prev = i;
        }
    }

    /// <summary>Linear gap fill (constant extrapolation) and a 1-bin dilation towards the conservative side (dir -1 = min).</summary>
    private static void FillAndDilateBins(float[] a, int dir)
    {
        int n = a.Length;
        int first = -1, last = -1;
        for (int i = 0; i < n; i++) if (!float.IsNaN(a[i])) { if (first < 0) first = i; last = i; }
        if (first < 0) { for (int i = 0; i < n; i++) a[i] = 0f; return; }
        for (int i = 0; i < first; i++) a[i] = a[first];
        for (int i = last + 1; i < n; i++) a[i] = a[last];
        int prev = first;
        for (int i = first + 1; i <= last; i++)
        {
            if (float.IsNaN(a[i])) continue;
            for (int k = prev + 1; k < i; k++) a[k] = Mathf.Lerp(a[prev], a[i], (k - prev) / (float)(i - prev));
            prev = i;
        }
        var tmp = (float[])a.Clone();
        for (int i = 0; i < n; i++)
        {
            float v = tmp[i];
            if (i > 0) v = dir < 0 ? Mathf.Min(v, tmp[i - 1]) : Mathf.Max(v, tmp[i - 1]);
            if (i < n - 1) v = dir < 0 ? Mathf.Min(v, tmp[i + 1]) : Mathf.Max(v, tmp[i + 1]);
            a[i] = v;
        }
    }

    /// <summary>Front-view max-Z height field of head skin + every eyeball (fills the eye openings), 1mm cells, holes filled.</summary>
    private void BuildFrontHeightField()
    {
        _hfX0 = -0.10f;
        _hfY0 = _eyeMid.y - 0.03f;
        _hfNx = 201;
        _hfNy = 131;
        var hf = new float[_hfNx * _hfNy];
        for (int i = 0; i < hf.Length; i++) hf[i] = float.NegativeInfinity;

        foreach (var fm in _meshes)
        {
            if (fm.Indices == null) continue;
            bool isHead = fm == _headMesh;
            int triCount = fm.Indices.Length / 3;
            var cp = fm.CanonPositions;
            var cn = fm.CanonNormals;
            for (int t = 0; t < triCount; t++)
            {
                int a = fm.Indices[t * 3], b = fm.Indices[t * 3 + 1], c = fm.Indices[t * 3 + 2];
                if (a >= fm.VertCount || b >= fm.VertCount || c >= fm.VertCount) continue;
                VertKind ka = fm.Kinds[a], kb = fm.Kinds[b], kc = fm.Kinds[c];
                bool skin = isHead && ka == VertKind.Skin && kb == VertKind.Skin && kc == VertKind.Skin;
                bool eye = ka == VertKind.Eye && kb == VertKind.Eye && kc == VertKind.Eye;
                if (!skin && !eye) continue;
                if (cn[a].z + cn[b].z + cn[c].z <= 0f) continue; // back-facing in front view
                RasterizeMaxZ(hf, cp[a], cp[b], cp[c]);
            }
        }

        // Fill holes (nostrils, mouth, gaps) by 4-neighbour averaging so slides near them stay continuous
        FillHeightFieldHoles(hf, _hfNx, _hfNy, 40);
        _hf = hf;
    }

    private void RasterizeMaxZ(float[] hf, Vector3 a, Vector3 b, Vector3 c)
        => RasterizeMaxZ(hf, _hfNx, _hfNy, _hfX0, _hfY0, a, b, c);

    private static void RasterizeMaxZ(float[] hf, int nx, int ny, float x0, float y0, Vector3 a, Vector3 b, Vector3 c)
    {
        float d = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
        if (Mathf.Abs(d) < 1e-12f) return;
        float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
        float minY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
        int i0 = Mathf.Max(0, Mathf.FloorToInt((minX - x0) / HfCell)), i1 = Mathf.Min(nx - 1, Mathf.CeilToInt((maxX - x0) / HfCell));
        int j0 = Mathf.Max(0, Mathf.FloorToInt((minY - y0) / HfCell)), j1 = Mathf.Min(ny - 1, Mathf.CeilToInt((maxY - y0) / HfCell));
        if (i1 < i0 || j1 < j0) return;
        float inv = 1f / d;
        for (int j = j0; j <= j1; j++)
        {
            float Y = y0 + j * HfCell;
            for (int i = i0; i <= i1; i++)
            {
                float X = x0 + i * HfCell;
                float l1 = ((X - a.x) * (c.y - a.y) - (c.x - a.x) * (Y - a.y)) * inv;
                float l2 = ((b.x - a.x) * (Y - a.y) - (X - a.x) * (b.y - a.y)) * inv;
                float l0 = 1f - l1 - l2;
                if (l0 < -1e-4f || l1 < -1e-4f || l2 < -1e-4f) continue;
                float z = l0 * a.z + l1 * b.z + l2 * c.z;
                int o = j * nx + i;
                if (z > hf[o]) hf[o] = z;
            }
        }
    }

    /// <summary>4-neighbour averaging hole fill (Jacobi) of -inf cells; stops early once nothing changes.</summary>
    private static void FillHeightFieldHoles(float[] hf, int nx, int ny, int passes)
    {
        var tmp = new float[hf.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            bool any = false;
            Array.Copy(hf, tmp, hf.Length);
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    int o = j * nx + i;
                    if (!float.IsNegativeInfinity(tmp[o])) continue;
                    float s = 0f; int n = 0;
                    if (i > 0 && !float.IsNegativeInfinity(tmp[o - 1])) { s += tmp[o - 1]; n++; }
                    if (i < nx - 1 && !float.IsNegativeInfinity(tmp[o + 1])) { s += tmp[o + 1]; n++; }
                    if (j > 0 && !float.IsNegativeInfinity(tmp[o - nx])) { s += tmp[o - nx]; n++; }
                    if (j < ny - 1 && !float.IsNegativeInfinity(tmp[o + nx])) { s += tmp[o + nx]; n++; }
                    if (n > 0) { hf[o] = s / n; any = true; }
                }
            if (!any) break;
        }
    }

    // =========================================================================
    // Bind-time helpers for the non-brow sliders (shading / fold / shell-clearance fixes)
    // =========================================================================

    /// <summary>
    /// Mask normals: head skin gets its welded area-weighted normal smoothed 4x over welded neighbours, so normal-dependent
    /// slider masks (Forehead Depth, Jawline ...) are continuous across UV seams and small creases; eyebrow shells take the
    /// skin's mask normal under them. Everything else keeps its canonical normal. Landmarks / brow rig keep CanonNormals.
    /// </summary>
    private void BuildMaskNormals()
    {
        foreach (var fm in _meshes)
            Array.Copy(fm.CanonNormals, fm.MaskNormals, fm.VertCount);
        var hm = _headMesh;
        if (hm != null && hm.Indices != null && hm.WeldId != null && hm.WeldCount > 0)
        {
            int vc = hm.VertCount, wc = hm.WeldCount, triCount = hm.Indices.Length / 3;
            var cp = hm.CanonPositions;
            var n = new Vector3[wc];
            var acc = new Vector3[wc];
            var isSkin = new bool[wc];
            for (int t = 0; t < triCount; t++)
            {
                int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
                if (a >= vc || b >= vc || c >= vc) continue;
                if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
                Vector3 fn = Vector3.Cross(cp[b] - cp[a], cp[c] - cp[a]);
                int wa = hm.WeldId[a], wb = hm.WeldId[b], wcI = hm.WeldId[c];
                n[wa] += fn;
                if (wb != wa) n[wb] += fn;
                if (wcI != wa && wcI != wb) n[wcI] += fn;
                isSkin[wa] = isSkin[wb] = isSkin[wcI] = true;
            }
            for (int w = 0; w < wc; w++) n[w] = n[w].sqrMagnitude > 1e-24f ? n[w].normalized : Vector3.zero;
            for (int iter = 0; iter < 4; iter++)
            {
                Array.Copy(n, acc, wc);
                for (int t = 0; t < triCount; t++)
                {
                    int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
                    if (a >= vc || b >= vc || c >= vc) continue;
                    if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
                    int wa = hm.WeldId[a], wb = hm.WeldId[b], wcI = hm.WeldId[c];
                    if (wa != wb) { acc[wa] += n[wb]; acc[wb] += n[wa]; }
                    if (wb != wcI) { acc[wb] += n[wcI]; acc[wcI] += n[wb]; }
                    if (wcI != wa) { acc[wcI] += n[wa]; acc[wa] += n[wcI]; }
                }
                for (int w = 0; w < wc; w++)
                    if (isSkin[w] && acc[w].sqrMagnitude > 1e-24f) n[w] = acc[w].normalized;
            }
            for (int i = 0; i < vc; i++)
            {
                if (hm.Kinds[i] != VertKind.Skin) continue;
                Vector3 sn = n[hm.WeldId[i]];
                if (sn.sqrMagnitude > 0.5f) hm.MaskNormals[i] = sn;
            }
            // Same-mesh eyebrow shell: the skin mask normal interpolated on its attach triangle
            if (hm.BrowAttachTri != null)
            {
                for (int i = 0; i < vc; i++)
                {
                    int t = hm.BrowAttachTri[i];
                    if (t < 0) continue;
                    Vector3 bc = hm.BrowAttachBary[i];
                    Vector3 s = hm.MaskNormals[hm.Indices[t]] * bc.x + hm.MaskNormals[hm.Indices[t + 1]] * bc.y + hm.MaskNormals[hm.Indices[t + 2]] * bc.z;
                    if (s.sqrMagnitude > 1e-12f) hm.MaskNormals[i] = s.normalized;
                }
            }
            // Separate eyebrow renderers: nearest head-skin mask normal (same rule as AttachBrowShells)
            foreach (var fm in _meshes)
            {
                if (fm == hm) continue;
                for (int i = 0; i < fm.VertCount; i++)
                {
                    if (fm.Kinds[i] != VertKind.Eyebrow) continue;
                    Vector3 p = fm.CanonPositions[i];
                    float best = 0.0004f; int bestV = -1;
                    for (int v = 0; v < vc; v++)
                    {
                        if (hm.Kinds[v] != VertKind.Skin) continue;
                        float d2 = (cp[v] - p).sqrMagnitude;
                        if (d2 < best) { best = d2; bestV = v; }
                    }
                    if (bestV >= 0) fm.MaskNormals[i] = hm.MaskNormals[bestV];
                }
            }
        }

        // Rigid-reference shell normals (same vertex order as _browShellPts)
        if (_browShellCount > 0 && _browShellNrm.Length == _browShellCount)
        {
            int k = 0;
            foreach (var fm in _meshes)
                for (int i = 0; i < fm.VertCount && k < _browShellCount; i++)
                    if (fm.Kinds[i] == VertKind.Eyebrow) _browShellNrm[k++] = fm.MaskNormals[i];
        }
    }

    /// <summary>Front-view max-Z height field of the head skin over the lower face (nose base .. under the chin), 1mm cells.</summary>
    private void BuildLowerFaceField()
    {
        _hfLo = null;
        var hm = _headMesh;
        if (hm == null || hm.Indices == null) return;
        _hfLoX0 = -0.08f;
        _hfLoY0 = _chinBottomY - 0.02f;
        _hfLoNx = 161;
        _hfLoNy = Mathf.Clamp(Mathf.FloorToInt((_noseTip.y + 0.02f - _hfLoY0) / HfCell) + 1, 2, 400);
        var hf = new float[_hfLoNx * _hfLoNy];
        for (int i = 0; i < hf.Length; i++) hf[i] = float.NegativeInfinity;
        int triCount = hm.Indices.Length / 3;
        var cp = hm.CanonPositions;
        var cn = hm.CanonNormals;
        for (int t = 0; t < triCount; t++)
        {
            int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
            if (a >= hm.VertCount || b >= hm.VertCount || c >= hm.VertCount) continue;
            if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
            if (cn[a].z + cn[b].z + cn[c].z <= 0f) continue;
            RasterizeMaxZ(hf, _hfLoNx, _hfLoNy, _hfLoX0, _hfLoY0, cp[a], cp[b], cp[c]);
        }
        FillHeightFieldHoles(hf, _hfLoNx, _hfLoNy, 60);
        _hfLo = hf;
    }

    /// <summary>1 on / just behind the lower-face front surface, 0 deeper than <paramref name="far"/> (spatially smooth).</summary>
    private float HfLoFront(Vector3 wp, float near, float far)
    {
        if (_hfLo == null) return 1f;
        float fx = (wp.x - _hfLoX0) / HfCell, fy = (wp.y - _hfLoY0) / HfCell;
        if (fx < 0f || fy < 0f || fx >= _hfLoNx - 1 || fy >= _hfLoNy - 1) return 1f;
        int i = (int)fx, j = (int)fy;
        float tx = fx - i, ty = fy - j;
        int o = j * _hfLoNx + i;
        float h00 = _hfLo[o], h10 = _hfLo[o + 1], h01 = _hfLo[o + _hfLoNx], h11 = _hfLo[o + _hfLoNx + 1];
        if (float.IsNegativeInfinity(h00) || float.IsNegativeInfinity(h10) || float.IsNegativeInfinity(h01) || float.IsNegativeInfinity(h11))
            return 1f;
        float z = (h00 * (1f - tx) + h10 * tx) * (1f - ty) + (h01 * (1f - tx) + h11 * tx) * ty;
        return SmoothStep(far, near, z - wp.z);
    }

    /// <summary>
    /// Lashes, beards and hair within reach of the head skin follow the displacement of the nearest head-skin vertex
    /// (lashes: whole card, beard / hair: roots within 2mm fully, fading out by 8mm). Measured without it: lashes detached
    /// up to 10mm, sideburns / hairline / moustache slid 8-50mm against the skin under them.
    /// </summary>
    private void BuildFollowers()
    {
        foreach (var fm in _meshes) { fm.FollowIdx = null; fm.FollowW = null; fm.FollowTri = null; fm.FollowBary = null; fm.FollowOff = null; }
        _skinGrid = null;
        _skinTriStart = Array.Empty<int>();
        _skinTriList = Array.Empty<int>();
        var hm = _headMesh;
        if (hm == null) return;
        const float cell = 0.007f;
        float invCell = 1f / cell;
        var grid = new Dictionary<long, List<int>>(4096);
        long Key(int x, int y, int z) => ((long)(x + 1048576) << 42) | ((long)(y + 1048576) << 21) | (long)(z + 1048576);
        Vector3 skinMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 skinMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int v = 0; v < hm.VertCount; v++)
        {
            if (hm.Kinds[v] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[v];
            skinMin = Vector3.Min(skinMin, p);
            skinMax = Vector3.Max(skinMax, p);
            long k = Key(Mathf.FloorToInt(p.x * invCell), Mathf.FloorToInt(p.y * invCell), Mathf.FloorToInt(p.z * invCell));
            if (!grid.TryGetValue(k, out var list)) { list = new List<int>(8); grid[k] = list; }
            list.Add(v);
        }
        if (grid.Count == 0) return;
        _skinGrid = grid;
        BuildSkinTriangleAdjacency(hm);

        int total = 0, triFollow = 0;
        foreach (var fm in _meshes)
        {
            for (int i = 0; i < fm.VertCount; i++)
            {
                VertKind kind = fm.Kinds[i];
                bool lash = kind == VertKind.Eyelash;
                if (!lash && kind != VertKind.Beard && kind != VertKind.Hair) continue;
                // Lashes 14mm, hair 35mm (rides the scalp), beard 10mm (clearance guard; displacement follow ends at 8mm)
                bool hair = kind == VertKind.Hair;
                float maxD = lash ? 0.014f : hair ? HairRideMax : HairGuardRange;
                Vector3 p = fm.CanonPositions[i];
                if (p.x < skinMin.x - maxD || p.y < skinMin.y - maxD || p.z < skinMin.z - maxD ||
                    p.x > skinMax.x + maxD || p.y > skinMax.y + maxD || p.z > skinMax.z + maxD)
                    continue; // long hair far below / beside the head: cheap reject
                int cx = Mathf.FloorToInt(p.x * invCell), cy = Mathf.FloorToInt(p.y * invCell), cz = Mathf.FloorToInt(p.z * invCell);
                int r = Mathf.CeilToInt(maxD * invCell);
                float best = maxD * maxD; int bestV = -1;
                // Expanding shells of cells: stop once the nearest hit is closer than the next shell can be
                for (int ring = 0; ring <= r; ring++)
                {
                    if (bestV >= 0 && best <= ((ring - 1) * cell) * ((ring - 1) * cell)) break;
                    for (int dx = -ring; dx <= ring; dx++)
                        for (int dy = -ring; dy <= ring; dy++)
                            for (int dz = -ring; dz <= ring; dz++)
                            {
                                if (Mathf.Max(Mathf.Abs(dx), Mathf.Max(Mathf.Abs(dy), Mathf.Abs(dz))) != ring) continue;
                                if (!grid.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out var list)) continue;
                                for (int q = 0; q < list.Count; q++)
                                {
                                    float d2 = (hm.CanonPositions[list[q]] - p).sqrMagnitude;
                                    if (d2 < best) { best = d2; bestV = list[q]; }
                                }
                            }
                }
                if (bestV < 0) continue;
                float d = Mathf.Sqrt(best);
                float w = lash ? SmoothStep(0.014f, 0.003f, d)
                    : hair ? SmoothStep(HairRideMax, HairRideFull, d)
                    : SmoothStep(0.008f, 0.002f, d);
                if (w <= 1e-4f) w = 0f;
                if (w <= 0f && lash) continue;
                if (fm.FollowIdx == null)
                {
                    fm.FollowIdx = new int[fm.VertCount];
                    fm.FollowW = new float[fm.VertCount];
                    for (int k2 = 0; k2 < fm.VertCount; k2++) fm.FollowIdx[k2] = -1;
                }
                fm.FollowIdx[i] = bestV;
                fm.FollowW[i] = w;
                if (w > 0f) total++;

                // Hair / beard within 10mm of the skin (scalp caps, hairline shading, side hair over the temples, sideburns):
                // ride the skin triangle under it and never get closer to it than at bind, so ANY slider that pushes the skin
                // outwards (eye size / spacing / depth / socket, temples, brows ...) pushes the hair out with it.
                float attachRange = hair ? HairRideMax : HairGuardRange;
                if (!lash && d <= attachRange &&
                    ClosestSkinTriangle(p, bestV, hm.CanonPositions, out int ft, out Vector3 fb, out _))
                {
                    var hIdx = hm.Indices;
                    Vector3 n = OutwardTriNormal(hIdx[ft], hIdx[ft + 1], hIdx[ft + 2], hm.CanonPositions);
                    Vector3 foot = hm.CanonPositions[hIdx[ft]] * fb.x + hm.CanonPositions[hIdx[ft + 1]] * fb.y + hm.CanonPositions[hIdx[ft + 2]] * fb.z;
                    float off = n == Vector3.zero ? -1f : Vector3.Dot(p - foot, n);
                    if (off > 0f && off <= attachRange)
                    {
                        if (fm.FollowTri == null)
                        {
                            fm.FollowTri = new int[fm.VertCount];
                            fm.FollowBary = new Vector3[fm.VertCount];
                            fm.FollowOff = new float[fm.VertCount];
                            for (int k2 = 0; k2 < fm.VertCount; k2++) fm.FollowTri[k2] = -1;
                        }
                        fm.FollowTri[i] = ft;
                        fm.FollowBary[i] = fb;
                        fm.FollowOff[i] = off;
                        triFollow++;
                    }
                }
            }
        }
        Plugin.Log.LogInfo($"[FaceMorph] Skin followers: {total} lash/beard/hair vertices ride on the head skin ({triFollow} hair/beard kept above skin triangles).");
    }

    private void BuildSkinTriangleAdjacency(FaceMeshData hm)
    {
        int vc = hm.VertCount;
        var idx = hm.Indices;
        int triCount = idx.Length / 3;
        var counts = new int[vc + 1];
        for (int t = 0; t < triCount; t++)
        {
            int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
            counts[a]++; counts[b]++; counts[c]++;
        }
        var start = new int[vc + 1];
        for (int v = 0; v < vc; v++) start[v + 1] = start[v] + counts[v];
        var list = new int[start[vc]];
        var fill = new int[vc];
        for (int t = 0; t < triCount; t++)
        {
            int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
            list[start[a] + fill[a]++] = t * 3;
            list[start[b] + fill[b]++] = t * 3;
            list[start[c] + fill[c]++] = t * 3;
        }
        _skinTriStart = start;
        _skinTriList = list;
    }

    /// <summary>Skin anchors in front of the front teeth (bind gap 0..8mm) for the teeth clearance bound.</summary>
    private void BuildTeethAnchors()
    {
        _teethAnc = Array.Empty<int>();
        _teethGap = Array.Empty<float>();
        _teethReq = Array.Empty<float>();
        var hm = _headMesh;
        if (hm == null) return;
        var teeth = new List<Vector3>(2048);
        for (int i = 0; i < hm.VertCount; i++)
            if (hm.Kinds[i] == VertKind.Teeth) teeth.Add(hm.CanonPositions[i]);
        if (teeth.Count == 0) return;

        var anc = new List<int>(256);
        var gap = new List<float>(256);
        float hw = _mouthHalfW * 1.4f;
        for (int v = 0; v < hm.VertCount; v++)
        {
            if (hm.Kinds[v] != VertKind.Skin) continue;
            Vector3 p = hm.CanonPositions[v];
            // From under the chin (gums / jaw interior sit 9-11mm behind it) to above the upper lip (upper gums under the philtrum)
            if (Mathf.Abs(p.x) >= hw || p.y <= _chinBottomY || p.y >= _upperLipY + 0.012f) continue;
            if (p.z <= _mouthCenter.z - 0.02f || hm.CanonNormals[v].z <= 0.2f) continue;
            float maxZ = float.MinValue;
            for (int k = 0; k < teeth.Count; k++)
            {
                Vector3 tp = teeth[k];
                float dx = tp.x - p.x, dy = tp.y - p.y;
                if (dx * dx + dy * dy < 0.002f * 0.002f && tp.z > maxZ) maxZ = tp.z;
            }
            if (maxZ == float.MinValue) continue;
            float g = p.z - maxZ;
            if (g < 0f || g >= 0.014f) continue;
            anc.Add(v);
            gap.Add(g);
        }
        _teethAnc = anc.ToArray();
        _teethGap = gap.ToArray();
        _teethReq = new float[_teethGap.Length];
        for (int k = 0; k < _teethGap.Length; k++) _teethReq[k] = Mathf.Min(_teethGap[k] * 0.8f, 0.0006f);
    }

    /// <summary>
    /// Attaches every eyebrow-shell vertex of the head mesh to the closest skin triangle (bind pose, mesh space) for the
    /// clearance guard, and replaces its canonical normal by that skin's normal. Companion eyebrow meshes only get the normal.
    /// </summary>
    private void AttachBrowShells()
    {
        var hm = _headMesh;
        int triCount = hm.Indices.Length / 3;
        foreach (var fm in _meshes)
        {
            bool same = fm == hm;
            float meshUnitsPerMetre = Mathf.Clamp(fm.CanonToMesh.MultiplyVector(Vector3.up).magnitude, 1e-4f, 1e4f);
            float maxSearchSq = (0.02f * meshUnitsPerMetre) * (0.02f * meshUnitsPerMetre);
            float triCullSq = (0.03f * meshUnitsPerMetre) * (0.03f * meshUnitsPerMetre);
            float minOff = 1e-5f * meshUnitsPerMetre;
            for (int i = 0; i < fm.VertCount; i++)
            {
                if (fm.Kinds[i] != VertKind.Eyebrow) continue;
                if (same)
                {
                    if (fm.BrowAttachTri == null)
                    {
                        fm.BrowAttachTri = new int[fm.VertCount];
                        fm.BrowAttachBary = new Vector3[fm.VertCount];
                        fm.BrowAttachOff = new float[fm.VertCount];
                        for (int k = 0; k < fm.VertCount; k++) fm.BrowAttachTri[k] = -1;
                    }
                    Vector3 p = fm.BasePositions[i];
                    float best = maxSearchSq;
                    int bestT = -1; Vector3 bestBary = Vector3.zero;
                    for (int t = 0; t < triCount; t++)
                    {
                        int a = hm.Indices[t * 3], b = hm.Indices[t * 3 + 1], c = hm.Indices[t * 3 + 2];
                        if (a >= hm.VertCount || b >= hm.VertCount || c >= hm.VertCount) continue;
                        if (hm.Kinds[a] != VertKind.Skin || hm.Kinds[b] != VertKind.Skin || hm.Kinds[c] != VertKind.Skin) continue;
                        Vector3 pa = hm.BasePositions[a];
                        if ((pa - p).sqrMagnitude > triCullSq) continue;
                        Vector3 q = ClosestPointOnTriangle(p, pa, hm.BasePositions[b], hm.BasePositions[c], out Vector3 bary);
                        float d2 = (q - p).sqrMagnitude;
                        if (d2 < best) { best = d2; bestT = t; bestBary = bary; }
                    }
                    if (bestT >= 0)
                    {
                        int a = hm.Indices[bestT * 3], b = hm.Indices[bestT * 3 + 1], c = hm.Indices[bestT * 3 + 2];
                        Vector3 pa = hm.BasePositions[a], pb = hm.BasePositions[b], pc = hm.BasePositions[c];
                        Vector3 n = Vector3.Cross(pb - pa, pc - pa);
                        if (n.sqrMagnitude > 1e-20f)
                        {
                            n.Normalize();
                            Vector3 foot = pa * bestBary.x + pb * bestBary.y + pc * bestBary.z;
                            float off = Vector3.Dot(p - foot, n);
                            if (Mathf.Abs(off) > minOff)
                            {
                                fm.BrowAttachTri[i] = bestT * 3;
                                fm.BrowAttachBary[i] = bestBary;
                                fm.BrowAttachOff[i] = off;
                            }
                            Vector3 sn = hm.CanonNormals[a] * bestBary.x + hm.CanonNormals[b] * bestBary.y + hm.CanonNormals[c] * bestBary.z;
                            if (sn.sqrMagnitude > 1e-12f) fm.CanonNormals[i] = sn.normalized;
                        }
                    }
                }
                else
                {
                    // Separate eyebrow renderer: copy the nearest head-skin normal (canonical space)
                    Vector3 p = fm.CanonPositions[i];
                    float best = 0.0004f; int bestV = -1;
                    for (int v = 0; v < hm.VertCount; v++)
                    {
                        if (hm.Kinds[v] != VertKind.Skin) continue;
                        float d2 = (hm.CanonPositions[v] - p).sqrMagnitude;
                        if (d2 < best) { best = d2; bestV = v; }
                    }
                    if (bestV >= 0) fm.CanonNormals[i] = hm.CanonNormals[bestV];
                }
            }
        }
    }

    private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 bary)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) { bary = new Vector3(1f, 0f, 0f); return a; }
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) { bary = new Vector3(0f, 1f, 0f); return b; }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            bary = new Vector3(1f - v, v, 0f);
            return a + ab * v;
        }
        Vector3 cpv = p - c;
        float d5 = Vector3.Dot(ab, cpv), d6 = Vector3.Dot(ac, cpv);
        if (d6 >= 0f && d5 <= d6) { bary = new Vector3(0f, 0f, 1f); return c; }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            bary = new Vector3(1f - w, 0f, w);
            return a + ac * w;
        }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            bary = new Vector3(0f, 1f - w, w);
            return b + (c - b) * w;
        }
        float denom = 1f / (va + vb + vc);
        float vv = vb * denom, ww = vc * denom;
        bary = new Vector3(1f - vv - ww, vv, ww);
        return a + ab * vv + ac * ww;
    }
}
