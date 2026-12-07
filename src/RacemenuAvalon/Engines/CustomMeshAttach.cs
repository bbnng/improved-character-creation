using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.Kandra;
using Awaken.Kandra.Data;
using Awaken.Kandra.Managers;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Character.Features.Config;
using HarmonyLib;
using RacemenuAvalon.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace RacemenuAvalon.Engines;

/// <summary>Kandra head mesh bound to its rig: bind-space geometry + the Head bone's bind pose.</summary>
public sealed class HeadBinding
{
    public HeadReference Ref;
    public KandraMesh Mesh;
    public string MeshName;
    public ushort[] UsedBones;      // bind slot -> rig bone index
    public int HeadRigIndex = -1;
    public Matrix4x4 HeadBindPose = Matrix4x4.identity; // model (bind) space -> Head bone local space
}

/// <summary>Loads (and caches per KandraMesh) the analysed head / body geometry used for fitting, conforming and tiles.</summary>
public static class HeadBindingCache
{
    private static readonly Dictionary<KandraMesh, HeadBinding> HeadCache = new Dictionary<KandraMesh, HeadBinding>();
    private static readonly Dictionary<KandraMesh, HeadReference> BodyCache = new Dictionary<KandraMesh, HeadReference>();

    /// <summary>Drops the cached geometry of a mesh (a released MeshIsolation copy) and of any destroyed mesh.</summary>
    public static void Forget(int meshInstanceId)
    {
        ForgetIn(HeadCache, meshInstanceId);
        ForgetIn(BodyCache, meshInstanceId);
    }

    private static void ForgetIn<T>(Dictionary<KandraMesh, T> cache, int meshInstanceId)
    {
        if (cache.Count == 0) return;
        List<KandraMesh> drop = null;
        foreach (var key in cache.Keys)
        {
            if (key == null || key.GetInstanceID() == meshInstanceId)
                (drop ??= new List<KandraMesh>()).Add(key);
        }
        if (drop == null) return;
        foreach (var key in drop) cache.Remove(key);
    }

    public static Matrix4x4 ToMatrix(in float3x4 m)
    {
        var r = Matrix4x4.identity;
        r.SetColumn(0, new Vector4(m.c0.x, m.c0.y, m.c0.z, 0f));
        r.SetColumn(1, new Vector4(m.c1.x, m.c1.y, m.c1.z, 0f));
        r.SetColumn(2, new Vector4(m.c2.x, m.c2.y, m.c2.z, 0f));
        r.SetColumn(3, new Vector4(m.c3.x, m.c3.y, m.c3.z, 1f));
        return r;
    }

    public static HeadBinding Get(TargetContext ctx)
    {
        var head = ctx?.FindHeadRenderer();
        var mesh = head?.rendererData.mesh;
        if (mesh == null) return null;
        if (HeadCache.TryGetValue(mesh, out var cached) && cached != null) return cached;
        var b = Load(ctx, head);
        if (b != null) HeadCache[mesh] = b;
        return b;
    }

    public static HeadReference GetBody(TargetContext ctx, HeadReference headRef)
    {
        if (ctx == null || !ctx.IsValid) return null;
        KandraRenderer body = null;
        var head = ctx.FindHeadRenderer();
        foreach (var r in ctx.FindRenderersByMarker(RendererMarkerMaterialType.Body))
        {
            if (r != null && r != head && r.rendererData.mesh != null) { body = r; break; }
        }
        var mesh = body?.rendererData.mesh;
        if (mesh == null) return null;
        if (BodyCache.TryGetValue(mesh, out var cached) && cached != null) return cached;
        var data = ReadGeometry(body, null, out _, out _);
        if (data == null) return null;
        data.ForwardSign = headRef != null ? headRef.ForwardSign : 1f;
        HeadFit.Bounds(data.Positions, out data.SkinMin, out data.SkinMax);
        data.SkinCenter = (data.SkinMin + data.SkinMax) * 0.5f;
        BodyCache[mesh] = data;
        return data;
    }

