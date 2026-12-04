using System;
using System.Collections.Generic;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>CPU-side texture used by the thumbnail rasterizer (row 0 = bottom, UV repeat).</summary>
public sealed class RasterTexture
{
    public Color32[] Px;
    public int W, H;

    public RasterTexture(Color32[] px, int w, int h) { Px = px; W = w; H = h; }

    public Color Sample(float u, float v)
    {
        u -= Mathf.Floor(u); v -= Mathf.Floor(v);
        float fx = u * W - 0.5f, fy = v * H - 0.5f;
        int x0 = (int)Mathf.Floor(fx), y0 = (int)Mathf.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        Color c00 = Get(x0, y0), c10 = Get(x0 + 1, y0), c01 = Get(x0, y0 + 1), c11 = Get(x0 + 1, y0 + 1);
        return Color.Lerp(Color.Lerp(c00, c10, tx), Color.Lerp(c01, c11, tx), ty);
    }

    private Color Get(int x, int y)
    {
        x = ((x % W) + W) % W; y = ((y % H) + H) % H;
        return Px[y * W + x];
    }
}

public enum RasterLayerMode
{
    Clay,          // matte white clay (native CC icon look)
    ClayInk,       // clay darkened toward Ink by texture coverage (B channel of a tattoo mask)
    ClayOverlay,   // clay with the texture's RGB painted by its alpha
    ClayAlbedo,    // clay tinted by the texture RGB (skins)
    HairStrands    // texture luminance x tint, alpha-tested (hair cards)
}

public sealed class RasterLayer
{
    public Vector3[] Pos;
    public Vector3[] Nrm;
    public Vector2[] Uv;
    public int[] Tris;
    public RasterLayerMode Mode = RasterLayerMode.Clay;
    public RasterTexture Tex;
    public Color Tint = new Color(0.86f, 0.84f, 0.81f, 1f);
    public Color Ink = new Color(0.15f, 0.135f, 0.125f, 1f);
    public Vector2 UvScale = Vector2.one;
    public Vector2 UvOffset = Vector2.zero;
    public float AlphaClip = 0.32f;
    public bool DoubleSided;
    public bool[] TriMask;       // optional: only rasterize triangles flagged true
}

/// <summary>
/// Small orthographic software rasterizer for Character Creator style tiles: lit clay meshes on a charcoal backdrop,
/// 2x supersampled. Pure managed code (verified offline by rendering PNGs).
/// </summary>
public static class ThumbnailRasterizer
{
    /// <param name="forwardSign">+1 when the character faces +Z in the meshes' space.</param>
    /// <param name="yawDeg">camera orbit around the character's up axis (0 = straight front, + = from the character's left).</param>
    /// <param name="focusMin">/<param name="focusMax"> bounds (mesh space) that must fill the frame.</param>
    public static Color32[] Render(List<RasterLayer> layers, int w, int h, float forwardSign, float yawDeg, float pitchDeg,
        Vector3 focusMin, Vector3 focusMax, float margin = 0.08f)
    {
        const int SS = 2;
        int W = w * SS, H = h * SS;
        var color = new Color[W * H];
        var depth = new float[W * H];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            color[y * W + x] = AssetTextureOps.Backdrop(false, x, y, W, H);
            depth[y * W + x] = float.MinValue;
        }

