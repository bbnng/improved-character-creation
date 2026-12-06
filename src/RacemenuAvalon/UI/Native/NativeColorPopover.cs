using System;
using System.Collections.Generic;
using RacemenuAvalon.Core;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Single shared floating HSV Color Popover:
/// - Backdrop and Card are siblings under a plain root so clicking inside the SV square never closes the popover.
/// - Tracks _wasInitiallyEnabled so Revert restores vanilla cleanly when override started off.
/// - Canvas-mode-independent positioning at left-column right edge + 14px, recording recent swatches only on change.
/// </summary>
public readonly struct ColorPresetSwatch
{
    public readonly Color SwatchColor;
    public readonly SerializableColor PickColor;
    public readonly Action OnSelected;

    public ColorPresetSwatch(Color swatchColor, SerializableColor pickColor, Action onSelected = null)
    {
        SwatchColor = new Color(swatchColor.r, swatchColor.g, swatchColor.b, 1f);
        PickColor = pickColor;
        OnSelected = onSelected;
    }
}

public sealed class NativeColorPopover
{
    public bool IsOpen => _root != null && _root.activeSelf;

    private GameObject _root;
    private RectTransform _rootRect;
    private RectTransform _cardRect;
    private Canvas _parentCanvas;
    private TextMeshProUGUI _titleText;
    private Image _previewSwatch;
    private RawImage _svImage;
    private RectTransform _svReticle;
    private RawImage _hueImage;
    private RectTransform _hueBar;
    private TMP_InputField _hexInput;
    private GameObject _extraSliderRow;
    private TextMeshProUGUI _extraSliderLabel;
    private Slider _extraSlider;
    private TextMeshProUGUI _extraSliderVal;
    private Transform _recentHost;
    private LayoutElement _recentHostLe;

    private Texture2D _svTex;
    private Texture2D _hueTex;

    private float _h, _s, _v, _a;
    private SerializableColor _initialColor;
    private float _initialExtra;
    private bool _wasInitiallyEnabled;
    private bool _changedThisSession;
    private Action<SerializableColor, float> _onChanged;
    private Action _onRevert;
    private bool _suppress;
    private bool _useAlpha;
    private bool _useExtra;
    private IReadOnlyList<ColorPresetSwatch> _activePresets;
    private readonly List<SerializableColor> _recentColors = new List<SerializableColor>(8);