    private static HeadReference ReadGeometry(KandraRenderer r, TargetContext ctx, out ushort[] usedBones, out float3x4[] bindposes)
    {
        usedBones = null;
        bindposes = null;
        var mgr = KandraRendererManager.Instance;
        var mesh = r?.rendererData.mesh;
        if (mgr?.StreamingManager == null || mesh == null) return null;
        var data = KandraMeshBlob.Load(mesh);
        if (data == null) return null;
        int vc = mesh.vertexCount;
        var hr = new HeadReference
        {
            MeshName = mesh.Name,
            Positions = new Vector3[vc],
            Normals = new Vector3[vc],
            Uvs = new Vector2[vc],
            Kinds = new byte[vc],
            Indices = new int[data.Indices.Length]
        };
        for (int i = 0; i < vc; i++)
        {
            CompressedVertex cv = data.Vertices[i];
            Vector3 p = cv.Pos(), n = cv.Nrm();
            hr.Positions[i] = new Vector3(p.x, p.y, p.z);
            hr.Normals[i] = new Vector3(n.x, n.y, n.z).normalized;
            Vector2 uv = data.Additional[i].Uv();
            hr.Uvs[i] = new Vector2(uv.x, uv.y);
        }
        for (uint i = 0; i < data.Indices.Length; i++) hr.Indices[i] = data.Indices[i];

        int bpCount = mesh.bindposesCount;
        var used = r.rendererData.bones;
        int bc = used != null ? Mathf.Min(bpCount, used.Length) : 0;
        usedBones = new ushort[bc];
        bindposes = new float3x4[bc];
        for (int b = 0; b < bc; b++) { usedBones[b] = used[b]; bindposes[b] = data.BindPoses[b]; }

        // Classify head submeshes (eyes / brows / lashes / teeth) exactly like the face slider engine does
        if (ctx != null && mesh.submeshes != null)
        {
            var mats = r.rendererData.RenderingMaterials ?? r.rendererData.materials;
            var subKinds = new byte[mesh.submeshes.Length];
            for (int s = 0; s < subKinds.Length; s++)
            {
                string mn = (mats != null && s < mats.Length && mats[s] != null) ? mats[s].name.ToLowerInvariant() : "";
                if (mn.Contains("lash") || mn.Contains("occlusion") || mn.Contains("tearline") || mn.Contains("tear_line")) subKinds[s] = HeadReference.KindLash;
                else if (mn.Contains("brow")) subKinds[s] = HeadReference.KindBrow;
                else if (mn.Contains("eye") || mn.Contains("cornea") || mn.Contains("sclera")) subKinds[s] = HeadReference.KindEye;
                else if (mn.Contains("teeth") || mn.Contains("tooth") || mn.Contains("tongue") || mn.Contains("mouth") || mn.Contains("oral")) subKinds[s] = HeadReference.KindTeeth;
            }
            if (ctx.Markers?.KandraMarkers != null)
            {
                foreach (var mk in ctx.Markers.KandraMarkers)
                {
                    if (mk.Renderer != r || mk.Index < 0 || mk.Index >= subKinds.Length) continue;
                    if ((mk.MaterialType & RendererMarkerMaterialType.Eyes) != 0) subKinds[mk.Index] = HeadReference.KindEye;
                    else if ((mk.MaterialType & RendererMarkerMaterialType.Eyebrows) != 0) subKinds[mk.Index] = HeadReference.KindBrow;
                }
            }
            for (int s = 0; s < mesh.submeshes.Length; s++)
            {
                if (subKinds[s] == HeadReference.KindSkin) continue;
                uint start = mesh.submeshes[s].indexStart;
                uint end = Math.Min((uint)hr.Indices.Length, start + mesh.submeshes[s].indexCount);
                for (uint idx = start; idx < end; idx++)
                {
                    int vi = hr.Indices[idx];
                    if (vi < vc) hr.Kinds[vi] = subKinds[s];
                }
            }
        }
        return hr;
    }