        // View basis: camera looks at the face from (yaw, pitch); view space x right, y up, z toward the camera.
        float yaw = yawDeg * Mathf.Deg2Rad, pitch = pitchDeg * Mathf.Deg2Rad;
        Vector3 toCam = new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch) * -1f, Mathf.Sin(pitch), Mathf.Cos(yaw) * Mathf.Cos(pitch));
        toCam = new Vector3(toCam.x * forwardSign, toCam.y, toCam.z * forwardSign).normalized;
        Vector3 look = -toCam;
        Vector3 right = Vector3.Cross(Vector3.up, look).normalized; // Unity convention: camera.right = up x forward
        Vector3 up = Vector3.Cross(look, right).normalized;
        Vector3 center = (focusMin + focusMax) * 0.5f;

        // Frame the focus box
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            Vector3 c = new Vector3((i & 1) == 0 ? focusMin.x : focusMax.x, (i & 2) == 0 ? focusMin.y : focusMax.y, (i & 4) == 0 ? focusMin.z : focusMax.z) - center;
            float vx = Vector3.Dot(c, right), vy = Vector3.Dot(c, up);
            minX = Mathf.Min(minX, vx); maxX = Mathf.Max(maxX, vx); minY = Mathf.Min(minY, vy); maxY = Mathf.Max(maxY, vy);
        }
        float spanX = Mathf.Max(1e-4f, maxX - minX), spanY = Mathf.Max(1e-4f, maxY - minY);
        float scale = Mathf.Min(W * (1f - 2f * margin) / spanX, H * (1f - 2f * margin) / spanY);
        float offX = W * 0.5f - (minX + maxX) * 0.5f * scale, offY = H * 0.5f - (minY + maxY) * 0.5f * scale;

        // Lights in view space
        Vector3 key = new Vector3(-0.55f, 0.62f, 0.56f).normalized;
        Vector3 fill = new Vector3(0.70f, 0.05f, 0.45f).normalized;

        foreach (var L in layers)
        {
            if (L?.Pos == null || L.Tris == null) continue;
            int vc = L.Pos.Length;
            var sx = new float[vc]; var sy = new float[vc]; var sz = new float[vc]; var lit = new float[vc];
            for (int i = 0; i < vc; i++)
            {
                Vector3 p = L.Pos[i] - center;
                sx[i] = Vector3.Dot(p, right) * scale + offX;
                sy[i] = Vector3.Dot(p, up) * scale + offY;
                sz[i] = Vector3.Dot(p, toCam);
                Vector3 n = L.Nrm != null && i < L.Nrm.Length ? L.Nrm[i] : Vector3.up;
                Vector3 vn = new Vector3(Vector3.Dot(n, right), Vector3.Dot(n, up), Vector3.Dot(n, toCam));
                if (L.DoubleSided && vn.z < 0f) vn = -vn;
                float k = Mathf.Max(0f, Vector3.Dot(vn, key)), f = Mathf.Max(0f, Vector3.Dot(vn, fill));
                float rim = Mathf.Pow(1f - Mathf.Clamp01(Mathf.Abs(vn.z)), 3f);
                lit[i] = 0.30f + 0.66f * k + 0.14f * f + 0.22f * rim;
            }

            int triCount = L.Tris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                if (L.TriMask != null && (t >= L.TriMask.Length || !L.TriMask[t])) continue;
                int i0 = L.Tris[t * 3], i1 = L.Tris[t * 3 + 1], i2 = L.Tris[t * 3 + 2];
                if ((uint)i0 >= vc || (uint)i1 >= vc || (uint)i2 >= vc) continue;
                float x0 = sx[i0], y0 = sy[i0], x1 = sx[i1], y1 = sy[i1], x2 = sx[i2], y2 = sy[i2];
                float area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (Mathf.Abs(area) < 1e-6f) continue;
                int bx0 = Math.Max(0, (int)Mathf.Floor(Mathf.Min(x0, Mathf.Min(x1, x2))));
                int bx1 = Math.Min(W - 1, (int)Mathf.Ceil(Mathf.Max(x0, Mathf.Max(x1, x2))));
                int by0 = Math.Max(0, (int)Mathf.Floor(Mathf.Min(y0, Mathf.Min(y1, y2))));
                int by1 = Math.Min(H - 1, (int)Mathf.Ceil(Mathf.Max(y0, Mathf.Max(y1, y2))));
                if (bx0 > bx1 || by0 > by1) continue;
                float inv = 1f / area;
                Vector2 uv0 = Uv(L, i0), uv1 = Uv(L, i1), uv2 = Uv(L, i2);
                for (int py = by0; py <= by1; py++)
                for (int px = bx0; px <= bx1; px++)
                {
                    float cx = px + 0.5f, cy = py + 0.5f;
                    float w0 = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) * inv;
                    float w1 = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) * inv;
                    float w2 = 1f - w0 - w1;
                    if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                    float z = sz[i0] * w0 + sz[i1] * w1 + sz[i2] * w2;
                    int idx = py * W + px;
                    if (z <= depth[idx]) continue;
                    float l = lit[i0] * w0 + lit[i1] * w1 + lit[i2] * w2;
                    Color albedo = L.Tint;
                    if (L.Mode != RasterLayerMode.Clay && L.Tex != null)
                    {
                        Vector2 uv = uv0 * w0 + uv1 * w1 + uv2 * w2;
                        Color s = L.Tex.Sample(uv.x, uv.y);
                        switch (L.Mode)
                        {
                            case RasterLayerMode.ClayInk:
                                albedo = Color.Lerp(L.Tint, L.Ink, Mathf.Clamp01(s.b));
                                break;
                            case RasterLayerMode.ClayOverlay:
                                albedo = Color.Lerp(L.Tint, new Color(s.r, s.g, s.b, 1f), Mathf.Clamp01(s.a));
                                break;
                            case RasterLayerMode.ClayAlbedo:
                                albedo = new Color(s.r * 1.05f, s.g * 1.05f, s.b * 1.05f, 1f);
                                break;
                            case RasterLayerMode.HairStrands:
                                if (s.a < L.AlphaClip) continue;
                                float lum = 0.35f + 0.65f * (0.2126f * s.r + 0.7152f * s.g + 0.0722f * s.b);
                                albedo = new Color(L.Tint.r * lum, L.Tint.g * lum, L.Tint.b * lum, 1f);
                                break;
                        }
                    }
                    depth[idx] = z;
                    color[idx] = new Color(albedo.r * l, albedo.g * l, albedo.b * l, 1f);
                }
            }
        }

        // 2x2 box downsample
        var o = new Color32[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            Color c = color[(y * 2) * W + x * 2] + color[(y * 2) * W + x * 2 + 1] + color[(y * 2 + 1) * W + x * 2] + color[(y * 2 + 1) * W + x * 2 + 1];
            c *= 0.25f;
            c.a = 1f;
            o[y * w + x] = c;
        }
        return o;
    }

    private static Vector2 Uv(RasterLayer L, int i)
    {
        if (L.Uv == null || i >= L.Uv.Length) return Vector2.zero;
        Vector2 uv = L.Uv[i];
        return new Vector2(uv.x * L.UvScale.x + L.UvOffset.x, uv.y * L.UvScale.y + L.UvOffset.y);
    }
}
