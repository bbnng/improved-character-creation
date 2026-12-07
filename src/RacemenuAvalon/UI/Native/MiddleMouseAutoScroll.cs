using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

using RacemenuAvalon.Core;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Browser-style autoscroll for the menus: press and hold the middle mouse button over a scrollable menu, then move the
/// mouse up / down: the list scrolls in that direction, faster the further the cursor is from where it was pressed.
/// While scrolling, the mouse pointer itself turns into an up/down arrow cursor (the arrow of the current direction lit);
/// on release the game's own cursor is handed back. Only starts on a press over a menu ScrollRect that can actually
/// scroll; anywhere else (3D viewport, sculpting) the middle button keeps its camera-pan behaviour.
/// Costs one UI raycast per middle-button press, nothing otherwise.
/// </summary>
public sealed class MiddleMouseAutoScroll
{
    /// <summary>True while the middle button belongs to a menu autoscroll (the viewport camera must not pan).</summary>
    public static bool OwnsMiddleMouse { get; private set; }

    /// <summary>True while a menu is being autoscrolled (the game's cursor logic must leave our cursor alone).</summary>
    public static bool IsScrolling { get; private set; }

    private const float DeadZone = 6f;   // px at 1080p around the anchor that do nothing
    private const float Linear = 6f;     // px/s per px of offset
    private const float Quadratic = 0.035f;

    private ScrollRect _target;
    private Canvas _canvas;
    private Vector2 _origin;
    private int _cursorState = -1;       // 0 = idle, 1 = scrolling up, 2 = scrolling down
    private readonly List<RaycastResult> _hits = new List<RaycastResult>(16);

    private static Texture2D[] s_cursors;
    private static int s_cursorSize;
    private static Component s_gameCursor;
    private static FieldInfo s_lastCursorField;
    private static bool s_gameCursorLookedUp;

    public void Update()
    {
        Vector2 mp = Input.mousePosition;

        if (_target == null)
        {
            OwnsMiddleMouse = false;
            if (IsScrolling) End();
            if (Input.GetMouseButtonDown(2) && TryFindScrollRect(mp, out var sr))
                Begin(sr, mp);
            return;
        }

        if (!Input.GetMouseButton(2) || !_target.isActiveAndEnabled || _target.content == null)
        {
            End();
            return;
        }

        float res = Mathf.Max(0.5f, Screen.height / 1080f);
        float off = (mp.y - _origin.y) / res;
        float o = Mathf.Max(0f, Mathf.Abs(off) - DeadZone);
        SetCursorState(o <= 0f ? 0 : (off > 0f ? 1 : 2));
        if (o <= 0f) return;

        RectTransform vp = _target.viewport != null ? _target.viewport : RuntimeCompat.As<RectTransform>(_target.transform);
        float scrollable = _target.content.rect.height - vp.rect.height;
        if (scrollable <= 1f) return;

        float speedPx = (o * Linear + o * o * Quadratic) * res;                       // screen px / s
        float sf = _canvas != null && _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
        float delta = speedPx / sf * Time.unscaledDeltaTime;                          // content units this frame
        // Cursor below the anchor -> scroll down (normalized position 1 = top)
        float dir = off < 0f ? 1f : -1f;
        _target.StopMovement();
        _target.verticalNormalizedPosition = Mathf.Clamp01(_target.verticalNormalizedPosition - dir * delta / scrollable);
    }

    private void Begin(ScrollRect sr, Vector2 mp)
    {
        _target = sr;
        _origin = mp;
        var c = sr.GetComponentInParent<Canvas>();
        _canvas = c != null ? c.rootCanvas : null;
        OwnsMiddleMouse = true;
        IsScrolling = true;
        sr.StopMovement();
        _cursorState = -1;
        SetCursorState(0);
    }

    /// <summary>Clears any active autoscroll and restores the game cursor (call when detaching the creator UI).</summary>
    public void Reset()
    {
        _target = null;
        _canvas = null;
        OwnsMiddleMouse = false;
        if (IsScrolling)
        {
            IsScrolling = false;
            _cursorState = -1;
            RestoreGameCursor();
        }
    }

    private void End()
    {
        _target = null;
        _canvas = null;
        // Stay "owned" until the next frame so the camera never sees this frame's press / release as a pan
        OwnsMiddleMouse = true;
        if (IsScrolling)
        {
            IsScrolling = false;
            _cursorState = -1;
            RestoreGameCursor();
        }
    }