    private static HeadBinding Load(TargetContext ctx, KandraRenderer head)
    {
        try
        {
            var hr = ReadGeometry(head, ctx, out var usedBones, out var bindposes);
            if (hr == null) return null;
            hr.Analyze();
            var b = new HeadBinding { Ref = hr, Mesh = head.rendererData.mesh, MeshName = hr.MeshName, UsedBones = usedBones };

            // Head bone bind slot (fallback: slot with the most vertex weight like the face slider engine)
            var rig = head.rendererData.rig;
            int slot = -1;
            for (int s = 0; s < usedBones.Length; s++)
            {
                int ri = usedBones[s];
                string bn = (rig?.boneNames != null && ri < rig.boneNames.Length) ? rig.boneNames[ri].ToString().ToLowerInvariant()
                    : (rig?.bones != null && ri < rig.bones.Length && rig.bones[ri] != null ? rig.bones[ri].name.ToLowerInvariant() : "");
                if (bn == "head" || bn.EndsWith(":head") || bn.EndsWith("_head")) { slot = s; break; }
            }
            if (slot < 0 && usedBones.Length > 0) slot = 0;
            if (slot >= 0)
            {
                b.HeadRigIndex = usedBones[slot];
                b.HeadBindPose = ToMatrix(in bindposes[slot]);
            }
            Plugin.Log.LogInfo($"[Assets] Head binding '{hr.MeshName}': {hr.Positions.Length} verts, fwd={hr.ForwardSign:+0;-0}, skullTop={hr.SkullTopY:F3}, chin={hr.ChinY:F3}, headBone={b.HeadRigIndex}.");
            return b;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Head binding failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Position deltas of the given head vertices for every blendshape (null entries = shape never touches them).</summary>
    public static Vector3[][] ReadBlendshapeDeltas(KandraMesh mesh, int[] headIdx)
    {
        try
        {
            var mgr = KandraRendererManager.Instance;
            int bsCount = mesh?.blendshapesNames?.Length ?? 0;
            if (mgr?.StreamingManager == null || bsCount == 0 || headIdx == null) return Array.Empty<Vector3[]>();
            var blob = KandraMeshBlob.Load(mesh, withBlendshapes: true);
            if (blob == null) return Array.Empty<Vector3[]>();
            var result = new Vector3[bsCount][];
            var bsArray = blob.Blendshapes ?? Array.Empty<PackedBlendshapeDatum[]>();
            try
            {
                for (uint s = 0; s < bsArray.Length && s < bsCount; s++)
                {
                    var bsData = bsArray[s];
                    Vector3[] arr = null;
                    for (int a = 0; a < headIdx.Length; a++)
                    {
                        int v = headIdx[a];
                        if (v < 0 || v >= bsData.Length) continue;
                        PackedBlendshapeDatum d = bsData[v];
                        Vector3 delta = KandraMeshBlob.DecodeDelta(d);
                        if (delta.x == 0f && delta.y == 0f && delta.z == 0f) continue;
                        arr ??= new Vector3[headIdx.Length];
                        arr[a] = new Vector3(delta.x, delta.y, delta.z);
                    }
                    result[s] = arr;
                }
            }
            finally
            {
                // managed copy: nothing to dispose
            }
            return result;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Blendshape read failed: {ex.Message}");
            return Array.Empty<Vector3[]>();
        }
    }

    public static void Clear()
    {
        HeadCache.Clear();
        BodyCache.Clear();
    }
}

/// <summary>
/// Builds native-looking materials for custom hair / beard meshes. Preferred: a clone of the game's own
/// <c>TG/Character/RealHair</c> material (verified: the shipped shader keeps non-<c>KANDRA_SKINNING</c> variants for every
/// pass incl. alpha-test + double-sided), so Hair/Beard Color and all dye channels drive it natively.
/// Fallback: HDRP/Lit with alpha clipping.
/// </summary>
public static class HairMaterialFactory
{
    public const string RealHairShader = "TG/Character/RealHair";
    private static Material _template;
    private static int _templateRank = -1; // 2 = vanilla hair FirstPass, 1 = other vanilla hair, 0 = eyebrow shell

    private static readonly int DiffuseMap = Shader.PropertyToID("_DiffuseMap");
    private static readonly int SpecularMap = Shader.PropertyToID("_SpecularMap");
    private static readonly int NormalMap = Shader.PropertyToID("_NormalMap");
    private static readonly int MaskMap = Shader.PropertyToID("_MaskMap");
    private static readonly int FlowMap = Shader.PropertyToID("_FlowMap");
    private static readonly int RootMap = Shader.PropertyToID("_RootMap");
    private static readonly int IdMap = Shader.PropertyToID("_IDMap");
    private static readonly int DiffuseTiling = Shader.PropertyToID("_Diffuse_Tiling");
    private static readonly int DiffuseOffset = Shader.PropertyToID("_Diffuse_Offset");
    private static readonly int BaseColorMap = Shader.PropertyToID("_BaseColorMap");
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

    private static Texture2D _flatNormal, _neutralMask, _neutralFlow, _neutralId;

    public static bool HasNativeTemplate => _template != null;

    public static void DisableKandraKeyword(Material m)
    {
        if (m == null || m.shader == null) return;
        try
        {
            if (Array.IndexOf(m.shader.keywordSpace.keywordNames, "KANDRA_SKINNING") >= 0)
                m.DisableKeyword("KANDRA_SKINNING");
        }
        catch { }
    }

    public static void TryCapture(Material m, bool isEyebrowShell)
    {
        if (m == null || m.shader == null || m.shader.name != RealHairShader) return;
        string ln = (m.name ?? "").ToLowerInvariant();
        int rank = isEyebrowShell || ln.Contains("brow") ? 0 : (ln.Contains("firstpass") ? 2 : 1);
        if (rank <= _templateRank && _template != null) return;
        var clone = new Material(m) { name = "RM_HairTemplate", hideFlags = HideFlags.HideAndDontSave };
        DisableKandraKeyword(clone);
        if (_template != null) UnityEngine.Object.Destroy(_template);
        _template = clone;
        _templateRank = rank;
    }

    /// <summary>Grabs a hair material template from whatever vanilla hair / beard / eyebrow the character wears right now.</summary>
    public static void CaptureFromTarget(TargetContext ctx)
    {
        if (ctx == null || !ctx.IsValid || _templateRank >= 2) return;
        try
        {
            foreach (var hc in ctx.RootObject.GetComponentsInChildren<HairController>(true))
            {
                var kr = hc != null ? hc.GetComponentInChildren<KandraRenderer>(true) : null;
                var mats = kr?.rendererData.materials;
                if (mats == null) continue;
                foreach (var m in mats) TryCapture(m, false);
            }
            if (_template == null)
            {
                foreach (var (_, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyebrows))
                {
                    TryCapture(mat, true);
                    if (_template != null) break;
                }
            }
        }
        catch { }
    }

    private static Texture2D Solid(ref Texture2D cache, Color32 c, string name)
    {
        if (cache != null) return cache;
        cache = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat };
        var px = new Color32[16];
        for (int i = 0; i < 16; i++) px[i] = c;
        cache.SetPixels32(px);
        cache.Apply(false, true);
        return cache;
    }

    public static Texture2D FlatNormal => Solid(ref _flatNormal, new Color32(128, 128, 255, 255), "RM_FlatNormal");

    /// <summary>"auto" | "hair" (native RealHair clone) | "lit" (HDRP/Lit).</summary>
    public static Material Create(string mode, Texture diffuse, Texture normal, Texture mask, Texture flow, Texture root, Texture id, out bool isNative)
    {
        isNative = false;
        Material mat = null;
        mode = (mode ?? "auto").ToLowerInvariant();
        if (mode != "lit")
        {
            if (_template != null)
            {
                mat = new Material(_template);
                if (_templateRank == 0)
                {
                    // Eyebrow shell -> strand hair look (values of the vanilla FirstPass opaque alpha-clip hair material)
                    SetF(mat, "_SurfaceType", 0f); SetF(mat, "_AlphaCutoffEnable", 1f);
                    mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT"); mat.EnableKeyword("_ALPHATEST_ON");
                    SetF(mat, "_DiffuseStrength", 1f); SetF(mat, "_SpecularMultiplier", 0.075f); SetF(mat, "_ShadowClip", 0.1f);
                    SetF(mat, "_AlphaClip", 0.1f); SetF(mat, "_NormalStrength", 0.5f); SetF(mat, "_RootColorStrength", 0.8f);
                    SetF(mat, "_HighlightAStrength", 1f); SetF(mat, "_HighlightBStrength", 1f); SetF(mat, "_SmoothnessMax", 1f);
                }
            }
            else
            {
                var sh = Shader.Find(RealHairShader);
                if (sh != null)
                {
                    mat = new Material(sh);
                    SetF(mat, "_SurfaceType", 0f); SetF(mat, "_AlphaCutoffEnable", 1f); SetF(mat, "_AlphaClip", 0.1f);
                    mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT"); mat.EnableKeyword("_ALPHATEST_ON");
                }
            }
        }

        if (mat != null)
        {
            isNative = true;
            mat.name = "RM_CustomHair";
            DisableKandraKeyword(mat);
            if (mat.HasProperty(DiffuseTiling)) mat.SetVector(DiffuseTiling, new Vector4(1f, 1f, 0f, 0f));
            if (mat.HasProperty(DiffuseOffset)) mat.SetVector(DiffuseOffset, Vector4.zero);
            // No strand texture: solid, fully opaque strands (the template's own card texture would not match the UVs)
            SetT(mat, DiffuseMap, diffuse != null ? diffuse : Texture2D.whiteTexture);
            SetT(mat, SpecularMap, diffuse != null ? diffuse : Texture2D.whiteTexture);
            SetT(mat, NormalMap, normal != null ? normal : FlatNormal);
            SetT(mat, MaskMap, mask != null ? mask : Solid(ref _neutralMask, new Color32(171, 220, 203, 93), "RM_HairMaskNeutral"));
            SetT(mat, FlowMap, flow != null ? flow : Solid(ref _neutralFlow, new Color32(171, 88, 171, 255), "RM_HairFlowNeutral"));
            SetT(mat, RootMap, root);
            SetT(mat, IdMap, id != null ? id : Solid(ref _neutralId, new Color32(153, 153, 153, 255), "RM_HairIdNeutral"));
            // Cards from arbitrary DCC exports: render both faces so nothing is inside-out
            SetF(mat, "_DoubleSidedEnable", 1f); SetF(mat, "_CullMode", 0f); SetF(mat, "_CullModeForward", 0f);
            mat.EnableKeyword("_DOUBLESIDED_ON");
        }
        else
        {
            var lit = Shader.Find("HDRP/Lit");
            if (lit == null) return null;
            mat = new Material(lit) { name = "RM_CustomHairLit" };
            SetT(mat, BaseColorMap, diffuse);
            if (normal != null) { SetT(mat, NormalMap, normal); mat.EnableKeyword("_NORMALMAP"); }
            SetF(mat, "_AlphaCutoffEnable", 1f); SetF(mat, "_AlphaCutoff", 0.35f); mat.EnableKeyword("_ALPHATEST_ON");
            SetF(mat, "_DoubleSidedEnable", 1f); SetF(mat, "_CullMode", 0f); SetF(mat, "_CullModeForward", 0f); mat.EnableKeyword("_DOUBLESIDED_ON");
            SetF(mat, "_Smoothness", 0.35f);
            if (mat.HasProperty(BaseColor)) mat.SetColor(BaseColor, new Color(0.28f, 0.19f, 0.12f, 1f));
        }
        try { HDMaterial.ValidateMaterial(mat); } catch { }
        DisableKandraKeyword(mat);
        return mat;
    }

    private static void SetF(Material m, string p, float v) { if (m.HasProperty(p)) m.SetFloat(p, v); }
    private static void SetT(Material m, int p, Texture t) { if (m.HasProperty(p)) m.SetTexture(p, t); }

    private static FieldInfo _fHairConfig, _fBeardConfig;

    /// <summary>Hair colour config the character's vanilla hair / beard currently uses (null if none).</summary>
    public static HairConfig GetVanillaHairConfig(BodyFeatures features, bool isBeard)
    {
        if (features == null) return null;
        try
        {
            _fHairConfig ??= RuntimeCompat.Field(typeof(BodyFeatures), "_hairConfig");
            _fBeardConfig ??= RuntimeCompat.Field(typeof(BodyFeatures), "_beardConfig");
            var cfg = (isBeard ? _fBeardConfig : _fHairConfig)?.GetValue(features) as HairConfig;
            if (cfg == null && isBeard) cfg = _fHairConfig?.GetValue(features) as HairConfig;
            return cfg;
        }
        catch { return null; }
    }
}

/// <summary>
/// Drives a custom hair / beard: renders it in the head mesh's bind space with exactly the matrix Kandra skins the head
/// with (Head bone x bind pose, incl. RaceMenu's injected height / head-scale bone matrices), mirrors the head's
/// visibility (first person, helmets / hoods via the game's cover flags) and conforms the vertices to head-shape
/// blendshapes, face sliders and sculpts through skin anchors.
/// </summary>
public sealed class RmCustomMeshFollower : MonoBehaviour
{
#if IL2CPP
    public RmCustomMeshFollower(System.IntPtr ptr) : base(ptr) { }
#endif
    public sealed class Part
    {
        public MeshFilter Filter;
        public Renderer Renderer;
        public Mesh Instance;          // owned copy (conformed); null when the source mesh is not readable
        public Vector3[] BaseVerts;    // bind space after fitting
        public int[] VAnchor;          // K per vertex (index into AnchorHeadIdx, -1 = none)
        public float[] VWeight;
        public Vector3[] Scratch;
    }

