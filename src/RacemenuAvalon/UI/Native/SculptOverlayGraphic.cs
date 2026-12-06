using System;
using RacemenuAvalon.Engines;
using UnityEngine;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Isolated uGUI mesh overlay rendered on its own child Canvas so it never triggers main Canvas rebuilds.
/// Works in Unity 6 HDRP (where OnRenderObject / GL lines are ignored) and draws only:
///   1. Wireframe overlay (visible edges of the morphed + sculpted head/body).
///   2. Mask shading (ZBrush-style dark tint on masked triangles).
/// Visibility is resolved on the CPU: screen-space back-face culling plus a small software depth buffer built from
/// the sculpt meshes themselves, so hidden surfaces (inner mouth, nostrils, the far side of the head) are never drawn
/// on top of the visible skin. The mesh is only rebuilt when the camera, skinned geometry, mask, or toggles change.
/// (Brush circles and the symmetry ring are separate Images.)
/// </summary>
public sealed class SculptOverlayGraphic : MaskableGraphic
{
#if IL2CPP
    public SculptOverlayGraphic(System.IntPtr ptr) : base(ptr) { }
#endif
    public Camera CanvasCamera;

    private const int MaxUiVerts = 64000;
    private const int DepthBufferWidth = 320;
    private const float MaskThreshold = 0.02f;
    private static readonly Color32 MaskColor = new Color32(24, 21, 19, 255);
    private const float MaskMaxAlpha = 150f;
    private static readonly Color32 WireColor = new Color32(226, 220, 208, 68);

    private sealed class MeshCache
    {
        public float[] U, V, W;       // normalized viewport coords (0..1) + view depth (clip w)
        public int[] FrontStamp;      // == frame stamp when the vertex touches a front-facing triangle
        public int[] VisStamp;        // == frame stamp once visibility was evaluated
        public bool[] Visible;
        public int[] EmitStamp;       // == frame stamp once emitted into the VertexHelper
        public int[] EmitIndex;

        public int[] MaskedTris = Array.Empty<int>();
        public int MaskedTriCount;
        public int MaskVersion = int.MinValue;
        public ushort[] IndicesRef;
        public float[] MaskRef;

        public void Ensure(int vc)
        {
            if (U != null && U.Length >= vc) return;
            U = new float[vc]; V = new float[vc]; W = new float[vc];
            FrontStamp = new int[vc]; VisStamp = new int[vc]; Visible = new bool[vc];
            EmitStamp = new int[vc]; EmitIndex = new int[vc];
        }
    }

    private readonly MeshCache _head = new MeshCache();
    private readonly MeshCache _body = new MeshCache();

    private float[] _depth;
    private int _dw, _dh;
    private int _stamp;

    // Change detection: rebuild only when something visible actually changed.
    private bool _forceRebuild = true;
    private int _lastGeomVer, _lastMaskVer, _lastFlags;
    private Matrix4x4 _lastVP;
    private Rect _lastPixelRect, _lastLocalRect;

#if IL2CPP
    public override void Awake() // interop exposes these as public
#else
    protected override void Awake()
#endif
    {
#if !IL2CPP
        base.Awake(); // IL2CPP: the interop base call dispatches virtually back into this override (stack overflow); UIBehaviour.Awake is empty anyway
#endif
        raycastTarget = false;
    }

    /// <summary>Unconditionally rebuilds the overlay on the next canvas update.</summary>
    public void RefreshOverlay()
    {
        _forceRebuild = true;
        SetVerticesDirty();
    }

    /// <summary>Rebuilds only if the camera, geometry, mask, or display toggles changed since the last build.</summary>
    public void RefreshOverlayIfChanged(SculptEngine sc)
    {
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (sc == null || cam == null) return;

        Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix;
        Rect pr = cam.pixelRect;
        Rect lr = rectTransform.rect;
        int flags = (sc.ShowWireframe ? 1 : 0) | (sc.ShowMask ? 2 : 0) | (sc.HasAnyMaskedVertices ? 4 : 0) |
                    (sc.CanSculptHead ? 8 : 0) | (sc.CanSculptBody ? 16 : 0);

        if (!_forceRebuild &&
            sc.GeometryVersion == _lastGeomVer &&
            sc.MaskVersion == _lastMaskVer &&
            flags == _lastFlags &&
            vp == _lastVP && pr == _lastPixelRect && lr == _lastLocalRect)
            return;

        _forceRebuild = false;
        _lastGeomVer = sc.GeometryVersion;
        _lastMaskVer = sc.MaskVersion;
        _lastFlags = flags;
        _lastVP = vp;
        _lastPixelRect = pr;
        _lastLocalRect = lr;
        SetVerticesDirty();
    }

#if IL2CPP
    public override void OnPopulateMesh(VertexHelper vh) // interop exposes these as public
#else
    protected override void OnPopulateMesh(VertexHelper vh)
#endif
    {
        vh.Clear();

        var sc = Plugin.Sculpt;
        if (sc == null || !Plugin.NativeUI.IsOpen || Plugin.NativeUI.ActiveCustomTab != CustomCreatorTab.Sculpt)
            return;

        bool drawMask = sc.ShowMask && sc.HasAnyMaskedVertices;
        bool drawWire = sc.ShowWireframe;
        if ((!drawMask && !drawWire) || !sc.HasSkinnedGeometry)
            return;

        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null) return;