    private bool TryFindScrollRect(Vector2 mp, out ScrollRect result)
    {
        result = null;
        var es = EventSystem.current;
        if (es == null) return false;
        _hits.Clear();
        es.RaycastAll(new PointerEventData(es) { position = mp }, _hits);
        for (int i = 0; i < _hits.Count; i++)
        {
            var go = _hits[i].gameObject;
            if (go == null) continue;
            // Innermost menu ScrollRect under the cursor that can scroll vertically (walks out of nested ones that can't)
            var sr = go.GetComponentInParent<ScrollRect>();
            while (sr != null)
            {
                if (sr.vertical && sr.isActiveAndEnabled && sr.content != null)
                {
                    RectTransform vp = sr.viewport != null ? sr.viewport : RuntimeCompat.As<RectTransform>(sr.transform);
                    if (sr.content.rect.height - vp.rect.height > 1f)
                    {
                        result = sr;
                        return true;
                    }
                }
                var up = sr.transform.parent;
                sr = up != null ? up.GetComponentInParent<ScrollRect>() : null;
            }
            return false; // topmost UI element under the cursor is not inside a scrollable menu
        }
        return false;
    }

    // =====================================================================
    // OS cursor: up/down arrows (swapped only when the direction changes)
    // =====================================================================

    private void SetCursorState(int state)
    {
        if (state == _cursorState) return;
        _cursorState = state;
        EnsureCursorTextures();
        int s = s_cursorSize;
        Cursor.SetCursor(s_cursors[state], new Vector2(s * 0.5f, s * 0.5f), CursorMode.Auto);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    /// <summary>Hands the pointer back: the game's cursor service re-applies its own cursor on its next end-of-frame pass.</summary>
    private static void RestoreGameCursor()
    {
#if IL2CPP
        try
        {
            var gc = Object.FindFirstObjectByType<Awaken.TG.Main.UI.Cursors.Cursor>();
            if (gc != null)
            {
                gc._lastCursor = string.Empty; // interop exposes the private field as a property
                return;
            }
        }
        catch { }
        Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
#else
        if (!s_gameCursorLookedUp)
        {
            s_gameCursorLookedUp = true;
            var t = AccessTools.TypeByName("Awaken.TG.Main.UI.Cursors.Cursor");
            if (t != null)
            {
                s_lastCursorField = RuntimeCompat.Field(t, "_lastCursor");
                s_gameCursor = Object.FindFirstObjectByType(t) as Component;
            }
        }
        if (s_gameCursor == null && s_lastCursorField != null)
            s_gameCursor = Object.FindFirstObjectByType(s_lastCursorField.DeclaringType) as Component;

        if (s_gameCursor != null && s_lastCursorField != null)
        {
            try
            {
                s_lastCursorField.SetValue(s_gameCursor, string.Empty);
                return;
            }
            catch { }
        }
        Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto); // fallback: system arrow
#endif
    }

    private static void EnsureCursorTextures()
    {
        int size = Screen.height > 1600 ? 48 : 32;
        if (s_cursors != null && s_cursorSize == size && s_cursors[0] != null) return;
        s_cursorSize = size;
        s_cursors = new[]
        {
            BuildCursor(size, 1f, 1f),
            BuildCursor(size, 1f, 0.45f),
            BuildCursor(size, 0.45f, 1f),
        };
    }

    /// <summary>Two anti-aliased chevrons (up / down) with a dark outline, centred on the hotspot.</summary>
    private static Texture2D BuildCursor(int size, float upBright, float downBright)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "RM_AutoScrollCursor",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        float k = size / 32f;
        float cx = size * 0.5f;
        // Texture rows go bottom -> top: the "up" chevron sits in the upper half
        Vector2 upApex = new Vector2(cx, size * 0.5f + 11.5f * k), upL = new Vector2(cx - 8f * k, size * 0.5f + 4f * k), upR = new Vector2(cx + 8f * k, size * 0.5f + 4f * k);
        Vector2 dnApex = new Vector2(cx, size * 0.5f - 11.5f * k), dnL = new Vector2(cx - 8f * k, size * 0.5f - 4f * k), dnR = new Vector2(cx + 8f * k, size * 0.5f - 4f * k);
        float core = 1.6f * k, outline = 3.0f * k;
        var light = new Color(0.949f, 0.933f, 0.902f);
        var dark = new Color(0.04f, 0.04f, 0.05f);

        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float dUp = Mathf.Min(SegDist(p, upApex, upL), SegDist(p, upApex, upR));
                float dDn = Mathf.Min(SegDist(p, dnApex, dnL), SegDist(p, dnApex, dnR));
                float d = Mathf.Min(dUp, dDn);
                float bright = dUp <= dDn ? upBright : downBright;
                float coreCov = Mathf.Clamp01(core + 0.5f - d);
                float outCov = Mathf.Clamp01(outline + 0.5f - d);
                Color c = Color.Lerp(dark, light * bright, coreCov);
                c.a = Mathf.Max(outCov * 0.85f, coreCov);
                px[y * size + x] = c;
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, false);
        return tex;
    }

    private static float SegDist(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
        return (p - (a + ab * t)).magnitude;
    }
}