    public string AssetId;
    public bool IsBeard;
    public KandraRig Rig;
    public Transform HeadBone;
    public int HeadRigIndex = -1;
    public Matrix4x4 BindPose = Matrix4x4.identity;
    public KandraRenderer HeadRenderer;
    public BodyFeatures Features;
    public CoverType CoverType = CoverType.ShortHair;
    public string HeadMeshName;
    public readonly List<Part> Parts = new List<Part>();
    public readonly List<Material> OwnedMaterials = new List<Material>();
    public readonly List<UnityEngine.Object> OwnedObjects = new List<UnityEngine.Object>();

    // Conformation data (shared by all parts)
    public int[] AnchorHeadIdx = Array.Empty<int>();
    public Vector3[][] AnchorBsDeltas = Array.Empty<Vector3[]>();
    private Vector3[] _anchorDisp = Array.Empty<Vector3>();
    private Vector3[] _anchorDispPrev = Array.Empty<Vector3>();
    private bool _conformDirty = true;
    private int _frame;
    private bool _hidden;
    private static AccessTools.FieldRef<BodyFeatures, CoverType> _refCover;
    private static bool _coverRefResolved;

    public bool CanConform => AnchorHeadIdx.Length > 0;

    public void MarkConformDirty() => _conformDirty = true;

