using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Character.Features;
using Awaken.Utility.LowLevel.Collections;
using Awaken.Utility.Maths;
using HarmonyLib;
using RacemenuAvalon.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public enum SculptBrushType
{
    Inflate,
    Deflate,
    Smooth,
    Move,
    Pinch,
    Flatten,
    MaskAdd,
    MaskSubtract
}

public enum SculptFalloff
{
    Smooth,
    Linear,
    Sharp
}

public enum SculptTargetMode
{
    Both,
    HeadOnly,
    BodyOnly
}

/// <summary>
/// Interactive 3D Vertex Sculpting Engine for Kandra meshes (v1.5.0 — Exact Kandra CPU Skinning + ZBrush Workflow).
/// Computes exact skinned + blendshape-deformed world-space vertices matching Kandra's GPU CSSkinning compute shader
/// (using KandraRendererPoseBaking's bone * bindpose math + half-float blendshape deltas), so raycast, brush strokes,
/// symmetry, wireframe, and mask align pixel-for-pixel with the rendered character head.
/// </summary>
public sealed unsafe class SculptEngine
{
    // Game affine 3x4 multiply (the IL2CPP interop takes its `in` parameters as `ref`)
    private static float3x4 MulAffine(float3x4 a, float3x4 b)
    {
return Affine.Mul(in a, in b);
    }

    public bool SculptModeActive { get; set; }
    private SculptTargetMode _targetMode = SculptTargetMode.Both;
    public SculptTargetMode TargetMode
    {
        get => _targetMode;
        set
        {
            if (_targetMode == value) return;
            _targetMode = value;
            _lastRaycastMouse = new Vector3(float.NaN, float.NaN, 0f);
        }
    }
    public SculptBrushType ActiveBrush { get; set; } = SculptBrushType.Inflate;
    public SculptFalloff Falloff { get; set; } = SculptFalloff.Smooth;
    public float BrushRadius { get; set; } = 0.032f;
    /// <summary>Intensity of the ACTIVE brush. Each brush remembers its own (Inflate/Deflate start at 1%: they build up fast).</summary>
    public float BrushStrength
    {
        get => GetBrushStrength(ActiveBrush);
        set => _brushStrengths[(int)ActiveBrush] = value;
    }
    public const float MinBrushStrength = 0.001f;   // = 1% in the UI
    public const float StandardBrushStrength = 0.008f;
    private readonly float[] _brushStrengths = CreateDefaultBrushStrengths();

    public static float DefaultBrushStrength(SculptBrushType brush) =>
        brush == SculptBrushType.Inflate || brush == SculptBrushType.Deflate ? MinBrushStrength : StandardBrushStrength;

    private static float[] CreateDefaultBrushStrengths()
    {
        var values = (SculptBrushType[])Enum.GetValues(typeof(SculptBrushType));
        var arr = new float[values.Length];
        foreach (var b in values) arr[(int)b] = DefaultBrushStrength(b);
        return arr;
    }

    public float GetBrushStrength(SculptBrushType brush)
    {
        int i = (int)brush;
        return i >= 0 && i < _brushStrengths.Length ? _brushStrengths[i] : StandardBrushStrength;
    }
    public bool SymmetryX { get; set; } = true;
    public bool LockNeckSeam { get; set; } = false;
    public bool ShowWireframe { get; set; } = false;
    public bool ShowMask { get; set; } = true;
    public bool RecalculateNormals { get; set; } = true;

    public bool CanSculptHead => TargetMode != SculptTargetMode.BodyOnly && _activeMesh != null && _vertexCount > 0;
    public bool CanSculptBody => TargetMode != SculptTargetMode.HeadOnly && _bodyMesh != null && _bodyVertCount > 0;
    private bool EffectiveLockNeckSeam => LockNeckSeam || TargetMode != SculptTargetMode.Both;

    public string ActiveMeshName => _activeMesh != null ? _activeMesh.Name : "None";
    public int ActiveVertexCount => _vertexCount;
    public int BodyVertexCount => _bodyVertCount;
    public int ModifiedVertexCount { get; private set; }
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public bool HasHit => _hasHit;
    public bool HasMirrorHit => _hasHit && SymmetryX;
    public bool IsStroking => _isStroking;
    public bool HasSkinnedGeometry => _skinnedWorldPositions != null && _vertexCount > 0;
    public bool HasBodyGeometry => _bodyWorldPositions != null && _bodyVertCount > 0;
    public bool HasAnyMaskedVertices => _hasAnyMasked;
    public Vector3[] SkinnedWorldPositions => _skinnedWorldPositions;
    public Vector3[] SkinnedWorldNormals => _skinnedWorldNormals;
    public float[] MaskValues => _mask;
    public ushort[] Indices => _indices;
    public int[] UniqueEdges => _uniqueEdges;
    public Vector3[] BodyWorldPositions => _bodyWorldPositions;
    public Vector3[] BodyWorldNormals => _bodyWorldNormals;
    public float[] BodyMaskValues => _bodyMask;
    public ushort[] BodyIndices => _bodyIndices;
    public int[] BodyUniqueEdges => _bodyUniqueEdges;
    public bool IsMaskModifierHeld => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
    public bool IsInvertModifierHeld => Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
    public bool IsSmoothModifierHeld => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

    // Active mesh working data (mesh bind-pose local space)
    private KandraRenderer _activeRenderer;
    private KandraMesh _activeMesh;
    private string _activeMeshName; // cached: KandraMesh.Name is a native string call on IL2CPP
    private bool _brushDataReady;   // true when topology, spatial chunks, blendshapes & neck seams are built (CharacterCreator only)
    private int _vertexCount;
    private float _meshCenterX;
    private Vector3 _meshCenter;
    private int _headSymVertIdx;
    private Vector3[] _basePositions;
    private Vector3[] _baseNormals;
    private Vector3[] _baseTangents;
    private Vector2[] _uvs;
    private Vector3[] _deltas;             // Pure sculpt deltas (uploaded on top of _basePositions to GPU)
    // NPC Editor head-shape bridge (RaceMenuState.HeadShapeBridges[exact head mesh name]) currently folded into _deltas.
    // Kept separately so it is never saved into RaceMenuState.Sculpts and survives a sculpt reset; null = none.
    private Vector3[] _bridgeApplied;
    private Vector3[] _sculptedPositions;  // _basePositions + _deltas (uploaded to GPU _originalVerticesBuffer)
    private Vector3[] _morphedLocalPositions; // _basePositions + active blendshapes + _deltas (for raycast & brush radius)
    private Vector3[] _currentNormals;
    private Vector3[] _currentTangents;    // tangents rotated with _currentNormals (same frame FaceMorphEngine uploads)
    private float[] _mask;                 // 0 = free, 1 = fully masked
    private bool _hasAnyMasked;
    private bool[] _neckLocked;
    private bool[] _headOpenBoundary;
    private ushort[] _indices;
    private int[] _uniqueEdges;            // Deduplicated edge vertex pairs for HDRP wireframe overlay
    private int[][] _adjacency;

    // Exact Kandra skinning & blendshape data for sub-millimeter world-space alignment
    private PackedBonesWeights[] _boneWeights;
    private float3x4[] _bindPoses;
    private float3x4[] _skinBones;
    private Vector3[][] _blendshapePosDeltas;
    private Vector3[] _skinnedWorldPositions;
    private Vector3[] _skinnedWorldNormals;
    private Bounds _skinnedBounds;
    private Matrix4x4 _hitInvSkinMatrix = Matrix4x4.identity;

    // Companion Body/Neck mesh for seamless zero-tear sculpting across the neck seam (v1.9.0)
    private KandraRenderer _bodyRenderer;
    private KandraMesh _bodyMesh;
    private string _bodyMeshName;
    private int _bodyVertCount;
    private Vector3[] _bodyBasePositions;
    private Vector3[] _bodyBaseNormals;
    private Vector3[] _bodyBaseTangents;
    private Vector3[] _bodyDeltas;
    private Vector3[] _bodySculptedPositions;
    private Vector3[] _bodyCurrentNormals;
    private float[] _bodyMask;
    private bool[] _bodySeamLocked;
    private ushort[] _bodyIndices;
    private PackedBonesWeights[] _bodyBoneWeights;
    private float3x4[] _bodyBindPoses;
    private float3x4[] _bodySkinBones;
    private Vector3[][] _bodyBlendshapePosDeltas;
    private Vector3[] _bodyMorphedLocalPositions;
    private Vector3[] _bodyWorldPositions;
    private Vector3[] _bodyWorldNormals;
    private Bounds _bodyRegionBounds;
    private int[] _bodyRegionVerts = Array.Empty<int>();
    private int[] _bodyRegionTris = Array.Empty<int>(); // triples of indices into _bodyBasePositions
    private int[] _bodyUniqueEdges;
    private Dictionary<int, int[]> _bodyRegionAdjacency;
    private readonly List<(int headVert, int bodyVert)> _seamPairs = new List<(int, int)>();
    private bool _bodyDirty;
    private int _bodyModifiedCount;
    private bool _lastHitIsBody;
    private int _bodySymArmL = -1, _bodySymArmR = -1, _bodySymHipL = -1, _bodySymHipR = -1;

    private sealed class SpatialChunk
    {
        public int[] TriOffsets;   // index into triangle array (multiples of 3)
        public int[] VertIndices;  // unique vertices in this chunk
        public Vector3 Min;
        public Vector3 Max;
    }

    private SpatialChunk[] _headChunks = Array.Empty<SpatialChunk>();
    private SpatialChunk[] _bodyChunks = Array.Empty<SpatialChunk>();
    private bool _headLocalDirty = true;
    private bool _bodyLocalDirty = true;
    private int _headBsWeightHash;
    private int _bodyBsWeightHash;
    private float3x4[] _prevHeadSkinBones;
    private float3x4[] _prevBodySkinBones;
    private bool _headWorldValid;
    private bool _bodyWorldValid;
    private bool _reskinnedThisFrame;
    private bool _strokeChangedGeometry;

    // Cached brush-footprint normal for the surface-conforming brush ring
    private Vector3 _brushAvgNormal = Vector3.up;
    private Vector3 _brushNormalCenter = new Vector3(float.NaN, 0f, 0f);
    private float _brushNormalRadius = -1f;
    private int _brushNormalVersion = int.MinValue;
    private bool _brushNormalIsBody;

    /// <summary>Bumped whenever head/body world positions are re-skinned (lets the overlay skip redundant rebuilds).</summary>
    public int GeometryVersion { get; private set; }
    /// <summary>Bumped whenever any mask value changes (lets the overlay cache its masked-triangle list).</summary>
    public int MaskVersion { get; private set; }
    private Vector3 _lastRaycastMouse = new Vector3(float.NaN, float.NaN, 0f);
    private Vector3 _lastRaycastCamPos = new Vector3(float.NaN, float.NaN, 0f);
    private Quaternion _lastRaycastCamRot = Quaternion.identity;
    private bool[] _headDirtyScratch;
    private bool[] _bodyDirtyScratch;
    private int[] _headBrushStamp;
    private int[] _bodyBrushStamp;
    private int _brushStampId;

    private sealed class SculptUndoSnapshot
    {
        public Dictionary<int, Vector3> HeadDeltas;
        public Dictionary<int, Vector3> BodyDeltas;
    }

    // Undo/redo stacks (atomic Head + Body sparse snapshots)
    private readonly Stack<SculptUndoSnapshot> _undoStack = new Stack<SculptUndoSnapshot>();
    private readonly Stack<SculptUndoSnapshot> _redoStack = new Stack<SculptUndoSnapshot>();
    private SculptUndoSnapshot _strokeStartSnapshot;
    private const int MaxUndoSteps = 50;

    // Pointer / brush state
    private bool _isStroking;
    private bool _hasHit;
    private Vector3 _hitWorldPos;
    private Vector3 _hitWorldNormal;
    private Vector3 _hitLocalPos;
    private Vector3 _hitLocalNormal;
    private Vector3 _mirrorWorldPos;
    private Vector3 _movePrevWorldPos;
    private readonly List<(int vert, float weight)> _moveGrabbed = new List<(int, float)>();
    private readonly List<(int vert, float weight)> _moveGrabbedMirror = new List<(int, float)>();
    private readonly List<(int vert, float weight)> _moveGrabbedBody = new List<(int, float)>();
    private readonly List<(int vert, float weight)> _moveGrabbedBodyMirror = new List<(int, float)>();

    private Material _glLineMat;

    public SculptEngine()
    {
        LockNeckSeam = false;
    }

    /// <summary>Clears cached sculpting buffers when starting a brand-new Character Creator session.</summary>
    public void ResetSessionState()
    {
        // v1.16.0: restore vanilla GPU vertices for any head/body this sculptor modified, so a previous character's
        // sculpt can never stay baked into the shared Kandra mesh (and its KandraGpu cache entry is dropped too).
        try
        {
            if (_activeMesh != null && _basePositions != null && _baseNormals != null && _baseTangents != null && !AllZero(_deltas, _vertexCount))
                UploadMeshToKandraGpu(_activeMesh, _basePositions, _baseNormals, _baseTangents, _vertexCount, pristine: true);
            if (_bodyMesh != null && _bodyBasePositions != null && _bodyBaseNormals != null && _bodyBaseTangents != null && !AllZero(_bodyDeltas, _bodyVertCount))
                UploadMeshToKandraGpu(_bodyMesh, _bodyBasePositions, _bodyBaseNormals, _bodyBaseTangents, _bodyVertCount, pristine: true);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Sculpt] Session GPU restore skipped: {ex.Message}");
        }

