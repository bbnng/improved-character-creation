using System;
using System.Collections.Generic;
using RacemenuAvalon.Core;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Pure Fall of Avalon Bone & Ink native uGUI builder.
/// - ZERO Unity Outline components, ZERO gold-brown fills.
/// - Decorative frame edges, SelectedCorner, and ModPip all set LayoutElement.ignoreLayout = true.
/// - Every fixed row sets flexibleHeight = 0 and HLG.childForceExpandHeight = false.
/// - Slider diamond handles preserve aspect ratio (11x11) and bipolar sliders fill from the center zero tick.
/// - TMP_InputFields are wired while inactive so OnEnable constructs caret + selection highlight cleanly.
/// </summary>
public static class NativeUIStyle
{
    public static FontAsset NativeFont { get; set; }
    public static Material NativeFontMaterial { get; set; }
    public static Sprite HarvestedCornerSprite { get; set; }
    public static Sprite HarvestedScrollbarSprite { get; set; }

    public static readonly Color InkBg = new Color(0.043f, 0.043f, 0.047f, 0.94f);        // #0B0B0C
    public static readonly Color BandBg = new Color(0.071f, 0.071f, 0.078f, 0.85f);       // #121214 @ 85%
    public static readonly Color RowBg = new Color(0.055f, 0.055f, 0.062f, 0.82f);
    public static readonly Color RowHover = new Color(0.115f, 0.112f, 0.110f, 0.92f);
    public static readonly Color BorderHairline = new Color(0.227f, 0.216f, 0.200f, 0.85f); // #3A3733
    public static readonly Color BorderSelected = new Color(0.949f, 0.933f, 0.902f, 0.95f); // #F2EEE6
    public static readonly Color TextPrimary = new Color(0.851f, 0.827f, 0.780f, 1f);       // #D9D3C7
    public static readonly Color TextMuted = new Color(0.557f, 0.529f, 0.486f, 1f);         // #8E877C
    public static readonly Color TextSelected = new Color(0.949f, 0.933f, 0.902f, 1f);      // #F2EEE6
    public static readonly Color TrackBg = new Color(0.18f, 0.175f, 0.168f, 0.90f);
    public static readonly Color SliderFill = new Color(0.851f, 0.827f, 0.780f, 0.70f);     // Bone @ 70%

    public static Sprite CornerSprite => HarvestedCornerSprite != null ? HarvestedCornerSprite : NativeIcons.CornerSelected;

    public static RectTransform CreateRect(string name, Transform parent)
    {
        var go = RuntimeCompat.NewGameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go.GetComponent<RectTransform>();
    }

    public static Image CreatePanel(string name, Transform parent, Color fillColor, Color? borderColor = null)
    {
        NativeIcons.EnsureBuilt();
        var rt = CreateRect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        img.sprite = NativeIcons.White;
        img.color = fillColor;

        if (borderColor.HasValue)
            AddHairlineFrame(rt, borderColor.Value);

        return img;
    }