        Rect pr = cam.pixelRect;
        if (pr.width < 2f || pr.height < 2f) return;
        var rt = rectTransform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, pr.min, CanvasCamera, out Vector2 l0) ||
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, pr.max, CanvasCamera, out Vector2 l1))
            return;

        bool headOn = sc.CanSculptHead && sc.SkinnedWorldPositions != null;
        bool bodyOn = sc.CanSculptBody && sc.HasBodyGeometry;

        if (drawMask)
        {
            if (headOn) RefreshMaskedTris(_head, sc.MaskVersion, sc.Indices, sc.MaskValues, sc.ActiveVertexCount);
            if (bodyOn) RefreshMaskedTris(_body, sc.MaskVersion, sc.BodyIndices, sc.BodyMaskValues, sc.BodyVertexCount);
        }

        // Skip meshes that have nothing to show (e.g. only the head is masked and the wireframe is off).
        bool headNeeded = headOn && (drawWire || (drawMask && _head.MaskedTriCount > 0));
        bool bodyNeeded = bodyOn && (drawWire || (drawMask && _body.MaskedTriCount > 0));
        if (!headNeeded && !bodyNeeded) return;

        if (++_stamp == int.MaxValue) ResetStamps();
        int stamp = _stamp;

        Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix;
        PrepareDepthBuffer(pr);

        int headWinding = headNeeded ? sc.ComputeWorldWindingSign(body: false) : 1;
        int bodyWinding = bodyNeeded ? sc.ComputeWorldWindingSign(body: true) : 1;

        if (headNeeded)
        {
            ProjectVertices(_head, sc.SkinnedWorldPositions, sc.ActiveVertexCount, in vp);
            RasterizeFrontFaces(_head, sc.Indices, sc.ActiveVertexCount, headWinding, stamp);
        }
        if (bodyNeeded)
        {
            ProjectVertices(_body, sc.BodyWorldPositions, sc.BodyVertexCount, in vp);
            RasterizeFrontFaces(_body, sc.BodyIndices, sc.BodyVertexCount, bodyWinding, stamp);
        }

        if (drawMask)
        {
            if (headNeeded) EmitMask(vh, _head, sc.Indices, sc.MaskValues, headWinding, stamp, l0, l1);
            if (bodyNeeded) EmitMask(vh, _body, sc.BodyIndices, sc.BodyMaskValues, bodyWinding, stamp, l0, l1);
        }

        if (drawWire)
        {
            if (headNeeded) EmitWire(vh, _head, sc.UniqueEdges, sc.ActiveVertexCount, stamp, l0, l1);
            if (bodyNeeded) EmitWire(vh, _body, sc.BodyUniqueEdges, sc.BodyVertexCount, stamp, l0, l1);
        }
    }

    private void ResetStamps()
    {
        _stamp = 1;
        foreach (var c in new[] { _head, _body })
        {
            if (c.FrontStamp == null) continue;
            Array.Clear(c.FrontStamp, 0, c.FrontStamp.Length);
            Array.Clear(c.VisStamp, 0, c.VisStamp.Length);
            Array.Clear(c.EmitStamp, 0, c.EmitStamp.Length);
        }
    }

    private static void RefreshMaskedTris(MeshCache c, int maskVersion, ushort[] indices, float[] mask, int vc)
    {
        if (indices == null || mask == null)
        {
            c.MaskedTriCount = 0;
            return;
        }
        if (c.MaskVersion == maskVersion && ReferenceEquals(c.IndicesRef, indices) && ReferenceEquals(c.MaskRef, mask))
            return;

        c.MaskVersion = maskVersion;
        c.IndicesRef = indices;
        c.MaskRef = mask;

        int triCount = indices.Length / 3;
        if (c.MaskedTris.Length < triCount) c.MaskedTris = new int[triCount];
        int n = 0;
        for (int t = 0; t < triCount; t++)
        {
            int a = indices[t * 3], b = indices[t * 3 + 1], d = indices[t * 3 + 2];
            if (a >= vc || b >= vc || d >= vc) continue;
            if (mask[a] < MaskThreshold && mask[b] < MaskThreshold && mask[d] < MaskThreshold) continue;
            c.MaskedTris[n++] = t;
        }
        c.MaskedTriCount = n;
    }

    private void PrepareDepthBuffer(Rect pixelRect)
    {
        int w = DepthBufferWidth;
        int h = Mathf.Clamp(Mathf.RoundToInt(w * pixelRect.height / pixelRect.width), 16, 512);
        if (_depth == null || _dw != w || _dh != h)
        {
            _dw = w;
            _dh = h;
            _depth = new float[w * h];
        }
        float[] d = _depth;
        for (int i = 0; i < d.Length; i++) d[i] = float.PositiveInfinity;
    }

    private static void ProjectVertices(MeshCache c, Vector3[] wp, int vc, in Matrix4x4 m)
    {
        c.Ensure(vc);
        float[] U = c.U, V = c.V, W = c.W;
        float m00 = m.m00, m01 = m.m01, m02 = m.m02, m03 = m.m03;
        float m10 = m.m10, m11 = m.m11, m12 = m.m12, m13 = m.m13;
        float m30 = m.m30, m31 = m.m31, m32 = m.m32, m33 = m.m33;
        for (int i = 0; i < vc; i++)
        {
            Vector3 p = wp[i];
            float w = m30 * p.x + m31 * p.y + m32 * p.z + m33;
            W[i] = w;
            if (w <= 0.01f) continue;
            float inv = 1f / w;
            U[i] = (m00 * p.x + m01 * p.y + m02 * p.z + m03) * inv * 0.5f + 0.5f;
            V[i] = (m10 * p.x + m11 * p.y + m12 * p.z + m13) * inv * 0.5f + 0.5f;
        }
    }

    /// <summary>True when the projected triangle faces the camera (Unity: clockwise on screen with y-up).</summary>
    private static bool IsFrontFacing(MeshCache c, int a, int b, int d, int winding)
    {
        if (c.W[a] <= 0.01f || c.W[b] <= 0.01f || c.W[d] <= 0.01f) return false;
        float area = (c.U[b] - c.U[a]) * (c.V[d] - c.V[a]) - (c.V[b] - c.V[a]) * (c.U[d] - c.U[a]);
        return area * winding < 0f;
    }

    private void RasterizeFrontFaces(MeshCache c, ushort[] indices, int vc, int winding, int stamp)
    {
        if (indices == null) return;
        float[] U = c.U, V = c.V, W = c.W;
        int[] front = c.FrontStamp;
        float[] depth = _depth;
        int dw = _dw, dh = _dh;
        int triCount = indices.Length / 3;

        for (int t = 0; t < triCount; t++)
        {
            int a = indices[t * 3], b = indices[t * 3 + 1], d = indices[t * 3 + 2];
            if (a >= vc || b >= vc || d >= vc) continue;
            if (!IsFrontFacing(c, a, b, d, winding)) continue;
            front[a] = stamp; front[b] = stamp; front[d] = stamp;

            float ax = U[a] * dw, ay = V[a] * dh;
            float bx = U[b] * dw, by = V[b] * dh;
            float cx = U[d] * dw, cy = V[d] * dh;

            int x0 = Mathf.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int x1 = Mathf.Min(dw - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Mathf.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int y1 = Mathf.Min(dh - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            if (x0 > x1 || y0 > y1) continue;

            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-6f)
            {
                // Sub-pixel sliver: still occludes the pixel it lands in.
                int px = Mathf.Clamp((int)ax, 0, dw - 1), py = Mathf.Clamp((int)ay, 0, dh - 1);
                float z = Math.Min(W[a], Math.Min(W[b], W[d]));
                int idx = py * dw + px;
                if (z < depth[idx]) depth[idx] = z;
                continue;
            }
            float invArea = 1f / area;
            float wa = W[a], wb = W[b], wc = W[d];

            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f;
                int row = y * dw;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f;
                    float l0 = ((bx - px) * (cy - py) - (by - py) * (cx - px)) * invArea;
                    float l1 = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) * invArea;
                    float l2 = 1f - l0 - l1;
                    if (l0 < -1e-4f || l1 < -1e-4f || l2 < -1e-4f) continue;
                    float z = l0 * wa + l1 * wb + l2 * wc;
                    int idx = row + x;
                    if (z < depth[idx]) depth[idx] = z;
                }
            }
        }
    }

    /// <summary>A vertex is visible when no nearer surface covers its depth-buffer neighbourhood.</summary>
    private bool IsVisible(MeshCache c, int v, int stamp)
    {
        if (c.VisStamp[v] == stamp) return c.Visible[v];
        c.VisStamp[v] = stamp;

        bool vis = false;
        float w = c.W[v];
        if (w > 0.01f)
        {
            int px = (int)(c.U[v] * _dw), py = (int)(c.V[v] * _dh);
            if (px < 0 || py < 0 || px >= _dw || py >= _dh)
            {
                vis = true; // off-screen: nothing to occlude against
            }
            else
            {
                // Lenient 3x3 max so silhouette pixels of a nearer feature don't punch holes into the surface behind.
                float far = 0f;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int y = py + dy;
                    if (y < 0 || y >= _dh) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = px + dx;
                        if (x < 0 || x >= _dw) continue;
                        float z = _depth[y * _dw + x];
                        if (z > far) far = z;
                    }
                }
                float tol = 0.004f + w * 0.008f;
                vis = w <= far + tol;
            }
        }
        c.Visible[v] = vis;
        return vis;
    }

    private static Vector2 ToLocal(MeshCache c, int v, Vector2 l0, Vector2 l1) =>
        new Vector2(l0.x + c.U[v] * (l1.x - l0.x), l0.y + c.V[v] * (l1.y - l0.y));

    private void EmitMask(VertexHelper vh, MeshCache c, ushort[] indices, float[] mask, int winding, int stamp, Vector2 l0, Vector2 l1)
    {
        int[] tris = c.MaskedTris;
        int n = c.MaskedTriCount;
        for (int k = 0; k < n; k++)
        {
            if (vh.currentVertCount > MaxUiVerts - 3) return;
            int t = tris[k];
            int a = indices[t * 3], b = indices[t * 3 + 1], d = indices[t * 3 + 2];
            if (!IsFrontFacing(c, a, b, d, winding)) continue;

            bool va = IsVisible(c, a, stamp), vb = IsVisible(c, b, stamp), vd = IsVisible(c, d, stamp);
            if (!va && !vb && !vd) continue;

            int ia = EmitMaskVert(vh, c, a, va ? mask[a] : 0f, stamp, l0, l1);
            int ib = EmitMaskVert(vh, c, b, vb ? mask[b] : 0f, stamp, l0, l1);
            int id = EmitMaskVert(vh, c, d, vd ? mask[d] : 0f, stamp, l0, l1);
            vh.AddTriangle(ia, ib, id);
        }
    }

    private static int EmitMaskVert(VertexHelper vh, MeshCache c, int v, float m, int stamp, Vector2 l0, Vector2 l1)
    {
        if (c.EmitStamp[v] == stamp) return c.EmitIndex[v];
        c.EmitStamp[v] = stamp;
        int idx = vh.currentVertCount;
        c.EmitIndex[v] = idx;

        // Smoothstep so the mask edge fades softly instead of showing hard triangle steps.
        float s = Mathf.Clamp01(m);
        s = s * s * (3f - 2f * s);
        var col = MaskColor;
        col.a = (byte)Mathf.RoundToInt(s * MaskMaxAlpha);

        var uv = UIVertex.simpleVert;
        uv.position = ToLocal(c, v, l0, l1);
        uv.color = col;
        vh.AddVert(uv);
        return idx;
    }

    private void EmitWire(VertexHelper vh, MeshCache c, int[] edges, int vc, int stamp, Vector2 l0, Vector2 l1)
    {
        if (edges == null) return;
        int[] front = c.FrontStamp;
        const float halfWidth = 0.55f;
        int edgeCount = edges.Length / 2;
        for (int e = 0; e < edgeCount; e++)
        {
            if (vh.currentVertCount > MaxUiVerts - 4) return;
            int a = edges[e * 2], b = edges[e * 2 + 1];
            if (a >= vc || b >= vc) continue;
            if (front[a] != stamp || front[b] != stamp) continue;
            if (!IsVisible(c, a, stamp) || !IsVisible(c, b, stamp)) continue;
            AddLineQuad(vh, ToLocal(c, a, l0, l1), ToLocal(c, b, l0, l1), halfWidth, WireColor);
        }
    }

    private static void AddLineQuad(VertexHelper vh, Vector2 a, Vector2 b, float halfW, Color32 col)
    {
        Vector2 d = b - a;
        float lenSq = d.sqrMagnitude;
        if (lenSq < 0.25f) return;
        float invLen = 1f / Mathf.Sqrt(lenSq);
        Vector2 perp = new Vector2(-d.y * invLen * halfW, d.x * invLen * halfW);

        int s = vh.currentVertCount;
        var v0 = UIVertex.simpleVert; v0.position = a - perp; v0.color = col; vh.AddVert(v0);
        var v1 = UIVertex.simpleVert; v1.position = a + perp; v1.color = col; vh.AddVert(v1);
        var v2 = UIVertex.simpleVert; v2.position = b + perp; v2.color = col; vh.AddVert(v2);
        var v3 = UIVertex.simpleVert; v3.position = b - perp; v3.color = col; vh.AddVert(v3);

        vh.AddTriangle(s, s + 1, s + 2);
        vh.AddTriangle(s, s + 2, s + 3);
    }
}