        _isStroking = false;
        _hasHit = false;
        _hasAnyMasked = false;
        _activeRenderer = null;
        _activeMesh = null;
        _activeMeshName = null;
        _brushDataReady = false;
        _vertexCount = 0;
        _basePositions = null;
        _deltas = null;
        _bridgeApplied = null;
        _sculptedPositions = null;
        _morphedLocalPositions = null;
        _skinnedWorldPositions = null;
        _skinnedWorldNormals = null;
        _currentNormals = null;
        _currentTangents = null;
        _mask = null;
        _uniqueEdges = null;
        _headChunks = Array.Empty<SpatialChunk>();
        _prevHeadSkinBones = null;
        _headLocalDirty = true;
        _headWorldValid = false;
        _headDirtyScratch = null;
        _headBrushStamp = null;
        _bodyBrushStamp = null;
        ClearCompanionBody();
        _undoStack.Clear();
        _redoStack.Clear();
        ModifiedVertexCount = 0;
    }

    private void ClearCompanionBody()
    {
        _bodyRenderer = null;
        _bodyMesh = null;
        _bodyMeshName = null;
        _bodyVertCount = 0;
        _bodyBasePositions = null;
        _bodyBaseNormals = null;
        _bodyBaseTangents = null;
        _bodyDeltas = null;
        _bodySculptedPositions = null;
        _bodyCurrentNormals = null;
        _bodyMask = null;
        _bodySeamLocked = null;
        _bodyIndices = null;
        _bodyBoneWeights = null;
        _bodyBindPoses = null;
        _bodySkinBones = null;
        _bodyBlendshapePosDeltas = null;
        _bodyMorphedLocalPositions = null;
        _bodyWorldPositions = null;
        _bodyWorldNormals = null;
        _bodyRegionVerts = Array.Empty<int>();
        _bodyRegionTris = Array.Empty<int>();
        _bodyChunks = Array.Empty<SpatialChunk>();
        _prevBodySkinBones = null;
        _bodyLocalDirty = true;
        _bodyWorldValid = false;
        _bodyDirtyScratch = null;
        _bodyUniqueEdges = null;
        _bodyRegionAdjacency = null;
        _bodySymArmL = _bodySymArmR = _bodySymHipL = _bodySymHipR = -1;
        _seamPairs.Clear();
        _bodyDirty = false;
        _bodyModifiedCount = 0;
    }

    public Vector3[] GetHeadSculptDeltas(string meshName)
    {
        if (_activeMesh != null && _deltas != null && string.Equals(_activeMesh.Name, meshName, StringComparison.Ordinal))
            return _deltas;
        return null;
    }

    public Vector3[] GetBodySculptDeltas(string meshName)
    {
        if (_bodyMesh != null && _bodyDeltas != null && string.Equals(_bodyMesh.Name, meshName, StringComparison.Ordinal))
            return _bodyDeltas;
        return null;
    }

    /// <summary>Called when the user selects a new vanilla Face preset, Gender, or Randomize so old sculpts never stay stuck on the new face!</summary>
    public void ClearAllSculptsForVanillaReset()
    {
        if (Plugin.ActiveState != null)
        {
            Plugin.ActiveState.Sculpts.Clear();
            // A new vanilla face replaces the look a head-shape bridge stood in for (NPC Editor): drop it as well
            Plugin.ActiveState.HeadShapeBridges?.Clear();
        }
        _bridgeApplied = null;

        _undoStack.Clear();
        _redoStack.Clear();

        bool hadAny = false;
        if (_deltas != null && _vertexCount > 0)
        {
            Array.Clear(_deltas, 0, _vertexCount);
            hadAny = true;
        }
        if (_bodyDeltas != null && _bodyVertCount > 0)
        {
            Array.Clear(_bodyDeltas, 0, _bodyVertCount);
            _bodyDirty = true;
            hadAny = true;
        }
        if (hadAny)
        {
            RebuildPositionsNormalsAndUpload();
            UpdateSkinnedWorldMesh();
        }
        ModifiedVertexCount = 0;
    }

    public bool BindTarget(TargetContext ctx, KandraRenderer preferredRenderer = null)
    {
        if (ctx == null || !ctx.IsValid) return false;
        var renderer = preferredRenderer ?? ctx.FindHeadRenderer();
        if (renderer == null || renderer.rendererData.mesh == null) return false;

        if (_activeRenderer == renderer && _activeMesh == renderer.rendererData.mesh && _basePositions != null &&
            (!ctx.IsCharacterCreator || _brushDataReady))
        {
            RefreshMorphComposition();
            if (_brushDataReady) UpdateSkinnedWorldMesh();
            return true;
        }

        return LoadMeshIntoSculptor(ctx, renderer);
    }

    public bool LoadMeshIntoSculptor(TargetContext ctx, KandraRenderer renderer)
    {
        try
        {
            if (renderer == null) return false;
            // Private mesh copies first (head + the companion body picked below): sculpts must never reach NPCs sharing
            // the assets. While Kandra releases a registered renderer this fails; MeshIsolation.IsolationCompleted re-applies.
            var headState = MeshIsolation.EnsureIsolated(renderer, ctx != null && ctx.IsNpc ? MeshIsolation.NpcReserveFraction : 0.10f);
            bool isolated = headState != MeshIsolation.State.Pending;
            if (ctx?.Renderers != null)
                isolated &= MeshIsolation.EnsureIsolated(ctx);
            if (!isolated) return false;
            if (ctx != null && ctx.IsNpc && headState == MeshIsolation.State.Refused)
            {
                // The NPC's head stays on the shared asset (Kandra pool too full for a copy right now): binding it would
                // still write the isolated companion body's half of the skull = a torn neck seam. Retried when copies free up.
                Plugin.Log.LogInfo($"[Sculpt] Not binding '{renderer.rendererData.mesh?.Name}' for {ctx.DisplayName}: its head could not get a private copy yet.");
                return false;
            }

            var mesh = renderer.rendererData.mesh; // read after isolation: the renderer may have just switched to its copy
            if (mesh == null) return false;

            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.StreamingManager == null) return false;

            // Outside Character Creator (live gameplay, 1st<->3rd switch, Inventory preview, NPCs) nobody is using the
            // 3D sculpt brush: skip reading/decoding 20-38 blendshapes, adjacency topology, octree chunks & CPU skinning!
            bool needBrushData = ctx != null && ctx.IsCharacterCreator;
            var data = KandraMeshBlob.Load(mesh, withBlendshapes: needBrushData);
            if (data == null) return false;
            int vc = mesh.vertexCount;

            _activeRenderer = renderer;
            _activeMesh = mesh;
            _activeMeshName = mesh.Name;
            _brushDataReady = needBrushData;
            _vertexCount = vc;

            _basePositions = new Vector3[vc];
            _baseNormals = new Vector3[vc];
            _baseTangents = new Vector3[vc];
            _uvs = needBrushData ? new Vector2[vc] : null;
            _deltas = new Vector3[vc];
            _sculptedPositions = new Vector3[vc];
            _morphedLocalPositions = needBrushData ? new Vector3[vc] : null;
            _currentNormals = new Vector3[vc];
            _currentTangents = new Vector3[vc];
            _mask = needBrushData ? new float[vc] : null;
            MaskVersion++;
            _neckLocked = new bool[vc];
            _headOpenBoundary = needBrushData ? new bool[vc] : null;
            _boneWeights = needBrushData ? new PackedBonesWeights[vc] : null;
            _skinnedWorldPositions = needBrushData ? new Vector3[vc] : null;
            _skinnedWorldNormals = needBrushData ? new Vector3[vc] : null;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < vc; i++)
            {
                CompressedVertex cv = data.Vertices[i];
                Vector3 p = cv.Pos();
                Vector3 n = cv.Nrm();
                Vector3 t = cv.Tan();

                var vPos = new Vector3(p.x, p.y, p.z);
                _basePositions[i] = vPos;
                _baseNormals[i] = new Vector3(n.x, n.y, n.z).normalized;
                _baseTangents[i] = new Vector3(t.x, t.y, t.z).normalized;
                _sculptedPositions[i] = vPos;
                _currentNormals[i] = _baseNormals[i];
                _currentTangents[i] = _baseTangents[i];
                if (needBrushData)
                {
                    if (vPos.x < minX) minX = vPos.x; if (vPos.x > maxX) maxX = vPos.x;
                    if (vPos.y < minY) minY = vPos.y; if (vPos.y > maxY) maxY = vPos.y;
                    if (vPos.z < minZ) minZ = vPos.z; if (vPos.z > maxZ) maxZ = vPos.z;
                    Vector2 uv = data.Additional[i].Uv();
                    _uvs[i] = new Vector2(uv.x, uv.y);
                    _morphedLocalPositions[i] = vPos;
                    _boneWeights[i] = data.BoneWeights[i];
                }
            }

            _indices = new ushort[data.Indices.Length];
            for (uint i = 0; i < data.Indices.Length; i++)
                _indices[i] = data.Indices[i];

            _undoStack.Clear();
            _redoStack.Clear();

            // Load any existing sculpt deltas from ActiveState (exact name, or topology-identical _CharacterCreator_ <-> _Talking_ head match)
            if (TryFindCompatibleSculpt(Plugin.ActiveState.Sculpts, mesh.Name, vc, out var saved))
            {
                foreach (var kv in saved.VertexDeltas)
                {
                    if (kv.Key >= 0 && kv.Key < vc)
                        _deltas[kv.Key] = kv.Value;
                }
            }
            else
            {
                ModifiedVertexCount = 0;
            }
            AddHeadShapeBridge(Plugin.ActiveState);

            if (!needBrushData)
            {
                _bindPoses = null;
                _skinBones = null;
                _blendshapePosDeltas = null;
                _adjacency = null;
                _uniqueEdges = null;
                _headChunks = Array.Empty<SpatialChunk>();
                _headLocalDirty = true;
                _headWorldValid = false;
                _prevHeadSkinBones = null;

                if (HasAnyBodySculptDeltas(Plugin.ActiveState))
                    BindCompanionBodyMesh(ctx, renderer, needBrushData: false);
                else
                    ClearCompanionBody();

                RebuildPositionsNormalsAndUpload();
                return true;
            }

            _meshCenterX = (minX + maxX) * 0.5f;
            _meshCenter = new Vector3(_meshCenterX, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f);

            // Pick a midline upper-head vertex (skinned 100% to Head bone) so world-space symmetry tracks head tilt/turn accurately!
            _headSymVertIdx = 0;
            float bestSymScore = float.MaxValue;
            Vector3 upperCenter = new Vector3(_meshCenterX, minY + (maxY - minY) * 0.72f, maxZ);
            for (int i = 0; i < vc; i++)
            {
                float d2 = (_basePositions[i] - upperCenter).sqrMagnitude;
                if (d2 < bestSymScore) { bestSymScore = d2; _headSymVertIdx = i; }
            }

            // Read bindposes for exact Kandra CPU skinning
            int bpCount = mesh.bindposesCount;
            _bindPoses = new float3x4[bpCount];
            _skinBones = new float3x4[bpCount];
            for (int b = 0; b < bpCount; b++)
                _bindPoses[b] = data.BindPoses[b];

            // Decode blendshape position deltas so raycasting matches active Face Shape morphs pixel-for-pixel!
            int bsCount = mesh.blendshapesNames?.Length ?? 0;
            _blendshapePosDeltas = new Vector3[bsCount][];
            if (bsCount > 0)
            {
                var bsArray = data.Blendshapes;
                try
                {
                    for (uint s = 0; s < bsArray.Length && s < bsCount; s++)
                    {
                        var bsData = bsArray[s];
                        var arr = new Vector3[vc];
                        for (int v = 0; v < vc && v < bsData.Length; v++)
                        {
                            PackedBlendshapeDatum d = bsData[v];
                            Vector3 delta = KandraMeshBlob.DecodeDelta(d);
                            arr[v] = new Vector3(delta.x, delta.y, delta.z);
                        }
                        _blendshapePosDeltas[s] = arr;
                    }
                }
                finally
                {
                    // managed copy: nothing to dispose
                }
            }

            BuildTopology();
            DetectNeckSeamBoundary();
            _headChunks = BuildSpatialChunks(_basePositions, _indices, vc, 4, 4, 4);
            _headLocalDirty = true;
            _headWorldValid = false;
            _prevHeadSkinBones = null;

            // First skin Head into WORLD SPACE so companion Body binding matches vertices by true world position
            // (works even when Head & Body have completely different bind-pose origins/rotations!)
            for (int i = 0; i < vc; i++)
            {
                Vector3 fd = Plugin.FaceMorphs != null ? Plugin.FaceMorphs.GetMorphDelta(_activeMeshName, i) : Vector3.zero;
                _sculptedPositions[i] = _basePositions[i] + _deltas[i] + fd;
            }
            UpdateSkinnedHeadOnly();

            // Bind companion Body mesh in WORLD SPACE so sculpting across the neck seam moves BOTH meshes seamlessly!
            BindCompanionBodyMesh(ctx, renderer, needBrushData: true);

            RebuildPositionsNormalsAndUpload();
            UpdateSkinnedWorldMesh();
            Plugin.Log.LogInfo($"[Sculpt] Bound mesh '{mesh.Name}' ({vc} verts, {_indices.Length / 3} tris, {bpCount} bones, {bsCount} shapes, worldCenter={_skinnedBounds.center}).");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Sculpt] Failed to bind mesh: {ex}");
            return false;
        }
    }

    private void BindCompanionBodyMesh(TargetContext ctx, KandraRenderer headRenderer, bool needBrushData = true)
    {
        ClearCompanionBody();
        try
        {
            if (ctx == null || !ctx.IsValid || headRenderer == null) return;
            var mgr = KandraRendererManager.Instance;
            if (mgr == null || mgr.StreamingManager == null) return;

            KandraRenderer bestBody = null;
            int bestVerts = 0;

            void Consider(KandraRenderer r)
            {
                if (r == null || r == headRenderer || r.rendererData.mesh == null) return;
                if (r.rendererData.mesh == _activeMesh) return;
                string mn = r.rendererData.mesh.Name ?? "";
                if (TargetContext.IsVfxMannequinMeshName(mn)) return;
                string ml = mn.ToLowerInvariant();
                if (ml.Contains("hair") || ml.Contains("beard") || ml.Contains("eye") || ml.Contains("brow") || ml.Contains("lash") || ml.Contains("teeth"))
                    return;
                int v = r.rendererData.mesh.vertexCount;
                if (v > bestVerts)
                {
                    bestVerts = v;
                    bestBody = r;
                }
            }

            foreach (var r in ctx.FindRenderersByMarker(RendererMarkerMaterialType.Body | RendererMarkerMaterialType.Skin))
                Consider(r);
            if (bestBody == null)
            {
                foreach (var r in ctx.Renderers)
                    Consider(r);
            }
            if (bestBody == null || bestBody.rendererData.mesh == null) return;

            bestBody.EnsureInitialized();
            var bMesh = bestBody.rendererData.mesh;
            var data = KandraMeshBlob.Load(bMesh, withBlendshapes: needBrushData);
            if (data == null) return;
            int bvc = bMesh.vertexCount;

            _bodyRenderer = bestBody;
            _bodyMesh = bMesh;
            _bodyMeshName = bMesh.Name;
            _bodyVertCount = bvc;
            _bodyBasePositions = new Vector3[bvc];
            _bodyBaseNormals = new Vector3[bvc];
            _bodyBaseTangents = new Vector3[bvc];
            _bodyDeltas = new Vector3[bvc];
            _bodySculptedPositions = new Vector3[bvc];
            _bodyMorphedLocalPositions = needBrushData ? new Vector3[bvc] : null;
            _bodyCurrentNormals = new Vector3[bvc];
            _bodyMask = needBrushData ? new float[bvc] : null;
            MaskVersion++;
            _bodySeamLocked = new bool[bvc];
            _bodyBoneWeights = needBrushData ? new PackedBonesWeights[bvc] : null;
            _bodyWorldPositions = needBrushData ? new Vector3[bvc] : null;
            _bodyWorldNormals = needBrushData ? new Vector3[bvc] : null;

            for (int i = 0; i < bvc; i++)
            {
                CompressedVertex cv = data.Vertices[i];
                Vector3 p = cv.Pos();
                Vector3 n = cv.Nrm();
                Vector3 t = cv.Tan();
                var vPos = new Vector3(p.x, p.y, p.z);
                _bodyBasePositions[i] = vPos;
                _bodyBaseNormals[i] = new Vector3(n.x, n.y, n.z).normalized;
                _bodyBaseTangents[i] = new Vector3(t.x, t.y, t.z).normalized;
                _bodySculptedPositions[i] = vPos;
                _bodyCurrentNormals[i] = _bodyBaseNormals[i];
                if (needBrushData)
                {
                    _bodyMorphedLocalPositions[i] = vPos;
                    _bodyBoneWeights[i] = data.BoneWeights[i];
                }
            }

            _bodyIndices = new ushort[data.Indices.Length];
            for (uint i = 0; i < data.Indices.Length; i++)
                _bodyIndices[i] = data.Indices[i];

            // Restore any saved body sculpt deltas BEFORE initial world-space skinning (only mark dirty if actually modified!)
            bool hasSavedBodyDeltas = false;
            if (TryFindCompatibleSculpt(Plugin.ActiveState.Sculpts, bMesh.Name, bvc, out var savedBody) && savedBody.VertexDeltas.Count > 0)
            {
                foreach (var kv in savedBody.VertexDeltas)
                {
                    if (kv.Key >= 0 && kv.Key < bvc)
                        _bodyDeltas[kv.Key] = kv.Value;
                }
                hasSavedBodyDeltas = true;
            }
            for (int i = 0; i < bvc; i++)
            {
                Vector3 morphD = Plugin.BodyMorphs != null ? Plugin.BodyMorphs.GetMorphDelta(_bodyMeshName, i) : Vector3.zero;
                _bodySculptedPositions[i] = _bodyBasePositions[i] + morphD + _bodyDeltas[i];
            }
            _bodyDirty = hasSavedBodyDeltas;

            if (!needBrushData)
                return;

            int bpCount = bMesh.bindposesCount;
            _bodyBindPoses = new float3x4[bpCount];
            _bodySkinBones = new float3x4[bpCount];
            for (int b = 0; b < bpCount; b++)
                _bodyBindPoses[b] = data.BindPoses[b];

            int bsCount = bMesh.blendshapesNames?.Length ?? 0;
            _bodyBlendshapePosDeltas = new Vector3[bsCount][];
            if (bsCount > 0)
            {
                var bsArray = data.Blendshapes;
                try
                {
                    for (uint s = 0; s < bsArray.Length && s < bsCount; s++)
                    {
                        var bsData = bsArray[s];
                        var arr = new Vector3[bvc];
                        for (int v = 0; v < bvc && v < bsData.Length; v++)
                        {
                            PackedBlendshapeDatum d = bsData[v];
                            Vector3 delta = KandraMeshBlob.DecodeDelta(d);
                            arr[v] = new Vector3(delta.x, delta.y, delta.z);
                        }
                        _bodyBlendshapePosDeltas[s] = arr;
                    }
                }
                finally
                {
                    // managed copy: nothing to dispose
                }
            }

            // Skin ALL Body vertices into WORLD SPACE once so we can match against Head in true world coordinates!
            if (!SkinAllBodyVerticesOnce())
            {
                Plugin.Log.LogWarning($"[Sculpt] Companion body '{bMesh.Name}' rig not ready yet.");
                ClearCompanionBody();
                return;
            }

            // Full Body Sculpting (v1.17.0): include ALL Body vertices, triangles, adjacency, and wireframe edges!
            _bodyRegionVerts = new int[bvc];
            for (int i = 0; i < bvc; i++) _bodyRegionVerts[i] = i;

            int triCount = _bodyIndices.Length / 3;
            _bodyRegionTris = new int[triCount * 3];
            var adjMap = new Dictionary<int, HashSet<int>>(bvc);
            var bodyEdgeSet = new HashSet<long>(triCount * 2);
            var bodyEdges = new List<int>(triCount * 3);
            for (int t = 0; t < triCount; t++)
            {
                int a = _bodyIndices[t * 3];
                int b = _bodyIndices[t * 3 + 1];
                int c = _bodyIndices[t * 3 + 2];
                if (a >= bvc || b >= bvc || c >= bvc) continue;
                _bodyRegionTris[t * 3] = a;
                _bodyRegionTris[t * 3 + 1] = b;
                _bodyRegionTris[t * 3 + 2] = c;
                AddAdj(adjMap, a, b); AddAdj(adjMap, a, c);
                AddAdj(adjMap, b, a); AddAdj(adjMap, b, c);
                AddAdj(adjMap, c, a); AddAdj(adjMap, c, b);

                void TryAddEdge(int u, int v)
                {
                    long k = u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
                    if (bodyEdgeSet.Add(k)) { bodyEdges.Add(u); bodyEdges.Add(v); }
                }
                TryAddEdge(a, b); TryAddEdge(b, c); TryAddEdge(c, a);
            }
            _bodyUniqueEdges = bodyEdges.ToArray();
            _bodyChunks = BuildSpatialChunks(_bodyBasePositions, _bodyIndices, bvc, 4, 6, 4);
            _bodyLocalDirty = true;
            _bodyWorldValid = false;
            _prevBodySkinBones = null;
            _bodyRegionAdjacency = new Dictionary<int, int[]>(adjMap.Count);
            foreach (var kv in adjMap)
            {
                var arr = new int[kv.Value.Count];
                kv.Value.CopyTo(arr);
                _bodyRegionAdjacency[kv.Key] = arr;
            }

            // Cache rig bone indices for dead-center Body symmetry plane (shoulders + hips)
            _bodySymArmL = _bodySymArmR = _bodySymHipL = _bodySymHipR = -1;
            var bodyRig = bestBody.rendererData.rig;
            if (bodyRig != null && bodyRig.bones != null)
            {
                for (int bi = 0; bi < bodyRig.bones.Length; bi++)
                {
                    var bt = bodyRig.bones[bi];
                    if (bt == null) continue;
                    string bn = (bodyRig.boneNames != null && bi < bodyRig.boneNames.Length) ? bodyRig.boneNames[bi].ToString() : bt.name;
                    string bl = (bn ?? "").ToLowerInvariant();
                    if (bl.Contains("fix") || bl.Contains("twist") || bl.Contains("ik")) continue;
                    if (bl == "leftarm" || bl.EndsWith("upperarm_l") || bl.EndsWith("arm_l")) _bodySymArmL = bi;
                    else if (bl == "rightarm" || bl.EndsWith("upperarm_r") || bl.EndsWith("arm_r")) _bodySymArmR = bi;
                    else if (bl.Contains("leftupleg") || bl.Contains("thigh_l")) _bodySymHipL = bi;
                    else if (bl.Contains("rightupleg") || bl.Contains("thigh_r")) _bodySymHipR = bi;
                }
            }

            // Fast neck-zone prefilter for Head<->Body seam pairing (within 20 cm of Head bounds)
            Vector3 hMin = _skinnedBounds.min - new Vector3(0.20f, 0.20f, 0.20f);
            Vector3 hMax = _skinnedBounds.max + new Vector3(0.20f, 0.20f, 0.20f);
            var neckCandidates = new List<int>(1024);
            for (int i = 0; i < bvc; i++)
            {
                Vector3 wp = _bodyWorldPositions[i];
                if (wp.x >= hMin.x && wp.x <= hMax.x && wp.y >= hMin.y && wp.y <= hMax.y && wp.z >= hMin.z && wp.z <= hMax.z)
                    neckCandidates.Add(i);
            }

            // Pair EVERY open Head boundary vertex against Body neck-zone vertices in WORLD SPACE (within 10 mm)!
            Array.Clear(_neckLocked, 0, _vertexCount);
            const float seamDistSq = 0.010f * 0.010f;
            for (int h = 0; h < _vertexCount; h++)
            {
                if (!_headOpenBoundary[h]) continue;
                Vector3 hwp = _skinnedWorldPositions[h];
                for (int ci = 0; ci < neckCandidates.Count; ci++)
                {
                    int b = neckCandidates[ci];
                    if ((_bodyWorldPositions[b] - hwp).sqrMagnitude <= seamDistSq)
                    {
                        _seamPairs.Add((h, b));
                        _neckLocked[h] = true;
                        _bodySeamLocked[b] = true;
                    }
                }
            }

            Plugin.Log.LogInfo($"[Sculpt] Bound full sculptable Body mesh '{bMesh.Name}' ({bvc} verts, {triCount} tris, {_seamPairs.Count} welded neck seam pairs).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Sculpt] Companion body bind skipped: {ex.Message}");
            ClearCompanionBody();
        }
    }

    private bool SkinAllBodyVerticesOnce()
    {
        if (_bodyRenderer == null || _bodyMesh == null || _bodyBasePositions == null) return false;
        var rig = _bodyRenderer.rendererData.rig;
        var usedBones = _bodyRenderer.rendererData.bones;
        if (rig == null || rig.bones == null || usedBones == null || _bodyBindPoses == null || _bodySkinBones == null)
            return false;

        int boneCount = Mathf.Min(_bodyBindPoses.Length, usedBones.Length);
        for (int b = 0; b < boneCount; b++)
        {
            ushort rigIdx = usedBones[b];
            if (rigIdx < rig.bones.Length && rig.bones[rigIdx] != null)
            {
                float3x4 rigMat = Plugin.Bones != null && Plugin.Bones.HasActiveOverrides
                    ? Plugin.Bones.ComputeFinalBoneMatrix(rig, rigIdx)
                    : Affine.FromMatrix(rig.bones[rigIdx].localToWorldMatrix);
                float3x4 bp = _bodyBindPoses[b];
                _bodySkinBones[b] = MulAffine(rigMat, bp);
            }
            else
            {
                _bodySkinBones[b] = Affine.Identity;
            }
        }

        Array.Copy(_bodySculptedPositions, _bodyMorphedLocalPositions, _bodyVertCount);
        ApplyBodyBlendshapesToLocal(null);

        for (int i = 0; i < _bodyVertCount; i++)
        {
            float3x4 m = ComputeBodySkin3x4(i, boneCount);
            Vector3 lp = _bodyMorphedLocalPositions[i];
            _bodyWorldPositions[i] = Affine.MulPoint(in m, lp);
        }
        return true;
    }

    private void ApplyBodyBlendshapesToLocal(int[] subsetVerts)
    {
        if (_bodyBlendshapePosDeltas == null || !KandraMeshBlob.TryGetBlendshapeWeights(_bodyRenderer, out float* wPtr, out int wLen))
            return;
        int bsCount = Mathf.Min(_bodyBlendshapePosDeltas.Length, wLen);
        for (int s = 0; s < bsCount; s++)
        {
            float w = wPtr[s];
            if (Mathf.Abs(w) <= 0.001f) continue;
            var shapeDeltas = _bodyBlendshapePosDeltas[s];
            if (shapeDeltas == null) continue;
            if (subsetVerts != null)
            {
                for (int ri = 0; ri < subsetVerts.Length; ri++)
                {
                    int v = subsetVerts[ri];
                    _bodyMorphedLocalPositions[v] += shapeDeltas[v] * w;
                }
            }
            else
            {
                for (int v = 0; v < _bodyVertCount; v++)
                    _bodyMorphedLocalPositions[v] += shapeDeltas[v] * w;
            }
        }
    }

    private static void AddAdj(Dictionary<int, HashSet<int>> map, int u, int v)
    {
        if (!map.TryGetValue(u, out var set))
        {
            set = new HashSet<int>();
            map[u] = set;
        }
        set.Add(v);
    }

    private void BuildTopology()
    {
        var adjSets = new HashSet<int>[_vertexCount];
        for (int i = 0; i < _vertexCount; i++)
            adjSets[i] = new HashSet<int>();

        var uniqueEdgeSet = new HashSet<ulong>(_indices.Length);
        var edgeList = new List<int>(_indices.Length);

        void TryAddUniqueEdge(int u, int v)
        {
            ulong key = u < v ? ((ulong)(uint)u << 32) | (uint)v : ((ulong)(uint)v << 32) | (uint)u;
            if (uniqueEdgeSet.Add(key))
            {
                edgeList.Add(u);
                edgeList.Add(v);
            }
        }

        int triCount = _indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int a = _indices[t * 3];
            int b = _indices[t * 3 + 1];
            int c = _indices[t * 3 + 2];
            if (a >= _vertexCount || b >= _vertexCount || c >= _vertexCount) continue;

            adjSets[a].Add(b); adjSets[a].Add(c);
            adjSets[b].Add(a); adjSets[b].Add(c);
            adjSets[c].Add(a); adjSets[c].Add(b);

            TryAddUniqueEdge(a, b);
            TryAddUniqueEdge(b, c);
            TryAddUniqueEdge(c, a);
        }

        _uniqueEdges = edgeList.ToArray();

        _adjacency = new int[_vertexCount][];
        for (int i = 0; i < _vertexCount; i++)
        {
            var arr = new int[adjSets[i].Count];
            adjSets[i].CopyTo(arr);
            _adjacency[i] = arr;
        }
    }

    private void DetectNeckSeamBoundary()
    {
        var edgeCounts = new Dictionary<ulong, int>(_indices.Length);
        int triCount = _indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int a = _indices[t * 3];
            int b = _indices[t * 3 + 1];
            int c = _indices[t * 3 + 2];
            AddEdge(edgeCounts, a, b);
            AddEdge(edgeCounts, b, c);
            AddEdge(edgeCounts, c, a);
        }

        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < _vertexCount; i++)
        {
            float y = _basePositions[i].y;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        float neckThreshold = minY + (maxY - minY) * 0.25f;

        foreach (var kv in edgeCounts)
        {
            if (kv.Value != 1) continue;
            int u = (int)(kv.Key >> 32);
            int v = (int)(kv.Key & 0xFFFFFFFF);
            if (u < _vertexCount)
            {
                _headOpenBoundary[u] = true;
                if (_basePositions[u].y <= neckThreshold) _neckLocked[u] = true;
            }
            if (v < _vertexCount)
            {
                _headOpenBoundary[v] = true;
                if (_basePositions[v].y <= neckThreshold) _neckLocked[v] = true;
            }
        }
    }

    private static void AddEdge(Dictionary<ulong, int> map, int a, int b)
    {
        ulong key = a < b ? ((ulong)(uint)a << 32) | (uint)b : ((ulong)(uint)b << 32) | (uint)a;
        map[key] = map.TryGetValue(key, out int c) ? c + 1 : 1;
    }

    private static SpatialChunk[] BuildSpatialChunks(Vector3[] basePos, ushort[] indices, int vertCount, int gx, int gy, int gz)
    {
        if (basePos == null || indices == null || indices.Length < 3 || vertCount <= 0)
            return Array.Empty<SpatialChunk>();

        Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int i = 0; i < vertCount; i++)
        {
            Vector3 p = basePos[i];
            if (p.x < bMin.x) bMin.x = p.x; if (p.x > bMax.x) bMax.x = p.x;
            if (p.y < bMin.y) bMin.y = p.y; if (p.y > bMax.y) bMax.y = p.y;
            if (p.z < bMin.z) bMin.z = p.z; if (p.z > bMax.z) bMax.z = p.z;
        }
        Vector3 size = bMax - bMin;
        float invX = size.x > 1e-5f ? gx / size.x : 0f;
        float invY = size.y > 1e-5f ? gy / size.y : 0f;
        float invZ = size.z > 1e-5f ? gz / size.z : 0f;

        int cellCount = gx * gy * gz;
        var triBuckets = new List<int>[cellCount];
        var vertBuckets = new HashSet<int>[cellCount];

        int triCount = indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            int off = t * 3;
            int a = indices[off], b = indices[off + 1], c = indices[off + 2];
            if (a >= vertCount || b >= vertCount || c >= vertCount) continue;
            Vector3 cen = (basePos[a] + basePos[b] + basePos[c]) * (1f / 3f);
            int ix = Mathf.Clamp((int)((cen.x - bMin.x) * invX), 0, gx - 1);
            int iy = Mathf.Clamp((int)((cen.y - bMin.y) * invY), 0, gy - 1);
            int iz = Mathf.Clamp((int)((cen.z - bMin.z) * invZ), 0, gz - 1);
            int cid = (iy * gz + iz) * gx + ix;

            var tb = triBuckets[cid];
            if (tb == null)
            {
                tb = new List<int>(64);
                triBuckets[cid] = tb;
                vertBuckets[cid] = new HashSet<int>();
            }
            tb.Add(off);
            var vb = vertBuckets[cid];
            vb.Add(a); vb.Add(b); vb.Add(c);
        }

        var result = new List<SpatialChunk>(cellCount);
        for (int c = 0; c < cellCount; c++)
        {
            if (triBuckets[c] == null || triBuckets[c].Count == 0) continue;
            var vb = vertBuckets[c];
            var verts = new int[vb.Count];
            vb.CopyTo(verts);
            result.Add(new SpatialChunk
            {
                TriOffsets = triBuckets[c].ToArray(),
                VertIndices = verts
            });
        }
        return result.ToArray();
    }

    private static void UpdateChunkBounds(SpatialChunk[] chunks, Vector3[] worldPositions)
    {
        if (chunks == null || worldPositions == null) return;
        for (int c = 0; c < chunks.Length; c++)
        {
            var ch = chunks[c];
            var verts = ch.VertIndices;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int k = 0; k < verts.Length; k++)
            {
                Vector3 p = worldPositions[verts[k]];
                if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y;
                if (p.z < minZ) minZ = p.z; if (p.z > maxZ) maxZ = p.z;
            }
            ch.Min = new Vector3(minX, minY, minZ);
            ch.Max = new Vector3(maxX, maxY, maxZ);
        }
    }

    private static bool RayIntersectsAabb(Vector3 ro, Vector3 invRd, Vector3 bMin, Vector3 bMax, float maxT)
    {
        float t1 = (bMin.x - ro.x) * invRd.x;
        float t2 = (bMax.x - ro.x) * invRd.x;
        float tmin = t1 < t2 ? t1 : t2;
        float tmax = t1 > t2 ? t1 : t2;

        float ty1 = (bMin.y - ro.y) * invRd.y;
        float ty2 = (bMax.y - ro.y) * invRd.y;
        float tymin = ty1 < ty2 ? ty1 : ty2;
        float tymax = ty1 > ty2 ? ty1 : ty2;
        if (tymin > tmin) tmin = tymin;
        if (tymax < tmax) tmax = tymax;

        float tz1 = (bMin.z - ro.z) * invRd.z;
        float tz2 = (bMax.z - ro.z) * invRd.z;
        float tzmin = tz1 < tz2 ? tz1 : tz2;
        float tzmax = tz1 > tz2 ? tz1 : tz2;
        if (tzmin > tmin) tmin = tzmin;
        if (tzmax < tmax) tmax = tzmax;

        return tmax >= 0f && tmin <= tmax && tmin <= maxT;
    }

    private static float PointToAabbDistSq(Vector3 pt, Vector3 bMin, Vector3 bMax)
    {
        float dx = pt.x < bMin.x ? bMin.x - pt.x : (pt.x > bMax.x ? pt.x - bMax.x : 0f);
        float dy = pt.y < bMin.y ? bMin.y - pt.y : (pt.y > bMax.y ? pt.y - bMax.y : 0f);
        float dz = pt.z < bMin.z ? bMin.z - pt.z : (pt.z > bMax.z ? pt.z - bMax.z : 0f);
        return dx * dx + dy * dy + dz * dz;
    }

    private static int ComputeBlendshapeWeightsHash(KandraRenderer renderer, int maxCount)
    {
        if (!KandraMeshBlob.TryGetBlendshapeWeights(renderer, out float* wPtr, out int wLen)) return 0;
        int n = Mathf.Min(maxCount, wLen);
        unchecked
        {
            int h = 17;
            for (int i = 0; i < n; i++)
                h = h * 31 + Mathf.RoundToInt(wPtr[i] * 1000f);
            return h;
        }
    }

    private static bool BonesChanged(float3x4[] cur, ref float3x4[] prev, int count)
    {
        if (prev == null || prev.Length < count)
        {
            prev = new float3x4[count];
            Array.Copy(cur, prev, count);
            return true;
        }
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            if (Affine.DiffSq(in cur[i], in prev[i]) > 1e-9f)
            {
                changed = true;
                break;
            }
        }
        if (changed)
            Array.Copy(cur, prev, count);
        return changed;
    }

    /// <summary>
    /// +1 if Cross(b - a, c - a) of a skinned world triangle points out of the surface (Unity's standard clockwise
    /// front faces), -1 if the mesh/skin is mirrored. Sampled against the authored normals so overlay back-face
    /// culling stays correct even for flipped rigs.
    /// </summary>
    public int ComputeWorldWindingSign(bool body)
    {
        ushort[] idx = body ? _bodyIndices : _indices;
        Vector3[] wp = body ? _bodyWorldPositions : _skinnedWorldPositions;
        int vc = body ? _bodyVertCount : _vertexCount;
        float3x4[] bones = body ? _bodySkinBones : _skinBones;
        if (idx == null || wp == null || bones == null || bones.Length == 0 || (body ? _bodyCurrentNormals : _currentNormals) == null)
            return 1;

        int triCount = idx.Length / 3;
        int step = Mathf.Max(1, triCount / 96);
        float sum = 0f;
        for (int t = 0; t < triCount; t += step)
        {
            int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
            if (a >= vc || b >= vc || c >= vc) continue;
            Vector3 fn = Vector3.Cross(wp[b] - wp[a], wp[c] - wp[a]);
            Vector3 vn = body ? ComputeBodyWorldNormal(a, bones.Length) : ComputeHeadWorldNormal(a, bones.Length);
            sum += Mathf.Sign(Vector3.Dot(fn, vn));
        }
        return sum < 0f ? -1 : 1;
    }

    private Vector3 ComputeHeadWorldNormal(int vertIdx, int boneCount)
    {
        float3x4 m = ComputeHeadSkin3x4(vertIdx, boneCount);
        Vector3 ln = _currentNormals[vertIdx];
        return Affine.MulVector(in m, ln).normalized;
    }

    private Vector3 ComputeBodyWorldNormal(int vertIdx, int boneCount)
    {
        float3x4 m = ComputeBodySkin3x4(vertIdx, boneCount);
        Vector3 ln = _bodyCurrentNormals[vertIdx];
        return Affine.MulVector(in m, ln).normalized;
    }

    /// <summary>
    /// Computes exact world-space positions matching Kandra's GPU skinning shader, with cached local blendshapes,
    /// 1-bone fast path, bone-motion early-out, and spatial chunk AABBs for ultra-fast Sculpt Mode FPS.
    /// </summary>
    public void UpdateSkinnedWorldMesh()
    {
        _reskinnedThisFrame = false;
        if (CanSculptHead || !_headWorldValid)
            UpdateSkinnedHeadOnly();
        if (CanSculptBody || !_bodyWorldValid)
            UpdateSkinnedBodyRegion();
    }

    private void UpdateSkinnedHeadOnly()
    {
        if (_activeRenderer == null || _activeMesh == null || _basePositions == null || _bindPoses == null) return;
        var rig = _activeRenderer.rendererData.rig;
        var usedBones = _activeRenderer.rendererData.bones;
        if (rig == null || rig.bones == null || usedBones == null) return;

        int boneCount = Mathf.Min(_bindPoses.Length, usedBones.Length);
        bool hasBoneOverrides = Plugin.Bones != null && Plugin.Bones.HasActiveOverrides;
        for (int b = 0; b < boneCount; b++)
        {
            ushort rigIdx = usedBones[b];
            if (rigIdx < rig.bones.Length && rig.bones[rigIdx] != null)
            {
                float3x4 rigMat = hasBoneOverrides
                    ? Plugin.Bones.ComputeFinalBoneMatrix(rig, rigIdx)
                    : Affine.FromMatrix(rig.bones[rigIdx].localToWorldMatrix);
                float3x4 bp = _bindPoses[b];
                _skinBones[b] = MulAffine(rigMat, bp);
            }
            else
            {
                _skinBones[b] = Affine.Identity;
            }
        }

        int bsHash = _blendshapePosDeltas != null ? ComputeBlendshapeWeightsHash(_activeRenderer, _blendshapePosDeltas.Length) : 0;
        bool localChanged = _headLocalDirty || bsHash != _headBsWeightHash;
        if (localChanged)
        {
            Array.Copy(_sculptedPositions, _morphedLocalPositions, _vertexCount);
            if (_blendshapePosDeltas != null && KandraMeshBlob.TryGetBlendshapeWeights(_activeRenderer, out float* wPtr, out int wLen))
            {
                int bsCount = Mathf.Min(_blendshapePosDeltas.Length, wLen);
                for (int s = 0; s < bsCount; s++)
                {
                    float w = wPtr[s];
                    if (Mathf.Abs(w) <= 0.001f) continue;
                    var shapeDeltas = _blendshapePosDeltas[s];
                    if (shapeDeltas == null) continue;
                    for (int v = 0; v < _vertexCount; v++)
                        _morphedLocalPositions[v] += shapeDeltas[v] * w;
                }
            }
            _headBsWeightHash = bsHash;
            _headLocalDirty = false;
        }

        bool bonesMoved = BonesChanged(_skinBones, ref _prevHeadSkinBones, boneCount);
        if (!localChanged && !bonesMoved && _headWorldValid)
            return;

        _reskinnedThisFrame = true;
        GeometryVersion++;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        for (int i = 0; i < _vertexCount; i++)
        {
            PackedBonesWeights bw = _boneWeights[i];
            int i0 = bw.I0(); if (i0 >= boneCount) i0 = 0;
            Vector3 lp = _morphedLocalPositions[i];
            Vector3 wp;

            // Fast 1-bone path (~90%+ of head vertices are 100% bound to the Head bone!)
            if (bw.W1() <= 0.0001f)
            {
                wp = Affine.MulPoint(in _skinBones[i0], lp);
            }
            else
            {
                float3x4 m = Affine.Skin(_skinBones, in bw, boneCount);
                wp = Affine.MulPoint(in m, lp);
            }

            _skinnedWorldPositions[i] = new Vector3(wp.x, wp.y, wp.z);
            if (wp.x < minX) minX = wp.x; if (wp.x > maxX) maxX = wp.x;
            if (wp.y < minY) minY = wp.y; if (wp.y > maxY) maxY = wp.y;
            if (wp.z < minZ) minZ = wp.z; if (wp.z > maxZ) maxZ = wp.z;
        }

        _skinnedBounds = new Bounds(
            new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f),
            new Vector3(maxX - minX + 0.04f, maxY - minY + 0.04f, maxZ - minZ + 0.04f));
        UpdateChunkBounds(_headChunks, _skinnedWorldPositions);
        _headWorldValid = true;
    }

    private float3x4 ComputeHeadSkin3x4(int vertIdx, int boneCount)
    {
        PackedBonesWeights bw = _boneWeights[vertIdx];
        return Affine.Skin(_skinBones, in bw, boneCount);
    }

    private float3x4 ComputeBodySkin3x4(int vertIdx, int boneCount)
    {
        PackedBonesWeights bw = _bodyBoneWeights[vertIdx];
        return Affine.Skin(_bodySkinBones, in bw, boneCount);
    }

    private static Vector3 WorldVectorToLocal(in float3x4 skinMat, Vector3 worldVec)
    {
        return Affine.InverseMulVector(in skinMat, worldVec);
    }

    private static Vector3 LocalVectorToWorld(in float3x4 skinMat, Vector3 localVec)
    {
        return Affine.MulVector(in skinMat, localVec);
    }

    private void ComputeWorldSymmetryPlane(out Vector3 origin, out Vector3 rightAxis)
    {
        // When sculpting the Body, use the live torso/pelvis sagittal plane so chest/abs/arms/legs stay 100% symmetric!
        if (_lastHitIsBody && _bodyRenderer != null && _bodyRenderer.rendererData.rig != null)
        {
            var bones = _bodyRenderer.rendererData.rig.bones;
            if (bones != null)
            {
                Vector3 sumMid = Vector3.zero;
                Vector3 sumRight = Vector3.zero;
                int cnt = 0;
                if (_bodySymArmL >= 0 && _bodySymArmR >= 0 && _bodySymArmL < bones.Length && _bodySymArmR < bones.Length &&
                    bones[_bodySymArmL] != null && bones[_bodySymArmR] != null)
                {
                    Vector3 pL = bones[_bodySymArmL].position;
                    Vector3 pR = bones[_bodySymArmR].position;
                    sumMid += (pL + pR) * 0.5f;
                    sumRight += (pR - pL).normalized;
                    cnt++;
                }
                if (_bodySymHipL >= 0 && _bodySymHipR >= 0 && _bodySymHipL < bones.Length && _bodySymHipR < bones.Length &&
                    bones[_bodySymHipL] != null && bones[_bodySymHipR] != null)
                {
                    Vector3 pL = bones[_bodySymHipL].position;
                    Vector3 pR = bones[_bodySymHipR].position;
                    sumMid += (pL + pR) * 0.5f;
                    sumRight += (pR - pL).normalized;
                    cnt++;
                }
                if (cnt > 0 && sumRight.sqrMagnitude > 1e-4f)
                {
                    origin = sumMid / cnt;
                    rightAxis = sumRight.normalized;
                    return;
                }
            }
            var rtf = _bodyRenderer.rendererData.rig.transform;
            origin = rtf.position;
            rightAxis = rtf.right.normalized;
            return;
        }

        // Transform the Head mesh's exact local symmetry plane (X = _meshCenterX, normal = +X) into WORLD SPACE
        // using the Head bone's live skin matrix so symmetry stays 100% dead-center on the nose bridge during idle animation!
        if (_skinBones != null && _skinBones.Length > 0 && _boneWeights != null && _headSymVertIdx < _vertexCount)
        {
            float3x4 headM = ComputeHeadSkin3x4(_headSymVertIdx, _skinBones.Length);
            origin = Affine.MulPoint(in headM, _meshCenter);
            Vector3 right3 = Affine.MulVector(in headM, Vector3.right);
            float rl = right3.magnitude;
            rightAxis = rl > 1e-12f ? right3 / rl : Vector3.right;
            return;
        }
        origin = _skinnedBounds.center;
        rightAxis = Vector3.right;
    }

    private Vector3 MirrorWorldPoint(Vector3 worldPt)
    {
        ComputeWorldSymmetryPlane(out Vector3 origin, out Vector3 right);
        float signedDist = Vector3.Dot(worldPt - origin, right);
        return worldPt - right * (2f * signedDist);
    }

    private Vector3 MirrorWorldDir(Vector3 worldDir)
    {
        ComputeWorldSymmetryPlane(out _, out Vector3 right);
        float proj = Vector3.Dot(worldDir, right);
        return worldDir - right * (2f * proj);
    }

    private void UpdateSkinnedBodyRegion()
    {
        if (_bodyRenderer == null || _bodyMesh == null || _bodyRegionVerts == null || _bodyRegionVerts.Length == 0)
            return;

        var rig = _bodyRenderer.rendererData.rig;
        var usedBones = _bodyRenderer.rendererData.bones;
        if (rig == null || rig.bones == null || usedBones == null || _bodyBindPoses == null || _bodySkinBones == null)
            return;

        int boneCount = Mathf.Min(_bodyBindPoses.Length, usedBones.Length);
        bool hasBoneOverrides = Plugin.Bones != null && Plugin.Bones.HasActiveOverrides;
        for (int b = 0; b < boneCount; b++)
        {
            ushort rigIdx = usedBones[b];
            if (rigIdx < rig.bones.Length && rig.bones[rigIdx] != null)
            {
                float3x4 rigMat = hasBoneOverrides
                    ? Plugin.Bones.ComputeFinalBoneMatrix(rig, rigIdx)
                    : Affine.FromMatrix(rig.bones[rigIdx].localToWorldMatrix);
                float3x4 bp = _bodyBindPoses[b];
                _bodySkinBones[b] = MulAffine(rigMat, bp);
            }
            else
            {
                _bodySkinBones[b] = Affine.Identity;
            }
        }

        int bsHash = _bodyBlendshapePosDeltas != null ? ComputeBlendshapeWeightsHash(_bodyRenderer, _bodyBlendshapePosDeltas.Length) : 0;
        bool localChanged = _bodyLocalDirty || bsHash != _bodyBsWeightHash;
        if (localChanged)
        {
            Array.Copy(_bodySculptedPositions, _bodyMorphedLocalPositions, _bodyVertCount);
            ApplyBodyBlendshapesToLocal(null);
            _bodyBsWeightHash = bsHash;
            _bodyLocalDirty = false;
        }

        bool bonesMoved = BonesChanged(_bodySkinBones, ref _prevBodySkinBones, boneCount);
        if (!localChanged && !bonesMoved && _bodyWorldValid)
            return;

        _reskinnedThisFrame = true;
        GeometryVersion++;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        for (int ri = 0; ri < _bodyRegionVerts.Length; ri++)
        {
            int i = _bodyRegionVerts[ri];
            PackedBonesWeights bw = _bodyBoneWeights[i];
            int i0 = bw.I0(); if (i0 >= boneCount) i0 = 0;
            Vector3 lp = _bodyMorphedLocalPositions[i];
            Vector3 wp;

            if (bw.W1() <= 0.0001f)
            {
                wp = Affine.MulPoint(in _bodySkinBones[i0], lp);
            }
            else
            {
                float3x4 m = Affine.Skin(_bodySkinBones, in bw, boneCount);
                wp = Affine.MulPoint(in m, lp);
            }

            _bodyWorldPositions[i] = new Vector3(wp.x, wp.y, wp.z);
            if (wp.x < minX) minX = wp.x; if (wp.x > maxX) maxX = wp.x;
            if (wp.y < minY) minY = wp.y; if (wp.y > maxY) maxY = wp.y;
            if (wp.z < minZ) minZ = wp.z; if (wp.z > maxZ) maxZ = wp.z;
        }

        _bodyRegionBounds = new Bounds(
            new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f),
            new Vector3(maxX - minX + 0.04f, maxY - minY + 0.04f, maxZ - minZ + 0.04f));
        UpdateChunkBounds(_bodyChunks, _bodyWorldPositions);
        _bodyWorldValid = true;
    }

    private Matrix4x4 ComputeBodyVertexSkinMatrix4x4(int vertIdx)
    {
        if (_bodySkinBones == null || _bodyBoneWeights == null || vertIdx < 0 || vertIdx >= _bodyVertCount)
            return Matrix4x4.identity;

        int boneCount = _bodySkinBones.Length;
        PackedBonesWeights bw = _bodyBoneWeights[vertIdx];
        return Affine.ToMatrix(Affine.Skin(_bodySkinBones, in bw, boneCount));
    }

    private Matrix4x4 ComputeVertexSkinMatrix4x4(int vertIdx)
    {
        if (_skinBones == null || _boneWeights == null || vertIdx < 0 || vertIdx >= _vertexCount)
            return Matrix4x4.identity;

        int boneCount = _skinBones.Length;
        PackedBonesWeights bw = _boneWeights[vertIdx];
        return Affine.ToMatrix(Affine.Skin(_skinBones, in bw, boneCount));
    }

    public float ComputeScreenBrushRadiusPx()
    {
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null) return 36f;

        Vector3 refPt = _hasHit ? _hitWorldPos : (_skinnedBounds.size.sqrMagnitude > 1e-5f ? _skinnedBounds.center : cam.transform.position + cam.transform.forward * 0.8f);
        float dist = Mathf.Max(0.12f, Vector3.Distance(cam.transform.position, refPt));
        float halfFovRad = cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
        float pixelsPerMeter = (Screen.height * 0.5f) / Mathf.Max(0.001f, dist * Mathf.Tan(halfFovRad));
        return Mathf.Clamp(BrushRadius * pixelsPerMeter, 8f, 340f);
    }

    /// <summary>
    /// World-space center + surface normal for drawing the brush ring flat on the surface (ZBrush-style).
    /// The normal is averaged over the brush footprint (sparse, cached) so the ring glides smoothly instead of
    /// jittering on individual triangles. mirror = the symmetry ring.
    /// </summary>
    public bool TryGetBrushSurfaceFrame(bool mirror, out Vector3 center, out Vector3 normal)
    {
        center = default;
        normal = default;
        if (!_hasHit) return false;
        if (mirror && !SymmetryX) return false;

        if (_brushNormalVersion != GeometryVersion ||
            Mathf.Abs(_brushNormalRadius - BrushRadius) > 1e-5f ||
            (_brushNormalCenter - _hitWorldPos).sqrMagnitude > 1e-10f ||
            _brushNormalIsBody != _lastHitIsBody)
        {
            _brushNormalVersion = GeometryVersion;
            _brushNormalRadius = BrushRadius;
            _brushNormalCenter = _hitWorldPos;
            _brushNormalIsBody = _lastHitIsBody;
            _brushAvgNormal = ComputeAveragedSurfaceNormal(_hitWorldPos, BrushRadius, _lastHitIsBody, _hitWorldNormal);
        }

        if (mirror)
        {
            center = _mirrorWorldPos;
            normal = MirrorWorldDir(_brushAvgNormal);
        }
        else
        {
            center = _hitWorldPos;
            normal = _brushAvgNormal;
        }
        return normal.sqrMagnitude > 1e-8f;
    }

    private Vector3 ComputeAveragedSurfaceNormal(Vector3 center, float radius, bool body, Vector3 fallback)
    {
        var chunks = body ? _bodyChunks : _headChunks;
        Vector3[] wp = body ? _bodyWorldPositions : _skinnedWorldPositions;
        int bc = body ? (_bodySkinBones?.Length ?? 0) : (_skinBones?.Length ?? 0);
        if (chunks == null || chunks.Length == 0 || wp == null || bc == 0) return fallback;

        float r2 = radius * radius;

        // Every vertex in the footprint, weighted (1 - d^2/r^2)^2: the weight reaches zero smoothly at the rim, so the
        // average is continuous while the idle animation moves vertices in and out of the brush. (A strided subset
        // picked by running count re-shuffled whenever one vertex crossed the rim -> the ring tilt jumped every frame.)
        Vector3 sum = Vector3.zero;
        for (int c = 0; c < chunks.Length; c++)
        {
            var ch = chunks[c];
            if (PointToAabbDistSq(center, ch.Min, ch.Max) > r2) continue;
            var verts = ch.VertIndices;
            for (int k = 0; k < verts.Length; k++)
            {
                int i = verts[k];
                float d2 = (wp[i] - center).sqrMagnitude;
                if (d2 >= r2) continue;
                float w = 1f - d2 / r2;
                w *= w;
                sum += (body ? ComputeBodyWorldNormal(i, bc) : ComputeHeadWorldNormal(i, bc)) * w;
            }
        }
        if (sum.sqrMagnitude < 1e-10f) return fallback;
        Vector3 n = sum.normalized;
        // Keep the same side as the exact hit normal (degenerate footprints, thin features).
        return Vector3.Dot(n, fallback) < 0f && fallback.sqrMagnitude > 1e-8f ? fallback : n;
    }

    public bool TryGetMirrorScreenPoint(out Vector2 screenPt)
    {
        screenPt = Vector2.zero;
        if (!HasMirrorHit) return false;
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null) return false;
        Vector3 sp = cam.WorldToScreenPoint(_mirrorWorldPos);
        if (sp.z <= 0.01f) return false;
        screenPt = new Vector2(sp.x, sp.y);
        return true;
    }

    /// <summary>
    /// Fast early-exit visibility test from <paramref name="camPos"/> to <paramref name="worldPt"/> against the
    /// skinned head/body spatial chunks. Returns true on the first triangle strictly closer than <paramref name="worldPt"/>.
    /// </summary>
    public bool IsWorldPointOccluded(Vector3 camPos, Vector3 worldPt, float bias = 0.010f)
    {
        Vector3 toPt = worldPt - camPos;
        float dist = toPt.magnitude;
        float maxT = dist - bias;
        if (maxT <= 0.01f) return false;

        Vector3 rd = toPt / dist;
        Ray ray = new Ray(camPos, rd);
        bool checkHead = CanSculptHead && _headChunks != null && _headChunks.Length > 0 && _skinnedBounds.IntersectRay(ray);
        bool checkBody = CanSculptBody && _bodyChunks != null && _bodyChunks.Length > 0 && _bodyRegionBounds.IntersectRay(ray);
        if (!checkHead && !checkBody) return false;

        Vector3 invRd = new Vector3(
            Mathf.Abs(rd.x) > 1e-8f ? 1f / rd.x : 1e8f,
            Mathf.Abs(rd.y) > 1e-8f ? 1f / rd.y : 1e8f,
            Mathf.Abs(rd.z) > 1e-8f ? 1f / rd.z : 1e8f);

        if (checkHead)
        {
            for (int c = 0; c < _headChunks.Length; c++)
            {
                var ch = _headChunks[c];
                if (!RayIntersectsAabb(camPos, invRd, ch.Min, ch.Max, maxT)) continue;
                var offs = ch.TriOffsets;
                for (int k = 0; k < offs.Length; k++)
                {
                    int off = offs[k];
                    if (RayTriangleIntersect(camPos, rd, _skinnedWorldPositions[_indices[off]], _skinnedWorldPositions[_indices[off + 1]], _skinnedWorldPositions[_indices[off + 2]], out float t, out _, out _) && t < maxT)
                        return true;
                }
            }
        }

        if (checkBody)
        {
            for (int c = 0; c < _bodyChunks.Length; c++)
            {
                var ch = _bodyChunks[c];
                if (!RayIntersectsAabb(camPos, invRd, ch.Min, ch.Max, maxT)) continue;
                var offs = ch.TriOffsets;
                for (int k = 0; k < offs.Length; k++)
                {
                    int off = offs[k];
                    if (RayTriangleIntersect(camPos, rd, _bodyWorldPositions[_bodyIndices[off]], _bodyWorldPositions[_bodyIndices[off + 1]], _bodyWorldPositions[_bodyIndices[off + 2]], out float t, out _, out _) && t < maxT)
                        return true;
                }
            }
        }

        return false;
    }

    public void Update()
    {
        if (!SculptModeActive || !Plugin.NativeUI.IsOpen)
        {
            if (_isStroking) EndStroke();
            _hasHit = false;
            return;
        }
        if (_activeRenderer == null || _activeMesh == null || _sculptedPositions == null) return;

        // Keep skinned world-space vertices synced every frame (handles character rotation, idle breathing, & blendshapes!)
        UpdateSkinnedWorldMesh();

        // Pause brush stroking while user is rotating/panning/zooming/resizing or choosing a brush with B
        if (Plugin.NativeUI.IsBrushPickerOpen || Plugin.NativeUI.IsCameraNavigating || Plugin.NativeUI.IsResizingBrush)
        {
            if (_isStroking && !Input.GetMouseButton(0)) EndStroke();
            _lastRaycastMouse = new Vector3(float.NaN, float.NaN, 0f);
            return;
        }

        if (Plugin.NativeUI.IsPointerOverUI())
        {
            _hasHit = false;
            if (_isStroking && Input.GetMouseButtonUp(0)) EndStroke();
            return;
        }

        // Ctrl+Z (Undo) / Ctrl+Shift+Z (Redo)
        if (IsMaskModifierHeld && Input.GetKeyDown(KeyCode.Z))
        {
            if (IsSmoothModifierHeld)
            {
                Redo();
                Plugin.NativeUI.ShowToast("Redo", 1.0f);
            }
            else
            {
                Undo();
                Plugin.NativeUI.ShowToast("Undo", 1.0f);
            }
            return;
        }

        // ZBrush X hotkey: toggle X-Axis Symmetry live!
        if (Input.GetKeyDown(KeyCode.X))
        {
            SymmetryX = !SymmetryX;
            if (SymmetryX && _hasHit)
                UpdateMirrorWorldPoint();
            Plugin.NativeUI.ShowToast(SymmetryX ? "Symmetry: ON" : "Symmetry: OFF", 1.1f);
        }

        // Number keys 1..8 switch brushes instantly in Active Sculpt Mode
        HandleBrushQuickKeys();

        // Bracket keys [ ] also adjust brush radius cleanly
        if (Input.GetKeyDown(KeyCode.LeftBracket))
            BrushRadius = Mathf.Max(0.004f, BrushRadius * 0.85f);
        if (Input.GetKeyDown(KeyCode.RightBracket))
            BrushRadius = Mathf.Min(0.22f, BrushRadius * 1.15f);

        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null) return;

        Ray ray = cam.ScreenPointToRay(Input.mousePosition);

        if (!_isStroking)
        {
            Vector3 curMouse = Input.mousePosition;
            Vector3 curCamPos = cam.transform.position;
            Quaternion curCamRot = cam.transform.rotation;
            bool needRaycast = _reskinnedThisFrame ||
                               (curMouse - _lastRaycastMouse).sqrMagnitude > 0.25f ||
                               (curCamPos - _lastRaycastCamPos).sqrMagnitude > 1e-8f ||
                               Quaternion.Angle(curCamRot, _lastRaycastCamRot) > 0.01f;
            if (needRaycast)
            {
                _lastRaycastMouse = curMouse;
                _lastRaycastCamPos = curCamPos;
                _lastRaycastCamRot = curCamRot;
                _hasHit = RaycastWorldMesh(ray, out _hitWorldPos, out _hitWorldNormal, out _hitLocalPos, out _hitLocalNormal, out int hitVert, out bool hitIsBody);
                if (_hasHit)
                {
                    _lastHitIsBody = hitIsBody;
                    Matrix4x4 skinMat = hitIsBody ? ComputeBodyVertexSkinMatrix4x4(hitVert) : ComputeVertexSkinMatrix4x4(hitVert);
                    _hitInvSkinMatrix = skinMat.inverse;
                    if (SymmetryX)
                        UpdateMirrorWorldPoint();
                }
            }
        }

        if (Input.GetMouseButtonDown(0))
        {
            if (_hasHit)
            {
                BeginStroke(cam);
            }
            else if (IsMaskModifierHeld)
            {
                // Classic ZBrush background Ctrl+Click gestures: Ctrl+Click empty = Invert Mask, Ctrl+Alt+Click empty = Clear Mask!
                if (IsInvertModifierHeld)
                {
                    ClearMask();
                    Plugin.NativeUI.ShowToast("Cleared Mask", 1.1f);
                }
                else
                {
                    InvertMask();
                    Plugin.NativeUI.ShowToast("Inverted Mask", 1.1f);
                }
            }
        }
        else if (Input.GetMouseButton(0) && _isStroking)
        {
            ContinueStroke(cam, ray);
        }
        else if (Input.GetMouseButtonUp(0) && _isStroking)
        {
            EndStroke();
        }
    }

    private void HandleBrushQuickKeys()
    {
        if (Input.GetKeyDown(KeyCode.Alpha1)) SwitchBrush(SculptBrushType.Inflate);
        else if (Input.GetKeyDown(KeyCode.Alpha2)) SwitchBrush(SculptBrushType.Deflate);
        else if (Input.GetKeyDown(KeyCode.Alpha3)) SwitchBrush(SculptBrushType.Smooth);
        else if (Input.GetKeyDown(KeyCode.Alpha4)) SwitchBrush(SculptBrushType.Move);
        else if (Input.GetKeyDown(KeyCode.Alpha5)) SwitchBrush(SculptBrushType.Pinch);
        else if (Input.GetKeyDown(KeyCode.Alpha6)) SwitchBrush(SculptBrushType.Flatten);
        else if (Input.GetKeyDown(KeyCode.Alpha7)) SwitchBrush(SculptBrushType.MaskAdd);
        else if (Input.GetKeyDown(KeyCode.Alpha8)) SwitchBrush(SculptBrushType.MaskSubtract);
    }

    private void SwitchBrush(SculptBrushType brush)
    {
        ActiveBrush = brush;
        Plugin.NativeUI.ShowToast($"Brush: {brush}", 1.1f);
    }

    private void UpdateMirrorWorldPoint()
    {
        Vector3 mirrorTarget = MirrorWorldPoint(_hitWorldPos);
        int bestV = 0;
        bool bestIsBody = _lastHitIsBody;
        float bestD2 = float.MaxValue;

        if (!_lastHitIsBody && CanSculptHead && _headChunks.Length > 0)
        {
            for (int c = 0; c < _headChunks.Length; c++)
            {
                var ch = _headChunks[c];
                if (PointToAabbDistSq(mirrorTarget, ch.Min, ch.Max) >= bestD2) continue;
                var verts = ch.VertIndices;
                for (int k = 0; k < verts.Length; k++)
                {
                    int i = verts[k];
                    float d2 = (_skinnedWorldPositions[i] - mirrorTarget).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; bestV = i; bestIsBody = false; }
                }
            }
        }
        else if (_lastHitIsBody && CanSculptBody && _bodyChunks.Length > 0)
        {
            for (int c = 0; c < _bodyChunks.Length; c++)
            {
                var ch = _bodyChunks[c];
                if (PointToAabbDistSq(mirrorTarget, ch.Min, ch.Max) >= bestD2) continue;
                var verts = ch.VertIndices;
                for (int k = 0; k < verts.Length; k++)
                {
                    int b = verts[k];
                    float d2 = (_bodyWorldPositions[b] - mirrorTarget).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; bestV = b; bestIsBody = true; }
                }
            }
        }
        else
        {
            if (CanSculptHead)
            {
                for (int i = 0; i < _vertexCount; i++)
                {
                    float d2 = (_skinnedWorldPositions[i] - mirrorTarget).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; bestV = i; bestIsBody = false; }
                }
            }
            if (CanSculptBody && _bodyRegionVerts != null)
            {
                for (int ri = 0; ri < _bodyRegionVerts.Length; ri++)
                {
                    int b = _bodyRegionVerts[ri];
                    float d2 = (_bodyWorldPositions[b] - mirrorTarget).sqrMagnitude;
                    if (d2 < bestD2) { bestD2 = d2; bestV = b; bestIsBody = true; }
                }
            }
        }

        // Exact mirrored point pressed onto the surface (tangent plane of the nearest vertex). Snapping to the vertex itself
        // made the symmetry ring hop from vertex to vertex while the main ring glides with the mouse.
        _mirrorWorldPos = mirrorTarget;
        if (bestD2 < float.MaxValue)
        {
            Vector3 vp = bestIsBody ? _bodyWorldPositions[bestV] : _skinnedWorldPositions[bestV];
            Vector3 vn = Vector3.zero;
            if (bestIsBody && _bodySkinBones != null && _bodySkinBones.Length > 0) vn = ComputeBodyWorldNormal(bestV, _bodySkinBones.Length);
            else if (!bestIsBody && _skinBones != null && _skinBones.Length > 0) vn = ComputeHeadWorldNormal(bestV, _skinBones.Length);
            _mirrorWorldPos = vn.sqrMagnitude > 0.5f ? mirrorTarget - vn * Vector3.Dot(mirrorTarget - vp, vn) : vp;
        }
    }

    public string GetEffectiveBrushLabel()
    {
        if (IsMaskModifierHeld)
            return IsInvertModifierHeld ? "UNMASK (CTRL+ALT)" : "MASK (CTRL)";
        if (IsSmoothModifierHeld)
            return "SMOOTH (SHIFT)";
        if (IsInvertModifierHeld)
        {
            return ActiveBrush switch
            {
                SculptBrushType.Inflate => "DEFLATE (ALT)",
                SculptBrushType.Deflate => "INFLATE (ALT)",
                SculptBrushType.Pinch => "SPREAD (ALT)",
                SculptBrushType.Flatten => "CREASE (ALT)",
                SculptBrushType.Move => "MOVE NORMAL (ALT)",
                SculptBrushType.MaskAdd => "UNMASK (ALT)",
                SculptBrushType.MaskSubtract => "MASK (ALT)",
                _ => ActiveBrush.ToString().ToUpperInvariant() + " (ALT)"
            };
        }
        return ActiveBrush.ToString().ToUpperInvariant();
    }

    private (SculptBrushType brush, bool inverted) ResolveEffectiveBrush()
    {
        bool ctrl = IsMaskModifierHeld;
        bool alt = IsInvertModifierHeld;
        bool shift = IsSmoothModifierHeld;

        // ZBrush priority: Ctrl = Mask (+ Alt = Unmask), Shift = Quick Smooth, Alt = Invert active brush!
        if (ctrl)
            return (alt ? SculptBrushType.MaskSubtract : SculptBrushType.MaskAdd, false);
        if (shift)
            return (SculptBrushType.Smooth, false);

        if (alt)
        {
            return ActiveBrush switch
            {
                SculptBrushType.Inflate => (SculptBrushType.Deflate, false),
                SculptBrushType.Deflate => (SculptBrushType.Inflate, false),
                SculptBrushType.MaskAdd => (SculptBrushType.MaskSubtract, false),
                SculptBrushType.MaskSubtract => (SculptBrushType.MaskAdd, false),
                _ => (ActiveBrush, true) // Pinch -> Spread, Flatten -> Crease, Move -> Normal Move
            };
        }

        return (ActiveBrush, false);
    }

    private void BeginStroke(Camera cam)
    {
        _isStroking = true;
        _movePrevWorldPos = _hitWorldPos;

        var (brush, inverted) = ResolveEffectiveBrush();
        // Mask strokes never move vertices: no undo snapshot, no mesh rebuild/GPU upload, no re-skin.
        _strokeChangedGeometry = false;
        _strokeStartSnapshot = IsMaskBrush(brush) ? null : CaptureSparseDeltas();
        if (IsMaskBrush(brush))
        {
            float dtMask = Mathf.Clamp(Time.unscaledDeltaTime * 45f, 0.35f, 1.5f);
            ApplyBrushAtWorld(brush, inverted, _hitWorldPos, _hitWorldNormal, dtMask);
            if (SymmetryX)
                ApplyBrushAtWorld(brush, inverted, MirrorWorldPoint(_hitWorldPos), MirrorWorldDir(_hitWorldNormal), dtMask);
        }
        else if (brush == SculptBrushType.Move)
        {
            _moveGrabbed.Clear();
            _moveGrabbedMirror.Clear();
            _moveGrabbedBody.Clear();
            _moveGrabbedBodyMirror.Clear();
            CollectVerticesInWorldRadius(_hitWorldPos, _moveGrabbed, _moveGrabbedBody);
            if (SymmetryX)
                CollectVerticesInWorldRadius(MirrorWorldPoint(_hitWorldPos), _moveGrabbedMirror, _moveGrabbedBodyMirror);
            _strokeChangedGeometry = true;
        }
        else
        {
            _strokeChangedGeometry = true;
            float dtScale = Mathf.Clamp(Time.unscaledDeltaTime * 45f, 0.35f, 1.5f);
            ApplyBrushAtWorld(brush, inverted, _hitWorldPos, _hitWorldNormal, dtScale);
            if (SymmetryX)
                ApplyBrushAtWorld(brush, inverted, MirrorWorldPoint(_hitWorldPos), MirrorWorldDir(_hitWorldNormal), dtScale);
            WeldNeckSeamWorldSpace();
            RebuildPositionsNormalsAndUpload();
            UpdateSkinnedWorldMesh();
        }
    }

    private void ContinueStroke(Camera cam, Ray ray)
    {
        var (brush, inverted) = ResolveEffectiveBrush();
        if (brush == SculptBrushType.Move && (_moveGrabbed.Count > 0 || _moveGrabbedBody.Count > 0))
        {
            Plane dragPlane = new Plane(-cam.transform.forward, _movePrevWorldPos);
            if (dragPlane.Raycast(ray, out float enter))
            {
                Vector3 curWorld = ray.GetPoint(enter);
                Vector3 rawDelta = curWorld - _movePrevWorldPos;
                _movePrevWorldPos = curWorld;
                _hitWorldPos = curWorld;

                float strengthScale = Mathf.Clamp(GetBrushStrength(SculptBrushType.Move) / StandardBrushStrength, 0.25f, 2.5f);
                Vector3 worldDelta = inverted
                    ? _hitWorldNormal * ((Vector3.Dot(rawDelta, cam.transform.up) + Vector3.Dot(rawDelta, cam.transform.right) * 0.5f) * strengthScale)
                    : rawDelta * strengthScale;

                ApplyMoveWorldDelta(_moveGrabbed, isBody: false, worldDelta);
                ApplyMoveWorldDelta(_moveGrabbedBody, isBody: true, worldDelta);
                if (SymmetryX)
                {
                    Vector3 mirDelta = MirrorWorldDir(worldDelta);
                    ApplyMoveWorldDelta(_moveGrabbedMirror, isBody: false, mirDelta);
                    ApplyMoveWorldDelta(_moveGrabbedBodyMirror, isBody: true, mirDelta);
                }

                WeldNeckSeamWorldSpace();
                RebuildPositionsNormalsAndUpload();
                UpdateSkinnedWorldMesh();
            }
        }
        else
        {
            if (RaycastWorldMesh(ray, out _hitWorldPos, out _hitWorldNormal, out _hitLocalPos, out _hitLocalNormal, out int hitVert, out bool hitIsBody))
            {
                _hasHit = true;
                _lastHitIsBody = hitIsBody;
                _hitInvSkinMatrix = (hitIsBody ? ComputeBodyVertexSkinMatrix4x4(hitVert) : ComputeVertexSkinMatrix4x4(hitVert)).inverse;
                UpdateMirrorWorldPoint();

                float dtScale = Mathf.Clamp(Time.unscaledDeltaTime * 35f, 0.25f, 1.6f);
                bool maskOnly = IsMaskBrush(brush);
                // Modifier changed mid-stroke (e.g. Ctrl released): snapshot before the first geometry edit so it stays undoable.
                if (!maskOnly && _strokeStartSnapshot == null)
                    _strokeStartSnapshot = CaptureSparseDeltas();

                ApplyBrushAtWorld(brush, inverted, _hitWorldPos, _hitWorldNormal, dtScale);
                if (SymmetryX)
                    ApplyBrushAtWorld(brush, inverted, MirrorWorldPoint(_hitWorldPos), MirrorWorldDir(_hitWorldNormal), dtScale);

                if (maskOnly) return;
                _strokeChangedGeometry = true;
                WeldNeckSeamWorldSpace();
                RebuildPositionsNormalsAndUpload();
                UpdateSkinnedWorldMesh();
            }
        }
    }

    private void EndStroke()
    {
        _isStroking = false;
        _moveGrabbed.Clear();
        _moveGrabbedMirror.Clear();
        _moveGrabbedBody.Clear();
        _moveGrabbedBodyMirror.Clear();

        if (_strokeStartSnapshot != null)
        {
            _undoStack.Push(_strokeStartSnapshot);
            if (_undoStack.Count > MaxUndoSteps)
            {
                var list = new List<SculptUndoSnapshot>(_undoStack);
                list.RemoveAt(list.Count - 1);
                _undoStack.Clear();
                for (int i = list.Count - 1; i >= 0; i--) _undoStack.Push(list[i]);
            }
            _redoStack.Clear();
            _strokeStartSnapshot = null;
        }

        if (_strokeChangedGeometry)
            SyncDeltasToActiveState();
        _strokeChangedGeometry = false;
    }

    private static bool IsMaskBrush(SculptBrushType brush) =>
        brush == SculptBrushType.MaskAdd || brush == SculptBrushType.MaskSubtract;

    private void CollectVerticesInWorldRadius(Vector3 centerWorld, List<(int, float)> headTarget, List<(int, float)> bodyTarget)
    {
        float r2 = BrushRadius * BrushRadius;
        bool lockSeam = EffectiveLockNeckSeam;
        if (CanSculptHead)
        {
            for (int i = 0; i < _vertexCount; i++)
            {
                if (lockSeam && _neckLocked[i]) continue;
                float invMask = 1f - _mask[i];
                if (invMask <= 0.001f) continue;

                float d2 = (_skinnedWorldPositions[i] - centerWorld).sqrMagnitude;
                if (d2 > r2) continue;
                float t = Mathf.Sqrt(d2) / BrushRadius;
                float w = EvaluateFalloff(t) * invMask;
                headTarget.Add((i, w));
            }
        }

        if (CanSculptBody && _bodyRegionVerts != null)
        {
            for (int ri = 0; ri < _bodyRegionVerts.Length; ri++)
            {
                int b = _bodyRegionVerts[ri];
                if (lockSeam && _bodySeamLocked[b]) continue;
                float invMask = 1f - _bodyMask[b];
                if (invMask <= 0.001f) continue;

                float d2 = (_bodyWorldPositions[b] - centerWorld).sqrMagnitude;
                if (d2 > r2) continue;
                float t = Mathf.Sqrt(d2) / BrushRadius;
                float w = EvaluateFalloff(t) * invMask;
                bodyTarget.Add((b, w));
            }
        }
    }

    private void ApplyMoveWorldDelta(List<(int vert, float weight)> grabbed, bool isBody, Vector3 worldDelta)
    {
        if (grabbed.Count == 0) return;
        if (!isBody)
        {
            int bc = _skinBones != null ? _skinBones.Length : 0;
            if (bc == 0) return;
            for (int i = 0; i < grabbed.Count; i++)
            {
                var (v, w) = grabbed[i];
                float3x4 m = ComputeHeadSkin3x4(v, bc);
                _deltas[v] += WorldVectorToLocal(in m, worldDelta * w);
            }
        }
        else if (_bodyDeltas != null && _bodySkinBones != null && _bodySkinBones.Length > 0)
        {
            int bc = _bodySkinBones.Length;
            for (int i = 0; i < grabbed.Count; i++)
            {
                var (v, w) = grabbed[i];
                float3x4 m = ComputeBodySkin3x4(v, bc);
                _bodyDeltas[v] += WorldVectorToLocal(in m, worldDelta * w);
            }
            _bodyDirty = true;
        }
    }

    /// <summary>
    /// Welds every paired Head/Body neck-seam vertex in WORLD SPACE so a gap can NEVER open,
    /// regardless of differences between Head and Body bind-pose coordinate systems!
    /// </summary>
    private void WeldNeckSeamWorldSpace()
    {
        if (EffectiveLockNeckSeam || _seamPairs.Count == 0 || _deltas == null || _bodyDeltas == null) return;
        if (_skinBones == null || _bodySkinBones == null) return;

        int hbc = _skinBones.Length;
        int bbc = _bodySkinBones.Length;
        if (hbc == 0 || bbc == 0) return;

        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < _seamPairs.Count; i++)
            {
                var (h, b) = _seamPairs[i];

                // Surgical: NEVER touch seam pairs where neither Head nor Body has been sculpted!
                if (_deltas[h].sqrMagnitude <= 1e-10f && _bodyDeltas[b].sqrMagnitude <= 1e-10f)
                    continue;

                // Recompute exact current world positions of both seam vertices (including active blendshapes!)
                Vector3 hLocal = _morphedLocalPositions[h] - (_sculptedPositions[h] - _basePositions[h]) + _deltas[h];
                Vector3 bLocal = _bodyMorphedLocalPositions[b] - (_bodySculptedPositions[b] - _bodyBasePositions[b]) + _bodyDeltas[b];

                float3x4 hm = ComputeHeadSkin3x4(h, hbc);
                float3x4 bm = ComputeBodySkin3x4(b, bbc);

                Vector3 pH = Affine.MulPoint(in hm, hLocal);
                Vector3 pB = Affine.MulPoint(in bm, bLocal);

                Vector3 diff = pB - pH;
                if (diff.sqrMagnitude < 1e-11f) continue;

                Vector3 half = diff * 0.5f;
                _deltas[h] += WorldVectorToLocal(in hm, half);
                _bodyDeltas[b] -= WorldVectorToLocal(in bm, half);
                _bodyDirty = true;
            }
        }
    }

    private int NextBrushStamp()
    {
        if (_brushStampId >= int.MaxValue - 2)
        {
            if (_headBrushStamp != null) Array.Clear(_headBrushStamp, 0, _headBrushStamp.Length);
            if (_bodyBrushStamp != null) Array.Clear(_bodyBrushStamp, 0, _bodyBrushStamp.Length);
            _brushStampId = 0;
        }
        return ++_brushStampId;
    }

    private void ApplyBrushAtWorld(SculptBrushType brush, bool inverted, Vector3 centerWorld, Vector3 normalWorld, float dtScale)
    {
        float r2 = BrushRadius * BrushRadius;
        // Strength of the brush actually applied (Shift quick-smooth uses Smooth's own intensity, not the active brush's).
        float strength = GetBrushStrength(brush) * dtScale;
        int hbc = _skinBones != null ? _skinBones.Length : 0;
        bool lockSeam = EffectiveLockNeckSeam;
        int stamp = NextBrushStamp();

        if (CanSculptHead && _headChunks != null && _headChunks.Length > 0)
        {
            if (_headBrushStamp == null || _headBrushStamp.Length < _vertexCount)
                _headBrushStamp = new int[_vertexCount];

            for (int c = 0; c < _headChunks.Length; c++)
            {
                var ch = _headChunks[c];
                if (PointToAabbDistSq(centerWorld, ch.Min, ch.Max) > r2) continue;
                var verts = ch.VertIndices;
                for (int k = 0; k < verts.Length; k++)
                {
                    int i = verts[k];
                    if (_headBrushStamp[i] == stamp) continue;
                    _headBrushStamp[i] = stamp;

                    Vector3 wp = _skinnedWorldPositions[i];
                    float d2 = (wp - centerWorld).sqrMagnitude;
                    if (d2 > r2) continue;

                    float t = Mathf.Sqrt(d2) / BrushRadius;
                    float falloff = EvaluateFalloff(t);

                    if (brush == SculptBrushType.MaskAdd)
                    {
                        _mask[i] = Mathf.Clamp01(_mask[i] + falloff * 0.40f * dtScale);
                        if (_mask[i] > 0.02f) _hasAnyMasked = true;
                        continue;
                    }
                    if (brush == SculptBrushType.MaskSubtract)
                    {
                        _mask[i] = Mathf.Clamp01(_mask[i] - falloff * 0.45f * dtScale);
                        continue;
                    }

                    if (lockSeam && _neckLocked[i]) continue;
                    float w = falloff * (1f - _mask[i]);
                    if (w <= 0.0001f || hbc == 0) continue;

                    Vector3 worldDisp = Vector3.zero;
                    switch (brush)
                    {
                        case SculptBrushType.Inflate:
                            worldDisp = ComputeHeadWorldNormal(i, hbc) * (strength * w);
                            break;

                        case SculptBrushType.Deflate:
                            worldDisp = -ComputeHeadWorldNormal(i, hbc) * (strength * w);
                            break;

                        case SculptBrushType.Smooth:
                        {
                            int[] neighbors = _adjacency[i];
                            if (neighbors.Length == 0) break;
                            Vector3 avg = Vector3.zero;
                            for (int n = 0; n < neighbors.Length; n++)
                                avg += _skinnedWorldPositions[neighbors[n]];
                            avg /= neighbors.Length;
                            worldDisp = (avg - wp) * Mathf.Clamp01(strength * 14f * w);
                            break;
                        }

                        case SculptBrushType.Pinch:
                        {
                            float dir = inverted ? -1f : 1f;
                            worldDisp = (centerWorld - wp) * (dir * Mathf.Clamp01(strength * 9f * w));
                            break;
                        }

                        case SculptBrushType.Flatten:
                        {
                            float distToPlane = Vector3.Dot(wp - centerWorld, normalWorld);
                            float dir = inverted ? -1f : 1f;
                            worldDisp = -normalWorld * (dir * distToPlane * Mathf.Clamp01(strength * 16f * w));
                            break;
                        }
                    }

                    if (worldDisp.sqrMagnitude > 1e-14f)
                    {
                        float3x4 m = ComputeHeadSkin3x4(i, hbc);
                        _deltas[i] += WorldVectorToLocal(in m, worldDisp);
                    }
                }
            }
        }

        // Also sculpt full Body mesh vertices in the EXACT same world-space radius (when TargetMode includes Body)!
        if (CanSculptBody && _bodyChunks != null && _bodyChunks.Length > 0 &&
            _bodySkinBones != null && _bodySkinBones.Length > 0)
        {
            if (_bodyBrushStamp == null || _bodyBrushStamp.Length < _bodyVertCount)
                _bodyBrushStamp = new int[_bodyVertCount];

            int bbc = _bodySkinBones.Length;
            for (int c = 0; c < _bodyChunks.Length; c++)
            {
                var ch = _bodyChunks[c];
                if (PointToAabbDistSq(centerWorld, ch.Min, ch.Max) > r2) continue;
                var verts = ch.VertIndices;
                for (int k = 0; k < verts.Length; k++)
                {
                    int b = verts[k];
                    if (_bodyBrushStamp[b] == stamp) continue;
                    _bodyBrushStamp[b] = stamp;

                    Vector3 wp = _bodyWorldPositions[b];
                    float d2 = (wp - centerWorld).sqrMagnitude;
                    if (d2 > r2) continue;

                    float t = Mathf.Sqrt(d2) / BrushRadius;
                    float falloff = EvaluateFalloff(t);

                    if (brush == SculptBrushType.MaskAdd)
                    {
                        _bodyMask[b] = Mathf.Clamp01(_bodyMask[b] + falloff * 0.40f * dtScale);
                        if (_bodyMask[b] > 0.02f) _hasAnyMasked = true;
                        continue;
                    }
                    if (brush == SculptBrushType.MaskSubtract)
                    {
                        _bodyMask[b] = Mathf.Clamp01(_bodyMask[b] - falloff * 0.45f * dtScale);
                        continue;
                    }

                    if (lockSeam && _bodySeamLocked[b]) continue;
                    float w = falloff * (1f - _bodyMask[b]);
                    if (w <= 0.0001f) continue;

                    Vector3 worldDisp = Vector3.zero;
                    switch (brush)
                    {
                        case SculptBrushType.Inflate:
                            worldDisp = ComputeBodyWorldNormal(b, bbc) * (strength * w);
                            break;

                        case SculptBrushType.Deflate:
                            worldDisp = -ComputeBodyWorldNormal(b, bbc) * (strength * w);
                            break;

                        case SculptBrushType.Smooth:
                        {
                            if (_bodyRegionAdjacency != null && _bodyRegionAdjacency.TryGetValue(b, out var neighbors) && neighbors.Length > 0)
                            {
                                Vector3 avg = Vector3.zero;
                                for (int n = 0; n < neighbors.Length; n++)
                                    avg += _bodyWorldPositions[neighbors[n]];
                                avg /= neighbors.Length;
                                worldDisp = (avg - wp) * Mathf.Clamp01(strength * 14f * w);
                            }
                            break;
                        }

                        case SculptBrushType.Pinch:
                        {
                            float dir = inverted ? -1f : 1f;
                            worldDisp = (centerWorld - wp) * (dir * Mathf.Clamp01(strength * 9f * w));
                            break;
                        }

                        case SculptBrushType.Flatten:
                        {
                            float distToPlane = Vector3.Dot(wp - centerWorld, normalWorld);
                            float dir = inverted ? -1f : 1f;
                            worldDisp = -normalWorld * (dir * distToPlane * Mathf.Clamp01(strength * 16f * w));
                            break;
                        }
                    }

                    if (worldDisp.sqrMagnitude > 1e-14f)
                    {
                        float3x4 m = ComputeBodySkin3x4(b, bbc);
                        _bodyDeltas[b] += WorldVectorToLocal(in m, worldDisp);
                        _bodyDirty = true;
                    }
                }
            }
        }

        if (IsMaskBrush(brush))
            MaskVersion++;
        if (brush == SculptBrushType.MaskSubtract)
            RecomputeHasAnyMasked();
    }

    private void RecomputeHasAnyMasked()
    {
        _hasAnyMasked = false;
        if (_mask != null)
        {
            for (int i = 0; i < _vertexCount; i++)
            {
                if (_mask[i] > 0.02f) { _hasAnyMasked = true; return; }
            }
        }
        if (_bodyMask != null)
        {
            for (int i = 0; i < _bodyVertCount; i++)
            {
                if (_bodyMask[i] > 0.02f) { _hasAnyMasked = true; return; }
            }
        }
    }

    private float EvaluateFalloff(float t)
    {
        t = Mathf.Clamp01(t);
        return Falloff switch
        {
            SculptFalloff.Linear => 1f - t,
            SculptFalloff.Sharp => (1f - t) * (1f - t) * (1f - t),
            _ => 1f - (3f * t * t - 2f * t * t * t) // Smoothstep
        };
    }

    private Vector3 MirrorX(Vector3 v) => new Vector3(2f * _meshCenterX - v.x, v.y, v.z);
    private static Vector3 MirrorDirX(Vector3 d) => new Vector3(-d.x, d.y, d.z);

    private bool RaycastWorldMesh(
        Ray worldRay,
        out Vector3 hitWorldPos, out Vector3 hitWorldNormal,
        out Vector3 hitLocalPos, out Vector3 hitLocalNormal,
        out int hitVertexIndex, out bool hitIsBody)
    {
        hitWorldPos = Vector3.zero;
        hitWorldNormal = Vector3.up;
        hitLocalPos = Vector3.zero;
        hitLocalNormal = Vector3.up;
        hitVertexIndex = 0;
        hitIsBody = false;

        bool hitHeadBounds = CanSculptHead && _skinnedBounds.IntersectRay(worldRay);
        bool hitBodyBounds = CanSculptBody && _bodyRegionTris != null && _bodyRegionTris.Length > 0 && _bodyRegionBounds.IntersectRay(worldRay);
        if (!hitHeadBounds && !hitBodyBounds) return false;

        Vector3 ro = worldRay.origin;
        Vector3 rd = worldRay.direction;
        Vector3 invRd = new Vector3(
            Mathf.Abs(rd.x) > 1e-8f ? 1f / rd.x : 1e8f,
            Mathf.Abs(rd.y) > 1e-8f ? 1f / rd.y : 1e8f,
            Mathf.Abs(rd.z) > 1e-8f ? 1f / rd.z : 1e8f);

        float bestT = float.MaxValue;
        float bestU = 0f, bestV = 0f;
        int bestA = 0, bestB = 0, bestC = 0;
        bool hit = false;

        if (hitHeadBounds)
        {
            if (_headChunks.Length > 0)
            {
                for (int c = 0; c < _headChunks.Length; c++)
                {
                    var ch = _headChunks[c];
                    if (!RayIntersectsAabb(ro, invRd, ch.Min, ch.Max, bestT)) continue;
                    var offs = ch.TriOffsets;
                    for (int k = 0; k < offs.Length; k++)
                    {
                        int off = offs[k];
                        int ia = _indices[off];
                        int ib = _indices[off + 1];
                        int ic = _indices[off + 2];
                        if (RayTriangleIntersect(ro, rd, _skinnedWorldPositions[ia], _skinnedWorldPositions[ib], _skinnedWorldPositions[ic], out float t, out float u, out float v) && t < bestT)
                        {
                            bestT = t; bestU = u; bestV = v;
                            bestA = ia; bestB = ib; bestC = ic;
                            hitIsBody = false; hit = true;
                        }
                    }
                }
            }
            else
            {
                int triCount = _indices.Length / 3;
                for (int i = 0; i < triCount; i++)
                {
                    int ia = _indices[i * 3];
                    int ib = _indices[i * 3 + 1];
                    int ic = _indices[i * 3 + 2];
                    if (RayTriangleIntersect(ro, rd, _skinnedWorldPositions[ia], _skinnedWorldPositions[ib], _skinnedWorldPositions[ic], out float t, out float u, out float v) && t < bestT)
                    {
                        bestT = t; bestU = u; bestV = v;
                        bestA = ia; bestB = ib; bestC = ic;
                        hitIsBody = false; hit = true;
                    }
                }
            }
        }

        if (hitBodyBounds)
        {
            if (_bodyChunks.Length > 0)
            {
                for (int c = 0; c < _bodyChunks.Length; c++)
                {
                    var ch = _bodyChunks[c];
                    if (!RayIntersectsAabb(ro, invRd, ch.Min, ch.Max, bestT)) continue;
                    var offs = ch.TriOffsets;
                    for (int k = 0; k < offs.Length; k++)
                    {
                        int off = offs[k];
                        int ia = _bodyIndices[off];
                        int ib = _bodyIndices[off + 1];
                        int ic = _bodyIndices[off + 2];
                        if (RayTriangleIntersect(ro, rd, _bodyWorldPositions[ia], _bodyWorldPositions[ib], _bodyWorldPositions[ic], out float t, out float u, out float v) && t < bestT)
                        {
                            bestT = t; bestU = u; bestV = v;
                            bestA = ia; bestB = ib; bestC = ic;
                            hitIsBody = true; hit = true;
                        }
                    }
                }
            }
            else
            {
                int bTriCount = _bodyRegionTris.Length / 3;
                for (int i = 0; i < bTriCount; i++)
                {
                    int ia = _bodyRegionTris[i * 3];
                    int ib = _bodyRegionTris[i * 3 + 1];
                    int ic = _bodyRegionTris[i * 3 + 2];
                    if (RayTriangleIntersect(ro, rd, _bodyWorldPositions[ia], _bodyWorldPositions[ib], _bodyWorldPositions[ic], out float t, out float u, out float v) && t < bestT)
                    {
                        bestT = t; bestU = u; bestV = v;
                        bestA = ia; bestB = ib; bestC = ic;
                        hitIsBody = true; hit = true;
                    }
                }
            }
        }

        if (hit)
        {
            float bw = 1f - bestU - bestV;
            hitWorldPos = ro + rd * bestT;
            if (!hitIsBody)
            {
                int hbc = _skinBones != null ? _skinBones.Length : 0;
                Vector3 na = hbc > 0 ? ComputeHeadWorldNormal(bestA, hbc) : _currentNormals[bestA];
                Vector3 nb = hbc > 0 ? ComputeHeadWorldNormal(bestB, hbc) : _currentNormals[bestB];
                Vector3 nc = hbc > 0 ? ComputeHeadWorldNormal(bestC, hbc) : _currentNormals[bestC];
                hitWorldNormal = (na * bw + nb * bestU + nc * bestV).normalized;
                hitLocalPos = _morphedLocalPositions[bestA] * bw + _morphedLocalPositions[bestB] * bestU + _morphedLocalPositions[bestC] * bestV;
                hitLocalNormal = (_currentNormals[bestA] * bw + _currentNormals[bestB] * bestU + _currentNormals[bestC] * bestV).normalized;
            }
            else
            {
                int bbc = _bodySkinBones != null ? _bodySkinBones.Length : 0;
                Vector3 na = bbc > 0 ? ComputeBodyWorldNormal(bestA, bbc) : _bodyCurrentNormals[bestA];
                Vector3 nb = bbc > 0 ? ComputeBodyWorldNormal(bestB, bbc) : _bodyCurrentNormals[bestB];
                Vector3 nc = bbc > 0 ? ComputeBodyWorldNormal(bestC, bbc) : _bodyCurrentNormals[bestC];
                hitWorldNormal = (na * bw + nb * bestU + nc * bestV).normalized;
                hitLocalPos = _bodyMorphedLocalPositions[bestA] * bw + _bodyMorphedLocalPositions[bestB] * bestU + _bodyMorphedLocalPositions[bestC] * bestV;
                hitLocalNormal = (_bodyCurrentNormals[bestA] * bw + _bodyCurrentNormals[bestB] * bestU + _bodyCurrentNormals[bestC] * bestV).normalized;
            }
            hitVertexIndex = (bw >= bestU && bw >= bestV) ? bestA : (bestU >= bestV ? bestB : bestC);
        }

        return hit;
    }

    private static bool RayTriangleIntersect(Vector3 ro, Vector3 rd, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out float u, out float v)
    {
        t = 0f; u = 0f; v = 0f;
        const float eps = 1e-6f;
        Vector3 e1 = v1 - v0;
        Vector3 e2 = v2 - v0;
        Vector3 h = Vector3.Cross(rd, e2);
        float a = Vector3.Dot(e1, h);
        if (a > -eps && a < eps) return false;
        float f = 1f / a;
        Vector3 s = ro - v0;
        u = f * Vector3.Dot(s, h);
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        v = f * Vector3.Dot(rd, q);
        if (v < 0f || u + v > 1f) return false;
        t = f * Vector3.Dot(e2, q);
        return t > eps;
    }

    public void RebuildPositionsNormalsAndUpload()
    {
        if (_basePositions == null || _activeMesh == null) return;

        int modified = 0;
        if (_headDirtyScratch == null || _headDirtyScratch.Length != _vertexCount)
            _headDirtyScratch = new bool[_vertexCount];
        else
            Array.Clear(_headDirtyScratch, 0, _vertexCount);
        var headDirty = _headDirtyScratch;
        bool headDirtyAny = false;
        _headLocalDirty = true;
        for (int i = 0; i < _vertexCount; i++)
        {
            Vector3 sd = _deltas[i];
            Vector3 fd = Plugin.FaceMorphs != null ? Plugin.FaceMorphs.GetMorphDelta(_activeMeshName, i) : Vector3.zero;
            if (sd.sqrMagnitude > 1e-10f) modified++;
            Vector3 total = sd + fd;
            if (total.sqrMagnitude > 1e-10f)
            {
                headDirty[i] = true;
                headDirtyAny = true;
            }
            _sculptedPositions[i] = _basePositions[i] + total;
        }

        // Surgical delta-only normal recalculation: untouched Head vertices (including untouched neck seam!)
        // keep 100% of their original authored _baseNormals so shading NEVER glitches!
        Array.Copy(_baseNormals, _currentNormals, _vertexCount);
        Array.Copy(_baseTangents, _currentTangents, _vertexCount);
        // When the parametric face sliders are bound to this head, use their welded delta-rotation normals (and tangents) so
        // both engines upload IDENTICAL shading for the same composed head (the plain per-vertex recompute below cracks at UV
        // seams and replaced the authored normals of every face-slider vertex the moment Sculpt mode was entered).
        if (RecalculateNormals && headDirtyAny && Plugin.FaceMorphs != null &&
            Plugin.FaceMorphs.TryRecomputeWeldedNormals(_activeMesh.Name, _sculptedPositions, headDirty, _currentNormals, _currentTangents, _vertexCount))
        {
            if (LockNeckSeam && _neckLocked != null)
            {
                for (int i = 0; i < _vertexCount; i++)
                    if (_neckLocked[i]) { _currentNormals[i] = _baseNormals[i]; _currentTangents[i] = _baseTangents[i]; }
            }
        }
        else if (RecalculateNormals && headDirtyAny)
        {
            var accum = new Vector3[_vertexCount];
            var touched = new bool[_vertexCount];
            int triCount = _indices.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                int a = _indices[t * 3];
                int b = _indices[t * 3 + 1];
                int c = _indices[t * 3 + 2];
                if (!headDirty[a] && !headDirty[b] && !headDirty[c]) continue;
                Vector3 fn = Vector3.Cross(_sculptedPositions[b] - _sculptedPositions[a], _sculptedPositions[c] - _sculptedPositions[a]);
                if (headDirty[a]) { accum[a] += fn; touched[a] = true; }
                if (headDirty[b]) { accum[b] += fn; touched[b] = true; }
                if (headDirty[c]) { accum[c] += fn; touched[c] = true; }
            }
            for (int i = 0; i < _vertexCount; i++)
            {
                if (!touched[i] || (LockNeckSeam && _neckLocked[i])) continue;
                if (accum[i].sqrMagnitude > 1e-10f)
                {
                    Vector3 newN = accum[i].normalized;
                    _currentNormals[i] = newN;
                    Quaternion rot = Quaternion.FromToRotation(_baseNormals[i], newN);
                    Vector3 tt = rot * _baseTangents[i];
                    tt -= newN * Vector3.Dot(tt, newN);
                    if (tt.sqrMagnitude > 1e-12f) _currentTangents[i] = tt.normalized;
                }
            }
        }

        // Rebuild companion Body ONLY when Body sculpt deltas actually changed (composing cleanly with BodyMorphEngine!)
        if (_bodyMesh != null && _bodyBasePositions != null && _bodyDirty)
        {
            int bMod = 0;
            bool anyBodyChange = false;
            if (_bodyDirtyScratch == null || _bodyDirtyScratch.Length != _bodyVertCount)
                _bodyDirtyScratch = new bool[_bodyVertCount];
            else
                Array.Clear(_bodyDirtyScratch, 0, _bodyVertCount);
            var bodyDirty = _bodyDirtyScratch;
            _bodyLocalDirty = true;
            for (int i = 0; i < _bodyVertCount; i++)
            {
                Vector3 sd = _bodyDeltas[i];
                Vector3 md = Plugin.BodyMorphs != null ? Plugin.BodyMorphs.GetMorphDelta(_bodyMeshName, i) : Vector3.zero;
                if (sd.sqrMagnitude > 1e-10f) bMod++;
                Vector3 total = sd + md;
                if (total.sqrMagnitude > 1e-10f) { bodyDirty[i] = true; anyBodyChange = true; }
                _bodySculptedPositions[i] = _bodyBasePositions[i] + total;
            }
            _bodyModifiedCount = bMod;
            modified += bMod;

            Array.Copy(_bodyBaseNormals, _bodyCurrentNormals, _bodyVertCount);
            if (RecalculateNormals && _bodyIndices != null && _bodyIndices.Length > 0)
            {
                var bAccum = new Vector3[_bodyVertCount];
                var bTouched = new bool[_bodyVertCount];
                int bTriCount = _bodyIndices.Length / 3;
                for (int t = 0; t < bTriCount; t++)
                {
                    int a = _bodyIndices[t * 3];
                    int b = _bodyIndices[t * 3 + 1];
                    int c = _bodyIndices[t * 3 + 2];
                    if (a >= _bodyVertCount || b >= _bodyVertCount || c >= _bodyVertCount) continue;
                    if (!bodyDirty[a] && !bodyDirty[b] && !bodyDirty[c]) continue;
                    Vector3 fn = Vector3.Cross(_bodySculptedPositions[b] - _bodySculptedPositions[a], _bodySculptedPositions[c] - _bodySculptedPositions[a]);
                    if (bodyDirty[a]) { bAccum[a] += fn; bTouched[a] = true; }
                    if (bodyDirty[b]) { bAccum[b] += fn; bTouched[b] = true; }
                    if (bodyDirty[c]) { bAccum[c] += fn; bTouched[c] = true; }
                }
                for (int i = 0; i < _bodyVertCount; i++)
                {
                    if (!bTouched[i] || (LockNeckSeam && _bodySeamLocked[i])) continue;
                    if (bAccum[i].sqrMagnitude > 1e-10f)
                        _bodyCurrentNormals[i] = bAccum[i].normalized;
                }

                // Weld seam normals in WORLD SPACE ONLY on seam pairs that were actually sculpted!
                if (!LockNeckSeam && _seamPairs.Count > 0 && _skinBones != null && _bodySkinBones != null &&
                    _skinBones.Length > 0 && _bodySkinBones.Length > 0)
                {
                    int hbc = _skinBones.Length;
                    int bbc = _bodySkinBones.Length;
                    for (int i = 0; i < _seamPairs.Count; i++)
                    {
                        var (h, b) = _seamPairs[i];
                        if (_deltas[h].sqrMagnitude <= 1e-10f && _bodyDeltas[b].sqrMagnitude <= 1e-10f)
                            continue;
                        float3x4 hm = ComputeHeadSkin3x4(h, hbc);
                        float3x4 bm = ComputeBodySkin3x4(b, bbc);
                        Vector3 wNH = LocalVectorToWorld(in hm, _currentNormals[h]).normalized;
                        Vector3 wNB = LocalVectorToWorld(in bm, _bodyCurrentNormals[b]).normalized;
                        Vector3 avgW = (wNH + wNB).normalized;
                        if (avgW.sqrMagnitude > 0.5f)
                        {
                            _currentNormals[h] = WorldVectorToLocal(in hm, avgW).normalized;
                            _bodyCurrentNormals[b] = WorldVectorToLocal(in bm, avgW).normalized;
                            Vector3 tn = _currentNormals[h];
                            Vector3 tt = _currentTangents[h] - tn * Vector3.Dot(_currentTangents[h], tn);
                            if (tt.sqrMagnitude > 1e-12f) _currentTangents[h] = tt.normalized;
                        }
                    }
                }
            }

            UploadMeshToKandraGpu(_bodyMesh, _bodySculptedPositions, _bodyCurrentNormals, _bodyBaseTangents, _bodyVertCount, pristine: !anyBodyChange);
            _bodyDirty = false;
        }
        else
        {
            modified += _bodyModifiedCount;
        }

        ModifiedVertexCount = modified;
        UploadMeshToKandraGpu(_activeMesh, _sculptedPositions, _currentNormals, _currentTangents, _vertexCount, pristine: !headDirtyAny);
    }

    public void RefreshMorphComposition()
    {
        if (_activeMesh != null && _basePositions != null && _deltas != null)
        {
            for (int i = 0; i < _vertexCount; i++)
            {
                Vector3 fd = Plugin.FaceMorphs != null ? Plugin.FaceMorphs.GetMorphDelta(_activeMeshName, i) : Vector3.zero;
                _sculptedPositions[i] = _basePositions[i] + _deltas[i] + fd;
            }
            _headLocalDirty = true;
        }
        if (_bodyMesh != null && _bodyBasePositions != null && _bodyDeltas != null)
        {
            for (int i = 0; i < _bodyVertCount; i++)
            {
                Vector3 md = Plugin.BodyMorphs != null ? Plugin.BodyMorphs.GetMorphDelta(_bodyMeshName, i) : Vector3.zero;
                _bodySculptedPositions[i] = _bodyBasePositions[i] + _bodyDeltas[i] + md;
            }
            _bodyLocalDirty = true;
        }
    }

    public void UploadToKandraGpu()
    {
        bool pristine = AllZero(_deltas, _vertexCount) &&
                        (Plugin.FaceMorphs == null || _activeMesh == null || !Plugin.FaceMorphs.HasActiveDeltas(_activeMesh.Name));
        UploadMeshToKandraGpu(_activeMesh, _sculptedPositions, _currentNormals, _currentTangents ?? _baseTangents, _vertexCount, pristine: pristine);
    }

    private static void UploadMeshToKandraGpu(KandraMesh mesh, Vector3[] positions, Vector3[] normals, Vector3[] tangents, int vertCount, bool pristine)
    {
        // v1.16.0: routed through the shared KandraGpu cache so Kandra mesh re-registrations (hero spawn, inventory
        // preview, LOD/gear swaps) re-show sculpts in the SAME frame instead of popping in seconds later.
        KandraGpu.Upload(mesh, positions, normals, tangents, vertCount, pristine, "Sculpt");
    }

    private static bool AllZero(Vector3[] deltas, int count)
    {
        if (deltas == null) return true;
        for (int i = 0; i < count; i++)
            if (deltas[i].sqrMagnitude > 1e-10f) return false;
        return true;
    }

    /// <summary>
    /// Finds a saved sculpt delta for <paramref name="meshName"/> with matching <paramref name="vertexCount"/>.
    /// Falls back across topology-identical mesh variants (e.g. CharacterCreator <c>Mesh_FemaleHead_Random_CharacterCreator_...</c>
    /// and in-world NPC <c>Mesh_FemaleHead_Random_Talking_...</c>, both 8,447 verts) when region and gender match.
    /// </summary>
    public static bool TryFindCompatibleSculpt(
        Dictionary<string, SculptMeshDelta> sculpts,
        string meshName,
        int vertexCount,
        out SculptMeshDelta delta)
    {
        delta = null;
        if (sculpts == null || sculpts.Count == 0 || string.IsNullOrEmpty(meshName) || vertexCount <= 0)
            return false;

        if (sculpts.TryGetValue(meshName, out var exact) && exact?.VertexDeltas != null && exact.VertexCount == vertexCount)
        {
            delta = exact;
            return true;
        }

        string lower = meshName.ToLowerInvariant();
        bool wantHead = lower.Contains("head") || lower.Contains("face");
        bool wantBody = !wantHead && lower.Contains("body");
        if (!wantHead && !wantBody) return false;

        bool wantFemale = lower.Contains("female");
        bool wantMale = !wantFemale && lower.Contains("male");

        foreach (var kv in sculpts)
        {
            var cand = kv.Value;
            if (cand?.VertexDeltas == null || cand.VertexDeltas.Count == 0 || cand.VertexCount != vertexCount)
                continue;
            string kl = (kv.Key ?? "").ToLowerInvariant();
            bool isHead = kl.Contains("head") || kl.Contains("face");
            bool isBody = !isHead && kl.Contains("body");
            if (wantHead != isHead || wantBody != isBody) continue;
            bool isFemale = kl.Contains("female");
            bool isMale = !isFemale && kl.Contains("male");
            if ((wantFemale && isMale) || (wantMale && isFemale)) continue;
            delta = cand;
            return true;
        }
        return false;
    }

    public static bool HasAnySculptDeltas(RaceMenuState state)
    {
        if (HasAnyHeadShapeBridge(state)) return true;
        if (state?.Sculpts == null || state.Sculpts.Count == 0) return false;
        foreach (var kv in state.Sculpts)
        {
            if (kv.Value?.VertexDeltas != null && kv.Value.VertexDeltas.Count > 0)
                return true;
        }
        return false;
    }

    /// <summary>True when <paramref name="state"/> carries a NPC Editor head-shape bridge (see RaceMenuState.HeadShapeBridges).</summary>
    public static bool HasAnyHeadShapeBridge(RaceMenuState state)
    {
        if (state?.HeadShapeBridges == null || state.HeadShapeBridges.Count == 0) return false;
        foreach (var kv in state.HeadShapeBridges)
            if (kv.Value?.VertexDeltas != null && kv.Value.VertexDeltas.Count > 0) return true;
        return false;
    }

    public static bool HasAnyBodySculptDeltas(RaceMenuState state)
    {
        if (state?.Sculpts == null || state.Sculpts.Count == 0) return false;
        foreach (var kv in state.Sculpts)
        {
            if (kv.Value?.VertexDeltas == null || kv.Value.VertexDeltas.Count == 0) continue;
            if (!RaceMenuState.IsHeadSculptKey(kv.Key)) return true;
        }
        return false;
    }

    /// <summary>
    /// Folds the head-shape bridge stored for the EXACT bound head mesh (no topology fallback: a bridge only makes sense on
    /// the mesh that lacks those blendshapes) into <see cref="_deltas"/>, remembering it so it is never saved as sculpt.
    /// Call right after <see cref="_deltas"/> was (re)loaded from the state.
    /// </summary>
    private void AddHeadShapeBridge(RaceMenuState state)
    {
        _bridgeApplied = null;
        if (_deltas == null || _vertexCount <= 0 || string.IsNullOrEmpty(_activeMeshName)) return;
        var bridges = state?.HeadShapeBridges;
        if (bridges == null || !bridges.TryGetValue(_activeMeshName, out var b) || b?.VertexDeltas == null ||
            b.VertexDeltas.Count == 0 || b.VertexCount != _vertexCount)
            return;
        var dense = new Vector3[_vertexCount];
        foreach (var kv in b.VertexDeltas)
        {
            if (kv.Key < 0 || kv.Key >= _vertexCount) continue;
            Vector3 d = kv.Value;
            dense[kv.Key] = d;
            _deltas[kv.Key] += d;
        }
        _bridgeApplied = dense;
    }

    private bool HasLiveNonZeroDeltas()
    {
        if (_deltas != null)
        {
            for (int i = 0; i < _deltas.Length; i++)
                if (_deltas[i].sqrMagnitude > 1e-10f) return true;
        }
        if (_bodyDeltas != null)
        {
            for (int i = 0; i < _bodyDeltas.Length; i++)
                if (_bodyDeltas[i].sqrMagnitude > 1e-10f) return true;
        }
        return false;
    }

    public void ApplyStateToTarget(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;
        // Fast path: skip expensive disk mesh + blendshape + seam loading when no sculpts exist and GPU is already clean!
        if (!HasAnySculptDeltas(state) && !HasLiveNonZeroDeltas())
            return; // (HasAnySculptDeltas also counts head-shape bridges)
        // Binding Head automatically binds companion Body mesh & restores/clears BOTH Head and Body sculpt deltas!
        var head = ctx.FindHeadRenderer();
        if (head == null || head.rendererData.mesh == null) return;

        // Fast path: if the same head (and companion body) clones are already bound, reload deltas in place without
        // re-reading .mdkandra / rebuilding topology & spatial chunks on every equip or preview update.
        bool headSame = _activeRenderer == head && _activeMesh == head.rendererData.mesh && _basePositions != null && _deltas != null &&
                        (!ctx.IsCharacterCreator || _brushDataReady);
        bool needBody = ctx.IsCharacterCreator || HasAnyBodySculptDeltas(state);
        bool bodySame = !needBody
            ? _bodyRenderer == null
            : (_bodyRenderer == null
                ? FindBestCompanionBodyRenderer(ctx, head) == null
                : (_bodyMesh != null && _bodyRenderer.rendererData.mesh == _bodyMesh && _bodyDeltas != null));
        if (headSame && bodySame)
        {
            Array.Clear(_deltas, 0, _vertexCount);
            if (TryFindCompatibleSculpt(state.Sculpts, _activeMeshName, _vertexCount, out var hSaved))
            {
                foreach (var kv in hSaved.VertexDeltas)
                    if (kv.Key >= 0 && kv.Key < _vertexCount) _deltas[kv.Key] = kv.Value;
            }
            AddHeadShapeBridge(state);
            if (_bodyDeltas != null && _bodyVertCount > 0 && !string.IsNullOrEmpty(_bodyMeshName))
            {
                Array.Clear(_bodyDeltas, 0, _bodyVertCount);
                if (TryFindCompatibleSculpt(state.Sculpts, _bodyMeshName, _bodyVertCount, out var bSaved))
                {
                    foreach (var kv in bSaved.VertexDeltas)
                        if (kv.Key >= 0 && kv.Key < _bodyVertCount) _bodyDeltas[kv.Key] = kv.Value;
                }
                _bodyDirty = true;
            }
            RebuildPositionsNormalsAndUpload();
            if (_brushDataReady) UpdateSkinnedWorldMesh();
            return;
        }

        LoadMeshIntoSculptor(ctx, head);
    }

    private KandraRenderer FindBestCompanionBodyRenderer(TargetContext ctx, KandraRenderer headRenderer)
    {
        if (ctx == null || headRenderer == null) return null;
        var headMesh = headRenderer.rendererData.mesh;
        KandraRenderer bestBody = null;
        int bestVerts = 0;

        void Consider(KandraRenderer r)
        {
            if (r == null || r == headRenderer || r.rendererData.mesh == null) return;
            if (r.rendererData.mesh == headMesh) return;
            string ml = (r.rendererData.mesh.Name ?? "").ToLowerInvariant();
            if (ml.Contains("hair") || ml.Contains("beard") || ml.Contains("eye") || ml.Contains("brow") || ml.Contains("lash") || ml.Contains("teeth"))
                return;
            int v = r.rendererData.mesh.vertexCount;
            if (v > bestVerts) { bestVerts = v; bestBody = r; }
        }

        foreach (var r in ctx.FindRenderersByMarker(RendererMarkerMaterialType.Body | RendererMarkerMaterialType.Skin))
            Consider(r);
        if (bestBody == null)
        {
            foreach (var r in ctx.Renderers)
                Consider(r);
        }
        return bestBody;
    }

    public void SyncDeltasToActiveState()
    {
        if (_activeMesh != null && _deltas != null)
            SyncMeshDeltasToState(_activeMesh.Name, _vertexCount, _deltas, _bridgeApplied);
        if (_bodyMesh != null && _bodyDeltas != null)
            SyncMeshDeltasToState(_bodyMesh.Name, _bodyVertCount, _bodyDeltas);
    }

    private static void SyncMeshDeltasToState(string meshName, int vc, Vector3[] deltas, Vector3[] exclude = null)
    {
        if (exclude != null && exclude.Length < vc) exclude = null;
        var deltaObj = new SculptMeshDelta
        {
            MeshName = meshName,
            VertexCount = vc
        };
        for (int i = 0; i < vc; i++)
        {
            Vector3 d = exclude != null ? deltas[i] - exclude[i] : deltas[i];
            if (d.sqrMagnitude > 1e-10f)
                deltaObj.VertexDeltas[i] = d;
        }

        if (deltaObj.VertexDeltas.Count > 0)
            Plugin.ActiveState.Sculpts[meshName] = deltaObj;
        else
            Plugin.ActiveState.Sculpts.Remove(meshName);
    }

    public void Undo()
    {
        if (_undoStack.Count == 0 || _deltas == null) return;
        _redoStack.Push(CaptureSparseDeltas());
        RestoreSparseDeltas(_undoStack.Pop());
        RebuildPositionsNormalsAndUpload();
        UpdateSkinnedWorldMesh();
        SyncDeltasToActiveState();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0 || _deltas == null) return;
        _undoStack.Push(CaptureSparseDeltas());
        RestoreSparseDeltas(_redoStack.Pop());
        RebuildPositionsNormalsAndUpload();
        UpdateSkinnedWorldMesh();
        SyncDeltasToActiveState();
    }

    public void ResetSculpt()
    {
        if (_deltas == null) return;
        _undoStack.Push(CaptureSparseDeltas());
        _redoStack.Clear();
        if (TargetMode != SculptTargetMode.BodyOnly)
        {
            Array.Clear(_deltas, 0, _vertexCount);
            // The head-shape bridge is part of the NPC's look, not of the sculpt being reset
            if (_bridgeApplied != null && _bridgeApplied.Length == _vertexCount)
                Array.Copy(_bridgeApplied, _deltas, _vertexCount);
        }
        if (TargetMode != SculptTargetMode.HeadOnly && _bodyDeltas != null && _bodyVertCount > 0)
        {
            Array.Clear(_bodyDeltas, 0, _bodyVertCount);
            _bodyDirty = true;
        }
        RebuildPositionsNormalsAndUpload();
        UpdateSkinnedWorldMesh();
        SyncDeltasToActiveState();
    }

    public void ClearMask()
    {
        if (_mask != null) Array.Clear(_mask, 0, _vertexCount);
        if (_bodyMask != null) Array.Clear(_bodyMask, 0, _bodyVertCount);
        _hasAnyMasked = false;
        MaskVersion++;
    }

    public void InvertMask()
    {
        if (_mask != null && TargetMode != SculptTargetMode.BodyOnly)
        {
            for (int i = 0; i < _vertexCount; i++)
                _mask[i] = 1f - _mask[i];
        }
        if (_bodyMask != null && _bodyRegionVerts != null && TargetMode != SculptTargetMode.HeadOnly)
        {
            for (int ri = 0; ri < _bodyRegionVerts.Length; ri++)
                _bodyMask[_bodyRegionVerts[ri]] = 1f - _bodyMask[_bodyRegionVerts[ri]];
        }
        MaskVersion++;
        RecomputeHasAnyMasked();
    }

    public bool ExportActiveHeadObj(string filePath)
    {
        if (TargetMode == SculptTargetMode.BodyOnly && _bodySculptedPositions != null && _bodyIndices != null && _bodyMesh != null)
        {
            ObjMeshIO.ExportObj(filePath, _bodyMesh.Name, _bodySculptedPositions, _bodyCurrentNormals, null, _bodyIndices);
            Plugin.Log.LogInfo($"[Sculpt] Exported body mesh to {filePath}");
            return true;
        }
        if (_sculptedPositions == null || _indices == null || _activeMesh == null) return false;
        ObjMeshIO.ExportObj(filePath, _activeMesh.Name, _sculptedPositions, _currentNormals, _uvs, _indices);
        Plugin.Log.LogInfo($"[Sculpt] Exported head mesh to {filePath}");
        return true;
    }

    public bool ImportHeadObj(string filePath, out string message)
    {
        message = "";
        if (_basePositions == null || _activeMesh == null)
        {
            message = "No active mesh bound.";
            return false;
        }
        var imported = ObjMeshIO.ReadObjPositions(filePath);
        bool matchesHead = imported.Length == _vertexCount;
        bool matchesBody = _bodyBasePositions != null && imported.Length == _bodyVertCount;
        if (!matchesHead && !matchesBody)
        {
            message = $"Vertex count mismatch: OBJ has {imported.Length} (head={_vertexCount}, body={_bodyVertCount}).";
            return false;
        }
        _undoStack.Push(CaptureSparseDeltas());
        _redoStack.Clear();
        if (matchesBody && (!matchesHead || TargetMode == SculptTargetMode.BodyOnly))
        {
            for (int i = 0; i < _bodyVertCount; i++)
            {
                if (EffectiveLockNeckSeam && _bodySeamLocked[i]) _bodyDeltas[i] = Vector3.zero;
                else
                {
                    Vector3 md = Plugin.BodyMorphs != null ? Plugin.BodyMorphs.GetMorphDelta(_bodyMeshName, i) : Vector3.zero;
                    _bodyDeltas[i] = imported[i] - _bodyBasePositions[i] - md;
                }
            }
            _bodyDirty = true;
            message = $"Imported {imported.Length} body vertices from {System.IO.Path.GetFileName(filePath)}.";
        }
        else
        {
            // Exported OBJs contain the COMPOSED head (base + sculpt + parametric face sliders). Subtract the live face-slider
            // deltas so the round trip is lossless; otherwise the face sliders were baked into the sculpt AND applied again.
            for (int i = 0; i < _vertexCount; i++)
            {
                if (EffectiveLockNeckSeam && _neckLocked[i]) _deltas[i] = Vector3.zero;
                else
                {
                    Vector3 fd = Plugin.FaceMorphs != null ? Plugin.FaceMorphs.GetMorphDelta(_activeMeshName, i) : Vector3.zero;
                    _deltas[i] = imported[i] - _basePositions[i] - fd;
                }
            }
            message = $"Imported {imported.Length} head vertices from {System.IO.Path.GetFileName(filePath)}.";
        }
        RebuildPositionsNormalsAndUpload();
        UpdateSkinnedWorldMesh();
        SyncDeltasToActiveState();
        return true;
    }

    private SculptUndoSnapshot CaptureSparseDeltas()
    {
        var head = new Dictionary<int, Vector3>();
        for (int i = 0; i < _vertexCount; i++)
        {
            if (_deltas[i].sqrMagnitude > 1e-10f)
                head[i] = _deltas[i];
        }
        Dictionary<int, Vector3> body = null;
        if (_bodyDeltas != null && _bodyVertCount > 0)
        {
            body = new Dictionary<int, Vector3>();
            for (int i = 0; i < _bodyVertCount; i++)
            {
                if (_bodyDeltas[i].sqrMagnitude > 1e-10f)
                    body[i] = _bodyDeltas[i];
            }
        }
        return new SculptUndoSnapshot { HeadDeltas = head, BodyDeltas = body };
    }

    private void RestoreSparseDeltas(SculptUndoSnapshot snap)
    {
        Array.Clear(_deltas, 0, _vertexCount);
        if (snap?.HeadDeltas != null)
        {
            foreach (var kv in snap.HeadDeltas)
            {
                if (kv.Key >= 0 && kv.Key < _vertexCount)
                    _deltas[kv.Key] = kv.Value;
            }
        }
        if (_bodyDeltas != null && _bodyVertCount > 0)
        {
            Array.Clear(_bodyDeltas, 0, _bodyVertCount);
            if (snap?.BodyDeltas != null)
            {
                foreach (var kv in snap.BodyDeltas)
                {
                    if (kv.Key >= 0 && kv.Key < _bodyVertCount)
                        _bodyDeltas[kv.Key] = kv.Value;
                }
            }
            _bodyDirty = true;
        }
    }

    public void OnRenderObject()
    {
        if (!SculptModeActive || !Plugin.NativeUI.IsOpen || _skinnedWorldPositions == null) return;
        if (!ShowWireframe && !ShowMask) return;

        EnsureGlMaterial();
        _glLineMat.SetPass(0);

        GL.PushMatrix();
        GL.MultMatrix(Matrix4x4.identity);

        // 1. Optional wireframe overlay in exact skinned world space
        if (ShowWireframe)
        {
            GL.Begin(GL.LINES);
            GL.Color(new Color(0.85f, 0.83f, 0.78f, 0.16f));
            int triCount = _indices.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 a = _skinnedWorldPositions[_indices[t * 3]];
                Vector3 b = _skinnedWorldPositions[_indices[t * 3 + 1]];
                Vector3 c = _skinnedWorldPositions[_indices[t * 3 + 2]];
                GL.Vertex(a); GL.Vertex(b);
                GL.Vertex(b); GL.Vertex(c);
                GL.Vertex(c); GL.Vertex(a);
            }
            GL.End();
        }

        // 2. Masked vertices indicator in exact skinned world space
        if (ShowMask && _hasAnyMasked)
        {
            int hbc = _skinBones != null ? _skinBones.Length : 0;
            GL.Begin(GL.LINES);
            GL.Color(new Color(0.95f, 0.45f, 0.18f, 0.80f));
            for (int i = 0; i < _vertexCount; i++)
            {
                if (_mask[i] < 0.05f) continue;
                Vector3 wp = _skinnedWorldPositions[i];
                Vector3 wn = (hbc > 0 ? ComputeHeadWorldNormal(i, hbc) : _currentNormals[i]) * 0.0025f;
                GL.Vertex(wp);
                GL.Vertex(wp + wn);
            }
            GL.End();
        }

        GL.PopMatrix();
    }

    private void EnsureGlMaterial()
    {
        if (_glLineMat != null) return;
        var shader = Shader.Find("Hidden/Internal-Colored");
        _glLineMat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _glLineMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        _glLineMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        _glLineMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        _glLineMat.SetInt("_ZWrite", 0);
    }
}