    public void Build(Transform canvasRoot)
    {
        if (_root != null) UnityEngine.Object.Destroy(_root);

        NativeIcons.EnsureBuilt();
        _parentCanvas = canvasRoot.GetComponentInParent<Canvas>();

        // Plain root container (backdrop and card are siblings)
        _rootRect = NativeUIStyle.CreateRect("RM_ColorPopoverRoot", canvasRoot);
        NativeUIStyle.StretchFill(_rootRect);
        _root = _rootRect.gameObject;

        // Sibling 1: Full-screen invisible click-catcher behind the card
        var backdrop = NativeUIStyle.CreateRect("Backdrop", _rootRect);
        NativeUIStyle.StretchFill(backdrop);
        var catchImg = backdrop.gameObject.AddComponent<Image>();
        catchImg.color = new Color(0f, 0f, 0f, 0.001f);
        var catchBtn = backdrop.gameObject.AddComponent<Button>();
        catchBtn.transition = Selectable.Transition.None;
        catchBtn.onClick.AddListener(Close);

        // Sibling 2: Floating card (obsidian ink, crisp ignoreLayout hairline border)
        var cardImg = NativeUIStyle.CreatePanel("PopoverCard", _rootRect, new Color(0.058f, 0.060f, 0.067f, 0.97f), borderColor: NativeUIStyle.BorderHairline);
        _cardRect = cardImg.rectTransform;
        _cardRect.anchorMin = new Vector2(0.5f, 0.5f);
        _cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        _cardRect.pivot = new Vector2(0f, 1f);
        _cardRect.sizeDelta = new Vector2(228f, 300f);

        var vlg = cardImg.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(10, 10, 8, 8);
        vlg.spacing = 6f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        // Header row (forceExpandWidth = false, explicit swatch 24x18)
        var hdr = NativeUIStyle.CreateFixedRow(cardImg.transform, 22f, 6f, forceExpandWidth: false);
        _titleText = NativeUIStyle.CreateText("Title", hdr.transform, "COLOR", 12.5f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft, uppercaseTracked: true);
        var titleLe = _titleText.gameObject.AddComponent<LayoutElement>();
        titleLe.flexibleWidth = 1f;
        titleLe.minHeight = 20f; titleLe.preferredHeight = 20f; titleLe.flexibleHeight = 0f;

        _previewSwatch = NativeUIStyle.CreatePanel("Preview", hdr.transform, Color.white, borderColor: NativeUIStyle.BorderHairline);
        var swLe = _previewSwatch.gameObject.AddComponent<LayoutElement>();
        swLe.minWidth = 24f; swLe.preferredWidth = 24f; swLe.flexibleWidth = 0f;
        swLe.minHeight = 18f; swLe.preferredHeight = 18f; swLe.flexibleHeight = 0f;

        NativeUIStyle.CreateIconButton("Close", hdr.transform, NativeIcons.CloseX, Close, 20f);

        // 2D SV Square (176x160) + Vertical Hue Strip (20x160)
        var pickerRow = NativeUIStyle.CreateFixedRow(cardImg.transform, 160f, 8f, forceExpandWidth: false);

        var svGo = RuntimeCompat.NewGameObject("SVSquare", typeof(RectTransform), typeof(RawImage), typeof(SVPadHandler));
        svGo.transform.SetParent(pickerRow.transform, false);
        var svLe = svGo.AddComponent<LayoutElement>();
        svLe.minWidth = 178f; svLe.preferredWidth = 178f; svLe.flexibleWidth = 0f;
        svLe.minHeight = 160f; svLe.preferredHeight = 160f; svLe.flexibleHeight = 0f;
        _svImage = svGo.GetComponent<RawImage>();
        _svTex = new Texture2D(64, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _svImage.texture = _svTex;
        svGo.GetComponent<SVPadHandler>().OnDragNormalized = (nx, ny) =>
        {
            _s = Mathf.Clamp01(nx);
            _v = Mathf.Clamp01(ny);
            UpdateReticles();
            Emit(updateHex: true);
        };

        var retImg = NativeUIStyle.CreateRect("Reticle", svGo.transform).gameObject.AddComponent<Image>();
        retImg.sprite = NativeIcons.Diamond;
        retImg.color = Color.white;
        retImg.raycastTarget = false;
        _svReticle = retImg.rectTransform;
        _svReticle.sizeDelta = new Vector2(11f, 11f);
        _svReticle.anchorMin = _svReticle.anchorMax = Vector2.zero;

        var hueGo = RuntimeCompat.NewGameObject("HueStrip", typeof(RectTransform), typeof(RawImage), typeof(SVPadHandler));
        hueGo.transform.SetParent(pickerRow.transform, false);
        var hueLe = hueGo.AddComponent<LayoutElement>();
        hueLe.minWidth = 20f; hueLe.preferredWidth = 20f; hueLe.flexibleWidth = 0f;
        hueLe.minHeight = 160f; hueLe.preferredHeight = 160f; hueLe.flexibleHeight = 0f;
        _hueImage = hueGo.GetComponent<RawImage>();
        _hueTex = BuildHueTexture();
        _hueImage.texture = _hueTex;
        hueGo.GetComponent<SVPadHandler>().OnDragNormalized = (_, ny) =>
        {
            _h = Mathf.Clamp01(ny);
            RebuildSVTexture();
            UpdateReticles();
            Emit(updateHex: true);
        };

        var barImg = NativeUIStyle.CreateRect("HueBar", hueGo.transform).gameObject.AddComponent<Image>();
        barImg.sprite = NativeIcons.White;
        barImg.color = Color.white;
        barImg.raycastTarget = false;
        _hueBar = barImg.rectTransform;
        _hueBar.anchorMin = new Vector2(0f, 0f);
        _hueBar.anchorMax = new Vector2(1f, 0f);
        _hueBar.sizeDelta = new Vector2(2f, 3f);

        // Optional Extra Slider Row (Glow or Alpha)
        var extraRow = NativeUIStyle.CreateFixedRow(cardImg.transform, 24f, 6f, forceExpandWidth: false);
        _extraSliderRow = extraRow.gameObject;
        _extraSliderLabel = NativeUIStyle.CreateText("ExtraLbl", extraRow.transform, "Glow", 12.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft);
        var exLblLe = _extraSliderLabel.gameObject.AddComponent<LayoutElement>();
        exLblLe.minWidth = 42f; exLblLe.preferredWidth = 42f; exLblLe.flexibleWidth = 0f;

        _extraSlider = NativeUIStyle.CreateBareSlider(extraRow.transform, 0f, 5f, 0f, val =>
        {
            if (_suppress) return;
            if (_useAlpha) _a = val;
            if (_extraSliderVal != null) _extraSliderVal.text = val.ToString("F2");
            Emit(updateHex: _useAlpha);
        });
        var exSlLe = _extraSlider.gameObject.AddComponent<LayoutElement>();
        exSlLe.flexibleWidth = 1f; exSlLe.minHeight = 20f; exSlLe.preferredHeight = 20f; exSlLe.flexibleHeight = 0f;

        _extraSliderVal = NativeUIStyle.CreateText("ExtraVal", extraRow.transform, "0.00", 12f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineRight);
        var exValLe = _extraSliderVal.gameObject.AddComponent<LayoutElement>();
        exValLe.minWidth = 34f; exValLe.preferredWidth = 34f; exValLe.flexibleWidth = 0f;

        // Hex + Revert row
        var hexRow = NativeUIStyle.CreateFixedRow(cardImg.transform, 24f, 6f, forceExpandWidth: false);
        var hexLbl = NativeUIStyle.CreateText("HexLbl", hexRow.transform, "Hex", 12.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft);
        var hlLe = hexLbl.gameObject.AddComponent<LayoutElement>();
        hlLe.minWidth = 28f; hlLe.preferredWidth = 28f; hlLe.flexibleWidth = 0f;

        _hexInput = NativeUIStyle.CreateInputField(hexRow.transform, "#FFFFFF", "#FFFFFF", val =>
        {
            if (_suppress) return;
            if (SerializableColor.TryParseHex(val, out var parsed))
            {
                Color c = parsed;
                Color.RGBToHSV(c, out _h, out _s, out _v);
                if (_useAlpha) _a = c.a;
                RebuildSVTexture();
                UpdateReticles();
                Emit(updateHex: false);
            }
        }, 24f);
        _hexInput.GetComponent<LayoutElement>().flexibleWidth = 1f;

        var revBtn = NativeUIStyle.CreateTextLink("Revert", hexRow.transform, "Revert", () =>
        {
            _suppress = true;
            Color c = _initialColor;
            Color.RGBToHSV(c, out _h, out _s, out _v);
            _a = c.a;
            if (_extraSlider != null) _extraSlider.value = _initialExtra;
            if (_extraSliderVal != null) _extraSliderVal.text = _initialExtra.ToString("F2");
            _hexInput.text = _initialColor.ToHex(_useAlpha);
            _previewSwatch.color = new Color(c.r, c.g, c.b, 1f);
            _suppress = false;
            RebuildSVTexture();
            UpdateReticles();

            // Mutually exclusive: if override was already active, restore initial custom color; otherwise revert to vanilla.
            if (_wasInitiallyEnabled)
                Emit(updateHex: true);
            else
                _onRevert?.Invoke();
            _changedThisSession = false;
        }, 12.5f);
        var rvLe = revBtn.GetComponent<LayoutElement>();
        rvLe.minWidth = 44f; rvLe.preferredWidth = 44f; rvLe.flexibleWidth = 0f;

        // Bottom preset/recent swatches grid (8 columns of 20x18 swatches, wraps cleanly for all vanilla dev colors)
        var recGridRt = NativeUIStyle.CreateRect("PresetSwatchesGrid", cardImg.transform);
        var glg = recGridRt.gameObject.AddComponent<GridLayoutGroup>();
        glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        glg.constraintCount = 8;
        glg.cellSize = new Vector2(20f, 18f);
        glg.spacing = new Vector2(6f, 4f);
        glg.childAlignment = TextAnchor.UpperLeft;
        _recentHostLe = recGridRt.gameObject.AddComponent<LayoutElement>();
        _recentHostLe.minHeight = 18f;
        _recentHostLe.preferredHeight = 18f;
        _recentHostLe.flexibleHeight = 0f;
        _recentHost = recGridRt;

        _root.SetActive(false);
    }

    public void Open(
        string title,
        RectTransform anchor,
        RectTransform columnRightAnchor,
        SerializableColor currentColor,
        bool wasInitiallyEnabled,
        Action<SerializableColor, float> onChanged,
        Action onRevert = null,
        bool showAlpha = false,
        string extraLabel = null,
        float extraMin = 0f,
        float extraMax = 5f,
        float extraInitial = 0f,
        IReadOnlyList<ColorPresetSwatch> presetSwatches = null)
    {
        if (_root == null) return;

        _titleText.text = title.ToUpperInvariant();
        _initialColor = currentColor;
        _initialExtra = showAlpha ? currentColor.a : extraInitial;
        _wasInitiallyEnabled = wasInitiallyEnabled;
        _changedThisSession = false;
        _onChanged = onChanged;
        _onRevert = onRevert;
        _useAlpha = showAlpha;
        _useExtra = showAlpha || !string.IsNullOrEmpty(extraLabel);
        _activePresets = presetSwatches;

        Color c = currentColor;
        Color.RGBToHSV(c, out _h, out _s, out _v);
        _a = c.a;

        _suppress = true;
        _extraSliderRow.SetActive(_useExtra);
        if (_useExtra)
        {
            _extraSliderLabel.text = showAlpha ? "Alpha" : extraLabel;
            _extraSlider.minValue = showAlpha ? 0f : extraMin;
            _extraSlider.maxValue = showAlpha ? 1f : extraMax;
            _extraSlider.value = _initialExtra;
            _extraSliderVal.text = _initialExtra.ToString("F2");
        }
        _hexInput.text = currentColor.ToHex(showAlpha);
        _suppress = false;

        int swatchCount = (_activePresets != null && _activePresets.Count > 0) ? _activePresets.Count : 8;
        int rows = Mathf.Max(1, (swatchCount + 7) / 8);
        float gridH = rows * 18f + Mathf.Max(0, rows - 1) * 4f;
        if (_recentHostLe != null)
        {
            _recentHostLe.minHeight = gridH;
            _recentHostLe.preferredHeight = gridH;
        }
        _cardRect.sizeDelta = new Vector2(228f, (_useExtra ? 274f : 244f) + gridH);

        _root.transform.SetAsLastSibling();
        _root.SetActive(true);
        Canvas.ForceUpdateCanvases();

        _suppress = true;
        _hexInput.text = currentColor.ToHex(showAlpha);
        _hexInput.ForceLabelUpdate();
        _suppress = false;

        PositionNear(anchor, columnRightAnchor);
        RebuildSVTexture();
        RebuildRecentRow();
        UpdateReticles();
        _previewSwatch.color = new Color(c.r, c.g, c.b, 1f);
    }

    public void Close()
    {
        if (_root == null || !_root.activeSelf) return;
        if (_changedThisSession) // Q4
            RecordRecent(CurrentColor);
        _root.SetActive(false);
    }

    public bool ContainsScreenPoint(Vector2 screenPos)
    {
        if (!IsOpen || _cardRect == null) return false;
        Camera cam = (_parentCanvas != null && _parentCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            ? _parentCanvas.worldCamera
            : null;
        return RectTransformUtility.RectangleContainsScreenPoint(_cardRect, screenPos, cam);
    }

    private SerializableColor CurrentColor
    {
        get
        {
            Color c = Color.HSVToRGB(_h, _s, _v);
            c.a = _useAlpha ? _a : 1f;
            return c;
        }
    }

    private void Emit(bool updateHex)
    {
        _changedThisSession = true;
        SerializableColor sc = CurrentColor;
        _previewSwatch.color = new Color(sc.r, sc.g, sc.b, 1f);
        if (updateHex && _hexInput != null)
        {
            _suppress = true;
            _hexInput.text = sc.ToHex(_useAlpha);
            _suppress = false;
        }
        float extraVal = _useExtra && _extraSlider != null ? _extraSlider.value : 0f;
        _onChanged?.Invoke(sc, extraVal);
    }

    /// <summary>Uses InverseTransformPoint (works in all Canvas modes) anchored to left column's right edge + 14px.</summary>
    private void PositionNear(RectTransform chipAnchor, RectTransform columnAnchor)
    {
        Rect rootRect = _rootRect.rect;
        float pw = _cardRect.sizeDelta.x;
        float ph = _cardRect.sizeDelta.y;

        float x = rootRect.xMin + 560f;
        float y = rootRect.yMax - 120f;

        if (columnAnchor != null)
        {
            Vector3[] colCorners = new Vector3[4];
            RuntimeCompat.GetWorldCorners(columnAnchor, colCorners);
            Vector3 localTR = _rootRect.InverseTransformPoint(colCorners[2]);
            x = localTR.x + 14f;
        }
        else if (chipAnchor != null)
        {
            Vector3[] corners = new Vector3[4];
            RuntimeCompat.GetWorldCorners(chipAnchor, corners);
            Vector3 localTR = _rootRect.InverseTransformPoint(corners[2]);
            x = localTR.x + 14f;
        }

        if (chipAnchor != null)
        {
            Vector3[] corners = new Vector3[4];
            RuntimeCompat.GetWorldCorners(chipAnchor, corners);
            Vector3 localTR = _rootRect.InverseTransformPoint(corners[2]);
            y = localTR.y + 10f;
        }

        x = Mathf.Clamp(x, rootRect.xMin + 16f, rootRect.xMax - pw - 16f);
        y = Mathf.Clamp(y, rootRect.yMin + ph + 20f, rootRect.yMax - 76f);
        _cardRect.anchoredPosition = new Vector2(x, y);
    }

    private void RebuildSVTexture()
    {
        if (_svTex == null) return;
        int w = _svTex.width, h = _svTex.height;
        for (int y = 0; y < h; y++)
        {
            float val = y / (float)(h - 1);
            for (int x = 0; x < w; x++)
            {
                float sat = x / (float)(w - 1);
                _svTex.SetPixel(x, y, Color.HSVToRGB(_h, sat, val));
            }
        }
        _svTex.Apply();
    }

    private static Texture2D BuildHueTexture()
    {
        var tex = new Texture2D(1, 128, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        for (int y = 0; y < 128; y++)
            tex.SetPixel(0, y, Color.HSVToRGB(y / 127f, 1f, 1f));
        tex.Apply();
        return tex;
    }

    private void UpdateReticles()
    {
        // Q5: Use live RectTransform dimensions instead of hardcoded constants
        if (_svReticle != null && _svImage != null)
        {
            Rect r = _svImage.rectTransform.rect;
            float w = r.width > 1f ? r.width : 178f;
            float h = r.height > 1f ? r.height : 160f;
            _svReticle.anchoredPosition = new Vector2(_s * w, _v * h);
        }
        if (_hueBar != null && _hueImage != null)
        {
            Rect r = _hueImage.rectTransform.rect;
            float h = r.height > 1f ? r.height : 160f;
            _hueBar.anchoredPosition = new Vector2(0f, _h * h);
        }
    }

    private void RecordRecent(SerializableColor col)
    {
        string hex = col.ToHex();
        _recentColors.RemoveAll(c => c.ToHex() == hex);
        _recentColors.Insert(0, col);
        if (_recentColors.Count > 8) _recentColors.RemoveAt(8);
    }

    private void RebuildRecentRow()
    {
        if (_recentHost == null) return;
        for (int i = _recentHost.childCount - 1; i >= 0; i--)
        {
            var go = _recentHost.GetChild(i).gameObject;
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
        }

        if (_activePresets != null && _activePresets.Count > 0)
        {
            for (int i = 0; i < _activePresets.Count; i++)
            {
                ColorPresetSwatch preset = _activePresets[i];
                var sw = NativeUIStyle.CreatePanel("Dev_" + i, _recentHost, preset.SwatchColor, borderColor: NativeUIStyle.BorderHairline);
                var btn = sw.gameObject.AddComponent<Button>();
                NativeUIStyle.ConfigureHoverColors(btn);
                btn.onClick.AddListener(() =>
                {
                    preset.OnSelected?.Invoke();
                    Color c = preset.PickColor;
                    Color.RGBToHSV(c, out _h, out _s, out _v);
                    RebuildSVTexture();
                    UpdateReticles();
                    Emit(updateHex: true);
                });
            }
            return;
        }

        for (int i = 0; i < 8; i++)
        {
            bool has = i < _recentColors.Count;
            Color swatchCol = has ? (Color)_recentColors[i] : new Color(0.10f, 0.10f, 0.11f, 0.45f);
            var sw = NativeUIStyle.CreatePanel("Rec_" + i, _recentHost, new Color(swatchCol.r, swatchCol.g, swatchCol.b, has ? 1f : 0.4f), borderColor: NativeUIStyle.BorderHairline);

            if (has)
            {
                SerializableColor captured = _recentColors[i];
                var btn = sw.gameObject.AddComponent<Button>();
                NativeUIStyle.ConfigureHoverColors(btn);
                btn.onClick.AddListener(() =>
                {
                    Color c = captured;
                    Color.RGBToHSV(c, out _h, out _s, out _v);
                    RebuildSVTexture();
                    UpdateReticles();
                    Emit(updateHex: true);
                });
            }
        }
    }

#if IL2CPP
    // IL2CPP: injected classes don't reliably receive EventSystem pointer callbacks, so the pad polls the mouse itself
    // (press must land on the pad as the topmost UI hit; it then keeps tracking until release, like a drag).
    internal sealed class SVPadHandler : MonoBehaviour
#else
    private sealed class SVPadHandler : MonoBehaviour, IPointerDownHandler, IDragHandler
#endif
    {
#if IL2CPP
        public SVPadHandler(System.IntPtr ptr) : base(ptr) { }

        private static readonly List<RaycastResult> s_hits = new List<RaycastResult>();
        private bool _dragging;
        private Vector2 _lastMouse = new Vector2(float.NaN, float.NaN);

        private void OnDisable() => _dragging = false;

        private void Update()
        {
            Vector2 mp = Input.mousePosition;
            if (Input.GetMouseButtonDown(0))
            {
                _dragging = IsTopmostUnder(mp);
                _lastMouse = new Vector2(float.NaN, float.NaN);
            }
            if (!_dragging) return;
            if (!Input.GetMouseButton(0)) { _dragging = false; return; }
            if (mp == _lastMouse) return;
            _lastMouse = mp;
            HandleScreen(mp, EventCamera());
        }

        private bool IsTopmostUnder(Vector2 mp)
        {
            var es = EventSystem.current;
            if (es == null) return false;
            s_hits.Clear();
            es.RaycastAll(new PointerEventData(es) { position = mp }, s_hits);
            return s_hits.Count > 0 && s_hits[0].gameObject != null && RuntimeCompat.Same(s_hits[0].gameObject, gameObject);
        }

        private Camera EventCamera()
        {
            var canvas = GetComponentInParent<Canvas>();
            if (canvas == null) return null;
            canvas = canvas.rootCanvas;
            return canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        }
#endif
        public Action<float, float> OnDragNormalized;

        public void OnPointerDown(PointerEventData eventData) => HandleScreen(eventData.position, eventData.pressEventCamera);
        public void OnDrag(PointerEventData eventData) => HandleScreen(eventData.position, eventData.pressEventCamera);

        private void HandleScreen(Vector2 screenPos, Camera cam)
        {
            var rt = RuntimeCompat.As<RectTransform>(transform);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screenPos, cam, out Vector2 lp))
            {
                Rect r = rt.rect;
                float nx = Mathf.InverseLerp(r.xMin, r.xMax, lp.x);
                float ny = Mathf.InverseLerp(r.yMin, r.yMax, lp.y);
                OnDragNormalized?.Invoke(nx, ny);
            }
        }
    }
}
