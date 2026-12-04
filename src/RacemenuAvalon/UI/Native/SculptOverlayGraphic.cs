using RacemenuAvalon.Engines;
using UnityEngine;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Isolated GPU uGUI mesh overlay rendered on its own child Canvas so it never triggers main Canvas rebuilds.
/// Works 100% in Unity 6 HDRP (where MonoBehaviour.OnRenderObject / GL lines are ignored) and draws ONLY:
///   1. Real-time HDRP Wireframe Overlay (front-facing deduplicated edges of the morphed + sculpted head).
///   2. Real-time HDRP Mask Shading (ZBrush-style dark charcoal tint on masked triangles).
/// (Brush circles & symmetry ring are rendered via zero-lag 512x512 trilinear mipmapped Images!)
/// </summary>
public sealed class SculptOverlayGraphic : MaskableGraphic
{
    public Camera CanvasCamera;

    private Vector2[] _projectedVerts;
    private bool[] _vertFrontFacing;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
    }

    public void RefreshOverlay()
    {
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();

        var sc = Plugin.Sculpt;
        if (sc == null || !Plugin.NativeUI.IsOpen || Plugin.NativeUI.ActiveCustomTab != CustomCreatorTab.Sculpt)
            return;

        if ((sc.ShowWireframe || (sc.ShowMask && sc.HasAnyMaskedVertices)) && sc.HasSkinnedGeometry)
            DrawMeshOverlays(vh, sc);
    }

    private void DrawMeshOverlays(VertexHelper vh, SculptEngine sc)
    {
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null) return;

        if (sc.CanSculptHead)
            DrawSingleMeshOverlay(vh, cam, sc, sc.SkinnedWorldPositions, sc.SkinnedWorldNormals, sc.ActiveVertexCount, sc.MaskValues, sc.Indices, sc.UniqueEdges);
        if (sc.CanSculptBody && sc.HasBodyGeometry)
            DrawSingleMeshOverlay(vh, cam, sc, sc.BodyWorldPositions, sc.BodyWorldNormals, sc.BodyVertexCount, sc.BodyMaskValues, sc.BodyIndices, sc.BodyUniqueEdges);
    }

    private void DrawSingleMeshOverlay(
        VertexHelper vh, Camera cam, SculptEngine sc,
        Vector3[] worldPos, Vector3[] worldNorm, int vc,
        float[] mask, ushort[] indices, int[] edges)
    {
        if (worldPos == null || worldNorm == null || vc <= 0) return;

        if (_projectedVerts == null || _projectedVerts.Length < vc)
        {
            _projectedVerts = new Vector2[vc];
            _vertFrontFacing = new bool[vc];
        }

        Vector3 camPos = cam.transform.position;
        var rt = rectTransform;

        for (int i = 0; i < vc; i++)
        {
            Vector3 wp = worldPos[i];
            Vector3 toCam = camPos - wp;
            bool front = Vector3.Dot(worldNorm[i], toCam) > -0.15f;
            if (!front)
            {
                _vertFrontFacing[i] = false;
                continue;
            }

            Vector3 sp = cam.WorldToScreenPoint(wp);
            if (sp.z <= 0.01f)
            {
                _vertFrontFacing[i] = false;
                continue;
            }

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, new Vector2(sp.x, sp.y), CanvasCamera, out Vector2 lp))
            {
                _projectedVerts[i] = lp;
                _vertFrontFacing[i] = true;
            }
            else
            {
                _vertFrontFacing[i] = false;
            }
        }

        // ZBrush-style dark charcoal mask overlay on masked front-facing triangles
        if (sc.ShowMask && sc.HasAnyMaskedVertices && mask != null && indices != null)
        {
            int triCount = indices.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                if (vh.currentVertCount > 52000) break;
                int a = indices[t * 3];
                int b = indices[t * 3 + 1];
                int c = indices[t * 3 + 2];
                if (a >= vc || b >= vc || c >= vc) continue;
                if (!_vertFrontFacing[a] || !_vertFrontFacing[b] || !_vertFrontFacing[c]) continue;

                float ma = mask[a], mb = mask[b], mc = mask[c];
                if (ma < 0.02f && mb < 0.02f && mc < 0.02f) continue;

                int vStart = vh.currentVertCount;
                var va = UIVertex.simpleVert;
                va.position = _projectedVerts[a];
                va.color = new Color32(18, 16, 15, (byte)Mathf.Clamp(Mathf.RoundToInt(ma * 175f), 0, 185));
                vh.AddVert(va);

                var vb = UIVertex.simpleVert;
                vb.position = _projectedVerts[b];
                vb.color = new Color32(18, 16, 15, (byte)Mathf.Clamp(Mathf.RoundToInt(mb * 175f), 0, 185));
                vh.AddVert(vb);

                var vcv = UIVertex.simpleVert;
                vcv.position = _projectedVerts[c];
                vcv.color = new Color32(18, 16, 15, (byte)Mathf.Clamp(Mathf.RoundToInt(mc * 175f), 0, 185));
                vh.AddVert(vcv);

                vh.AddTriangle(vStart, vStart + 1, vStart + 2);
            }
        }

        // Crisp Bone-white front-facing wireframe overlay
        if (sc.ShowWireframe && edges != null)
        {
            Color32 wireCol = new Color32(226, 220, 208, 68);
            float halfWidth = 0.55f;
            int edgeCount = edges.Length / 2;
            for (int e = 0; e < edgeCount; e++)
            {
                if (vh.currentVertCount > 60000) break;
                int a = edges[e * 2];
                int b = edges[e * 2 + 1];
                if (a >= vc || b >= vc) continue;
                if (!_vertFrontFacing[a] || !_vertFrontFacing[b]) continue;
                AddLineQuad(vh, _projectedVerts[a], _projectedVerts[b], halfWidth, wireCol);
            }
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
