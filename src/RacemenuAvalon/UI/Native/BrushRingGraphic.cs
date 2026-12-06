using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Brush cursor ring drawn as an anti-aliased ellipse with constant on-screen line thickness (white core + dark halo,
/// matching the old sprite ring). The ellipse is given by two perpendicular semi-axis vectors in local UI units, so the
/// host can lay the ring flat on the sculpted surface (ZBrush-style). Moving the ring only changes anchoredPosition;
/// the ~430-vertex mesh is rebuilt only when the axes or color actually change.
/// </summary>
public sealed class BrushRingGraphic : MaskableGraphic
{
#if IL2CPP
    public BrushRingGraphic(System.IntPtr ptr) : base(ptr) { }
#endif
    private const int Segments = 72;
    private const float CoreHalfWidth = 0.9f;
    private const float HaloHalfWidth = 2.1f;
    private const float Feather = 1.0f;
    private static readonly Color32 HaloRgb = new Color32(6, 6, 8, 255);

    private static readonly float[] Offsets =
        { -(HaloHalfWidth + Feather), -HaloHalfWidth, -CoreHalfWidth, CoreHalfWidth, HaloHalfWidth, HaloHalfWidth + Feather };
    private readonly Color32[] _layerColors = new Color32[6];

    private Vector2 _axisA = new Vector2(32f, 0f);
    private Vector2 _axisB = new Vector2(0f, 32f);

    // Other ring (relative centre + perpendicular semi-axes): the part of this ring inside it fades out, so two overlapping
    // rings read as one fused outline (union) instead of two crossing circles.
    private bool _hasOther;
    private Vector2 _otherC, _otherA, _otherB;

    public Vector2 AxisA => _axisA;
    public Vector2 AxisB => _axisB;

    // Sample angles of the current outline: 72 uniform + dense extra samples only around crossings with the other ring
    private readonly List<float> _angles = new List<float>(160);
    private const int CrossingSubdiv = 16;
    private const float FusePixels = 1.5f; // cut width at the crossing (UI units), independent of ring size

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

    /// <summary>Sets the ellipse semi-axes (local UI units). Rebuilds only on a visible change (> 0.05 units).</summary>
    public void SetAxes(Vector2 axisA, Vector2 axisB)
    {
        if ((axisA - _axisA).sqrMagnitude < 0.0025f && (axisB - _axisB).sqrMagnitude < 0.0025f) return;
        _axisA = axisA;
        _axisB = axisB;
        SetVerticesDirty();
    }

    public void SetCircle(float radius) => SetAxes(new Vector2(radius, 0f), new Vector2(0f, radius));

    /// <summary>Fuse with another ring: centre relative to this ring + its semi-axes (local UI units).</summary>
    public void SetOther(Vector2 relCenter, Vector2 axisA, Vector2 axisB)
    {
        // No visible overlap possible: treat as no other ring (avoids rebuilds while the rings are far apart)
        float reach = Mathf.Sqrt(Mathf.Max(_axisA.sqrMagnitude, _axisB.sqrMagnitude)) +
                      Mathf.Sqrt(Mathf.Max(axisA.sqrMagnitude, axisB.sqrMagnitude)) + 4f;
        if (relCenter.sqrMagnitude > reach * reach) { ClearOther(); return; }
        if (_hasOther && (relCenter - _otherC).sqrMagnitude < 0.0025f &&
            (axisA - _otherA).sqrMagnitude < 0.0025f && (axisB - _otherB).sqrMagnitude < 0.0025f) return;
        _hasOther = true;
        _otherC = relCenter; _otherA = axisA; _otherB = axisB;
        SetVerticesDirty();
    }

    public void ClearOther()
    {
        if (!_hasOther) return;
        _hasOther = false;
        SetVerticesDirty();
    }

    /// <summary>
    /// 0 inside the other ring, 1 outside it; the transition is ~1.5 UI units wide and centred exactly on the other ring's
    /// outline, so both strokes end at the crossing point (no stubs poking into the other circle).
    /// </summary>
    private float OutsideOther(Vector2 p)
    {
        Vector2 q = p - _otherC;
        float a2 = Mathf.Max(_otherA.sqrMagnitude, 1e-4f), b2 = Mathf.Max(_otherB.sqrMagnitude, 1e-4f);
        float u = Vector2.Dot(q, _otherA) / a2, v = Vector2.Dot(q, _otherB) / b2;
        float r = Mathf.Sqrt(u * u + v * v);
        float meanR = Mathf.Max(4f, Mathf.Sqrt(Mathf.Sqrt(a2 * b2)));
        float feather = FusePixels / meanR;
        return Mathf.Clamp01((r - 1f) / feather + 0.5f);
    }

    private Vector2 PointAt(float ang) => _axisA * Mathf.Cos(ang) + _axisB * Mathf.Sin(ang);

#if IL2CPP
    public override void OnPopulateMesh(VertexHelper vh) // interop exposes these as public
#else
    protected override void OnPopulateMesh(VertexHelper vh)
#endif
    {
        vh.Clear();

        Color32 core = color;
        Color32 halo = HaloRgb;
        halo.a = (byte)Mathf.RoundToInt(core.a * 0.8f);
        Color32 clear = HaloRgb;
        clear.a = 0;

        // Layers across the line (outward positive): feathered halo / core / feathered halo.
        var cols = _layerColors;
        cols[0] = clear; cols[1] = halo; cols[2] = core; cols[3] = core; cols[4] = halo; cols[5] = clear;
        float[] offs = Offsets;
        const int Layers = 6;

        // Outline samples: uniform, plus CrossingSubdiv extra samples inside any segment the other ring cuts, so the cut
        // lands exactly on the crossing instead of fading across a whole (up to ~13px) segment.
        const float Step = Mathf.PI * 2f / Segments;
        _angles.Clear();
        for (int s = 0; s < Segments; s++)
        {
            float a0 = s * Step;
            _angles.Add(a0);
            if (!_hasOther) continue;
            float k0 = OutsideOther(PointAt(a0)), k1 = OutsideOther(PointAt(a0 + Step));
            bool cut = (k0 > 0.001f && k0 < 0.999f) || (k1 > 0.001f && k1 < 0.999f) || Mathf.Abs(k0 - k1) > 0.5f;
            if (!cut) continue;
            for (int j = 1; j < CrossingSubdiv; j++) _angles.Add(a0 + Step * j / CrossingSubdiv);
        }
        int count = _angles.Count;

        var v = UIVertex.simpleVert;
        for (int s = 0; s < count; s++)
        {
            float ang = _angles[s];
            float c = Mathf.Cos(ang), sn = Mathf.Sin(ang);
            Vector2 p = _axisA * c + _axisB * sn;
            Vector2 tangent = -_axisA * sn + _axisB * c;
            Vector2 n = new Vector2(tangent.y, -tangent.x);
            float len = n.magnitude;
            n = len > 1e-5f ? n / len : (p.sqrMagnitude > 1e-6f ? p.normalized : Vector2.up);
            if (Vector2.Dot(n, p) < 0f) n = -n;

            float keep = _hasOther ? OutsideOther(p) : 1f;
            for (int l = 0; l < Layers; l++)
            {
                v.position = p + n * offs[l];
                Color32 lc = cols[l];
                if (keep < 1f) lc.a = (byte)(lc.a * keep);
                v.color = lc;
                vh.AddVert(v);
            }
        }

        for (int s = 0; s < count; s++)
        {
            int a0 = s * Layers;
            int b0 = ((s + 1) % count) * Layers;
            for (int l = 0; l < Layers - 1; l++)
            {
                vh.AddTriangle(a0 + l, b0 + l, b0 + l + 1);
                vh.AddTriangle(a0 + l, b0 + l + 1, a0 + l + 1);
            }
        }
    }
}
