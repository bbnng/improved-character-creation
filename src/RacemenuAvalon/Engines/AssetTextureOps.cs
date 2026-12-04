using System;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Pure managed pixel conversions for custom assets (verified offline). Pixel arrays use Unity's layout: row 0 = bottom.
///
/// Verified against the game's own data:
///  * Tattoo masks (<c>Tex_*_Tattoo_B_RGBA</c>) store ink coverage in BLUE with alpha = 1. The 4 mask channels R/G/B/A drive
///    <c>_TattooColorA/B/C/D</c>; the Character Creator writes its colour to C (= Blue) and keeps A/B/D transparent.
///  * Iris (<c>Tex_Eye_Iris_01_BaseColor</c>) is grayscale (tinted by <c>_Iris_Tint</c>) with an alpha disc that fades out
///    between r = 0.39 and r = 0.50 of the texture.
///  * Eyebrows (<c>Tex_*_Brow_*</c>) are dark gray (~0.25) strands whose alpha carries the shape.
/// </summary>
public static class AssetTextureOps
{
    public static float Lum(Color32 c) => (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) / 255f;

    public struct ImageStats
    {
        public bool HasAlpha;       // meaningful transparency present
        public float BorderLum;
        public Color32 Border;
        public bool Grayscale;
        public float ContentLum;    // alpha-weighted mean luminance of visible pixels
        public float Saturation;    // mean (max-min) of visible pixels
    }

    public static ImageStats Analyze(Color32[] px, int w, int h)
    {
        var s = new ImageStats();
        int n = px.Length, translucent = 0, colored = 0;
        double lumW = 0, wSum = 0, sat = 0;
        int step = Math.Max(1, n / 262144);
        int counted = 0;
        for (int i = 0; i < n; i += step)
        {
            var c = px[i];
            counted++;
            if (c.a < 250) translucent++;
            int mx = Math.Max(c.r, Math.Max(c.g, c.b)), mn = Math.Min(c.r, Math.Min(c.g, c.b));
            if (mx - mn > 12) colored++;
            float a = c.a / 255f;
            lumW += Lum(c) * a; wSum += a;
            sat += (mx - mn) / 255f * a;
        }
        s.HasAlpha = translucent > counted * 0.005f;
        s.Grayscale = colored < counted * 0.02f;
        s.ContentLum = wSum > 1e-6 ? (float)(lumW / wSum) : 0f;
        s.Saturation = wSum > 1e-6 ? (float)(sat / wSum) : 0f;

        // Border colour (2 px frame)
        long r = 0, g = 0, b = 0, cnt = 0;
        for (int y = 0; y < h; y++)
        {
            bool edgeRow = y < 2 || y >= h - 2;
            for (int x = 0; x < w; x++)
            {
                if (!edgeRow && x >= 2 && x < w - 2) { x = w - 3; continue; }
                var c = px[y * w + x];
                r += c.r; g += c.g; b += c.b; cnt++;
            }
        }
        if (cnt > 0) s.Border = new Color32((byte)(r / cnt), (byte)(g / cnt), (byte)(b / cnt), 255);
        s.BorderLum = Lum(s.Border);
        return s;
    }

    /// <summary>
    /// Per-pixel ink coverage 0..1 of a modder image. Modes: auto | alpha | luminance | inverse | channels | background.
    /// auto: transparent art -> alpha; dark background -> luminance (or max channel for packed / coloured masks);
    /// light / mid background (black ink on paper, coloured art on white) -> distance from the background colour.
    /// </summary>
    public static float[] Coverage(Color32[] px, int w, int h, string mode, out string used)
    {
        var st = Analyze(px, w, h);
        used = (mode ?? "auto").ToLowerInvariant();
        if (used == "auto" || used == "packed")
        {
            if (st.HasAlpha) used = "alpha";
            else if (st.BorderLum < 0.12f) used = st.Grayscale ? "luminance" : "channels";
            else used = "background";
        }
        var cov = new float[px.Length];
        Color32 bg = st.Border;
        for (int i = 0; i < px.Length; i++)
        {
            var c = px[i];
            float v;
            switch (used)
            {
                case "alpha": v = c.a / 255f; break;
                case "luminance": v = Lum(c); break;
                case "inverse": v = 1f - Lum(c); break;
                case "channels": v = Math.Max(c.r, Math.Max(c.g, c.b)) / 255f; break;
                default:
                    int d = Math.Max(Math.Abs(c.r - bg.r), Math.Max(Math.Abs(c.g - bg.g), Math.Abs(c.b - bg.b)));
                    v = Mathf.Clamp01(d / 153f); // full ink at 60 % contrast from the paper
                    break;
            }
            cov[i] = v;
        }
        return cov;
    }