    // The character (hero or customized NPC) whose bones / face sliders / sculpts this follower must track
    private CharacterSession _owner;
    private int _ownerCheckedFrame = -1000;

    private CharacterSession OwnerSession()
    {
        if (_owner == null || _owner.Disposed || _frame - _ownerCheckedFrame > 60)
        {
            _ownerCheckedFrame = _frame;
            CharacterSession npc = null;
            try { npc = Features != null ? Plugin.NpcAddon?.SessionFor(Features) : null; } catch { }
            _owner = npc ?? Plugin.HeroSession;
        }
        return _owner;
    }

    private void LateUpdate()
    {
        try
        {
            if (HeadBone == null) { Destroy(gameObject); return; }
            using var frame = CharacterScope.Push(OwnerSession());
            DriveTransform();
            _frame++;
            if ((_frame & 7) == 0 || _conformDirty) UpdateVisibility();
            bool menuOpen = Plugin.NativeUI != null && Plugin.NativeUI.IsAttached;
            if (CanConform && (_conformDirty || menuOpen || (_frame % 30) == 0))
                Conform();
        }
        catch (Exception ex)
        {
            if ((_frame % 600) == 1) Plugin.Log.LogWarning($"[Assets] Follower: {ex.Message}");
        }
    }

    private void DriveTransform()
    {
        Matrix4x4 boneW;
        if (Rig != null && HeadRigIndex >= 0 && Plugin.Bones != null && Plugin.Bones.HasActiveOverrides && Plugin.Bones.IsDrivingRig(Rig))
            boneW = HeadBindingCache.ToMatrix(Plugin.Bones.ComputeFinalBoneMatrix(Rig, HeadRigIndex));
        else
            boneW = HeadBone.localToWorldMatrix;
        Matrix4x4 local = HeadBone.worldToLocalMatrix * (boneW * BindPose);
        Vector3 pos = local.GetColumn(3);
        Vector3 cx = local.GetColumn(0), cy = local.GetColumn(1), cz = local.GetColumn(2);
        Vector3 scale = new Vector3(cx.magnitude, cy.magnitude, cz.magnitude);
        if (Vector3.Dot(Vector3.Cross(cx, cy), cz) < 0f) scale.x = -scale.x;
        Quaternion rot = (cz.sqrMagnitude > 1e-12f && cy.sqrMagnitude > 1e-12f) ? Quaternion.LookRotation(cz, cy) : Quaternion.identity;
        var t = transform;
        t.localPosition = pos;
        t.localRotation = rot;
        t.localScale = scale;
    }