    public static void AddHairlineFrame(RectTransform parent, Color color)
    {
        MakeEdge(parent, "B_Top", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(0, -0.5f), color);
        MakeEdge(parent, "B_Bot", new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(0, 0.5f), color);
        MakeEdge(parent, "B_Left", new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 0), new Vector2(0.5f, 0), color);
        MakeEdge(parent, "B_Right", new Vector2(1, 0), new Vector2(1, 1), new Vector2(1, 0), new Vector2(-0.5f, 0), color);
    }

    private static void MakeEdge(RectTransform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 size, Vector2 pos, Color col)
    {
        var rt = CreateRect(name, parent);
        rt.anchorMin = aMin;
        rt.anchorMax = aMax;
        rt.sizeDelta = size;
        rt.anchoredPosition = pos;
        // ignoreLayout so parent LayoutGroups never lay out decorative border edges.
        var le = rt.gameObject.AddComponent<LayoutElement>();
        le.ignoreLayout = true;
        var img = rt.gameObject.AddComponent<Image>();
        img.sprite = NativeIcons.White;
        img.color = col;
        img.raycastTarget = false;
    }

    public static TextMeshProUGUI CreateText(
        string name, Transform parent, string text,
        float fontSize = 15f, Color? color = null,
        TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft,
        bool uppercaseTracked = false)
    {
        var rt = CreateRect(name, parent);
        var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
        if (NativeFont != null)
        {
            tmp.font = NativeFont;
            if (NativeFontMaterial != null)
                tmp.fontSharedMaterial = NativeFontMaterial;
        }
        tmp.text = uppercaseTracked ? text.ToUpperInvariant() : text;
        tmp.fontSize = fontSize;
        tmp.color = color ?? TextPrimary;
        tmp.alignment = align;
        tmp.characterSpacing = uppercaseTracked ? 3.5f : 0.4f;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        tmp.raycastTarget = false;
        return tmp;
    }

    public static HorizontalLayoutGroup CreateFixedRow(Transform parent, float height, float spacing = 6f, int padH = 0, bool forceExpandWidth = true)
    {
        var rt = CreateRect("Row", parent);
        var le = rt.gameObject.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0f;

        var hlg = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(padH, padH, 0, 0);
        hlg.spacing = spacing;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = forceExpandWidth;
        hlg.childForceExpandHeight = false;
        return hlg;
    }

    public static GameObject CreateSectionHeader(
        Transform parent, string title,
        string action1Label = null, Action onAction1 = null,
        string action2Label = null, Action onAction2 = null)
    {
        var wrap = CreateRect("Section_" + title, parent);
        var wrapLe = wrap.gameObject.AddComponent<LayoutElement>();
        wrapLe.minHeight = 30f;
        wrapLe.preferredHeight = 30f;
        wrapLe.flexibleHeight = 0f;

        var row = CreateFixedRow(wrap, 24f, 10f, forceExpandWidth: false);
        var rowRt = row.GetComponent<RectTransform>();
        rowRt.anchorMin = new Vector2(0f, 0.15f);
        rowRt.anchorMax = new Vector2(1f, 1f);
        rowRt.offsetMin = Vector2.zero;
        rowRt.offsetMax = Vector2.zero;

        var lbl = CreateText("Title", row.transform, title, 16f, TextPrimary, TextAlignmentOptions.BottomLeft, uppercaseTracked: true);
        var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1f;
        lblLe.preferredHeight = 24f;
        lblLe.flexibleHeight = 0f;

        if (!string.IsNullOrEmpty(action1Label))
            CreateTextLink("Act1", row.transform, action1Label, onAction1, 13f);
        if (!string.IsNullOrEmpty(action2Label))
            CreateTextLink("Act2", row.transform, action2Label, onAction2, 13f);

        var line = CreatePanel("Hairline", wrap, BorderHairline);
        line.rectTransform.anchorMin = new Vector2(0f, 0f);
        line.rectTransform.anchorMax = new Vector2(1f, 0f);
        line.rectTransform.sizeDelta = new Vector2(0f, 1f);
        line.rectTransform.anchoredPosition = new Vector2(0f, 1f);
        line.raycastTarget = false;

        return wrap.gameObject;
    }

    public static RectTransform CreateCollapsibleHeader(Transform parent, string title, GameObject targetBody, bool startExpanded, Action<bool> onToggled = null)
    {
        NativeIcons.EnsureBuilt();

        var rowImg = CreatePanel("Collapse_" + title, parent, BandBg);
        var le = rowImg.gameObject.AddComponent<LayoutElement>();
        le.minHeight = 28f;
        le.preferredHeight = 28f;
        le.flexibleHeight = 0f;

        var hlg = rowImg.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(8, 8, 0, 0);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        var chevImg = CreateRect("Chevron", rowImg.transform).gameObject.AddComponent<Image>();
        chevImg.sprite = NativeIcons.ChevronRight; // rotated to "down" by the CollapseAnimator
        chevImg.color = TextMuted;
        chevImg.raycastTarget = false;
        var chevLe = chevImg.gameObject.AddComponent<LayoutElement>();
        chevLe.minWidth = 14f; chevLe.preferredWidth = 14f;
        chevLe.minHeight = 14f; chevLe.preferredHeight = 14f;
        chevLe.flexibleHeight = 0f;

        var lbl = CreateText("Title", rowImg.transform, title, 14f, TextPrimary, TextAlignmentOptions.MidlineLeft, uppercaseTracked: true);
        var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1f;
        lblLe.preferredHeight = 24f;
        lblLe.flexibleHeight = 0f;

        bool expanded = startExpanded;
        var anim = CollapseAnimator.Attach(targetBody, chevImg.rectTransform, startExpanded);
        var btn = rowImg.gameObject.AddComponent<Button>();
        ConfigureHoverColors(btn);
        btn.onClick.AddListener(() =>
        {
            expanded = !expanded;
            anim.SetExpanded(expanded);
            onToggled?.Invoke(expanded);
        });
        return rowImg.rectTransform;
    }

    public static Button CreateTextLink(string name, Transform parent, string label, Action onClick, float fontSize = 13.5f, bool active = false)
    {
        var rt = CreateRect(name, parent);
        var le = rt.gameObject.AddComponent<LayoutElement>();
        le.minHeight = 22f;
        le.preferredHeight = 22f;
        le.flexibleHeight = 0f;
        le.flexibleWidth = 0f;

        var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
        if (NativeFont != null)
        {
            tmp.font = NativeFont;
            if (NativeFontMaterial != null) tmp.fontSharedMaterial = NativeFontMaterial;
        }
        tmp.text = label;
        tmp.fontSize = fontSize;
        tmp.color = active ? TextSelected : TextMuted;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.raycastTarget = true;

        var btn = rt.gameObject.AddComponent<Button>();
        btn.targetGraphic = tmp;
        var cb = btn.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.35f, 1.35f, 1.35f, 1f);
        cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        cb.fadeDuration = 0.06f;
        btn.colors = cb;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        return btn;
    }

    public static Button CreateButton(
        string name, Transform parent, string label, Action onClick,
        float height = 28f, float fontSize = 14f, bool selected = false, bool uppercase = false)
    {
        var img = CreatePanel(name, parent, selected ? RowHover : BandBg, borderColor: selected ? BorderSelected : BorderHairline);
        var le = img.gameObject.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0f;

        var btn = img.gameObject.AddComponent<Button>();
        ConfigureHoverColors(btn);
        if (onClick != null) btn.onClick.AddListener(() => onClick());

        var txt = CreateText("Label", img.transform, label, fontSize, selected ? TextSelected : TextPrimary, TextAlignmentOptions.Center, uppercase);
        StretchFill(txt.rectTransform, 6f, 6f, 2f, 2f);

        if (selected) AddSelectedCorner(img.rectTransform, 10f);
        return btn;
    }

    /// <summary>Toggles a CreateButton() button between its selected and normal look (fill, frame, corner tick, label).</summary>
    public static void SetButtonSelected(Button btn, bool selected)
    {
        if (btn == null) return;
        var img = btn.GetComponent<Image>();
        if (img != null) img.color = selected ? RowHover : BandBg;

        Color frame = selected ? BorderSelected : BorderHairline;
        foreach (string edge in new[] { "B_Top", "B_Bot", "B_Left", "B_Right" })
        {
            var e = btn.transform.Find(edge)?.GetComponent<Image>();
            if (e != null) e.color = frame;
        }

        var corner = btn.transform.Find("SelectedCorner");
        if (corner != null) corner.gameObject.SetActive(selected);
        else if (selected && img != null) AddSelectedCorner(img.rectTransform, 10f);

        var lbl = btn.transform.Find("Label")?.GetComponent<TextMeshProUGUI>();
        if (lbl != null) lbl.color = selected ? TextSelected : TextPrimary;
    }

    public static Button CreateIconButton(string name, Transform parent, Sprite icon, Action onClick, float size = 22f)
    {
        var rt = CreateRect(name, parent);
        var le = rt.gameObject.AddComponent<LayoutElement>();
        le.minWidth = size; le.preferredWidth = size; le.flexibleWidth = 0f;
        le.minHeight = size; le.preferredHeight = size; le.flexibleHeight = 0f;

        var bg = rt.gameObject.AddComponent<Image>();
        bg.sprite = NativeIcons.White;
        bg.color = new Color(0, 0, 0, 0.001f);

        var ic = CreateRect("Icon", rt).gameObject.AddComponent<Image>();
        ic.sprite = icon;
        ic.color = TextMuted;
        ic.preserveAspect = true;
        ic.raycastTarget = false;
        StretchFill(ic.rectTransform, 3f, 3f, 3f, 3f);

        var btn = rt.gameObject.AddComponent<Button>();
        btn.targetGraphic = ic;
        var cb = btn.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.5f, 1.5f, 1.5f, 1f);
        cb.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        cb.fadeDuration = 0.05f;
        btn.colors = cb;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        return btn;
    }

    public static void CreateCycleRow(Transform parent, string label, string[] options, int initialIndex, Action<int> onChanged)
    {
        var rowImg = CreatePanel("Cycle_" + label, parent, BandBg);
        var le = rowImg.gameObject.AddComponent<LayoutElement>();
        le.minHeight = 28f;
        le.preferredHeight = 28f;
        le.flexibleHeight = 0f;

        var hlg = rowImg.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 8, 0, 0);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        var lbl = CreateText("Label", rowImg.transform, label, 14.5f, TextMuted, TextAlignmentOptions.MidlineLeft);
        var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1f;
        lblLe.preferredHeight = 24f;
        lblLe.flexibleHeight = 0f;

        int idx = Mathf.Clamp(initialIndex, 0, Math.Max(0, options.Length - 1));
        TextMeshProUGUI valTxt = null;

        void Step(int delta)
        {
            if (options.Length == 0) return;
            idx = (idx + delta + options.Length) % options.Length;
            if (valTxt != null) valTxt.text = options[idx];
            onChanged?.Invoke(idx);
        }

        var prevBtn = CreateTextLink("Prev", rowImg.transform, "<", () => Step(-1), 16f);
        prevBtn.GetComponent<LayoutElement>().minWidth = 22f;
        prevBtn.GetComponent<LayoutElement>().preferredWidth = 22f;

        // Measure widest option cleanly so option text never truncates with "..."
        int maxChars = 4;
        foreach (string o in options) if (o != null && o.Length > maxChars) maxChars = o.Length;
        float valW = Mathf.Clamp(maxChars * 8.2f + 16f, 84f, 172f);

        valTxt = CreateText("Val", rowImg.transform, options.Length > 0 ? options[idx] : "", 14f, TextPrimary, TextAlignmentOptions.Center);
        var valLe = valTxt.gameObject.AddComponent<LayoutElement>();
        valLe.minWidth = valW;
        valLe.preferredWidth = valW;
        valLe.preferredHeight = 24f;
        valLe.flexibleHeight = 0f;

        var nextBtn = CreateTextLink("Next", rowImg.transform, ">", () => Step(+1), 16f);
        nextBtn.GetComponent<LayoutElement>().minWidth = 22f;
        nextBtn.GetComponent<LayoutElement>().preferredWidth = 22f;
    }

    public static Slider CreateSliderRow(
        Transform parent, string label, float min, float max, float initial, float defaultVal,
        Action<float> onChanged, bool displayAsPercentInt = true, string customFormat = "F2")
    {
        NativeIcons.EnsureBuilt();

        // Q9: Auto-widen symmetric bounds if stored value exceeds the current range
        if (initial < min) min = Mathf.Floor(initial * 2f) * 0.5f;
        if (initial > max) max = Mathf.Ceil(initial * 2f) * 0.5f;

        var rowImg = CreatePanel("Slider_" + label, parent, RowBg);
        var le = rowImg.gameObject.AddComponent<LayoutElement>();
        le.minHeight = 28f;
        le.preferredHeight = 28f;
        le.flexibleHeight = 0f;

        var hlg = rowImg.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 6, 0, 0);
        hlg.spacing = 8f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        var lbl = CreateText("Label", rowImg.transform, label, 14.5f, TextMuted, TextAlignmentOptions.MidlineLeft);
        var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
        lblLe.minWidth = 170f;
        lblLe.preferredWidth = 185f;
        lblLe.preferredHeight = 24f;
        lblLe.flexibleHeight = 0f;

        var slider = CreateBareSlider(rowImg.transform, min, max, initial, null, defaultVal);
        var slLe = slider.gameObject.AddComponent<LayoutElement>();
        slLe.flexibleWidth = 1f;
        slLe.minWidth = 96f;
        slLe.preferredHeight = 28f;
        slLe.flexibleHeight = 0f;

        string FormatVal(float v) => displayAsPercentInt ? Mathf.RoundToInt(v * 100f).ToString() : v.ToString(customFormat);

        var valTxt = CreateText("Value", rowImg.transform, FormatVal(slider.value), 14f, TextPrimary, TextAlignmentOptions.MidlineRight);
        // Size the value column for the WIDEST string this slider can show (e.g. "-0.040"), so negative / 3-decimal
        // values never collapse to "-0.0..."; never ellipsize the numeric readout.
        int valChars = Mathf.Max(FormatVal(min).Length, Mathf.Max(FormatVal(max).Length, FormatVal(slider.value).Length));
        float valW = Mathf.Max(42f, valChars * 9.0f + 4f);
        valTxt.overflowMode = TextOverflowModes.Overflow;
        var valLe = valTxt.gameObject.AddComponent<LayoutElement>();
        valLe.minWidth = valW;
        valLe.preferredWidth = valW;
        valLe.preferredHeight = 24f;
        valLe.flexibleHeight = 0f;

        Button resetBtn = CreateIconButton("Reset", rowImg.transform, NativeIcons.ResetArc, () =>
        {
            slider.value = defaultVal;
        }, size: 20f);

        void UpdateDirtyVisual(float v)
        {
            bool dirty = Mathf.Abs(v - defaultVal) > 0.005f;
            if (resetBtn != null && resetBtn.targetGraphic != null)
                resetBtn.targetGraphic.color = dirty ? TextPrimary : new Color(TextMuted.r, TextMuted.g, TextMuted.b, 0.22f);
            lbl.color = dirty ? TextPrimary : TextMuted;
        }

        UpdateDirtyVisual(slider.value);

        slider.onValueChanged.AddListener(v =>
        {
            valTxt.text = FormatVal(v);
            UpdateDirtyVisual(v);
            onChanged?.Invoke(v);
        });

        return slider;
    }

    public static Slider CreateBareSlider(Transform parent, float min, float max, float initial, Action<float> onChanged, float? defaultTickValue = null)
    {
        NativeIcons.EnsureBuilt();
        var sliderRt = CreateRect("Slider", parent);
        var slider = sliderRt.gameObject.AddComponent<Slider>();
        slider.minValue = min;
        slider.maxValue = max;
        slider.value = Mathf.Clamp(initial, min, max);
        slider.direction = Slider.Direction.LeftToRight;

        // Full-height invisible raycast hit area so clicking anywhere along the slider strip grabs it effortlessly
        var hitGo = RuntimeCompat.NewGameObject("HitArea", typeof(RectTransform), typeof(Image));
        hitGo.transform.SetParent(sliderRt, false);
        var hitImg = hitGo.GetComponent<Image>();
        hitImg.color = new Color(0f, 0f, 0f, 0f);
        hitImg.raycastTarget = true;
        var hitRt = hitGo.GetComponent<RectTransform>();
        hitRt.anchorMin = Vector2.zero;
        hitRt.anchorMax = Vector2.one;
        hitRt.offsetMin = new Vector2(-6f, 0f);
        hitRt.offsetMax = new Vector2(6f, 0f);

        // 2px crisp horizontal track
        var bg = CreatePanel("TrackBg", sliderRt, TrackBg);
        bg.rectTransform.anchorMin = new Vector2(0f, 0.5f);
        bg.rectTransform.anchorMax = new Vector2(1f, 0.5f);
        bg.rectTransform.sizeDelta = new Vector2(0f, 2f);
        bg.raycastTarget = false;

        // N10: Inset tick area by -10px to match handleArea & fillArea pixel-for-pixel!
        if (defaultTickValue.HasValue && max > min)
        {
            var tickArea = CreateRect("TickArea", sliderRt);
            tickArea.anchorMin = new Vector2(0f, 0.5f);
            tickArea.anchorMax = new Vector2(1f, 0.5f);
            tickArea.sizeDelta = new Vector2(-10f, 10f);

            float norm = Mathf.Clamp01((defaultTickValue.Value - min) / (max - min));
            var tick = CreatePanel("DefaultTick", tickArea, BorderHairline);
            tick.rectTransform.anchorMin = new Vector2(norm, 0.5f);
            tick.rectTransform.anchorMax = new Vector2(norm, 0.5f);
            tick.rectTransform.sizeDelta = new Vector2(1.5f, 9f);
            tick.raycastTarget = false;
        }

        // Fill (Q9: bipolar sliders fill cleanly from the center zero tick!)
        bool isBipolar = min < -0.001f && max > 0.001f;
        var fillArea = CreateRect("FillArea", sliderRt);
        fillArea.anchorMin = new Vector2(0f, 0.5f);
        fillArea.anchorMax = new Vector2(1f, 0.5f);
        fillArea.sizeDelta = new Vector2(-10f, 2f);
        var fill = CreatePanel("Fill", fillArea, SliderFill);
        fill.raycastTarget = false;

        if (isBipolar)
        {
            float zeroNorm = Mathf.Clamp01((0f - min) / (max - min));
            void UpdateBipolarFill(float v)
            {
                float curNorm = Mathf.Clamp01((v - min) / (max - min));
                fill.rectTransform.anchorMin = new Vector2(Mathf.Min(zeroNorm, curNorm), 0f);
                fill.rectTransform.anchorMax = new Vector2(Mathf.Max(zeroNorm, curNorm), 1f);
                fill.rectTransform.offsetMin = Vector2.zero;
                fill.rectTransform.offsetMax = Vector2.zero;
            }
            UpdateBipolarFill(slider.value);
            slider.onValueChanged.AddListener(UpdateBipolarFill);
        }
        else
        {
            StretchFill(fill.rectTransform);
            slider.fillRect = fill.rectTransform;
        }

        // Generous 26x26 invisible grab hitbox on the handle while keeping the crisp 12x12 diamond visual centered
        var handleArea = CreateRect("HandleArea", sliderRt);
        handleArea.anchorMin = new Vector2(0f, 0.5f);
        handleArea.anchorMax = new Vector2(1f, 0.5f);
        handleArea.sizeDelta = new Vector2(-10f, 26f);
        handleArea.anchoredPosition = Vector2.zero;

        var handleGo = RuntimeCompat.NewGameObject("Handle", typeof(RectTransform), typeof(Image));
        handleGo.transform.SetParent(handleArea, false);
        var handleHitImg = handleGo.GetComponent<Image>();
        handleHitImg.color = new Color(0f, 0f, 0f, 0f);
        handleHitImg.raycastTarget = true;
        var handleRt = handleGo.GetComponent<RectTransform>();
        handleRt.sizeDelta = new Vector2(26f, 0f);

        var handleVisGo = RuntimeCompat.NewGameObject("HandleVisual", typeof(RectTransform), typeof(Image));
        handleVisGo.transform.SetParent(handleRt, false);
        var handleImg = handleVisGo.GetComponent<Image>();
        handleImg.sprite = NativeIcons.Diamond;
        handleImg.color = TextSelected;
        handleImg.preserveAspect = true;
        handleImg.raycastTarget = false;
        var handleVisRt = handleVisGo.GetComponent<RectTransform>();
        handleVisRt.anchorMin = new Vector2(0.5f, 0.5f);
        handleVisRt.anchorMax = new Vector2(0.5f, 0.5f);
        handleVisRt.pivot = new Vector2(0.5f, 0.5f);
        handleVisRt.anchoredPosition = Vector2.zero;
        handleVisRt.sizeDelta = new Vector2(12f, 12f);

        slider.handleRect = handleRt;
        slider.targetGraphic = handleImg;

        if (onChanged != null) slider.onValueChanged.AddListener(v => onChanged(v));
        return slider;
    }

    public static Button CreateColorChip(
        Transform parent, string label, SerializableColor color, bool isCustomActive,
        Action<RectTransform, Image> onClick, float height = 30f)
    {
        NativeIcons.EnsureBuilt();
        var rowImg = CreatePanel("ColorChip_" + label, parent, BandBg, borderColor: isCustomActive ? BorderSelected : BorderHairline);
        var le = rowImg.gameObject.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0f;

        var hlg = rowImg.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(6, 8, 2, 2);
        hlg.spacing = 7f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        var swatch = CreatePanel("Swatch", rowImg.transform, new Color(color.r, color.g, color.b, 1f), borderColor: BorderHairline);
        float swSize = Mathf.Clamp(height - 10f, 14f, 22f);
        var swLe = swatch.gameObject.AddComponent<LayoutElement>();
        swLe.minWidth = swSize; swLe.preferredWidth = swSize; swLe.flexibleWidth = 0f;
        swLe.minHeight = swSize; swLe.preferredHeight = swSize; swLe.flexibleHeight = 0f;
        if (isCustomActive) AddSelectedCorner(swatch.rectTransform, 8f);

        var lbl = CreateText("Lbl", rowImg.transform, label, 13.5f, isCustomActive ? TextSelected : TextPrimary, TextAlignmentOptions.MidlineLeft);
        lbl.overflowMode = TextOverflowModes.Truncate;
        var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
        lblLe.flexibleWidth = 1f;
        lblLe.minHeight = height - 4f;
        lblLe.preferredHeight = height - 4f;
        lblLe.flexibleHeight = 0f;

        var btn = rowImg.gameObject.AddComponent<Button>();
        ConfigureHoverColors(btn);
        btn.onClick.AddListener(() => onClick?.Invoke(rowImg.rectTransform, swatch));
        return btn;
    }

    /// <summary>
    /// Native-styled asset tiles. Thumbnails fill in lazily (one generated per frame, cached in memory + on disk) so
    /// opening a tab never stalls. <paramref name="onVanilla"/> adds a leading "Vanilla" tile that removes the custom
    /// part of this category (shown only while a custom part is active).
    /// </summary>
    public static void CreateAssetTileGrid(
        Transform parent,
        IReadOnlyList<Engines.AssetEntry> entries,
        string activeId,
        Action<Engines.AssetEntry> onSelect,
        int columns = 6,
        Action onVanilla = null)
    {
        if (entries == null || entries.Count == 0) return;
        NativeIcons.EnsureBuilt();

        var gridGo = CreateRect("CustomAssetGrid", parent);
        var glg = gridGo.gameObject.AddComponent<GridLayoutGroup>();
        glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        glg.constraintCount = columns;
        glg.cellSize = new Vector2(68f, 76f);
        glg.spacing = new Vector2(6f, 6f);
        glg.padding = new RectOffset(4, 4, 4, 4);

        int tileCount = entries.Count + (onVanilla != null ? 1 : 0);
        int rows = Mathf.CeilToInt(tileCount / (float)columns);
        float totalH = rows * 76f + Mathf.Max(0, rows - 1) * 6f + 8f;
        var le = gridGo.gameObject.AddComponent<LayoutElement>();
        le.minHeight = totalH;
        le.preferredHeight = totalH;
        le.flexibleHeight = 0f;

        if (onVanilla != null)
        {
            var vt = CreatePanel("Tile_Vanilla", gridGo, BandBg, borderColor: BorderHairline);
            var vbtn = vt.gameObject.AddComponent<Button>();
            ConfigureHoverColors(vbtn);
            vbtn.onClick.AddListener(() => onVanilla());
            var vm = CreateText("Mono", vt.transform, "VANILLA", 10.5f, TextPrimary, TextAlignmentOptions.Center, uppercaseTracked: true);
            StretchFill(vm.rectTransform, 4f, 4f, 4f, 18f);
            var vcap = CreateText("Cap", vt.transform, "Use Vanilla", 10.5f, TextMuted, TextAlignmentOptions.Center);
            vcap.rectTransform.anchorMin = new Vector2(0f, 0f);
            vcap.rectTransform.anchorMax = new Vector2(1f, 0f);
            vcap.rectTransform.sizeDelta = new Vector2(-4f, 16f);
            vcap.rectTransform.anchoredPosition = new Vector2(0f, 9f);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            bool selected = string.Equals(activeId, entry.Id, StringComparison.OrdinalIgnoreCase);

            var tile = CreatePanel("Tile_" + i, gridGo, BandBg, borderColor: selected ? BorderSelected : BorderHairline);
            var btn = tile.gameObject.AddComponent<Button>();
            ConfigureHoverColors(btn);
            btn.onClick.AddListener(() => onSelect?.Invoke(entry));

            var raw = CreateRect("Thumb", tile.transform).gameObject.AddComponent<RawImage>();
            raw.raycastTarget = false;
            StretchFill(raw.rectTransform, 3f, 3f, 3f, 18f);
            var mTxt = CreateText("Mono", tile.transform, GetMonogram(entry.DisplayName), 18f, TextPrimary, TextAlignmentOptions.Center, uppercaseTracked: true);
            StretchFill(mTxt.rectTransform, 4f, 4f, 4f, 18f);
            raw.enabled = false;
            if (entry.Source != Engines.AssetSourceKind.VanillaTemplate)
            {
                if (Plugin.Assets.TryGetThumbnail(entry, out var ready) && ready != null)
                {
                    raw.texture = ready; raw.enabled = true; mTxt.gameObject.SetActive(false);
                }
                else if (ready == null)
                {
                    var lazy = tile.gameObject.AddComponent<LazyAssetThumb>();
                    lazy.Entry = entry; lazy.Raw = raw; lazy.Mono = mTxt;
                }
            }

            string cleanName = entry.DisplayName;
            int br = cleanName.IndexOf(']');
            if (br >= 0 && br + 1 < cleanName.Length) cleanName = cleanName.Substring(br + 1).Trim();
            var cap = CreateText("Cap", tile.transform, cleanName, 10.5f, TextMuted, TextAlignmentOptions.Center);
            cap.overflowMode = TextOverflowModes.Ellipsis;
            cap.rectTransform.anchorMin = new Vector2(0f, 0f);
            cap.rectTransform.anchorMax = new Vector2(1f, 0f);
            cap.rectTransform.sizeDelta = new Vector2(-4f, 16f);
            cap.rectTransform.anchoredPosition = new Vector2(0f, 9f);

            if (entry.Source != Engines.AssetSourceKind.VanillaTemplate)
            {
                var pip = CreateRect("ModPip", tile.transform).gameObject.AddComponent<Image>();
                pip.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                pip.sprite = NativeIcons.ModPip;
                pip.color = TextSelected;
                pip.raycastTarget = false;
                pip.rectTransform.anchorMin = new Vector2(1f, 1f);
                pip.rectTransform.anchorMax = new Vector2(1f, 1f);
                pip.rectTransform.pivot = new Vector2(1f, 1f);
                pip.rectTransform.sizeDelta = new Vector2(9f, 9f);
                pip.rectTransform.anchoredPosition = new Vector2(-3f, -3f);
            }

            if (selected) AddSelectedCorner(tile.rectTransform, 14f);
        }
    }

    public static void AddSelectedCorner(RectTransform parent, float size)
    {
        var corner = CreateRect("SelectedCorner", parent).gameObject.AddComponent<Image>();
        corner.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        corner.sprite = CornerSprite;
        corner.color = TextSelected;
        corner.raycastTarget = false;
        corner.rectTransform.anchorMin = Vector2.zero;
        corner.rectTransform.anchorMax = Vector2.zero;
        corner.rectTransform.pivot = Vector2.zero;
        corner.rectTransform.sizeDelta = new Vector2(size, size);
        corner.rectTransform.anchoredPosition = new Vector2(1f, 1f);
    }

    /// <summary>
    /// Deactivates container before adding & wiring TMP_InputField so OnEnable creates caret + selection highlight.
    /// </summary>
    public static TMP_InputField CreateInputField(Transform parent, string placeholder, string initial, Action<string> onChanged, float height = 28f)
    {
        var bg = CreatePanel("Input_" + placeholder, parent, BandBg, borderColor: BorderHairline);
        bg.gameObject.SetActive(false);

        var le = bg.gameObject.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0f;
        le.flexibleWidth = 1f;

        var viewport = CreateRect("TextArea", bg.transform);
        StretchFill(viewport, 6f, 6f, 1f, 1f);
        viewport.gameObject.AddComponent<RectMask2D>();

        var ph = CreateText("Placeholder", viewport, placeholder, 13f, TextMuted, TextAlignmentOptions.MidlineLeft);
        ph.overflowMode = TextOverflowModes.Overflow;
        StretchFill(ph.rectTransform);

        var txt = CreateText("Text", viewport, initial ?? "", 13f, TextPrimary, TextAlignmentOptions.MidlineLeft);
        txt.overflowMode = TextOverflowModes.Overflow;
        StretchFill(txt.rectTransform);

        var input = bg.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = txt;
        input.placeholder = ph;
        input.text = initial ?? "";
        input.caretColor = TextSelected;
        input.selectionColor = new Color(0.85f, 0.83f, 0.78f, 0.30f);
        if (onChanged != null) input.onValueChanged.AddListener(v => onChanged(v));

        bg.gameObject.SetActive(true);
        return input;
    }

    public static RectTransform CreateScrollView(Transform parent, out ScrollRect scrollRect)
    {
        NativeIcons.EnsureBuilt();
        var root = CreateRect("ScrollView", parent);
        var rootLe = root.gameObject.AddComponent<LayoutElement>();
        rootLe.flexibleHeight = 1f;
        rootLe.flexibleWidth = 1f;

        scrollRect = root.gameObject.AddComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 32f;

        var vp = CreateRect("Viewport", root);
        vp.anchorMin = Vector2.zero;
        vp.anchorMax = Vector2.one;
        vp.offsetMin = Vector2.zero;
        vp.offsetMax = new Vector2(-10f, 0f);
        vp.gameObject.AddComponent<RectMask2D>();
        var vpImg = vp.gameObject.AddComponent<Image>();
        vpImg.color = new Color(0, 0, 0, 0.001f);
        scrollRect.viewport = vp;

        var content = CreateRect("Content", vp);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;

        var vlg = content.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(8, 10, 4, 16);
        vlg.spacing = 4f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        var csf = content.gameObject.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scrollRect.content = content;

        var sbBg = CreatePanel("Scrollbar", root, new Color(0.14f, 0.14f, 0.15f, 0.45f));
        sbBg.rectTransform.anchorMin = new Vector2(1f, 0f);
        sbBg.rectTransform.anchorMax = new Vector2(1f, 1f);
        sbBg.rectTransform.pivot = new Vector2(1f, 0.5f);
        sbBg.rectTransform.sizeDelta = new Vector2(4f, 0f);

        var sbHandle = CreatePanel("Handle", sbBg.transform, TextSelected);
        if (HarvestedScrollbarSprite != null)
        {
            sbHandle.sprite = HarvestedScrollbarSprite;
            if (HarvestedScrollbarSprite.border != Vector4.zero)
                sbHandle.type = Image.Type.Sliced; // Q10
        }
        StretchFill(sbHandle.rectTransform);

        var sb = sbBg.gameObject.AddComponent<Scrollbar>();
        sb.direction = Scrollbar.Direction.BottomToTop;
        sb.handleRect = sbHandle.rectTransform;
        sb.targetGraphic = sbHandle;
        scrollRect.verticalScrollbar = sb;
        scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

        return content;
    }

    /// <summary>Always assigns targetGraphic so runtime-added Unity Buttons show hover/press tint.</summary>
    public static void ConfigureHoverColors(Button btn)
    {
        btn.targetGraphic ??= btn.GetComponent<Graphic>();
        var cb = btn.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.25f, 1.24f, 1.22f, 1f);
        cb.pressedColor = new Color(0.82f, 0.80f, 0.78f, 1f);
        cb.fadeDuration = 0.06f;
        btn.colors = cb;
    }

    public static void StretchFill(RectTransform rt, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    public static void ValidateLayoutHeights(Transform root)
    {
        if (root == null) return;
        Canvas.ForceUpdateCanvases();
        foreach (var le in root.GetComponentsInChildren<LayoutElement>(false))
        {
            if (le.ignoreLayout) continue;
            if (le.flexibleHeight == 0f && le.preferredHeight > 0f)
            {
                var rt = RuntimeCompat.As<RectTransform>(le.transform);
                if (rt != null && rt.rect.height > le.preferredHeight + 2.5f)
                {
                    Plugin.Log.LogWarning($"[LayoutAssert] Row '{le.gameObject.name}' stretched to {rt.rect.height:F1}px (preferred {le.preferredHeight:F1}px)");
                }
            }
        }
    }

    private static string GetMonogram(string displayName)
    {
        string clean = displayName;
        int br = clean.IndexOf(']');
        if (br >= 0 && br + 1 < clean.Length) clean = clean.Substring(br + 1).Trim();
        var parts = clean.Split(new[] { ' ', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        return clean.Length >= 2 ? clean.Substring(0, 2).ToUpperInvariant() : clean.ToUpperInvariant();
    }
}

/// <summary>Fills a tile's thumbnail once the registry has generated it (budgeted to one build per frame).</summary>
public sealed class LazyAssetThumb : MonoBehaviour
{
#if IL2CPP
    public LazyAssetThumb(System.IntPtr ptr) : base(ptr) { }
#endif
    public Engines.AssetEntry Entry;
    public RawImage Raw;
    public TextMeshProUGUI Mono;

    private void Update()
    {
        if (Entry == null || Raw == null) { Destroy(this); return; }
        if (!Plugin.Assets.TryGetThumbnail(Entry, out var tex)) return; // still queued
        if (tex != null)
        {
            Raw.texture = tex;
            Raw.enabled = true;
            if (Mono != null) Mono.gameObject.SetActive(false);
        }
        Destroy(this);
    }
}