    /// <summary>
    /// Converts any modder image into a vanilla-layout tattoo mask: R=0, G=0, B=coverage (Channel C), A=255.
    /// "packed" keeps an already channel-packed RGBA mask untouched (expert mode, all 4 channels preserved).
    /// </summary>
    public static Color32[] ToTattooMask(Color32[] px, int w, int h, string mode, out string used)
    {
        if (string.Equals(mode, "packed", StringComparison.OrdinalIgnoreCase))
        {
            used = "packed";
            return (Color32[])px.Clone();
        }
        var cov = Coverage(px, w, h, mode, out used);
        var o = new Color32[px.Length];
        for (int i = 0; i < o.Length; i++)
            o[i] = new Color32(0, 0, (byte)Mathf.RoundToInt(cov[i] * 255f), 255);
        return o;
    }

    /// <summary>
    /// Iris: opaque art gets the vanilla alpha disc (fades r 0.39..0.50); every texture gets a fully transparent
    /// 2-px border so the shader's clamped sampling can never smear iris alpha into a '+' across the sclera.
    /// </summary>
    public static void ProcessIris(Color32[] px, int w, int h, out bool colorful)
    {
        var st = Analyze(px, w, h);
        colorful = st.Saturation > 0.10f;
        if (!st.HasAlpha)
        {
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w - 0.5f, v = (y + 0.5f) / h - 0.5f;
                float r = Mathf.Sqrt(u * u + v * v);
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.39f, 0.50f, r));
                int i = y * w + x;
                px[i].a = (byte)Mathf.RoundToInt(a * 255f);
            }
        }
        ClearBorderAlpha(px, w, h, w >= 256 && h >= 256 ? 2 : 1);
    }

    public static void ClearBorderAlpha(Color32[] px, int w, int h, int pad)
    {
        for (int y = 0; y < h; y++)
        {
            bool edge = y < pad || y >= h - pad;
            for (int x = 0; x < w; x++)
            {
                if (edge || x < pad || x >= w - pad) px[y * w + x].a = 0;
            }
        }
    }

    /// <summary>Eyebrows without transparency: shape from ink coverage, vanilla dark-gray strand colour.</summary>
    public static void ProcessEyebrow(Color32[] px, int w, int h)
    {
        var st = Analyze(px, w, h);
        if (st.HasAlpha) return;
        var cov = Coverage(px, w, h, "auto", out _);
        for (int i = 0; i < px.Length; i++)
            px[i] = new Color32(64, 64, 64, (byte)Mathf.RoundToInt(cov[i] * 255f));
    }

    /// <summary>Puts the luminance of a separate <c>_alpha</c> image into the diffuse alpha (resampled when sizes differ).</summary>
    public static void MergeAlpha(Color32[] dst, int w, int h, Color32[] alphaSrc, int aw, int ah)
    {
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Min(ah - 1, y * ah / h);
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Min(aw - 1, x * aw / w);
                var a = alphaSrc[sy * aw + sx];
                dst[y * w + x].a = (byte)Mathf.RoundToInt(Lum(a) * (a.a / 255f) * 255f);
            }
        }
    }

    /// <summary>Area-averaged sample of the source rectangle [u0,u1]x[v0,v1] (UV 0..1).</summary>
    public static Color SampleBox(Color32[] src, int w, int h, float u0, float v0, float u1, float v1)
    {
        int x0 = Mathf.Clamp((int)(u0 * w), 0, w - 1), x1 = Mathf.Clamp(Mathf.CeilToInt(u1 * w) - 1, x0, w - 1);
        int y0 = Mathf.Clamp((int)(v0 * h), 0, h - 1), y1 = Mathf.Clamp(Mathf.CeilToInt(v1 * h) - 1, y0, h - 1);
        int sx = Math.Max(1, (x1 - x0 + 1) / 4), sy = Math.Max(1, (y1 - y0 + 1) / 4); // at most ~16 taps per axis
        float r = 0, g = 0, b = 0, a = 0; int n = 0;
        for (int y = y0; y <= y1; y += sy)
        for (int x = x0; x <= x1; x += sx)
        {
            var c = src[y * w + x];
            float ca = c.a / 255f;
            r += c.r * ca; g += c.g * ca; b += c.b * ca; a += ca; n++;
        }
        if (n == 0 || a <= 1e-5f) return new Color(0, 0, 0, 0);
        return new Color(r / a / 255f, g / a / 255f, b / a / 255f, a / n);
    }

    public static Color32[] Resample(Color32[] src, int sw, int sh, int dw, int dh)
    {
        var o = new Color32[dw * dh];
        for (int y = 0; y < dh; y++)
        for (int x = 0; x < dw; x++)
        {
            Color c = SampleBox(src, sw, sh, x / (float)dw, y / (float)dh, (x + 1) / (float)dw, (y + 1) / (float)dh);
            o[y * dw + x] = c;
        }
        return o;
    }

    public enum ThumbStyle { Auto, Ink, Image, Iris }

    // Native Character Creator tile palette (charcoal backdrop, warm parchment for dark ink, off-white sclera)
    public static readonly Color CharcoalTop = new Color(0.165f, 0.163f, 0.170f, 1f);
    public static readonly Color CharcoalBottom = new Color(0.090f, 0.090f, 0.098f, 1f);
    public static readonly Color ParchmentTop = new Color(0.860f, 0.828f, 0.765f, 1f);
    public static readonly Color ParchmentBottom = new Color(0.735f, 0.700f, 0.638f, 1f);
    public static readonly Color InkColor = new Color(0.150f, 0.135f, 0.125f, 1f);

    public static Color Backdrop(bool light, int x, int y, int w, int h)
    {
        float t = y / (float)Math.Max(1, h - 1);
        Color c = light ? Color.Lerp(ParchmentBottom, ParchmentTop, t) : Color.Lerp(CharcoalBottom, CharcoalTop, t);
        float dx = (x + 0.5f) / w - 0.5f, dy = (y + 0.5f) / h - 0.5f;
        float vig = 1f - 0.35f * Mathf.Clamp01((dx * dx + dy * dy) * 2.2f);
        return new Color(c.r * vig, c.g * vig, c.b * vig, 1f);
    }

    /// <summary>
    /// 2D tile for a texture asset (used when no character head is available to project onto).
    /// Dark ink on transparency gets a parchment backdrop so it is never black-on-black; light art gets charcoal.
    /// Transparent art is cropped to its content so small marks stay visible.
    /// </summary>
    public static Color32[] ComposeTextureThumb(Color32[] src, int w, int h, int tw, int th, ThumbStyle style)
    {
        var o = new Color32[tw * th];
        var st = Analyze(src, w, h);
        if (style == ThumbStyle.Auto)
            style = st.HasAlpha ? (st.ContentLum < 0.42f ? ThumbStyle.Ink : ThumbStyle.Auto) : ThumbStyle.Image;

        if (style == ThumbStyle.Iris)
        {
            for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                Color bg = Backdrop(false, x, y, tw, th);
                float u = (x + 0.5f) / tw - 0.5f, v = (y + 0.5f) / th - 0.5f;
                float aspect = tw / (float)th;
                float r = Mathf.Sqrt(u * u * aspect * aspect + v * v);
                float sclera = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.40f, 0.44f, r));
                Color c = Color.Lerp(bg, new Color(0.90f, 0.87f, 0.84f, 1f) * (1f - 0.25f * r), sclera);
                // iris occupies the central 70 %
                float iu = u * aspect / 0.70f + 0.5f, iv = v / 0.70f + 0.5f;
                if (iu >= 0f && iu <= 1f && iv >= 0f && iv <= 1f)
                {
                    Color ir = SampleBox(src, w, h, iu, iv, iu + 1f / (tw * 0.7f), iv + 1f / (th * 0.7f));
                    c = Color.Lerp(c, new Color(ir.r, ir.g, ir.b, 1f), ir.a * sclera);
                }
                o[y * tw + x] = c;
            }
            return o;
        }

        // Content crop (transparent art / ink) or full image
        float cu0 = 0, cv0 = 0, cu1 = 1, cv1 = 1;
        float[] cov = null;
        if (style == ThumbStyle.Ink)
            cov = Coverage(src, w, h, "auto", out _);
        if (st.HasAlpha || cov != null)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float a = cov != null ? cov[i] : src[i].a / 255f;
                if (a < 0.06f) continue;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
            if (maxX >= minX)
            {
                float cw = maxX - minX + 1, ch = maxY - minY + 1;
                float pad = Mathf.Max(cw, ch) * 0.10f + 2f;
                // match tile aspect
                float targetAspect = tw / (float)th;
                float bw = cw + pad * 2f, bh = ch + pad * 2f;
                if (bw / bh < targetAspect) bw = bh * targetAspect; else bh = bw / targetAspect;
                float cx = (minX + maxX + 1) * 0.5f, cy = (minY + maxY + 1) * 0.5f;
                cu0 = (cx - bw * 0.5f) / w; cu1 = (cx + bw * 0.5f) / w;
                cv0 = (cy - bh * 0.5f) / h; cv1 = (cy + bh * 0.5f) / h;
            }
        }
        else
        {
            // Opaque image: centre-crop to the tile aspect
            float targetAspect = tw / (float)th, srcAspect = w / (float)h;
            if (srcAspect > targetAspect) { float k = targetAspect / srcAspect; cu0 = 0.5f - k * 0.5f; cu1 = 0.5f + k * 0.5f; }
            else { float k = srcAspect / targetAspect; cv0 = 0.5f - k * 0.5f; cv1 = 0.5f + k * 0.5f; }
        }

        bool light = style == ThumbStyle.Ink || (st.HasAlpha && st.ContentLum < 0.42f);
        for (int y = 0; y < th; y++)
        for (int x = 0; x < tw; x++)
        {
            float u0 = Mathf.Lerp(cu0, cu1, x / (float)tw), u1 = Mathf.Lerp(cu0, cu1, (x + 1) / (float)tw);
            float v0 = Mathf.Lerp(cv0, cv1, y / (float)th), v1 = Mathf.Lerp(cv0, cv1, (y + 1) / (float)th);
            Color bg = Backdrop(light, x, y, tw, th);
            Color c;
            bool outside = u1 <= 0f || u0 >= 1f || v1 <= 0f || v0 >= 1f;
            if (outside) c = bg;
            else if (style == ThumbStyle.Ink)
            {
                float k = CoverageBox(cov, w, h, Mathf.Max(0f, u0), Mathf.Max(0f, v0), Mathf.Min(1f, u1), Mathf.Min(1f, v1));
                c = Color.Lerp(bg, InkColor, k);
            }
            else
            {
                Color s = SampleBox(src, w, h, Mathf.Max(0f, u0), Mathf.Max(0f, v0), Mathf.Min(1f, u1), Mathf.Min(1f, v1));
                c = Color.Lerp(bg, new Color(s.r, s.g, s.b, 1f), st.HasAlpha ? s.a : 1f);
            }
            c.a = 1f;
            o[y * tw + x] = c;
        }
        return o;
    }

    private static float CoverageBox(float[] cov, int w, int h, float u0, float v0, float u1, float v1)
    {
        int x0 = Mathf.Clamp((int)(u0 * w), 0, w - 1), x1 = Mathf.Clamp(Mathf.CeilToInt(u1 * w) - 1, x0, w - 1);
        int y0 = Mathf.Clamp((int)(v0 * h), 0, h - 1), y1 = Mathf.Clamp(Mathf.CeilToInt(v1 * h) - 1, y0, h - 1);
        int sx = Math.Max(1, (x1 - x0 + 1) / 4), sy = Math.Max(1, (y1 - y0 + 1) / 4);
        float s = 0; int n = 0;
        for (int y = y0; y <= y1; y += sy)
        for (int x = x0; x <= x1; x += sx) { s += cov[y * w + x]; n++; }
        return n > 0 ? s / n : 0f;
    }
}