    private void UpdateVisibility()
    {
        bool visible = true;
        if (HeadRenderer != null)
            visible = HeadRenderer.enabled && HeadRenderer.gameObject.activeInHierarchy;
        if (visible && Features != null && CoverType != CoverType.None)
        {
#if IL2CPP
            {
                CoverType cover = Features._aggregatedCover; // interop property over the private field
#else
            if (!_coverRefResolved)
            {
                _coverRefResolved = true;
                try { _refCover = AccessTools.FieldRefAccess<BodyFeatures, CoverType>("_aggregatedCover"); } catch { }
            }
            if (_refCover != null)
            {
                CoverType cover = _refCover(Features);
#endif
                if (cover != CoverType.None && (CoverType | cover) == cover)
                    visible = false;
            }
        }
        ShadowCastingMode shadows = ShadowCastingMode.On;
        uint layers = 0;
        int unityLayer = -1;
        if (HeadRenderer != null)
        {
            shadows = HeadRenderer.rendererData.filteringSettings.shadowCastingMode;
            layers = HeadRenderer.rendererData.filteringSettings.renderingLayersMask;
            unityLayer = HeadRenderer.gameObject.layer;
        }
        foreach (var p in Parts)
        {
            if (p.Renderer == null) continue;
            if (p.Renderer.enabled != visible) p.Renderer.enabled = visible;
            p.Renderer.shadowCastingMode = shadows;
            if (layers != 0) p.Renderer.renderingLayerMask = layers;
            if (unityLayer >= 0 && p.Renderer.gameObject.layer != unityLayer) p.Renderer.gameObject.layer = unityLayer;
        }
        _hidden = !visible;
    }

    private void Conform()
    {
        int na = AnchorHeadIdx.Length;
        if (_anchorDisp.Length != na) { _anchorDisp = new Vector3[na]; _anchorDispPrev = new Vector3[na]; _conformDirty = true; }
        for (int a = 0; a < na; a++) _anchorDisp[a] = Vector3.zero;

        // 1. Head-shape / morph blendshapes (weights live on the head renderer)
        if (HeadRenderer != null && AnchorBsDeltas.Length > 0)
        {
            unsafe
            {
                if (KandraMeshBlob.TryGetBlendshapeWeights(HeadRenderer, out float* wPtr, out int wLen))
                {
                    int n = Mathf.Min(AnchorBsDeltas.Length, wLen);
                    for (int s = 0; s < n; s++)
                    {
                        float w = wPtr[s];
                        var d = AnchorBsDeltas[s];
                        if (d == null || Mathf.Abs(w) <= 1e-4f) continue;
                        for (int a = 0; a < na; a++) _anchorDisp[a] += d[a] * w;
                    }
                }
            }
        }
        // 2. Face sliders
        var fm = Plugin.FaceMorphs?.GetMorphDeltas(HeadMeshName);
        if (fm != null)
            for (int a = 0; a < na; a++) { int v = AnchorHeadIdx[a]; if (v < fm.Length) _anchorDisp[a] += fm[v]; }
        // 3. Sculpts (live sculptor arrays while bound, otherwise the saved sparse deltas)
        var sd = Plugin.Sculpt?.GetHeadSculptDeltas(HeadMeshName);
        if (sd != null)
        {
            for (int a = 0; a < na; a++) { int v = AnchorHeadIdx[a]; if (v < sd.Length) _anchorDisp[a] += sd[v]; }
        }
        else if (Plugin.ActiveState?.Sculpts != null && Plugin.ActiveState.Sculpts.TryGetValue(HeadMeshName ?? "", out var saved) && saved?.VertexDeltas != null && saved.VertexDeltas.Count > 0)
        {
            for (int a = 0; a < na; a++)
                if (saved.VertexDeltas.TryGetValue(AnchorHeadIdx[a], out var dv)) _anchorDisp[a] += (Vector3)dv;
        }

        bool changed = _conformDirty;
        if (!changed)
        {
            for (int a = 0; a < na; a++)
            {
                if ((_anchorDisp[a] - _anchorDispPrev[a]).sqrMagnitude > 1e-10f) { changed = true; break; }
            }
        }
        if (!changed) return;
        Array.Copy(_anchorDisp, _anchorDispPrev, na);
        _conformDirty = false;

        foreach (var p in Parts)
        {
            if (p.Instance == null || p.BaseVerts == null || p.VAnchor == null) continue;
            int vc = p.BaseVerts.Length;
            p.Scratch ??= new Vector3[vc];
            for (int i = 0; i < vc; i++)
            {
                Vector3 v = p.BaseVerts[i];
                int k0 = i * 3;
                for (int k = 0; k < 3; k++)
                {
                    int a = p.VAnchor[k0 + k];
                    if (a >= 0) v += _anchorDisp[a] * p.VWeight[k0 + k];
                }
                p.Scratch[i] = v;
            }
            p.Instance.SetVertices(p.Scratch);
            p.Instance.RecalculateBounds();
        }
    }

    public IEnumerable<Material> Materials
    {
        get
        {
            foreach (var p in Parts)
            {
                if (p.Renderer == null) continue;
                foreach (var m in p.Renderer.sharedMaterials)
                    if (m != null) yield return m;
            }
        }
    }

    private void OnDestroy()
    {
        foreach (var p in Parts)
            if (p.Instance != null) Destroy(p.Instance);
        foreach (var m in OwnedMaterials)
            if (m != null) Destroy(m);
        foreach (var o in OwnedObjects)
            if (o != null) Destroy(o);
        Parts.Clear();
        OwnedMaterials.Clear();
        OwnedObjects.Clear();
    }
}
