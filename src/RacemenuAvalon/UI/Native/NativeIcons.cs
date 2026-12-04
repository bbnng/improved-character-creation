using UnityEngine;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Generates crisp, anti-aliased procedural sprites once at runtime (marked HideAndDontSave
/// so UnloadUnusedAssets never drops them) so there are NEVER missing Unicode square glyphs.
/// </summary>
public static class NativeIcons
{
    public static Sprite White { get; private set; }
    public static Sprite Diamond { get; private set; }
    public static Sprite CornerSelected { get; private set; }
    public static Sprite ResetArc { get; private set; }
    public static Sprite CloseX { get; private set; }
    public static Sprite EyeOpen { get; private set; }
    public static Sprite EyeClosed { get; private set; }
    public static Sprite ChevronRight { get; private set; }
    public static Sprite ChevronDown { get; private set; }
    public static Sprite Plus { get; private set; }
    public static Sprite ModPip { get; private set; }
    public static Sprite TabSculpt { get; private set; }
    public static Sprite TabPresets { get; private set; }
    public static Sprite MouseWheel { get; private set; }
    public static Sprite MouseLMB { get; private set; }
    public static Sprite MouseRMB { get; private set; }
    public static Sprite MouseMMB { get; private set; }
    public static Sprite BrushRing { get; private set; }
    public static Sprite LinkChain { get; private set; }
    public static Sprite UnlinkChain { get; private set; }

    private static int _resetArcSize;

    public static void EnsureBuilt()
    {
        int wantResetSize = Screen.height > 1080 ? 64 : 24;
        if (White != null && ResetArc != null && _resetArcSize == wantResetSize && MouseMMB != null && TabSculpt != null && BrushRing != null && LinkChain != null)
            return;

        if (White == null)
        {
            White = MakeSolid(Color.white);
            Diamond = MakeDiamond(20);
            CornerSelected = MakeCornerTriangle(28);
            CloseX = MakeCloseX(24);
            EyeOpen = MakeEye(24, open: true);
            EyeClosed = MakeEye(24, open: false);
            ChevronRight = MakeChevron(20, down: false);
            ChevronDown = MakeChevron(20, down: true);
            Plus = MakePlus(20);
            ModPip = MakeDiamond(14);
            TabSculpt = MakeSculptTabIcon(64);
            TabPresets = MakePresetsTabIcon(64);
            MouseWheel = MakeMouseIcon(24, mode: 3); // Scroll wheel with up/down tick
            MouseLMB = MakeMouseIcon(24, mode: 1);   // Left button filled
            MouseRMB = MakeMouseIcon(24, mode: 2);   // Right button filled
            MouseMMB = MakeMouseIcon(24, mode: 4);   // Solid filled middle button pill (distinct from Wheel!)
            BrushRing = MakeBrushRing(512);
            LinkChain = MakeChainLink(64);
            UnlinkChain = LinkChain;
        }

        if (ResetArc == null || _resetArcSize != wantResetSize)
        {
            ResetArc = MakeResetArc(wantResetSize);
            _resetArcSize = wantResetSize;
        }
    }

    /// <summary>Procedural 64x64 anti-aliased interlocking two-loop chain link with clean over/under crossing gaps.</summary>
    private static Sprite MakeChainLink(int s)
    {
        var tex = NewTex(s, s);
        float cx = (s - 1) * 0.5f;
        float cy = (s - 1) * 0.5f;

        static float SdRoundedCapsuleRing(float px, float py, float halfW, float radius, float stroke)
        {
            float dx = Mathf.Max(Mathf.Abs(px) - halfW, 0f);
            float dist = Mathf.Sqrt(dx * dx + py * py);
            return Mathf.Abs(dist - radius) - stroke;
        }

        const float offset = 8.4f;
        const float halfW = 7.4f;
        const float radius = 8.2f;
        const float stroke = 2.65f;
        const float gapHalo = 2.8f;

        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float px = x - cx;
                float py = y - cy;

                float dL = SdRoundedCapsuleRing(px + offset, py, halfW, radius, stroke);
                float dR = SdRoundedCapsuleRing(px - offset, py, halfW, radius, stroke);

                float aL = Mathf.Clamp01(0.75f - dL);
                float aR = Mathf.Clamp01(0.75f - dR);

                // Interlocking over/under gaps:
                // Top crossing (py > 0): Left loop passes OVER Right loop (cut Right loop around Left loop)
                if (py > 0f && aR > 0f)
                {
                    float mask = Mathf.Clamp01((dL - gapHalo) * 0.9f + 0.5f);
                    aR *= mask;
                }
                // Bottom crossing (py < 0): Right loop passes OVER Left loop (cut Left loop around Right loop)
                if (py < 0f && aL > 0f)
                {
                    float mask = Mathf.Clamp01((dR - gapHalo) * 0.9f + 0.5f);
                    aL *= mask;
                }

                float a = Mathf.Max(aL, aR);
                if (a > 0.01f)
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        return Finalize(tex);
    }

    private static Sprite Finalize(Texture2D tex)
    {
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.Apply();
        var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }

    private static Texture2D NewTex(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixels32(new Color32[w * h]);
        return tex;
    }

    private static Sprite MakeSolid(Color c)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixels(new[] { c, c, c, c });
        return Finalize(tex);
    }

    private static Sprite MakeDiamond(int s)
    {
        var tex = NewTex(s, s);
        float half = (s - 1) * 0.5f;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                float d = Mathf.Abs(x - half) + Mathf.Abs(y - half);
                float a = Mathf.Clamp01((half - 1f - d) * 1.4f);
                if (a > 0f) tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        return Finalize(tex);
    }

    private static Sprite MakeCornerTriangle(int s)
    {
        var tex = NewTex(s, s);
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                float d = (s - 1) - (x + y);
                float a = Mathf.Clamp01(d * 0.9f);
                if (a > 0f) tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        return Finalize(tex);
    }

    /// <summary>Anti-aliased counterclockwise circular reset arrow (24x24 at <=1080p, 64x64 with mipmaps above 1080p).</summary>
    private static Sprite MakeResetArc(int s)
    {
        bool hiRes = s > 24;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, hiRes) { hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixels32(new Color32[s * s]);
        float cx = (s - 1) * 0.5f;
        float cy = (s - 1) * 0.5f;
        float r = s * 0.33f;
        float halfStroke = hiRes ? s * 0.058f : Mathf.Max(0.95f, s * 0.055f);

        // Arc sweeps counterclockwise from 245 deg (bottom-left tail) -> 360/0 (right) -> 90 (top) -> 155 deg (top-left head)
        // Gap is cleanly at the lower-left (155..245 deg), with a bold filled triangular arrowhead at 155 deg pointing down-left.
        const float startDeg = 245f;
        const float endDeg = 155f;
        float tailRad = startDeg * Mathf.Deg2Rad;
        float headRad = endDeg * Mathf.Deg2Rad;
        Vector2 tailPt = new Vector2(cx + Mathf.Cos(tailRad) * r, cy + Mathf.Sin(tailRad) * r);
        Vector2 headPt = new Vector2(cx + Mathf.Cos(headRad) * r, cy + Mathf.Sin(headRad) * r);

        // Counterclockwise tangent at headRad: (-sin, cos)
        Vector2 tang = new Vector2(-Mathf.Sin(headRad), Mathf.Cos(headRad)).normalized;
        Vector2 radOut = new Vector2(Mathf.Cos(headRad), Mathf.Sin(headRad)).normalized;

        // Bold filled triangular arrowhead centered on headPt pointing forward along tang
        Vector2 tip = headPt + tang * (s * 0.145f);
        Vector2 baseCenter = headPt - tang * (s * 0.055f);
        Vector2 wingOut = baseCenter + radOut * (s * 0.145f);
        Vector2 wingIn = baseCenter - radOut * (s * 0.135f);

        static float EdgeSign(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
        static float PointToSegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-6f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2);
            return Vector2.Distance(p, a + ab * t);
        }

        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                Vector2 p = new Vector2(x, y);
                float dx = x - cx, dy = y - cy;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                if (ang < 0f) ang += 360f;

                float a = 0f;

                // 1. Main circular arc (245..360 and 0..155)
                bool inArc = ang >= startDeg || ang <= endDeg;
                if (inArc)
                {
                    float dRing = Mathf.Abs(dist - r) - halfStroke;
                    a = Mathf.Max(a, Mathf.Clamp01(0.75f - dRing));
                }

                // Rounded tail cap at 245 deg
                float dTail = Vector2.Distance(p, tailPt) - halfStroke;
                a = Mathf.Max(a, Mathf.Clamp01(0.75f - dTail));

                // 2. Filled triangular arrowhead with anti-aliased edges
                float s1 = EdgeSign(p, tip, wingOut);
                float s2 = EdgeSign(p, wingOut, wingIn);
                float s3 = EdgeSign(p, wingIn, tip);
                bool inside = (s1 >= 0f && s2 >= 0f && s3 >= 0f) || (s1 <= 0f && s2 <= 0f && s3 <= 0f);
                if (inside)
                {
                    a = 1f;
                }
                else
                {
                    float eDist = Mathf.Min(
                        PointToSegDist(p, tip, wingOut),
                        Mathf.Min(PointToSegDist(p, wingOut, wingIn), PointToSegDist(p, wingIn, tip)));
                    a = Mathf.Max(a, Mathf.Clamp01(0.85f - eDist));
                }

                if (a > 0.01f)
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = hiRes ? FilterMode.Trilinear : FilterMode.Bilinear;
        tex.Apply(hiRes, false);
        var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }

    private static Sprite MakeCloseX(int s)
    {
        var tex = NewTex(s, s);
        float p = s * 0.24f, q = s * 0.76f;
        DrawLine(tex, p, p, q, q, 1.4f);
        DrawLine(tex, p, q, q, p, 1.4f);
        return Finalize(tex);
    }

    private static Sprite MakePlus(int s)
    {
        var tex = NewTex(s, s);
        float m = (s - 1) * 0.5f;
        DrawLine(tex, s * 0.22f, m, s * 0.78f, m, 1.4f);
        DrawLine(tex, m, s * 0.22f, m, s * 0.78f, 1.4f);
        return Finalize(tex);
    }

    private static Sprite MakeChevron(int s, bool down)
    {
        var tex = NewTex(s, s);
        if (down)
        {
            DrawLine(tex, s * 0.22f, s * 0.62f, s * 0.50f, s * 0.34f, 1.4f);
            DrawLine(tex, s * 0.50f, s * 0.34f, s * 0.78f, s * 0.62f, 1.4f);
        }
        else
        {
            DrawLine(tex, s * 0.36f, s * 0.78f, s * 0.66f, s * 0.50f, 1.4f);
            DrawLine(tex, s * 0.66f, s * 0.50f, s * 0.36f, s * 0.22f, 1.4f);
        }
        return Finalize(tex);
    }

    private static Sprite MakeEye(int s, bool open)
    {
        var tex = NewTex(s, s);
        float cx = (s - 1) * 0.5f, cy = (s - 1) * 0.5f;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                float nx = (x - cx) / (s * 0.40f);
                float ny = (y - cy) / (s * 0.24f);
                float almond = Mathf.Abs(ny) + nx * nx * 0.85f;
                float rim = 1f - Mathf.Clamp01(Mathf.Abs(almond - 1f) * 4.5f);
                if (rim > 0f && Mathf.Abs(nx) <= 1.05f) BlendPixel(tex, x, y, rim);

                if (open)
                {
                    float pd = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    float pupil = Mathf.Clamp01(s * 0.14f - pd);
                    if (pupil > 0f) BlendPixel(tex, x, y, pupil);
                }
            }
        if (!open)
            DrawLine(tex, s * 0.2f, s * 0.2f, s * 0.8f, s * 0.8f, 1.4f);
        return Finalize(tex);
    }

    /// <summary>Clean, bold angled Sculpting Chisel silhouette matching Fall of Avalon's vanilla tab icons.</summary>
    private static Sprite MakeSculptTabIcon(int s)
    {
        var tex = NewTex(s, s);
        // Chisel axis from bottom-left (tip) to top-right (handle end)
        Vector2 tip = new Vector2(s * 0.16f, s * 0.16f);
        Vector2 end = new Vector2(s * 0.84f, s * 0.84f);
        Vector2 axis = (end - tip).normalized;
        Vector2 perp = new Vector2(-axis.y, axis.x);
        float totalLen = Vector2.Distance(tip, end);

        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                Vector2 p = new Vector2(x, y) - tip;
                float u = Vector2.Dot(p, axis) / totalLen; // 0 = sharp tip, 1 = handle butt
                float v = Vector2.Dot(p, perp);
                if (u < -0.02f || u > 1.02f) continue;

                float halfWidth;
                if (u < 0.0f) continue;
                else if (u < 0.14f)
                {
                    // Sharp beveled chisel tip (flat cutting edge widening slightly)
                    halfWidth = Mathf.Lerp(s * 0.075f, s * 0.085f, u / 0.14f);
                }
                else if (u < 0.44f)
                {
                    // Steel chisel blade tapering toward neck
                    float t = (u - 0.14f) / 0.30f;
                    halfWidth = Mathf.Lerp(s * 0.085f, s * 0.048f, t);
                }
                else if (u < 0.52f)
                {
                    // Metal bolster / ferrule collar (slightly wider ring)
                    halfWidth = s * 0.088f;
                }
                else if (u <= 0.96f)
                {
                    // Contoured ergonomic wooden handle (flares smoothly then tapers at pommel)
                    float t = (u - 0.52f) / 0.44f;
                    float bulge = Mathf.Sin(t * Mathf.PI);
                    halfWidth = Mathf.Lerp(s * 0.072f, s * 0.062f, t) + bulge * (s * 0.040f);
                }
                else
                {
                    // Rounded pommel cap
                    float t = (u - 0.96f) / 0.04f;
                    halfWidth = Mathf.Lerp(s * 0.060f, 0f, t);
                }

                float edge = Mathf.Clamp01((halfWidth - Mathf.Abs(v)) * 1.6f);
                if (edge > 0.01f)
                {
                    // Carve crisp dark separation lines at the bevel edge & ferrule collar so the chisel reads instantly
                    bool bevelGroove = Mathf.Abs(u - 0.14f) < 0.018f;
                    bool collarTop = Mathf.Abs(u - 0.52f) < 0.018f;
                    bool collarBot = Mathf.Abs(u - 0.44f) < 0.018f;
                    float a = (bevelGroove || collarTop || collarBot) ? edge * 0.25f : edge * 0.97f;
                    BlendPixel(tex, x, y, a);
                }
            }
        }
        return Finalize(tex);
    }

    /// <summary>Bold solid-silhouette bookmark/preset ribbon icon matching vanilla tab buttons.</summary>
    private static Sprite MakePresetsTabIcon(int s)
    {
        var tex = NewTex(s, s);
        float l = s * 0.23f, r = s * 0.77f, t = s * 0.85f, b = s * 0.15f, notch = s * 0.34f;
        float mid = s * 0.50f;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                if (x < l || x > r || y > t || y < b) continue;
                float frac = Mathf.Abs(x - mid) / Mathf.Max(1f, (r - l) * 0.5f);
                float minY = Mathf.Lerp(notch, b, frac);
                if (y >= minY)
                {
                    // Carve two crisp horizontal preset lines inside the bookmark
                    bool cut1 = y >= s * 0.66f && y <= s * 0.71f && x >= s * 0.34f && x <= s * 0.66f;
                    bool cut2 = y >= s * 0.53f && y <= s * 0.58f && x >= s * 0.34f && x <= s * 0.58f;
                    if (!cut1 && !cut2)
                        BlendPixel(tex, x, y, 0.96f);
                }
            }
        return Finalize(tex);
    }

    /// <summary>High-resolution 512x512 mipmapped anti-aliased brush ring with dark outer halo — zero lag & crisp at every scale!</summary>
    private static Sprite MakeBrushRing(int s)
    {
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, mipChain: true) { hideFlags = HideFlags.HideAndDontSave };
        var pixels = new Color32[s * s];
        float cx = (s - 1) * 0.5f, cy = (s - 1) * 0.5f;
        float rOuter = s * 0.46f;
        float whiteHalfW = s * 0.0085f;
        float haloHalfW = s * 0.0175f;
        float aa = 1.6f;

        for (int y = 0; y < s; y++)
        {
            float dy = y - cy;
            int row = y * s;
            for (int x = 0; x < s; x++)
            {
                float dx = x - cx;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float ringDist = Mathf.Abs(dist - rOuter);
                if (ringDist > haloHalfW + aa) continue;

                float whiteAlpha = Mathf.Clamp01((whiteHalfW - ringDist) / aa + 0.5f);
                float haloAlpha = Mathf.Clamp01((haloHalfW - ringDist) / aa + 0.5f);

                if (whiteAlpha > 0.005f)
                {
                    // Blend white ring cleanly over dark halo
                    float outA = Mathf.Max(whiteAlpha, haloAlpha * 0.80f);
                    byte rgb = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(6f, 255f, whiteAlpha)), 0, 255);
                    byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(outA * 255f), 0, 255);
                    pixels[row + x] = new Color32(rgb, rgb, rgb, a);
                }
                else if (haloAlpha > 0.005f)
                {
                    byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(haloAlpha * 204f), 0, 255);
                    pixels[row + x] = new Color32(6, 6, 8, a);
                }
            }
        }
        tex.SetPixels32(pixels);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Trilinear;
        tex.Apply(updateMipmaps: true, makeNoLongerReadable: false);
        var sp = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f));
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }

    /// <summary>1=LMB, 2=RMB, 3=ScrollWheel (chevron arrows), 4=MMB (solid filled middle pill).</summary>
    private static Sprite MakeMouseIcon(int s, int mode)
    {
        var tex = NewTex(s, s);
        float cx = (s - 1) * 0.5f, cy = (s - 1) * 0.5f;
        float rx = s * 0.29f, ry = s * 0.40f;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                float nx = (x - cx) / rx;
                float ny = (y - cy) / ry;
                float d = Mathf.Sqrt(nx * nx + ny * ny);
                float rim = 1f - Mathf.Clamp01(Mathf.Abs(d - 1f) * 5f);
                if (rim > 0f) BlendPixel(tex, x, y, rim * 0.9f);

                if (d < 0.88f && y > cy + 1f)
                {
                    if (mode == 1 && x < cx - 1f) BlendPixel(tex, x, y, 0.88f);
                    if (mode == 2 && x > cx + 1f) BlendPixel(tex, x, y, 0.88f);
                    if (mode == 4 && Mathf.Abs(x - cx) <= 2.3f && y > cy + 2.5f && y < cy + ry * 0.82f)
                        BlendPixel(tex, x, y, 1.0f);
                }
            }
        DrawLine(tex, cx - rx * 0.85f, cy + 1f, cx + rx * 0.85f, cy + 1f, 0.9f);
        if (mode == 3)
        {
            // Scroll wheel: center bar + tiny up/down arrows outside mouse rim
            DrawLine(tex, cx, cy + 2f, cx, cy + ry * 0.72f, 1.4f);
            DrawLine(tex, cx - 2.5f, s - 2.5f, cx, s - 0.8f, 1.0f);
            DrawLine(tex, cx + 2.5f, s - 2.5f, cx, s - 0.8f, 1.0f);
            DrawLine(tex, cx - 2.5f, 2.5f, cx, 0.8f, 1.0f);
            DrawLine(tex, cx + 2.5f, 2.5f, cx, 0.8f, 1.0f);
        }
        else if (mode != 4)
        {
            DrawLine(tex, cx, cy + 1f, cx, cy + ry * 0.9f, 0.9f);
        }
        return Finalize(tex);
    }

    private static void DrawLine(Texture2D tex, float x0, float y0, float x1, float y1, float thickness)
    {
        int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(x0, x1) - thickness - 2));
        int maxX = Mathf.Min(tex.width - 1, Mathf.CeilToInt(Mathf.Max(x0, x1) + thickness + 2));
        int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(y0, y1) - thickness - 2));
        int maxY = Mathf.Min(tex.height - 1, Mathf.CeilToInt(Mathf.Max(y0, y1) + thickness + 2));

        Vector2 a = new Vector2(x0, y0), b = new Vector2(x1, y1), ab = b - a;
        float lenSq = Mathf.Max(0.0001f, ab.sqrMagnitude);

        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                Vector2 p = new Vector2(x, y);
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
                float dist = (p - (a + ab * t)).magnitude;
                float alpha = Mathf.Clamp01(thickness - dist + 0.5f);
                if (alpha > 0f) BlendPixel(tex, x, y, alpha);
            }
    }

    private static void BlendPixel(Texture2D tex, int x, int y, float alpha)
    {
        Color prev = tex.GetPixel(x, y);
        tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Max(prev.a, Mathf.Clamp01(alpha))));
    }
}
