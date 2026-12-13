using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.TG.MVC;
using Awaken.TG.MVC.UI.Handlers.States;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Parts;
using Awaken.TG.Main.UI.Components;
using Awaken.TG.Main.UI.RawImageRendering;
using Awaken.TG.Main.UI.TitleScreen.Loading;
using Awaken.TG.Main.Utility.UI;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using RacemenuAvalon.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

public enum CustomCreatorTab
{
    None,
    Sculpt,
    Presets
}

/// <summary>
/// Unified 7-tab integration into Fall of Avalon's native VCharacterCreator:
/// - Attached in CharacterCreator.OnFullyInitialized (after View, Tabs, and Body tab are live), reading hosts from view directly.
/// - Clones custom tabs into templateBtn.transform.parent (before Name), hooks ARButton.OnClick on every vanilla tab, restores selection by type.
/// - Never mutates vanilla's shared ContentHost; picks shallowest tab-level ScrollRect or creates RM_TabScroll inside tabView; sets explicit width on RM_TabExtension.
/// - Splits OnVanillaTabSpawned vs RefreshVanillaExtension, saves scroll before tab swap, uses Canvas-mode-safe InverseTransformPoint, harvests clean body font from VCCPartHost.
/// </summary>
public sealed class NativeRaceMenuHost
{
    public bool IsAttached => _creatorView != null && _overlayRoot != null;
    public bool IsOpen => IsAttached;
    /// <summary>The Character Creator preview body is (re)loading; the ready step in Update applies the profile once it is live.</summary>
    public bool IsWaitingForPreviewBody => _waitingForPreviewBody || _pendingVanillaSnapshotRefresh;
    public CharacterCreator ActiveCreatorModel => _creatorModel;
    public CustomCreatorTab ActiveCustomTab { get; private set; } = CustomCreatorTab.None;
    public bool IsActiveSculptMode => ActiveCustomTab == CustomCreatorTab.Sculpt && _activeSculptMode;
    public bool IsBrushPickerOpen => _brushPickerOpen;
    public bool SuppressNextPresetRefresh { get; set; }
    public bool IsVanillaFaceResetting { get; set; }
    public bool ShouldHideGameCursor => IsAttached && IsActiveSculptMode && !_brushPickerOpen && !IsCameraNavigating && _appHasFocus &&
                                        !MiddleMouseAutoScroll.IsScrolling;

    public bool IsCameraNavigating => ViewportCam.IsZBrushNavigating;
    public bool IsResizingBrush => ViewportCam.IsResizingBrush;
    public Vector2 BrushResizeAnchorScreen => ViewportCam.BrushResizeAnchorScreen;
    public NativeColorPopover ColorPopover { get; } = new NativeColorPopover();
    public GeneralUndoHistory GeneralUndo { get; } = new GeneralUndoHistory();
    public ViewportCameraController ViewportCam { get; } = new ViewportCameraController();
    private readonly MiddleMouseAutoScroll _menuAutoScroll = new MiddleMouseAutoScroll();
    public RectTransform LeftColumnAnchor =>
        _customContentHost != null && _customContentHost.gameObject.activeInHierarchy
        ? _customContentHost
        : (_creatorView != null ? RuntimeCompat.As<RectTransform>(_creatorView.ContentHost) : null);

    private VCharacterCreator _creatorView;
    private CharacterCreator _creatorModel;
    private CharacterCreator _suppressedCreator; // never re-attach to a closing or failed CharacterCreator
    private bool _waitingForPreviewBody;         // refresh initial Body extension once HeroRenderer finishes loading preview body
    private bool _pendingVanillaSnapshotRefresh; // re-snapshot vanilla morph defaults once async RefreshPreset completes
    private float _quickMorphReapplyTimer;
    private float _nextCreatorPollTime;
    private float _nextUndoTickTime;
    private bool _activeSculptMode;
    private bool _appHasFocus = true;
    private Canvas _parentCanvas;
    private GameObject _overlayRoot;
    private RectTransform _customContentHost;
    private CanvasGroup _customContentGroup;
    private CanvasGroup _tabButtonsGroup;
    private RectTransform _customPanelBody;
    private ScrollRect _customScrollRect;
    private VCharacterCreatorTab _activeVanillaTab;
    private Transform _vanillaButtonsParent;

    // Body tab floating [F] prompt viewport clipper
    private RectTransform _bodyRandomPromptRt;
    private CanvasGroup _bodyRandomPromptGroup;
    private RectTransform _bodyScrollViewport;

    // Active Sculpt Mode HUD (isolated wireframe/mask sub-canvas + zero-lag 512x512 Image brush rings + Hold-B Picker)
    private SculptOverlayGraphic _sculptOverlay;
    private bool _sculptOverlayHadMesh;
    private RectTransform _brushCursorLayerRt;
    private RectTransform _brushCursorRt;
    private BrushRingGraphic _brushCursorImg;
    private RectTransform _brushCenterDotRt;
    private Image _brushCenterDotImg;
    private RectTransform _brushSymRingRt;
    private BrushRingGraphic _brushSymRingImg;
    private Vector3 _brushRingNormal, _brushSymRingNormal;
    private bool _brushRingNormalValid, _brushSymRingNormalValid;
    private float _brushSymRingAlpha = 1f, _brushSymDotAlpha = 1f;
    private RectTransform _brushSymDotRt;
    private Image _brushSymDotImg;
    private GameObject _sculptModeBannerGo;
    private TextMeshProUGUI _sculptModeBannerTxt;
    private string _lastSculptBannerText;
    private RectTransform _brushSizeReadoutRt;
    private TextMeshProUGUI _brushSizeReadoutTxt;
    private string _lastBrushSizeText;

    // ZBrush Hold-B Brush Picker Popup
    private RectTransform _brushPickerRt;
    private bool _brushPickerOpen;
    private int _brushPickerHoveredIdx = -1;
    private readonly List<BrushPickerTile> _brushPickerTiles = new List<BrushPickerTile>();
    private readonly List<BrushPickerTile> _brushPickerTargetTiles = new List<BrushPickerTile>();
    private RectTransform _brushPickerTargetRowRt;
    private RectTransform _brushPickerIntensityRowRt;
    private RectTransform _brushPickerIntensityTrackRt;
    private RectTransform _brushPickerIntensityFillRt;
    private RectTransform _brushPickerIntensityThumbRt;
    private TextMeshProUGUI _brushPickerIntensityValTxt;
    private Image _brushPickerIntensityRowBg;
    private bool _brushPickerDraggingIntensity;
    private const float PickerIntensityMin = 0.001f;
    private const float PickerIntensityMax = 0.040f;

    private sealed class BrushPickerTile
    {
        public RectTransform Rect;
        public Image Bg;
        public GameObject SelectedCorner;
        public TextMeshProUGUI Label;
        public string Title;
        public Action OnPick;
    }

    private GameObject _sculptTabBtnGo;
    private GameObject _sculptTabSelection;
    private GameObject _presetsTabBtnGo;
    private GameObject _presetsTabSelection;

    private TextMeshProUGUI _toastLabel;
    private GameObject _toastGo;
    private float _toastTimer;

    private readonly Dictionary<string, float> _scrollPositions = new Dictionary<string, float>();
    private readonly List<ARButton> _hookedVanillaButtons = new List<ARButton>();
    private readonly NativePanels _panels = new NativePanels();

    private static FieldInfo _fTitle;
    private static FieldInfo _fSelection;
    private static FieldInfo _fButtonConfig;
    private static FieldInfo _fChangingLock;
    private static FieldInfo _fBodySkinColor;
    private static FieldInfo _fBodyRandomPromptView;
    private static FieldInfo _fFaceEyesColor;
    private static FieldInfo _fHairColor;
    private static FieldInfo _fBeardColor;
    private static FieldInfo _fFaceTattooColor;
    private static FieldInfo _fBodyTattooColor;
    private static FieldInfo _fOnlyCharacterPanel;

    public void AttachTo(CharacterCreator creator)
    {
        if (creator == null || creator.HasBeenDiscarded) return;
        if (RuntimeCompat.Same(creator, _suppressedCreator)) return;
        var view = creator.View<VCharacterCreator>();
        if (view == null) return;
        if (_creatorView == view && _overlayRoot != null) return;

        Detach(suppressCurrent: false);
        // Every creator session (hero or NPC studio) starts on tattoo layer slot 1
        TattooSlots.SetActive(true, 0);
        TattooSlots.SetActive(false, 0);

        try
        {
            _creatorModel = creator;
            _creatorView = view;
            _parentCanvas = view.GetComponentInParent<Canvas>();
            _waitingForPreviewBody = true; // will rebuild once HeroRenderer finishes loading preview body
            _appHasFocus = Application.isFocused;
            NativeIcons.EnsureBuilt();

            // Fresh New Game CharacterCreator (_onlyCharacterPanel == false): ALWAYS start with a clean vanilla slate!
            // (F8 showracemenu & NPC Editor set _onlyCharacterPanel == true and keep the target's existing customizations.)
            _fOnlyCharacterPanel ??= RuntimeCompat.Field(typeof(CharacterCreator), "_onlyCharacterPanel");
            bool isNpcCreator = Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(creator);
            bool isMidGameShowRaceMenu = _fOnlyCharacterPanel?.GetValue(creator) is bool onlyPanel && onlyPanel;
            if (!isMidGameShowRaceMenu && !isNpcCreator)
            {
                Plugin.CoSave.ResetKeys(); // never overwrite any previously loaded save's co-save on New Game
                Plugin.NpcAddon?.OnNewGame(); // per-save NPC edits belong to the previous world (global overrides stay)
                Plugin.HeroState = new RaceMenuState();
                Plugin.BodyMorphs.ResetSessionState();
                Plugin.Sculpt.ResetSessionState();
                // Restore vanilla GPU vertices of any head/companion mesh the face sliders touched for the previous character
                // (the same KandraMesh is reused by the new preview, so stale face morphs would otherwise stay on screen).
                Plugin.FaceMorphs.ResetSessionState();
                Plugin.Log.LogInfo("[NativeUI] New Game Character Creator detected — reset RaceMenu state to clean vanilla baseline.");
            }

            HarvestVanillaAssets(view);

            Plugin.Target.Refresh();
            Plugin.Morphs.MarkVanillaSnapshotDirty();
            Plugin.Morphs.ScanTarget(Plugin.Target, force: true);
            Plugin.Bones.RefreshRig(Plugin.Target, force: true);
            Plugin.Bones.MigrateLegacyFingerScales(Plugin.ActiveState);
            Plugin.Assets.EnsureVanillaHarvested();

            var rootRt = NativeUIStyle.CreateRect("RaceMenuAvalon_Overlay", view.transform);
            NativeUIStyle.StretchFill(rootRt);
            _overlayRoot = rootRt.gameObject;

            BuildCustomContentHost(rootRt);
            InjectCustomTabButtons(hideNameTab: isNpcCreator);

            ColorPopover.Build(rootRt);
            ViewportCam.Attach(_creatorModel, _creatorView, rootRt);
            BuildSculptModeHud(rootRt);
            BuildToast(rootRt);

            if (isNpcCreator)
                Plugin.NpcAddon.CustomizeCreatorUI(_creatorModel, _creatorView, rootRt);

            ActiveCustomTab = CustomCreatorTab.None;
            _activeSculptMode = false;
            _customContentHost.gameObject.SetActive(false);

            // The first tab (Body) already spawned during CharacterCreator.OnFullyInitialized -> inject it now.
            var initialTab = _creatorView.ContentHost != null
                ? _creatorView.ContentHost.GetComponentInChildren<VCharacterCreatorTab>(true)
                : null;
            if (initialTab != null)
                OnVanillaTabSpawned(initialTab);

            Plugin.Log.LogInfo(isNpcCreator
                ? "[NativeUI] Attached RaceMenu Avalon inside VCharacterCreator (NPC Editor mode)."
                : "[NativeUI] Attached unified 7-tab RaceMenu Avalon cleanly inside VCharacterCreator.");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[NativeUI] AttachTo failed, suppressing retries for this creator: {ex}");
            Detach(suppressCurrent: true);
        }
    }

    public void Detach(bool suppressCurrent = false)
    {
        var detachingCreator = _creatorModel;
        if (suppressCurrent && _creatorModel != null)
            _suppressedCreator = _creatorModel;

        SetActiveSculptMode(false);
        _menuAutoScroll.Reset();
        RestoreSystemCursor();
        Plugin.Sculpt.SculptModeActive = false;
        _waitingForPreviewBody = false;
        _pendingVanillaSnapshotRefresh = false;
        _quickMorphReapplyTimer = 0f;
        ViewportCam.Detach();
        ColorPopover.Close();
        GeneralUndo.Reset();
        if (detachingCreator != null)
            Plugin.NpcAddon?.OnCreatorDetached(detachingCreator);

        if (_tabButtonsGroup != null)
        {
            _tabButtonsGroup.alpha = 1f;
            _tabButtonsGroup.blocksRaycasts = true;
            _tabButtonsGroup.interactable = true;
            _tabButtonsGroup = null;
        }

        foreach (var arBtn in _hookedVanillaButtons)
        {
            if (arBtn != null) RuntimeCompat.RemoveOnClick(arBtn, ExitCustomTab);
        }
        _hookedVanillaButtons.Clear();

        if (_sculptTabBtnGo != null) { UnityEngine.Object.Destroy(_sculptTabBtnGo); _sculptTabBtnGo = null; }
        if (_presetsTabBtnGo != null) { UnityEngine.Object.Destroy(_presetsTabBtnGo); _presetsTabBtnGo = null; }
        if (_overlayRoot != null) { UnityEngine.Object.Destroy(_overlayRoot); _overlayRoot = null; }

        _sculptTabSelection = null;
        _presetsTabSelection = null;
        _vanillaButtonsParent = null;
        _customContentHost = null;
        _customContentGroup = null;
        _customPanelBody = null;
        _customScrollRect = null;
        _bodyRandomPromptRt = null;
        _bodyRandomPromptGroup = null;
        _bodyScrollViewport = null;
        _sculptOverlay = null;
        _sculptOverlayHadMesh = false;
        _brushCursorLayerRt = null;
        _brushCursorRt = null;
        _brushCursorImg = null;
        _brushCenterDotRt = null;
        _brushCenterDotImg = null;
        _brushSymRingRt = null;
        _brushSymRingImg = null;
        _brushSymDotRt = null;
        _brushSymDotImg = null;
        _sculptModeBannerGo = null;
        _sculptModeBannerTxt = null;
        _brushSizeReadoutRt = null;
        _brushSizeReadoutTxt = null;
        _brushPickerRt = null;
        _brushPickerOpen = false;
        _brushPickerHoveredIdx = -1;
        _brushPickerDraggingIntensity = false;
        _brushPickerIntensityRowRt = null;
        _brushPickerIntensityTrackRt = null;
        _brushPickerIntensityFillRt = null;
        _brushPickerIntensityThumbRt = null;
        _brushPickerIntensityValTxt = null;
        _brushPickerIntensityRowBg = null;
        _brushPickerTargetRowRt = null;
        _brushPickerTargetTiles.Clear();
        _brushPickerTiles.Clear();
        _activeVanillaTab = null;
        _toastGo = null;
        _toastLabel = null;
        _creatorView = null;
        _creatorModel = null;
        _parentCanvas = null;
        ActiveCustomTab = CustomCreatorTab.None;
    }

    private void HarvestVanillaAssets(VCharacterCreator view)
    {
        // Prefer harvesting clean body font/material from a VCCPartHost label; fallback to title
        TextMeshProUGUI bodySample = null;
        if (view.ContentHost != null)
        {
            var hostComp = view.ContentHost.GetComponentInChildren<VCCPartHost>(true);
            if (hostComp != null)
                bodySample = hostComp.GetComponentInChildren<TextMeshProUGUI>(true);
        }

        if (bodySample != null && bodySample.font != null)
        {
            NativeUIStyle.NativeFont = bodySample.font;
            NativeUIStyle.NativeFontMaterial = bodySample.fontSharedMaterial;
        }
        else
        {
            _fTitle ??= RuntimeCompat.Field(typeof(VCharacterCreator), "title");
            var titleTmp = _fTitle?.GetValue(view) as TextMeshProUGUI;
            if (titleTmp != null && titleTmp.font != null)
            {
                NativeUIStyle.NativeFont = titleTmp.font;
                NativeUIStyle.NativeFontMaterial = titleTmp.font.material; // clean base material, not title's drop-shadow/outline
            }
        }

        HarvestScrollbarSprite(view);
    }

    private static void HarvestScrollbarSprite(Component root)
    {
        if (NativeUIStyle.HarvestedScrollbarSprite != null || root == null) return;
        foreach (var sb in root.GetComponentsInChildren<Scrollbar>(true))
        {
            if (sb.handleRect != null)
            {
                var img = sb.handleRect.GetComponent<Image>();
                if (img != null && img.sprite != null)
                {
                    NativeUIStyle.HarvestedScrollbarSprite = img.sprite;
                    break;
                }
            }
        }
    }

    private void BuildCustomContentHost(RectTransform rootRt)
    {
        var hostRt = NativeUIStyle.CreateRect("RM_CustomContentHost", rootRt);
        _customContentHost = hostRt;
        _customContentGroup = hostRt.gameObject.AddComponent<CanvasGroup>();
        SyncCustomHostToContentHost();

        var vlg = hostRt.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(0, 0, 0, 0);
        vlg.spacing = 6f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        _customPanelBody = NativeUIStyle.CreateScrollView(hostRt, out _customScrollRect);
    }

    /// <summary>Uses InverseTransformPoint (works in ScreenSpaceOverlay and ScreenSpaceCamera canvases).</summary>
    private void SyncCustomHostToContentHost()
    {
        if (_customContentHost == null || _creatorView == null) return;
        var nativeHost = RuntimeCompat.As<RectTransform>(_creatorView.ContentHost);
        var parentRt = RuntimeCompat.As<RectTransform>(_customContentHost.parent);
        if (nativeHost != null && parentRt != null)
        {
            Vector3[] corners = new Vector3[4];
            RuntimeCompat.GetWorldCorners(nativeHost, corners);
            Vector3 bl = parentRt.InverseTransformPoint(corners[0]);
            Vector3 tr = parentRt.InverseTransformPoint(corners[2]);
            if (tr.x - bl.x > 80f && tr.y - bl.y > 80f)
            {
                _customContentHost.anchorMin = new Vector2(0.5f, 0.5f);
                _customContentHost.anchorMax = new Vector2(0.5f, 0.5f);
                _customContentHost.pivot = new Vector2(0.5f, 0.5f);
                _customContentHost.anchoredPosition = new Vector2((bl.x + tr.x) * 0.5f, (bl.y + tr.y) * 0.5f);
                _customContentHost.sizeDelta = new Vector2(tr.x - bl.x, tr.y - bl.y);
                return;
            }
        }

        _customContentHost.anchorMin = new Vector2(0f, 0f);
        _customContentHost.anchorMax = new Vector2(0f, 1f);
        _customContentHost.pivot = new Vector2(0f, 0.5f);
        _customContentHost.offsetMin = new Vector2(40f, 76f);
        _customContentHost.offsetMax = new Vector2(610f, -210f);
    }

    /// <summary>Clones Sculpt & Presets buttons into templateBtn.transform.parent right before Name, and hooks ARButton.OnClick on every vanilla button.</summary>
    private void InjectCustomTabButtons(bool hideNameTab = false)
    {
        if (_creatorView?.TabButtonsHost == null) return;
        var vanillaBtns = _creatorView.TabButtonsHost.GetComponentsInChildren<VCCharacterCreatorTabButton>(true);
        if (vanillaBtns == null || vanillaBtns.Length == 0)
        {
            Plugin.Log.LogWarning("[NativeUI] No VCCharacterCreatorTabButton found under TabButtonsHost.");
            return;
        }

        _vanillaButtonsParent = vanillaBtns[0].transform.parent;

        // Hook Awaken's ARButton.OnClick on every vanilla tab button so returning even to the same tab exits Sculpt/Presets.
        int nameIndex = _vanillaButtonsParent.childCount - 1;
        for (int i = 0; i < vanillaBtns.Length; i++)
        {
            var vb = vanillaBtns[i];
            if (vb.Type == CharacterCreatorTabType.Name && vb.transform.parent == _vanillaButtonsParent)
            {
                nameIndex = vb.transform.GetSiblingIndex();
                if (hideNameTab)
                    vb.gameObject.SetActive(false);
            }

            var arBtn = vb.GetComponentInChildren<ARButton>(true);
            if (arBtn != null)
            {
                RuntimeCompat.AddOnClick(arBtn, ExitCustomTab);
                _hookedVanillaButtons.Add(arBtn);
            }
        }

        var templateBtn = vanillaBtns[0];
        var compareBtn = vanillaBtns.Length >= 2 ? vanillaBtns[1] : null;
        bool hasLayoutGroup = _vanillaButtonsParent.GetComponent<HorizontalOrVerticalLayoutGroup>() != null ||
                              _vanillaButtonsParent.GetComponent<GridLayoutGroup>() != null;

        _sculptTabBtnGo = CloneNativeTabButton(templateBtn, compareBtn, _vanillaButtonsParent, "RM_Tab_Sculpt", NativeIcons.TabSculpt,
            () => OpenCustomTab(CustomCreatorTab.Sculpt), out _sculptTabSelection);
        _sculptTabBtnGo.transform.SetSiblingIndex(Mathf.Clamp(nameIndex, 0, _vanillaButtonsParent.childCount - 1));

        _presetsTabBtnGo = CloneNativeTabButton(templateBtn, compareBtn, _vanillaButtonsParent, "RM_Tab_Presets", NativeIcons.TabPresets,
            () => OpenCustomTab(CustomCreatorTab.Presets), out _presetsTabSelection);
        _presetsTabBtnGo.transform.SetSiblingIndex(Mathf.Clamp(nameIndex + 1, 0, _vanillaButtonsParent.childCount - 1));

        // Fallback: if parent has no LayoutGroup, compute pitch from first two buttons and position manually
        if (!hasLayoutGroup && vanillaBtns.Length >= 2)
        {
            var rt0 = RuntimeCompat.As<RectTransform>(vanillaBtns[0].transform);
            var rt1 = RuntimeCompat.As<RectTransform>(vanillaBtns[1].transform);
            if (rt0 != null && rt1 != null)
            {
                Vector2 step = rt1.anchoredPosition - rt0.anchoredPosition;
                var lastVanillaRt = RuntimeCompat.As<RectTransform>(vanillaBtns[vanillaBtns.Length - 1].transform);
                if (lastVanillaRt != null)
                {
                    Vector2 basePos = lastVanillaRt.anchoredPosition;
                    RuntimeCompat.As<RectTransform>(_sculptTabBtnGo.transform).anchoredPosition = basePos;
                    RuntimeCompat.As<RectTransform>(_presetsTabBtnGo.transform).anchoredPosition = basePos + step;
                    lastVanillaRt.anchoredPosition = basePos + step * 2f;
                }
            }
        }
    }

    private static string GetRelativePath(Transform root, Transform node)
    {
        if (node == null || node == root) return string.Empty;
        string path = node.name;
        var cur = node.parent;
        while (cur != null && cur != root)
        {
            path = cur.name + "/" + path;
            cur = cur.parent;
        }
        return path;
    }

    private GameObject CloneNativeTabButton(
        VCCharacterCreatorTabButton template, VCCharacterCreatorTabButton compareTemplate,
        Transform parent, string name, Sprite icon,
        Action onClick, out GameObject selectionObj)
    {
        selectionObj = null;
        var clone = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
        clone.name = name;

        _fSelection ??= RuntimeCompat.Field(typeof(VCCharacterCreatorTabButton), "selection");
        _fButtonConfig ??= RuntimeCompat.Field(typeof(VCCharacterCreatorTabButton), "buttonConfig");

        ButtonConfig btnCfg = null;
        var origComp = clone.GetComponent<VCCharacterCreatorTabButton>();
        if (origComp != null)
        {
            selectionObj = _fSelection?.GetValue(origComp) as GameObject;
            btnCfg = _fButtonConfig?.GetValue(origComp) as ButtonConfig;
            UnityEngine.Object.DestroyImmediate(origComp);
        }
        btnCfg ??= clone.GetComponentInChildren<ButtonConfig>(true);

        // Remove ONLY vanilla tab-controller scripts; KEEP ButtonConfig & ARButton so native textured vignette
        // hover/press states and native FMOD click/hover sounds work identically to the 5 vanilla tab buttons!
        foreach (var mb in clone.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null) continue;
            string tn = mb.GetType().Name;
            if (tn.Contains("VCTab") || tn.Contains("CharacterCreatorTab"))
                UnityEngine.Object.DestroyImmediate(mb);
        }

        var arBtn = btnCfg != null && btnCfg.button != null
            ? btnCfg.button
            : clone.GetComponentInChildren<ARButton>(true);

        // Identify the exact vanilla icon Image (Body silhouette) by diffing sprites against a sibling tab button
        // (e.g. Face tab). Every background/vignette/frame/hover/selection Image shares the exact same sprite across tabs;
        // only the tab's foreground icon sprite differs!
        Image vanillaIconImg = null;
        if (compareTemplate != null)
        {
            var compareSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (var cImg in compareTemplate.GetComponentsInChildren<Image>(true))
            {
                string rp = GetRelativePath(compareTemplate.transform, cImg.transform);
                if (!compareSprites.ContainsKey(rp))
                    compareSprites[rp] = cImg.sprite;
            }
            foreach (var img in clone.GetComponentsInChildren<Image>(true))
            {
                if (img.gameObject == clone) continue;
                if (selectionObj != null && (img.gameObject == selectionObj || img.transform.IsChildOf(selectionObj.transform)))
                    continue;
                string rp = GetRelativePath(clone.transform, img.transform);
                if (compareSprites.TryGetValue(rp, out var otherSprite) && otherSprite != img.sprite)
                {
                    vanillaIconImg = img;
                    break;
                }
            }
        }

        // Collect protected background / decor graphics so a fallback search can never disable the textured vignette fill
        var protectedGraphics = new HashSet<Graphic>();
        if (btnCfg != null)
        {
            var bgField = RuntimeCompat.Field(typeof(ButtonConfig), "background");
            var hdField = RuntimeCompat.Field(typeof(ButtonConfig), "hoverDecor");
            if (bgField?.GetValue(btnCfg) is Graphic bgG) protectedGraphics.Add(bgG);
            if (hdField?.GetValue(btnCfg) is Graphic hdG) protectedGraphics.Add(hdG);
        }
        if (arBtn != null)
        {
            if (arBtn.hoverGraphic != null) protectedGraphics.Add(arBtn.hoverGraphic);
            if (arBtn.selectedGraphic != null) protectedGraphics.Add(arBtn.selectedGraphic);
            if (arBtn.additiveSelectedGraphic != null) protectedGraphics.Add(arBtn.additiveSelectedGraphic);
            if (arBtn.pressGraphic != null) protectedGraphics.Add(arBtn.pressGraphic);
            if (arBtn.disableGraphic != null) protectedGraphics.Add(arBtn.disableGraphic);
        }

        if (vanillaIconImg != null)
        {
            vanillaIconImg.enabled = false;
        }
        else
        {
            foreach (var img in clone.GetComponentsInChildren<Image>(true))
            {
                if (img.gameObject == clone) continue;
                if (protectedGraphics.Contains(img)) continue;
                if (selectionObj != null && (img.gameObject == selectionObj || img.transform.IsChildOf(selectionObj.transform)))
                    continue;
                string n = img.gameObject.name;
                bool looksLikeIcon = n.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("glyph", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     n.IndexOf("symbol", StringComparison.OrdinalIgnoreCase) >= 0;
                if (looksLikeIcon)
                {
                    vanillaIconImg = img;
                    img.enabled = false;
                    break;
                }
            }
        }

        // Explicitly create our own crisp centered icon Image at the exact layer of the vanilla icon
        Transform iconParent = vanillaIconImg != null && vanillaIconImg.transform.parent != null
            ? vanillaIconImg.transform.parent
            : clone.transform;
        var iconRt = NativeUIStyle.CreateRect("RM_TabIcon", iconParent);
        iconRt.anchorMin = new Vector2(0.5f, 0.5f);
        iconRt.anchorMax = new Vector2(0.5f, 0.5f);
        iconRt.pivot = new Vector2(0.5f, 0.5f);
        iconRt.anchoredPosition = Vector2.zero;
        iconRt.sizeDelta = new Vector2(30f, 30f);
        var iconImg = iconRt.gameObject.AddComponent<Image>();
        iconImg.sprite = icon;
        iconImg.color = NativeUIStyle.TextSelected;
        iconImg.preserveAspect = true;
        iconImg.raycastTarget = false;
        if (vanillaIconImg != null)
            iconRt.SetSiblingIndex(vanillaIconImg.transform.GetSiblingIndex());
        else if (selectionObj != null && selectionObj.transform.parent == iconParent)
            iconRt.SetSiblingIndex(Mathf.Max(0, selectionObj.transform.GetSiblingIndex()));

        if (arBtn != null && vanillaIconImg != null && arBtn.targetGraphic == vanillaIconImg)
            arBtn.targetGraphic = iconImg;

        if (selectionObj != null) selectionObj.SetActive(false);

        if (arBtn != null)
        {
            arBtn.ClearAllOnClickEvents();
            if (btnCfg != null)
            {
                // Initializes native background vignette color + hover/press tweens AND hooks onClick;
                // ARButton.Start() will automatically attach native FMOD click/hover audio on the next frame!
                btnCfg.InitializeButton(() => onClick?.Invoke());
            }
            else
            {
                RuntimeCompat.AddOnClick(arBtn, () => onClick?.Invoke());
            }
        }
        else
        {
            var uBtn = clone.GetComponent<Button>() ?? clone.AddComponent<Button>();
            uBtn.onClick.RemoveAllListeners();
            NativeUIStyle.ConfigureHoverColors(uBtn);
            uBtn.onClick.AddListener(() => onClick?.Invoke());
        }

        return clone;
    }

    public void OpenCustomTab(CustomCreatorTab tab)
    {
        ColorPopover.Close();

        // Save old custom tab scroll position before mutating ActiveCustomTab.
        if (ActiveCustomTab != CustomCreatorTab.None)
            SaveScrollPos("custom_" + ActiveCustomTab, _customScrollRect);

        bool tabChanged = ActiveCustomTab != tab;
        ActiveCustomTab = tab;

        SyncCustomHostToContentHost();

        if (_creatorView?.ContentHost != null)
            _creatorView.ContentHost.gameObject.SetActive(false);

        SetVanillaTabSelections(active: false);
        if (_sculptTabSelection != null) _sculptTabSelection.SetActive(tab == CustomCreatorTab.Sculpt);
        if (_presetsTabSelection != null) _presetsTabSelection.SetActive(tab == CustomCreatorTab.Presets);

        if (_customContentHost != null)
            _customContentHost.gameObject.SetActive(true);

        bool isSculpt = (tab == CustomCreatorTab.Sculpt);
        if (!isSculpt)
        {
            SetActiveSculptMode(false);
            OnExitSculptTabCleanup();
        }
        Plugin.Sculpt.SculptModeActive = isSculpt && _activeSculptMode;
        ViewportCam.SetSculptLegend(isSculpt && _activeSculptMode);

        Plugin.Target.Refresh();
        if (isSculpt)
        {
            Plugin.Sculpt.BindTarget(Plugin.Target);
            // Keep the current zoom/pan when entering Sculpt (user controls framing; R resets).
        }

        RebuildCustomTabContent(saveScrollFirst: !tabChanged);
    }

    public void ExitCustomTab()
    {
        if (ActiveCustomTab == CustomCreatorTab.None) return;
        SaveScrollPos("custom_" + ActiveCustomTab, _customScrollRect);

        SetActiveSculptMode(false);
        ColorPopover.Close();
        ActiveCustomTab = CustomCreatorTab.None;
        OnExitSculptTabCleanup();
        Plugin.Sculpt.SculptModeActive = false;
        ViewportCam.SetSculptLegend(false);

        if (_sculptTabSelection != null) _sculptTabSelection.SetActive(false);
        if (_presetsTabSelection != null) _presetsTabSelection.SetActive(false);
        if (_customContentHost != null) _customContentHost.gameObject.SetActive(false);
        if (_creatorView?.ContentHost != null) _creatorView.ContentHost.gameObject.SetActive(true);

        // Restore active vanilla tab button's selection highlight by matching CurrentType
        SetVanillaTabSelections(active: true);

        // Refresh active vanilla tab extension so any preset loaded while on Presets tab is immediately reflected.
        if (_activeVanillaTab != null)
            RefreshVanillaExtension(_activeVanillaTab);
    }

    private void SetVanillaTabSelections(bool active)
    {
        if (_vanillaButtonsParent == null || _fSelection == null || _creatorModel == null) return;
        foreach (var vb in _vanillaButtonsParent.GetComponentsInChildren<VCCharacterCreatorTabButton>(true))
        {
            var sel = _fSelection.GetValue(vb) as GameObject;
            if (sel != null)
                sel.SetActive(active && vb.Type == _creatorModel.CurrentType);
        }
    }

    public void RebuildCustomTabContent(bool saveScrollFirst = true)
    {
        if (_customPanelBody == null || ActiveCustomTab == CustomCreatorTab.None) return;
        string key = "custom_" + ActiveCustomTab;
        if (saveScrollFirst) SaveScrollPos(key, _customScrollRect);

        for (int i = _customPanelBody.childCount - 1; i >= 0; i--)
        {
            var child = _customPanelBody.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }

        Plugin.Target.Refresh();
        if (ActiveCustomTab == CustomCreatorTab.Sculpt)
            _panels.BuildSculptTab(_customPanelBody, Plugin.Target, this);
        else if (ActiveCustomTab == CustomCreatorTab.Presets)
            _panels.BuildPresetsTab(_customPanelBody, Plugin.Target, this);

        RestoreScrollPos(key, _customScrollRect);
        NativeUIStyle.ValidateLayoutHeights(_customPanelBody);
    }

    /// <summary>Runs once when a vanilla tab spawns (scans target, reframes camera, harvests font/scrollbar, injects extension).</summary>
    public void OnVanillaTabSpawned(VCharacterCreatorTab tabView)
    {
        if (!IsAttached || tabView == null) return;
        _activeVanillaTab = tabView;
        ExitCustomTab();

        HarvestScrollbarSprite(tabView);
        // Harvest crisp body text font from VCCPartHost if not already harvested from one
        var partHost = tabView.GetComponentInChildren<VCCPartHost>(true);
        if (partHost != null)
        {
            var tmp = partHost.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp != null && tmp.font != null)
            {
                NativeUIStyle.NativeFont = tmp.font;
                NativeUIStyle.NativeFontMaterial = tmp.fontSharedMaterial;
            }
        }

        Plugin.Target.Refresh();
        Plugin.Morphs.ScanTarget(Plugin.Target, force: false);
        Plugin.Bones.RefreshRig(Plugin.Target, force: false);
        Plugin.Assets.EnsureVanillaHarvested();

        // Smoothly reframe universal camera to match the newly opened vanilla tab.
        ViewportCam.OnVanillaTabFramed(tabView.ViewTarget);

        RefreshVanillaExtension(tabView);
    }

    /// <summary>Lightweight extension rebuild with exact pixel scroll preservation and zero left-edge clipping.</summary>
    public void RefreshVanillaExtension(VCharacterCreatorTab tabView)
    {
        if (!IsAttached || tabView == null) return;
        Transform targetContainer = FindOrCreateTabScrollContent(tabView, out ScrollRect tabScroll);
        if (targetContainer == null) return;

        var existing = targetContainer.Find("RM_TabExtension");
        bool hadExisting = existing != null;
        float savedContentY = tabScroll != null && tabScroll.content != null ? tabScroll.content.anchoredPosition.y : 0f;

        if (existing != null)
            UnityEngine.Object.DestroyImmediate(existing.gameObject);

        var extRt = NativeUIStyle.CreateRect("RM_TabExtension", targetContainer);

        // Explicitly set preferredWidth & flexibleWidth so even VLGs with childControlWidth=false never squash it to 100px.
        float containerWidth = 520f;
        if (RuntimeCompat.As<RectTransform>(targetContainer) is { } tcRt && tcRt.rect.width > 120f)
            containerWidth = tcRt.rect.width - 12f;
        extRt.sizeDelta = new Vector2(containerWidth, 0f);
        var extLe = extRt.gameObject.AddComponent<LayoutElement>();
        extLe.minWidth = Mathf.Min(containerWidth, 360f);
        extLe.preferredWidth = containerWidth;
        extLe.flexibleWidth = 1f;

        var extVlg = extRt.gameObject.AddComponent<VerticalLayoutGroup>();
        extVlg.padding = new RectOffset(8, 8, 14, 18);
        extVlg.spacing = 5f;
        extVlg.childControlWidth = true;
        extVlg.childControlHeight = true;
        extVlg.childForceExpandWidth = true;
        extVlg.childForceExpandHeight = false;

        var extCsf = extRt.gameObject.AddComponent<ContentSizeFitter>();
        extCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        if (RuntimeCompat.As<VCharacterCreatorBody>(tabView) is { } bodyView)
        {
            ReplaceVanillaBodyColorHost(bodyView);
            _panels.BuildBodyExtension(extRt, Plugin.Target, this, tabView);
        }
        else if (RuntimeCompat.As<VCharacterCreatorFace>(tabView) is { } faceView)
        {
            ReplaceVanillaEyeColorHost(faceView);
            _panels.BuildFaceExtension(extRt, Plugin.Target, this, tabView);
        }
        else if (RuntimeCompat.As<VCharacterCreatorHair>(tabView) is { } hairView)
        {
            ReplaceVanillaHairColorHosts(hairView);
            _panels.BuildHairExtension(extRt, Plugin.Target, this, tabView);
        }
        else if (RuntimeCompat.As<VCharacterCreatorTattoo>(tabView) is { } tattooView)
        {
            ReplaceVanillaTattooColorHosts(tattooView);
            _panels.BuildTattoosExtension(extRt, Plugin.Target, this, tabView);
        }

        if (tabScroll != null && tabScroll.content != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(extRt);
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabScroll.content);
            Canvas.ForceUpdateCanvases();
            if (hadExisting)
            {
                float vpH = tabScroll.viewport != null ? tabScroll.viewport.rect.height : RuntimeCompat.As<RectTransform>(tabScroll.transform).rect.height;
                float maxY = Mathf.Max(0f, tabScroll.content.rect.height - vpH);
                var pos = tabScroll.content.anchoredPosition;
                pos.y = Mathf.Clamp(savedContentY, 0f, maxY);
                tabScroll.content.anchoredPosition = pos;
            }
            else
            {
                tabScroll.verticalNormalizedPosition = 1f;
            }
        }
        NativeUIStyle.ValidateLayoutHeights(extRt);
    }

    /// <summary>Replaces any vanilla color swatch grid VCCPartHost directly in-place with our clean Bone & Ink selector.</summary>
    private void ReplacePartHostInline(VCCPartHost partHost, string replacementName, Action<RectTransform> buildContent, bool visible = true)
    {
        if (partHost == null || partHost.transform.parent == null) return;
        var parent = partHost.transform.parent;

        var old = parent.Find(replacementName);
        if (old != null)
            UnityEngine.Object.DestroyImmediate(old.gameObject);

        partHost.gameObject.SetActive(false);
        if (!visible) return;

        var repRt = NativeUIStyle.CreateRect(replacementName, parent);
        repRt.SetSiblingIndex(partHost.transform.GetSiblingIndex() + 1);

        float w = 520f;
        if (RuntimeCompat.As<RectTransform>(parent) is { } prt && prt.rect.width > 120f) w = prt.rect.width - 12f;
        repRt.sizeDelta = new Vector2(w, 0f);
        var le = repRt.gameObject.AddComponent<LayoutElement>();
        le.minWidth = Mathf.Min(w, 360f);
        le.preferredWidth = w;
        le.flexibleWidth = 1f;
        le.flexibleHeight = 0f;

        var vlg = repRt.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(8, 8, 4, 6);
        vlg.spacing = 5f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        var csf = repRt.gameObject.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        buildContent(repRt);
        LayoutRebuilder.ForceRebuildLayoutImmediate(repRt);
    }

    private void ReplaceVanillaBodyColorHost(VCharacterCreatorBody bodyView)
    {
        try
        {
            _fBodySkinColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorBody), "skinColor");
            var skinHost = _fBodySkinColor?.GetValue(bodyView) as VCCPartHost;
            ReplacePartHostInline(skinHost, "RM_SkinColorReplacement",
                repRt => _panels.BuildInlineSkinColorControl(repRt, Plugin.Target, this, bodyView));
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NativeUI] ReplaceVanillaBodyColorHost failed: {ex}");
        }
    }

    private void ReplaceVanillaEyeColorHost(VCharacterCreatorFace faceView)
    {
        try
        {
            _fFaceEyesColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorFace), "eyesColor");
            var eyeHost = _fFaceEyesColor?.GetValue(faceView) as VCCPartHost;
            ReplacePartHostInline(eyeHost, "RM_EyeColorReplacement",
                repRt => _panels.BuildInlineEyeColorControl(repRt, Plugin.Target, this, faceView));
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NativeUI] ReplaceVanillaEyeColorHost failed: {ex}");
        }
    }

    private void ReplaceVanillaHairColorHosts(VCharacterCreatorHair hairView)
    {
        try
        {
            _fHairColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorHair), "hairColor");
            _fBeardColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorHair), "beardColor");

            var hairHost = _fHairColor?.GetValue(hairView) as VCCPartHost;
            ReplacePartHostInline(hairHost, "RM_HairColorReplacement",
                repRt => _panels.BuildInlineHairColorControl(repRt, Plugin.Target, this, hairView));

            bool showBeards = Plugin.Target.CurrentGender == Gender.Male || Plugin.ActiveState.Assets.AllowCrossGender;
            var beardHost = _fBeardColor?.GetValue(hairView) as VCCPartHost;
            ReplacePartHostInline(beardHost, "RM_BeardColorReplacement",
                repRt => _panels.BuildInlineBeardColorControl(repRt, Plugin.Target, this, hairView),
                visible: showBeards);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NativeUI] ReplaceVanillaHairColorHosts failed: {ex}");
        }
    }

    private void ReplaceVanillaTattooColorHosts(VCharacterCreatorTattoo tattooView)
    {
        try
        {
            _fFaceTattooColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorTattoo), "faceTattooColor");
            _fBodyTattooColor ??= RuntimeCompat.Field(typeof(VCharacterCreatorTattoo), "bodyTattooColor");

            var faceTatHost = _fFaceTattooColor?.GetValue(tattooView) as VCCPartHost;
            ReplacePartHostInline(faceTatHost, "RM_FaceTattooLayersReplacement",
                repRt => _panels.BuildInlineTattooLayersControl(repRt, isFace: true, Plugin.Target, this, tattooView));

            var bodyTatHost = _fBodyTattooColor?.GetValue(tattooView) as VCCPartHost;
            ReplacePartHostInline(bodyTatHost, "RM_BodyTattooLayersReplacement",
                repRt => _panels.BuildInlineTattooLayersControl(repRt, isFace: false, Plugin.Target, this, tattooView));
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NativeUI] ReplaceVanillaTattooColorHosts failed: {ex}");
        }
    }

    /// <summary>Reuses shallowest vertical ScrollRect, or wraps non-scrolling Body tab without letting VLG/CSF collapse RM_TabScroll to 0px.</summary>
    private Transform FindOrCreateTabScrollContent(VCharacterCreatorTab tabView, out ScrollRect scrollRect)
    {
        scrollRect = null;

        // 1. Check if we already created RM_TabScroll inside this tabView
        var existingScroll = tabView.transform.Find("RM_TabScroll");
        if (existingScroll != null)
        {
            scrollRect = existingScroll.GetComponent<ScrollRect>();
            if (scrollRect != null && scrollRect.content != null)
            {
                SyncRectToContentHost(scrollRect.GetComponent<RectTransform>());
                return scrollRect.content;
            }
        }

        // 2. Find the shallowest vertical ScrollRect whose content actually holds the tab's VCCPartHosts
        ScrollRect bestSr = null;
        int bestDepth = int.MaxValue;
        foreach (var sr in tabView.GetComponentsInChildren<ScrollRect>(true))
        {
            if (!sr.vertical || sr.content == null) continue;
            if (sr.content.GetComponentInChildren<VCCPartHost>(true) == null) continue;
            int depth = GetDepthRelativeTo(sr.transform, tabView.transform);
            if (depth < bestDepth)
            {
                bestDepth = depth;
                bestSr = sr;
            }
        }
        if (bestSr != null)
        {
            scrollRect = bestSr;
            return bestSr.content;
        }

        // 3. No native vertical ScrollRect (e.g. VCharacterCreatorBody):
        var tabRt = RuntimeCompat.As<RectTransform>(tabView.transform);
        Canvas.ForceUpdateCanvases();

        var existingVlg = tabView.GetComponent<VerticalLayoutGroup>();
        var existingCsf = tabView.GetComponent<ContentSizeFitter>();
        bool hadVlg = existingVlg != null && existingVlg.enabled;
        bool hadCsf = existingCsf != null && existingCsf.enabled;

        // Collect all existing direct children & log exact prefab structure for diagnostics
        var toMove = new List<Transform>();
        var childDiag = new System.Text.StringBuilder();
        for (int i = 0; i < tabView.transform.childCount; i++)
        {
            var ch = tabView.transform.GetChild(i);
            if (ch.name == "RM_TabScroll") continue;
            if (RuntimeCompat.As<RectTransform>(ch) is { } cr)
                childDiag.Append($"{ch.name}[{cr.rect.width:F0}x{cr.rect.height:F0},a={cr.anchorMin.y:F1}..{cr.anchorMax.y:F1},act={ch.gameObject.activeSelf}] ");

            // Skip pure full-height decorative background panels (no VCCPartHost, Selectable, or text)
            if (RuntimeCompat.As<RectTransform>(ch) is { } bgRt && bgRt.anchorMin.y <= 0.01f && bgRt.anchorMax.y >= 0.99f &&
                ch.GetComponentInChildren<VCCPartHost>(true) == null &&
                ch.GetComponentInChildren<Selectable>(true) == null &&
                ch.GetComponentInChildren<TextMeshProUGUI>(true) == null)
                continue;

            toMove.Add(ch);
        }

        // CRITICAL FIX: Disable VLG & CSF on tabView itself so it NEVER collapses RM_TabScroll to 0px height!
        float copiedSpacing = hadVlg ? existingVlg.spacing : 12f;
        RectOffset copiedPadding = hadVlg
            ? new RectOffset(Mathf.Max(existingVlg.padding.left, 8), Mathf.Max(existingVlg.padding.right, 8), existingVlg.padding.top, existingVlg.padding.bottom)
            : new RectOffset(8, 8, 4, 16);
        TextAnchor copiedAlign = hadVlg ? existingVlg.childAlignment : TextAnchor.UpperLeft;
        bool copiedCtrlW = hadVlg ? existingVlg.childControlWidth : true;
        bool copiedCtrlH = hadVlg ? existingVlg.childControlHeight : true;
        bool copiedExpandW = hadVlg ? existingVlg.childForceExpandWidth : true;

        if (existingCsf != null) existingCsf.enabled = false;
        if (existingVlg != null) existingVlg.enabled = false;

        // Ensure tabView itself fills ContentHost so RM_TabScroll has full non-zero dimensions
        if (tabRt != null)
            NativeUIStyle.StretchFill(tabRt);

        var scrollContent = NativeUIStyle.CreateScrollView(tabView.transform, out scrollRect);
        var scrollGo = scrollRect.gameObject;
        scrollGo.name = "RM_TabScroll";
        var scrollRt = scrollGo.GetComponent<RectTransform>();
        var scrollLe = scrollGo.GetComponent<LayoutElement>() ?? scrollGo.AddComponent<LayoutElement>();
        scrollLe.ignoreLayout = true;
        SyncRectToContentHost(scrollRt);

        if (hadVlg)
        {
            // Body tab originally laid out its children via its own VerticalLayoutGroup -> move them straight into scrollContent!
            var contentVlg = scrollContent.GetComponent<VerticalLayoutGroup>();
            if (contentVlg != null)
            {
                contentVlg.spacing = copiedSpacing;
                contentVlg.padding = copiedPadding;
                contentVlg.childAlignment = copiedAlign;
                contentVlg.childControlWidth = copiedCtrlW;
                contentVlg.childControlHeight = copiedCtrlH;
                contentVlg.childForceExpandWidth = copiedExpandW;
                contentVlg.childForceExpandHeight = false;
            }
            foreach (var ch in toMove)
            {
                ch.SetParent(scrollContent, worldPositionStays: false);
                if (RuntimeCompat.As<RectTransform>(ch) is { } chRt && !copiedCtrlH)
                {
                    float h = chRt.rect.height > 8f ? chRt.rect.height : chRt.sizeDelta.y;
                    if (h > 8f)
                    {
                        var le = ch.gameObject.GetComponent<LayoutElement>() ?? ch.gameObject.AddComponent<LayoutElement>();
                        le.minHeight = Mathf.Max(le.minHeight, h);
                        le.preferredHeight = Mathf.Max(le.preferredHeight, h);
                        le.flexibleHeight = 0f;
                    }
                }
            }
        }
        else
        {
            // Anchored layout: wrap existing children inside a non-layout RM_VanillaGroup with generous non-zero height
            float vanillaH = 540f;
            var vanillaGroup = NativeUIStyle.CreateRect("RM_VanillaGroup", scrollContent);
            vanillaGroup.sizeDelta = new Vector2(0f, vanillaH);
            var vgLe = vanillaGroup.gameObject.AddComponent<LayoutElement>();
            vgLe.minHeight = vanillaH;
            vgLe.preferredHeight = vanillaH;
            vgLe.flexibleHeight = 0f;
            vgLe.flexibleWidth = 1f;

            foreach (var ch in toMove)
                ch.SetParent(vanillaGroup, worldPositionStays: false);
        }

        // Force all reparented vanilla MaskableGraphics (including TMP/Prompt icons) to register with RectMask2D!
        if (scrollRect.viewport != null)
            MaskUtilities.Notify2DMaskStateChanged(scrollRect.viewport);
        foreach (var mg in scrollContent.GetComponentsInChildren<MaskableGraphic>(true))
        {
            mg.maskable = true;
            mg.RecalculateClipping();
            mg.RecalculateMasking();
        }

        // Track Body tab's [F] Random prompt so it ALWAYS fades out when scrolled past the viewport edge!
        if (RuntimeCompat.As<VCharacterCreatorBody>(tabView) is { } bodyView)
        {
            _bodyScrollViewport = scrollRect.viewport;
            _fBodyRandomPromptView ??= RuntimeCompat.Field(typeof(VCharacterCreatorBody), "randomPromptView");
            var promptComp = _fBodyRandomPromptView?.GetValue(bodyView) as Component;
            if (promptComp != null)
            {
                _bodyRandomPromptRt = RuntimeCompat.As<RectTransform>(promptComp.transform);
                _bodyRandomPromptGroup = promptComp.GetComponent<CanvasGroup>() ?? promptComp.gameObject.AddComponent<CanvasGroup>();
            }
        }

        Canvas.ForceUpdateCanvases();
        var vpRt = scrollRect.viewport;
        Plugin.Log.LogInfo($"[NativeUI] Wrapped {tabView.GetType().Name}: hadVlg={hadVlg} hadCsf={hadCsf} tabRect={(tabRt != null ? tabRt.rect.width : 0f):F0}x{(tabRt != null ? tabRt.rect.height : 0f):F0} scrollRect={scrollRt.rect.width:F0}x{scrollRt.rect.height:F0} vp={(vpRt != null ? vpRt.rect.width : 0f):F0}x{(vpRt != null ? vpRt.rect.height : 0f):F0} children=[{childDiag}]");
        return scrollContent;
    }

    private void SyncRectToContentHost(RectTransform targetRt)
    {
        if (targetRt == null) return;
        var nativeHost = RuntimeCompat.As<RectTransform>(_creatorView?.ContentHost);
        var parentRt = RuntimeCompat.As<RectTransform>(targetRt.parent);
        if (nativeHost != null && parentRt != null)
        {
            Vector3[] corners = new Vector3[4];
            RuntimeCompat.GetWorldCorners(nativeHost, corners);
            Vector3 bl = parentRt.InverseTransformPoint(corners[0]);
            Vector3 tr = parentRt.InverseTransformPoint(corners[2]);
            if (tr.x - bl.x > 80f && tr.y - bl.y > 80f)
            {
                targetRt.anchorMin = new Vector2(0.5f, 0.5f);
                targetRt.anchorMax = new Vector2(0.5f, 0.5f);
                targetRt.pivot = new Vector2(0.5f, 0.5f);
                targetRt.anchoredPosition = new Vector2((bl.x + tr.x) * 0.5f, (bl.y + tr.y) * 0.5f);
                targetRt.sizeDelta = new Vector2(tr.x - bl.x, tr.y - bl.y);
                return;
            }
        }
        // Fallback explicit dimensions matching Fall of Avalon's left column (never 0x0!)
        targetRt.anchorMin = new Vector2(0f, 1f);
        targetRt.anchorMax = new Vector2(0f, 1f);
        targetRt.pivot = new Vector2(0f, 1f);
        targetRt.anchoredPosition = Vector2.zero;
        targetRt.sizeDelta = new Vector2(560f, 740f);
    }

    public void NotifyVanillaPresetChanging()
    {
        if (SuppressNextPresetRefresh) return;
        _pendingVanillaSnapshotRefresh = true;
    }

    public void OnPresetLoadFinished()
    {
        if (!IsAttached) return;
        _pendingVanillaSnapshotRefresh = false;
        // A loaded preset brings its own tattoo slots: start on slot 1 and point the vanilla highlight at it
        TattooSlots.SetActive(true, 0);
        TattooSlots.SetActive(false, 0);
        TattooSlots.SyncCreatorIndices(Plugin.Target, Plugin.ActiveState);
        if (ActiveCustomTab != CustomCreatorTab.None)
            RebuildCustomTabContent(saveScrollFirst: true);
        else if (_activeVanillaTab != null)
            RefreshVanillaExtension(_activeVanillaTab);
    }

    public void RefreshActiveVanillaTabIfOpen()
    {
        if (!IsAttached || ActiveCustomTab != CustomCreatorTab.None || _activeVanillaTab == null) return;
        RefreshVanillaExtension(_activeVanillaTab);
    }

    public void ScheduleQuickMorphReapply(float delay = 0.08f)
    {
        _quickMorphReapplyTimer = Mathf.Max(_quickMorphReapplyTimer, delay);
    }

    public void ToggleActiveSculptMode()
    {
        if (ActiveCustomTab != CustomCreatorTab.Sculpt) return;
        SetActiveSculptMode(!_activeSculptMode);
    }

    public void SetActiveSculptMode(bool active)
    {
        if (active && ActiveCustomTab != CustomCreatorTab.Sculpt)
            active = false;

        _activeSculptMode = active;
        Plugin.Sculpt.SculptModeActive = active;
        ViewportCam.SetSculptLegend(active);

        if (active)
        {
            ColorPopover.Close();
            Plugin.Target.Refresh();
            Plugin.Sculpt.BindTarget(Plugin.Target);
        }

        // Completely hide left Sculpt panel & top tab bar in Active Sculpt Mode for a clean unobstructed viewport
        if (_customContentGroup != null)
        {
            _customContentGroup.alpha = active ? 0f : 1f;
            _customContentGroup.blocksRaycasts = !active;
            _customContentGroup.interactable = !active;
        }
        if (_vanillaButtonsParent != null)
        {
            _tabButtonsGroup ??= _vanillaButtonsParent.GetComponent<CanvasGroup>() ?? _vanillaButtonsParent.gameObject.AddComponent<CanvasGroup>();
            _tabButtonsGroup.alpha = active ? 0f : 1f;
            _tabButtonsGroup.blocksRaycasts = !active;
            _tabButtonsGroup.interactable = !active;
        }

        if (_sculptModeBannerGo != null)
            _sculptModeBannerGo.SetActive(active);

        if (!active)
        {
            CloseBrushPicker(applyHovered: false);
            HideBrushCursorImages();
            if (_brushSizeReadoutRt != null) _brushSizeReadoutRt.gameObject.SetActive(false);
            RestoreSystemCursor();
        }

        if (IsAttached && ActiveCustomTab == CustomCreatorTab.Sculpt && _customPanelBody != null)
            RebuildCustomTabContent(saveScrollFirst: true);
    }

    private bool _ringHoldValid;
    private Vector2 _ringHoldMouse;
    private Vector3 _ringHoldCamPos;
    private Quaternion _ringHoldCamRot;
    private Quaternion _ringHoldCharRot;
    private float _ringHoldRadius;
    private bool _ringHoldSym, _ringHoldHit;

    /// <summary>True when nothing the user does could move the brush rings since the last live update.</summary>
    private bool ShouldHoldBrushRings(Engines.SculptEngine sc, Vector2 cursorScreen)
    {
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
        Quaternion camRot = cam != null ? cam.transform.rotation : Quaternion.identity;
        Quaternion charRot = ViewportCam.CharacterRotation;

        bool idle = _ringHoldValid &&
                    !Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2) &&
                    !Input.anyKeyDown && Input.mouseScrollDelta.sqrMagnitude < 1e-6f &&
                    !IsResizingBrush && !IsCameraNavigating &&
                    (cursorScreen - _ringHoldMouse).sqrMagnitude < 0.25f &&
                    (camPos - _ringHoldCamPos).sqrMagnitude < 1e-10f &&
                    Quaternion.Angle(camRot, _ringHoldCamRot) < 0.01f &&
                    Quaternion.Angle(charRot, _ringHoldCharRot) < 0.01f &&
                    Mathf.Abs(sc.BrushRadius - _ringHoldRadius) < 1e-6f &&
                    sc.SymmetryX == _ringHoldSym && sc.HasHit == _ringHoldHit;
        if (idle) return true;

        _ringHoldValid = true;
        _ringHoldMouse = cursorScreen;
        _ringHoldCamPos = camPos;
        _ringHoldCamRot = camRot;
        _ringHoldCharRot = charRot;
        _ringHoldRadius = sc.BrushRadius;
        _ringHoldSym = sc.SymmetryX;
        _ringHoldHit = sc.HasHit;
        return false;
    }

    /// <summary>
    /// Projects the brush circle (world radius, lying in the surface tangent plane) to screen and sets the ring's
    /// ellipse axes. The normal is smoothed over time so the ring glides instead of snapping between triangles.
    /// Cost: 3 WorldToScreenPoint calls + a 2x2 eigen solve per ring per frame.
    /// </summary>
    private bool TryLayRingOnSurface(BrushRingGraphic ring, Engines.SculptEngine sc, bool mirror, float sf,
        ref Vector3 smoothedNormal, ref bool smoothedValid, out Vector3 worldCenter, out Vector3 rawNormal)
    {
        worldCenter = default;
        rawNormal = default;
        var cam = Plugin.Target.ActiveCamera ?? Camera.main;
        if (cam == null || !sc.TryGetBrushSurfaceFrame(mirror, out Vector3 cw, out Vector3 nTarget))
        {
            smoothedValid = false;
            return false;
        }

        nTarget.Normalize();
        worldCenter = cw;
        rawNormal = nTarget;
        if (!smoothedValid || Vector3.Dot(smoothedNormal, nTarget) < 0.2f)
            smoothedNormal = nTarget; // first frame or big jump (new feature): snap
        else
            smoothedNormal = Vector3.Slerp(smoothedNormal, nTarget, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 28f)).normalized;
        smoothedValid = true;
        Vector3 n = smoothedNormal;

        Vector3 t1 = Vector3.Cross(n, Mathf.Abs(n.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
        Vector3 t2 = Vector3.Cross(n, t1);
        float r = sc.BrushRadius;

        Vector3 s0 = cam.WorldToScreenPoint(cw);
        Vector3 s1 = cam.WorldToScreenPoint(cw + t1 * r);
        Vector3 s2 = cam.WorldToScreenPoint(cw + t2 * r);
        if (s0.z <= 0.01f || s1.z <= 0.01f || s2.z <= 0.01f) return false;

        // Conjugate semi-diameters in UI units -> principal axes (eigen-decomposition of M * M^T).
        float inv = 1f / sf;
        Vector2 u = new Vector2(s1.x - s0.x, s1.y - s0.y) * inv;
        Vector2 v = new Vector2(s2.x - s0.x, s2.y - s0.y) * inv;
        float a = u.x * u.x + v.x * v.x;
        float b = u.x * u.y + v.x * v.y;
        float c = u.y * u.y + v.y * v.y;
        float half = (a + c) * 0.5f;
        float disc = Mathf.Sqrt(Mathf.Max(0f, (a - c) * (a - c) * 0.25f + b * b));
        float major = Mathf.Sqrt(Mathf.Max(0f, half + disc));
        float minor = Mathf.Sqrt(Mathf.Max(0f, half - disc));
        if (major < 1e-3f) return false;

        // Same on-screen size limits as the flat ring; keep a sliver visible at grazing angles.
        float maxR = 340f * inv, minR = 8f * inv;
        float k = major > maxR ? maxR / major : (major < minR ? minR / major : 1f);
        major *= k;
        minor = Mathf.Max(minor * k, major * 0.12f);

        float ang = 0.5f * Mathf.Atan2(2f * b, a - c);
        Vector2 dirMajor = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
        Vector2 dirMinor = new Vector2(-dirMajor.y, dirMajor.x);
        ring.SetAxes(dirMajor * major, dirMinor * minor);
        return true;
    }

    private void HideBrushCursorImages()
    {
        _ringHoldValid = false;
        if (_brushCursorRt != null) _brushCursorRt.gameObject.SetActive(false);
        if (_brushCenterDotRt != null) _brushCenterDotRt.gameObject.SetActive(false);
        if (_brushSymRingRt != null) _brushSymRingRt.gameObject.SetActive(false);
        if (_brushSymDotRt != null) _brushSymDotRt.gameObject.SetActive(false);
    }

    public void OnExitSculptTabCleanup()
    {
        HideBrushCursorImages();
        if (_sculptOverlay != null && _sculptOverlayHadMesh)
        {
            _sculptOverlayHadMesh = false;
            _sculptOverlay.RefreshOverlay();
        }
    }

    public void OnApplicationFocusChanged(bool hasFocus)
    {
        _appHasFocus = hasFocus;
        if (!hasFocus)
        {
            CloseBrushPicker(applyHovered: false);
            RestoreSystemCursor();
        }
    }

    private void RestoreSystemCursor()
    {
        UnityEngine.Cursor.lockState = CursorLockMode.None;
        UnityEngine.Cursor.visible = true;
    }

    private void BuildSculptModeHud(RectTransform rootRt)
    {
        // 1. Isolated sub-canvas for HDRP Wireframe & Mask shading ONLY (never triggers main Canvas rebuilds!)
        var overlayRt = NativeUIStyle.CreateRect("RM_SculptVectorOverlay", rootRt);
        NativeUIStyle.StretchFill(overlayRt);
        overlayRt.SetAsFirstSibling();
        var ovCanvas = overlayRt.gameObject.AddComponent<Canvas>();
        ovCanvas.overrideSorting = false;
        _sculptOverlay = overlayRt.gameObject.AddComponent<SculptOverlayGraphic>();
        _sculptOverlay.CanvasCamera = CanvasCamera;

        // 2. Zero-lag sub-canvas for 512x512 trilinear mipmapped Image Brush Cursor + Mirror Symmetry Ring
        var cursorLayer = NativeUIStyle.CreateRect("RM_BrushCursorLayer", rootRt);
        NativeUIStyle.StretchFill(cursorLayer);
        var curCanvas = cursorLayer.gameObject.AddComponent<Canvas>();
        curCanvas.overrideSorting = false;
        _brushCursorLayerRt = cursorLayer;

        BrushRingGraphic MakeRingImg(string name, Vector2 size, Color col)
        {
            var rt = NativeUIStyle.CreateRect(name, cursorLayer);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            var ring = rt.gameObject.AddComponent<BrushRingGraphic>();
            ring.color = col;
            ring.raycastTarget = false;
            rt.gameObject.SetActive(false);
            return ring;
        }

        Image MakeDotImg(string name, Color col)
        {
            var rt = NativeUIStyle.CreateRect(name, cursorLayer);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(6f, 6f);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = NativeIcons.Diamond;
            img.color = col;
            img.raycastTarget = false;
            rt.gameObject.SetActive(false);
            return img;
        }

        _brushSymRingImg = MakeRingImg("RM_BrushSymRing", new Vector2(64f, 64f), new Color(0.70f, 0.84f, 1.0f, 0.72f));
        _brushSymRingRt = _brushSymRingImg.rectTransform;
        _brushSymDotImg = MakeDotImg("RM_BrushSymDot", new Color(0.70f, 0.84f, 1.0f, 0.78f));
        _brushSymDotRt = _brushSymDotImg.rectTransform;

        _brushCursorImg = MakeRingImg("RM_BrushCursor", new Vector2(64f, 64f), NativeUIStyle.TextSelected);
        _brushCursorRt = _brushCursorImg.rectTransform;
        _brushCenterDotImg = MakeDotImg("RM_BrushCenterDot", NativeUIStyle.TextSelected);
        _brushCenterDotRt = _brushCenterDotImg.rectTransform;

        // 3. Top-center non-blocking status pill (lives inside cursorLayer sub-Canvas so text updates NEVER dirty rootRt!)
        var banner = NativeUIStyle.CreatePanel("RM_SculptModeBanner", cursorLayer, new Color(0.043f, 0.043f, 0.047f, 0.88f), borderColor: NativeUIStyle.BorderSelected);
        banner.raycastTarget = false;
        _sculptModeBannerGo = banner.gameObject;
        var brt = banner.rectTransform;
        brt.anchorMin = new Vector2(0.5f, 1f);
        brt.anchorMax = new Vector2(0.5f, 1f);
        brt.pivot = new Vector2(0.5f, 1f);
        brt.anchoredPosition = new Vector2(0f, -18f);
        brt.sizeDelta = new Vector2(820f, 30f);

        _sculptModeBannerTxt = NativeUIStyle.CreateText("Txt", brt, "", 12.5f, NativeUIStyle.TextSelected, TextAlignmentOptions.Center, uppercaseTracked: true);
        NativeUIStyle.StretchFill(_sculptModeBannerTxt.rectTransform, 12f, 12f, 2f, 2f);
        _sculptModeBannerGo.SetActive(false);

        // 3b. Floating brush size readout (lives inside cursorLayer sub-Canvas for zero rootRt rebuilds!)
        var readPanel = NativeUIStyle.CreatePanel("RM_BrushSizeReadout", cursorLayer, new Color(0.043f, 0.043f, 0.047f, 0.86f), borderColor: NativeUIStyle.BorderHairline);
        readPanel.raycastTarget = false;
        _brushSizeReadoutRt = readPanel.rectTransform;
        _brushSizeReadoutRt.anchorMin = new Vector2(0.5f, 0.5f);
        _brushSizeReadoutRt.anchorMax = new Vector2(0.5f, 0.5f);
        _brushSizeReadoutRt.pivot = new Vector2(0f, 0.5f);
        _brushSizeReadoutRt.sizeDelta = new Vector2(72f, 22f);
        _brushSizeReadoutTxt = NativeUIStyle.CreateText("Txt", _brushSizeReadoutRt, "", 12f, NativeUIStyle.TextSelected, TextAlignmentOptions.Center);
        NativeUIStyle.StretchFill(_brushSizeReadoutTxt.rectTransform, 4f, 4f, 1f, 1f);
        _brushSizeReadoutRt.gameObject.SetActive(false);

        // 4. ZBrush Hold-B Quick Brush Picker Palette (4x2 Bone & Ink grid)
        BuildBrushPickerPopup(rootRt);
    }

    private void BuildBrushPickerPopup(RectTransform rootRt)
    {
        _brushPickerTiles.Clear();
        _brushPickerTargetTiles.Clear();

        var card = NativeUIStyle.CreatePanel("RM_BrushPicker", rootRt, NativeUIStyle.InkBg, borderColor: NativeUIStyle.BorderSelected);
        card.raycastTarget = false;
        _brushPickerRt = card.rectTransform;
        _brushPickerRt.anchorMin = new Vector2(0.5f, 0.5f);
        _brushPickerRt.anchorMax = new Vector2(0.5f, 0.5f);
        _brushPickerRt.pivot = new Vector2(0.5f, 0.5f);
        _brushPickerRt.sizeDelta = new Vector2(404f, 222f);

        var vlg = card.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(10, 10, 8, 10);
        vlg.spacing = 6f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        var hdr = NativeUIStyle.CreateText("Hdr", _brushPickerRt, "SELECT BRUSH  (HOVER & RELEASE B)", 12f, NativeUIStyle.TextMuted, TextAlignmentOptions.Center, uppercaseTracked: true);
        var hdrLe = hdr.gameObject.AddComponent<LayoutElement>();
        hdrLe.minHeight = 18f; hdrLe.preferredHeight = 18f; hdrLe.flexibleHeight = 0f;

        var gridGo = NativeUIStyle.CreateRect("Grid", _brushPickerRt);
        var glg = gridGo.gameObject.AddComponent<GridLayoutGroup>();
        glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        glg.constraintCount = 4;
        glg.cellSize = new Vector2(90f, 44f);
        glg.spacing = new Vector2(8f, 8f);
        var gridLe = gridGo.gameObject.AddComponent<LayoutElement>();
        gridLe.minHeight = 96f; gridLe.preferredHeight = 96f; gridLe.flexibleHeight = 0f;

        void AddTile(string title, Action onPick)
        {
            var tileImg = NativeUIStyle.CreatePanel("BT_" + title, gridGo, NativeUIStyle.BandBg, borderColor: NativeUIStyle.BorderHairline);
            tileImg.raycastTarget = false;
            var lbl = NativeUIStyle.CreateText("Lbl", tileImg.transform, title, 13.5f, NativeUIStyle.TextPrimary, TextAlignmentOptions.Center);
            NativeUIStyle.StretchFill(lbl.rectTransform, 4f, 4f, 2f, 2f);

            var corner = NativeUIStyle.CreateRect("SelCorner", tileImg.transform).gameObject.AddComponent<Image>();
            corner.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            corner.sprite = NativeUIStyle.CornerSprite;
            corner.color = NativeUIStyle.TextSelected;
            corner.raycastTarget = false;
            corner.rectTransform.anchorMin = Vector2.zero;
            corner.rectTransform.anchorMax = Vector2.zero;
            corner.rectTransform.pivot = Vector2.zero;
            corner.rectTransform.sizeDelta = new Vector2(10f, 10f);
            corner.rectTransform.anchoredPosition = new Vector2(1f, 1f);
            corner.gameObject.SetActive(false);

            _brushPickerTiles.Add(new BrushPickerTile
            {
                Rect = tileImg.rectTransform,
                Bg = tileImg,
                SelectedCorner = corner.gameObject,
                Label = lbl,
                Title = title,
                OnPick = onPick
            });
        }

        AddTile("Inflate", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Inflate; ShowToast("Brush: Inflate", 1.1f); });
        AddTile("Deflate", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Deflate; ShowToast("Brush: Deflate", 1.1f); });
        AddTile("Smooth", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Smooth; ShowToast("Brush: Smooth", 1.1f); });
        AddTile("Move", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Move; ShowToast("Brush: Move", 1.1f); });
        AddTile("Pinch", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Pinch; ShowToast("Brush: Pinch", 1.1f); });
        AddTile("Flatten", () => { Plugin.Sculpt.ActiveBrush = Engines.SculptBrushType.Flatten; ShowToast("Brush: Flatten", 1.1f); });
        AddTile("Invert Mask", () => { Plugin.Sculpt.InvertMask(); ShowToast("Inverted Mask", 1.1f); });
        AddTile("Clear Mask", () => { Plugin.Sculpt.ClearMask(); ShowToast("Cleared Mask", 1.1f); });

        // Hairline divider + interactive Brush Intensity slider right beneath the 4x2 brush grid
        var div = NativeUIStyle.CreatePanel("IntensityDivider", _brushPickerRt, NativeUIStyle.BorderHairline);
        div.raycastTarget = false;
        var divLe = div.gameObject.AddComponent<LayoutElement>();
        divLe.minHeight = 1f; divLe.preferredHeight = 1f; divLe.flexibleHeight = 0f;

        var intRow = NativeUIStyle.CreatePanel("IntensityRow", _brushPickerRt, NativeUIStyle.BandBg, borderColor: NativeUIStyle.BorderHairline);
        intRow.raycastTarget = false;
        _brushPickerIntensityRowBg = intRow;
        _brushPickerIntensityRowRt = intRow.rectTransform;
        var intRowLe = intRow.gameObject.AddComponent<LayoutElement>();
        intRowLe.minHeight = 30f; intRowLe.preferredHeight = 30f; intRowLe.flexibleHeight = 0f;

        var hlg = intRow.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(8, 8, 0, 0);
        hlg.spacing = 8f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        var intLbl = NativeUIStyle.CreateText("Lbl", intRow.transform, "Intensity", 12.5f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft);
        var intLblLe = intLbl.gameObject.AddComponent<LayoutElement>();
        intLblLe.minWidth = 66f; intLblLe.preferredWidth = 66f; intLblLe.flexibleWidth = 0f;
        intLblLe.minHeight = 24f; intLblLe.preferredHeight = 24f;

        var trackRt = NativeUIStyle.CreateRect("TrackArea", intRow.transform);
        _brushPickerIntensityTrackRt = trackRt;
        var trackLe = trackRt.gameObject.AddComponent<LayoutElement>();
        trackLe.flexibleWidth = 1f;
        trackLe.minHeight = 24f; trackLe.preferredHeight = 24f;

        var rail = NativeUIStyle.CreatePanel("Rail", trackRt, NativeUIStyle.TrackBg);
        rail.raycastTarget = false;
        rail.rectTransform.anchorMin = new Vector2(0f, 0.5f);
        rail.rectTransform.anchorMax = new Vector2(1f, 0.5f);
        rail.rectTransform.sizeDelta = new Vector2(0f, 2f);
        rail.rectTransform.anchoredPosition = Vector2.zero;

        var fill = NativeUIStyle.CreatePanel("Fill", trackRt, NativeUIStyle.SliderFill);
        fill.raycastTarget = false;
        _brushPickerIntensityFillRt = fill.rectTransform;
        _brushPickerIntensityFillRt.anchorMin = new Vector2(0f, 0.5f);
        _brushPickerIntensityFillRt.anchorMax = new Vector2(0.2f, 0.5f);
        _brushPickerIntensityFillRt.sizeDelta = new Vector2(0f, 2f);
        _brushPickerIntensityFillRt.anchoredPosition = Vector2.zero;

        var thumb = NativeUIStyle.CreateRect("Thumb", trackRt).gameObject.AddComponent<Image>();
        thumb.sprite = NativeIcons.Diamond;
        thumb.color = NativeUIStyle.TextSelected;
        thumb.raycastTarget = false;
        _brushPickerIntensityThumbRt = thumb.rectTransform;
        _brushPickerIntensityThumbRt.anchorMin = new Vector2(0.2f, 0.5f);
        _brushPickerIntensityThumbRt.anchorMax = new Vector2(0.2f, 0.5f);
        _brushPickerIntensityThumbRt.pivot = new Vector2(0.5f, 0.5f);
        _brushPickerIntensityThumbRt.sizeDelta = new Vector2(10f, 10f);
        _brushPickerIntensityThumbRt.anchoredPosition = Vector2.zero;

        _brushPickerIntensityValTxt = NativeUIStyle.CreateText("Val", intRow.transform, "20%", 12.5f, NativeUIStyle.TextSelected, TextAlignmentOptions.MidlineRight);
        var valLe = _brushPickerIntensityValTxt.gameObject.AddComponent<LayoutElement>();
        valLe.minWidth = 40f; valLe.preferredWidth = 40f; valLe.flexibleWidth = 0f;
        valLe.minHeight = 24f; valLe.preferredHeight = 24f;

        // Sculpt Target selector row (Both / Head / Body) right below Intensity
        var tgtRow = NativeUIStyle.CreateFixedRow(_brushPickerRt, 28f, 6f, forceExpandWidth: true);
        _brushPickerTargetRowRt = tgtRow.GetComponent<RectTransform>();
        void AddTargetTile(string title, Engines.SculptTargetMode mode)
        {
            var tileImg = NativeUIStyle.CreatePanel("TT_" + mode, tgtRow.transform, NativeUIStyle.BandBg, borderColor: NativeUIStyle.BorderHairline);
            tileImg.raycastTarget = false;
            var tle = tileImg.gameObject.AddComponent<LayoutElement>();
            tle.minHeight = 26f; tle.preferredHeight = 26f; tle.flexibleWidth = 1f;
            var lbl = NativeUIStyle.CreateText("Lbl", tileImg.transform, title, 12f, NativeUIStyle.TextPrimary, TextAlignmentOptions.Center);
            NativeUIStyle.StretchFill(lbl.rectTransform, 4f, 4f, 1f, 1f);

            var corner = NativeUIStyle.CreateRect("SelCorner", tileImg.transform).gameObject.AddComponent<Image>();
            corner.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            corner.sprite = NativeUIStyle.CornerSprite;
            corner.color = NativeUIStyle.TextSelected;
            corner.raycastTarget = false;
            corner.rectTransform.anchorMin = Vector2.zero;
            corner.rectTransform.anchorMax = Vector2.zero;
            corner.rectTransform.pivot = Vector2.zero;
            corner.rectTransform.sizeDelta = new Vector2(8f, 8f);
            corner.rectTransform.anchoredPosition = new Vector2(1f, 1f);
            corner.gameObject.SetActive(false);

            _brushPickerTargetTiles.Add(new BrushPickerTile
            {
                Rect = tileImg.rectTransform,
                Bg = tileImg,
                SelectedCorner = corner.gameObject,
                Label = lbl,
                Title = mode.ToString(),
                OnPick = () => { Plugin.Sculpt.TargetMode = mode; ShowToast($"Sculpt Target: {title}", 1.1f); }
            });
        }
        AddTargetTile("Both", Engines.SculptTargetMode.Both);
        AddTargetTile("Head", Engines.SculptTargetMode.HeadOnly);
        AddTargetTile("Body", Engines.SculptTargetMode.BodyOnly);

        _brushPickerRt.gameObject.SetActive(false);
    }

    private void RefreshBrushPickerIntensityVisuals()
    {
        float t = Mathf.Clamp01(Mathf.InverseLerp(PickerIntensityMin, PickerIntensityMax, Plugin.Sculpt.BrushStrength));
        if (_brushPickerIntensityFillRt != null)
        {
            _brushPickerIntensityFillRt.anchorMin = new Vector2(0f, 0.5f);
            _brushPickerIntensityFillRt.anchorMax = new Vector2(t, 0.5f);
            _brushPickerIntensityFillRt.sizeDelta = new Vector2(0f, 2f);
            _brushPickerIntensityFillRt.anchoredPosition = Vector2.zero;
        }
        if (_brushPickerIntensityThumbRt != null)
        {
            _brushPickerIntensityThumbRt.anchorMin = new Vector2(t, 0.5f);
            _brushPickerIntensityThumbRt.anchorMax = new Vector2(t, 0.5f);
            _brushPickerIntensityThumbRt.anchoredPosition = Vector2.zero;
        }
        if (_brushPickerIntensityValTxt != null)
        {
            int pct = Mathf.RoundToInt(Mathf.Lerp(1f, 100f, t));
            _brushPickerIntensityValTxt.text = $"{pct}%";
        }
    }

    private void OpenBrushPickerAtCursor()
    {
        if (_brushPickerRt == null || RuntimeCompat.As<RectTransform>(_brushPickerRt.parent) is not { } parentRt) return;
        _brushPickerOpen = true;
        _brushPickerHoveredIdx = -1;
        _brushPickerDraggingIntensity = false;

        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRt, Input.mousePosition, CanvasCamera, out Vector2 localPt))
        {
            // Clamp comfortably inside screen bounds so no tile ever clips off-edge
            Rect pr = parentRt.rect;
            float hw = _brushPickerRt.sizeDelta.x * 0.5f + 12f;
            float hh = _brushPickerRt.sizeDelta.y * 0.5f + 12f;
            localPt.x = Mathf.Clamp(localPt.x, pr.xMin + hw, pr.xMax - hw);
            localPt.y = Mathf.Clamp(localPt.y, pr.yMin + hh, pr.yMax - hh);
            _brushPickerRt.anchoredPosition = localPt;
        }

        _brushPickerRt.SetAsLastSibling();
        _brushPickerRt.gameObject.SetActive(true);
        RefreshBrushPickerIntensityVisuals();
        RestoreSystemCursor();
        UpdateBrushPickerHover();
    }

    private void UpdateBrushPickerHover()
    {
        if (!_brushPickerOpen) return;
        Vector2 mp = Input.mousePosition;
        var cam = CanvasCamera;

        bool overIntensity = _brushPickerIntensityRowRt != null &&
                             RectTransformUtility.RectangleContainsScreenPoint(_brushPickerIntensityRowRt, mp, cam);

        if (overIntensity && Input.GetMouseButtonDown(0))
            _brushPickerDraggingIntensity = true;

        if (_brushPickerDraggingIntensity)
        {
            if (Input.GetMouseButton(0) && _brushPickerIntensityTrackRt != null)
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_brushPickerIntensityTrackRt, mp, cam, out Vector2 lp))
                {
                    Rect tr = _brushPickerIntensityTrackRt.rect;
                    float t = tr.width > 1f ? Mathf.Clamp01((lp.x - tr.xMin) / tr.width) : 0f;
                    Plugin.Sculpt.BrushStrength = Mathf.Lerp(PickerIntensityMin, PickerIntensityMax, t);
                    RefreshBrushPickerIntensityVisuals();
                }
            }
            else
            {
                _brushPickerDraggingIntensity = false;
            }
        }
        else if (overIntensity)
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                Plugin.Sculpt.BrushStrength = Mathf.Clamp(
                    Plugin.Sculpt.BrushStrength + Mathf.Sign(scroll) * 0.002f,
                    PickerIntensityMin, PickerIntensityMax);
                RefreshBrushPickerIntensityVisuals();
            }
        }

        if (_brushPickerIntensityRowBg != null)
            _brushPickerIntensityRowBg.color = (_brushPickerDraggingIntensity || overIntensity) ? NativeUIStyle.RowHover : NativeUIStyle.BandBg;

        bool overTarget = _brushPickerTargetRowRt != null &&
                          RectTransformUtility.RectangleContainsScreenPoint(_brushPickerTargetRowRt, mp, cam);
        for (int i = 0; i < _brushPickerTargetTiles.Count; i++)
        {
            var tt = _brushPickerTargetTiles[i];
            bool isHovT = !_brushPickerDraggingIntensity && RectTransformUtility.RectangleContainsScreenPoint(tt.Rect, mp, cam);
            if (isHovT && Input.GetMouseButtonDown(0))
                tt.OnPick?.Invoke();
            bool isCurT = string.Equals(tt.Title, Plugin.Sculpt.TargetMode.ToString(), StringComparison.OrdinalIgnoreCase);
            tt.Bg.color = isHovT ? new Color(0.22f, 0.21f, 0.20f, 0.98f) : (isCurT ? NativeUIStyle.RowHover : NativeUIStyle.BandBg);
            tt.Label.color = (isHovT || isCurT) ? NativeUIStyle.TextSelected : NativeUIStyle.TextPrimary;
            tt.SelectedCorner.SetActive(isHovT || isCurT);
        }

        int hovered = -1;
        string activeName = Plugin.Sculpt.ActiveBrush.ToString();

        if (!_brushPickerDraggingIntensity && !overIntensity && !overTarget)
        {
            for (int i = 0; i < _brushPickerTiles.Count; i++)
            {
                var t = _brushPickerTiles[i];
                if (RectTransformUtility.RectangleContainsScreenPoint(t.Rect, mp, cam))
                    hovered = i;
            }
        }
        _brushPickerHoveredIdx = hovered;

        for (int i = 0; i < _brushPickerTiles.Count; i++)
        {
            var t = _brushPickerTiles[i];
            bool isHov = (i == hovered);
            bool isCur = string.Equals(t.Title, activeName, StringComparison.OrdinalIgnoreCase);
            t.Bg.color = isHov ? new Color(0.22f, 0.21f, 0.20f, 0.98f) : (isCur ? NativeUIStyle.RowHover : NativeUIStyle.BandBg);
            t.Label.color = (isHov || isCur) ? NativeUIStyle.TextSelected : NativeUIStyle.TextPrimary;
            t.SelectedCorner.SetActive(isHov || isCur);
        }
    }

    private void CloseBrushPicker(bool applyHovered)
    {
        if (!_brushPickerOpen) return;
        if (applyHovered && !_brushPickerDraggingIntensity && _brushPickerHoveredIdx >= 0 && _brushPickerHoveredIdx < _brushPickerTiles.Count)
            _brushPickerTiles[_brushPickerHoveredIdx].OnPick?.Invoke();

        _brushPickerOpen = false;
        _brushPickerHoveredIdx = -1;
        _brushPickerDraggingIntensity = false;
        if (_brushPickerRt != null) _brushPickerRt.gameObject.SetActive(false);
    }

    private void UpdateBrushPickerInput()
    {
        if (!IsActiveSculptMode) return;
        // ZBrush Hold-B Brush Picker: press & hold B -> hover tile -> release B to select!
        if (Input.GetKeyDown(KeyCode.B) && !_brushPickerOpen)
            OpenBrushPickerAtCursor();
        else if (_brushPickerOpen)
        {
            if (Input.GetKey(KeyCode.B))
                UpdateBrushPickerHover();
            else
                CloseBrushPicker(applyHovered: true);
        }
    }

    public void UpdateSculptModeHud()
    {
        if (!IsAttached || _sculptOverlay == null) return;

        var sc = Plugin.Sculpt;
        if (ActiveCustomTab != CustomCreatorTab.Sculpt)
        {
            HideBrushCursorImages();
            if (_sculptOverlayHadMesh)
            {
                _sculptOverlayHadMesh = false;
                _sculptOverlay.RefreshOverlay();
            }
            return;
        }

        // Only redraw the isolated mesh overlay sub-canvas when Wireframe or Mask is actually enabled & visible!
        bool wantMeshOverlay = sc.ShowWireframe || (sc.ShowMask && sc.HasAnyMaskedVertices);
        _sculptOverlay.CanvasCamera = CanvasCamera;
        if (wantMeshOverlay)
        {
            if (!IsActiveSculptMode)
                sc.UpdateSkinnedWorldMesh();
            if (!_sculptOverlayHadMesh)
            {
                _sculptOverlayHadMesh = true;
                _sculptOverlay.RefreshOverlay();
            }
            else
            {
                // Rebuild only when the camera, skinned geometry, mask, or toggles actually changed.
                _sculptOverlay.RefreshOverlayIfChanged(sc);
            }
        }
        else if (_sculptOverlayHadMesh)
        {
            _sculptOverlayHadMesh = false;
            _sculptOverlay.RefreshOverlay();
        }

        if (!IsActiveSculptMode)
        {
            HideBrushCursorImages();
            return;
        }

        string hk = Plugin.SculptModeHotkey?.Value.ToString().ToUpperInvariant() ?? "TAB";
        string brushName = sc.GetEffectiveBrushLabel();
        string symTag = sc.SymmetryX ? "SYM:ON" : "SYM:OFF";
        int intPct = Mathf.RoundToInt(Mathf.Lerp(1f, 100f, Mathf.Clamp01(Mathf.InverseLerp(PickerIntensityMin, PickerIntensityMax, sc.BrushStrength))));
        string tgtTag = sc.TargetMode switch
        {
            Engines.SculptTargetMode.HeadOnly => "HEAD",
            Engines.SculptTargetMode.BodyOnly => "BODY",
            _ => "BOTH"
        };
        if (_sculptModeBannerTxt != null)
        {
            string bannerStr = $"SCULPT [{tgtTag}]   |   {brushName}   |   {symTag}   |   SIZE {sc.BrushRadius * 100f:F1} CM   |   INT {intPct}%   |   [B] BRUSHES   |   [{hk}] EXIT";
            if (!string.Equals(_lastSculptBannerText, bannerStr, StringComparison.Ordinal))
            {
                _lastSculptBannerText = bannerStr;
                _sculptModeBannerTxt.text = bannerStr;
            }
        }

        if (ShouldHideGameCursor)
        {
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = false;
        }

        if (_brushPickerOpen || IsCameraNavigating || MiddleMouseAutoScroll.IsScrolling)
        {
            HideBrushCursorImages();
            if (_brushSizeReadoutRt != null) _brushSizeReadoutRt.gameObject.SetActive(false);
            return;
        }

        if (_brushCursorLayerRt == null) return;

        Vector2 cursorScreen = IsResizingBrush ? BrushResizeAnchorScreen : (Vector2)Input.mousePosition;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_brushCursorLayerRt, cursorScreen, CanvasCamera, out Vector2 localPt))
        {
            float radiusPx = sc.ComputeScreenBrushRadiusPx();
            float sf = _parentCanvas != null && _parentCanvas.scaleFactor > 0.01f ? _parentCanvas.scaleFactor : 1f;
            float radiusUi = Mathf.Clamp(radiusPx / sf, 8f, 340f);

            Color ringCol;
            if (IsResizingBrush)
                ringCol = new Color(1f, 0.94f, 0.68f, 1f);
            else if (sc.IsMaskModifierHeld || sc.ActiveBrush == Engines.SculptBrushType.MaskAdd || sc.ActiveBrush == Engines.SculptBrushType.MaskSubtract)
                ringCol = new Color(0.95f, 0.62f, 0.28f, 0.96f);
            else if (sc.IsInvertModifierHeld)
                ringCol = new Color(0.95f, 0.48f, 0.44f, 0.96f);
            else if (sc.IsSmoothModifierHeld)
                ringCol = new Color(0.62f, 0.86f, 0.96f, 0.96f);
            else
                ringCol = sc.HasHit ? NativeUIStyle.TextSelected : new Color(0.85f, 0.83f, 0.78f, 0.55f);

            // Hold the rings still while the user does nothing: the idle breathing animation re-skins the head every
            // frame, which otherwise makes both rings tilt / drift by tiny amounts. Any mouse move, button, wheel, key,
            // brush resize or camera change resumes live tracking immediately.
            bool holdRings = ShouldHoldBrushRings(sc, cursorScreen);

            // Ultra-fast Image transform update (0.001ms, zero Canvas vertex rebuilds, crisp 512x512 mipmapped sprite!)
            _brushCursorRt.gameObject.SetActive(true);
            _brushCursorRt.anchoredPosition = localPt;
            _brushCursorImg.color = ringCol;
            // ZBrush-style: lay the ring flat on the surface under the cursor (ellipse), flat circle off-mesh.
            bool mainOnSurf = false;
            Vector3 mainCw = default, mainN = default;
            if (!holdRings)
            {
                mainOnSurf = TryLayRingOnSurface(_brushCursorImg, sc, mirror: false, sf, ref _brushRingNormal, ref _brushRingNormalValid, out mainCw, out mainN);
                if (!mainOnSurf)
                    _brushCursorImg.SetCircle(radiusUi);
            }

            _brushCenterDotRt.gameObject.SetActive(true);
            _brushCenterDotRt.anchoredPosition = localPt;
            _brushCenterDotImg.color = ringCol;

            if (holdRings)
            {
                // Geometry frozen: only the colour follows modifier keys (preserving symmetry fade)
                if (_brushSymRingRt.gameObject.activeSelf)
                {
                    Color scCol = ringCol;
                    scCol.a *= _brushSymRingAlpha;
                    _brushSymRingImg.color = scCol;
                }
                if (_brushSymDotRt.gameObject.activeSelf)
                {
                    Color sdCol = ringCol;
                    sdCol.a *= _brushSymDotAlpha;
                    _brushSymDotImg.color = sdCol;
                }
            }
            else
            {
                bool showSymDot = false;
                bool showSymRing = false;
                bool fuseRings = false;
                Vector2 symLocal = default;

                var cam = Plugin.Target.ActiveCamera ?? Camera.main;
                if (cam != null && sc.SymmetryX && sc.HasMirrorHit &&
                    sc.TryGetBrushSurfaceFrame(mirror: true, out Vector3 mirCw, out Vector3 mirN) &&
                    sc.TryGetMirrorScreenPoint(out Vector2 symScreen) &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(_brushCursorLayerRt, symScreen, CanvasCamera, out symLocal))
                {
                    mirN.Normalize();
                    Vector3 camPos = cam.transform.position;
                    float mirFacing = Vector3.Dot(mirN, (camPos - mirCw).normalized);

                    // Back-face cull first (free: 1 dot product), then early-exit mesh occlusion check if front-facing.
                    if (mirFacing > 0.08f && !sc.IsWorldPointOccluded(camPos, mirCw, 0.010f))
                    {
                        _brushSymDotAlpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.28f, mirFacing));
                        showSymDot = _brushSymDotAlpha > 0.02f;

                        _brushSymRingAlpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.18f, 0.55f, mirFacing));
                        if (_brushSymRingAlpha > 0.02f)
                        {
                            showSymRing = true;
                            if (!TryLayRingOnSurface(_brushSymRingImg, sc, mirror: true, sf, ref _brushSymRingNormal, ref _brushSymRingNormalValid, out _, out _))
                                _brushSymRingImg.SetCircle(radiusUi);

                            // Only fuse into one union outline when both rings truly overlap in 3D AND face the camera
                            // at a similar angle (clean in front view; avoids awkward cutout/hook shapes at 3/4 angles).
                            if (mainOnSurf && _brushSymRingAlpha >= 0.85f)
                            {
                                float mainFacing = Vector3.Dot(mainN, (camPos - mainCw).normalized);
                                float maxFuseDist = sc.BrushRadius * 1.98f;
                                if (mainFacing >= 0.45f &&
                                    Mathf.Abs(mainFacing - mirFacing) < 0.25f &&
                                    Vector3.Dot(mainN, mirN) > 0.25f &&
                                    (mainCw - mirCw).sqrMagnitude < maxFuseDist * maxFuseDist)
                                {
                                    fuseRings = true;
                                }
                            }
                        }
                    }
                }

                if (showSymRing)
                {
                    _brushSymRingRt.gameObject.SetActive(true);
                    _brushSymRingRt.anchoredPosition = symLocal;
                    Color symCol = ringCol;
                    symCol.a *= _brushSymRingAlpha;
                    _brushSymRingImg.color = symCol;
                }
                else
                {
                    _brushSymRingRt.gameObject.SetActive(false);
                    _brushSymRingNormalValid = false;
                }

                if (showSymDot)
                {
                    _brushSymDotRt.gameObject.SetActive(true);
                    _brushSymDotRt.anchoredPosition = symLocal;
                    Color dotCol = ringCol;
                    dotCol.a *= _brushSymDotAlpha;
                    _brushSymDotImg.color = dotCol;
                }
                else
                {
                    _brushSymDotRt.gameObject.SetActive(false);
                }

                if (fuseRings)
                {
                    _brushCursorImg.SetOther(symLocal - localPt, _brushSymRingImg.AxisA, _brushSymRingImg.AxisB);
                    _brushSymRingImg.SetOther(localPt - symLocal, _brushCursorImg.AxisA, _brushCursorImg.AxisB);
                }
                else
                {
                    _brushCursorImg.ClearOther();
                    _brushSymRingImg.ClearOther();
                }
            }

            if (_brushSizeReadoutRt != null)
            {
                bool showReadout = IsResizingBrush;
                if (_brushSizeReadoutRt.gameObject.activeSelf != showReadout)
                    _brushSizeReadoutRt.gameObject.SetActive(showReadout);
                if (showReadout)
                {
                    _brushSizeReadoutRt.anchoredPosition = localPt + new Vector2(radiusUi + 10f, 0f);
                    string szStr = $"{sc.BrushRadius * 100f:F1} cm";
                    if (!string.Equals(_lastBrushSizeText, szStr, StringComparison.Ordinal))
                    {
                        _lastBrushSizeText = szStr;
                        _brushSizeReadoutTxt.text = szStr;
                    }
                }
            }
        }
    }

    private static readonly Vector3[] _clipCornersA = new Vector3[4];
    private static readonly Vector3[] _clipCornersB = new Vector3[4];

    private void UpdateBodyPromptClipping()
    {
        if (_bodyRandomPromptRt == null || _bodyRandomPromptGroup == null || _bodyScrollViewport == null)
            return;
        if (ActiveCustomTab != CustomCreatorTab.None || !RuntimeCompat.Is<VCharacterCreatorBody>(_activeVanillaTab))
            return;

        RuntimeCompat.GetWorldCorners(_bodyScrollViewport, _clipCornersA);
        RuntimeCompat.GetWorldCorners(_bodyRandomPromptRt, _clipCornersB);

        float vpMinY = _clipCornersA[0].y;
        float vpMaxY = _clipCornersA[2].y;
        float prMinY = _clipCornersB[0].y;
        float prMaxY = _clipCornersB[2].y;
        float prMidY = (prMinY + prMaxY) * 0.5f;

        bool inside = prMidY >= vpMinY && prMaxY <= vpMaxY + 4f;
        _bodyRandomPromptGroup.alpha = inside ? 1f : 0f;
        _bodyRandomPromptGroup.blocksRaycasts = inside;
    }

    private static int GetDepthRelativeTo(Transform node, Transform root)
    {
        int d = 0;
        while (node != null && node != root) { node = node.parent; d++; }
        return d;
    }

    public void Update()
    {
        if (_creatorView == null)
        {
            float now = Time.unscaledTime;
            if (now < _nextCreatorPollTime) return;
            _nextCreatorPollTime = now + 0.25f;
            var cc = World.Any<CharacterCreator>();
            if (cc != null && !cc.HasBeenDiscarded && !RuntimeCompat.Same(cc, _suppressedCreator) && cc.View<VCharacterCreator>() != null)
                AttachTo(cc);
            else if (cc == null && _suppressedCreator != null)
                _suppressedCreator = null;
            return;
        }
        else if (_creatorModel == null || _creatorModel.HasBeenDiscarded)
        {
            Detach(suppressCurrent: false);
            return;
        }

        if (!IsAttached) return;

        // Once HeroRenderer finishes loading the preview body (and RefreshPreset unlocks),
        // snapshot pure vanilla morph baselines, re-apply RaceMenu overrides, and refresh active tab/Sculpt!
        if (_waitingForPreviewBody || _pendingVanillaSnapshotRefresh)
        {
            var hr = _creatorModel?.HeroRenderer;
            _fChangingLock ??= RuntimeCompat.Field(typeof(CharacterCreator), "_changingLock");
            bool changing = _fChangingLock?.GetValue(_creatorModel) is bool lockVal && lockVal;
            // The preview shares its KandraMesh assets with NPCs: give it private copies (MeshIsolation) before any
            // sculpt / face / body slider can write vertices, so the first edit never flickers or leaks.
            bool ready = hr != null && !hr.IsLoading && !changing && _creatorModel.DisplayFeatures?.SafeGameObject != null
                         && Plugin.Target.Refresh() && Plugin.Target.FindHeadRenderer() != null
                         && Engines.MeshIsolation.EnsureIsolated(Plugin.Target.Renderers);
            if (ready)
            {
                bool wasPresetChange = _pendingVanillaSnapshotRefresh;
                _waitingForPreviewBody = false;
                _pendingVanillaSnapshotRefresh = false;
                Plugin.Target.Refresh();
                Plugin.Morphs.MarkVanillaSnapshotDirty();
                Plugin.Morphs.ScanTarget(Plugin.Target, force: true, snapshotAllAsVanilla: wasPresetChange);
                Plugin.Morphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
                Plugin.Bones.ApplyBodyFatBlendshape(Plugin.Target, Plugin.ActiveState.BodyFat);
                Plugin.Bones.RefreshRig(Plugin.Target, force: true);
                Plugin.Bones.ApplyTransformsToSkeleton();
                Plugin.BodyMorphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
                if (wasPresetChange)
                {
                    // Gender switch keeps the tattoo slots: put their composite on the reloaded body
                    Plugin.Overlays.ApplyAll(Plugin.Target, Plugin.ActiveState);
                }
                else
                {
                    // Mid-game F8 showracemenu / NPC Editor: mirror baked NPC visuals if needed, then apply RaceMenu overrides!
                    if (Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(_creatorModel))
                        Plugin.NpcAddon.OnStudioPreviewReady(_creatorModel);
                    Plugin.Assets.ApplySelectedAsync(Plugin.Target, Plugin.ActiveState).Forget();
                    Plugin.Colors.ApplyAll(Plugin.Target, Plugin.ActiveState.Colors);
                    Plugin.Overlays.ApplyAll(Plugin.Target, Plugin.ActiveState);
                    Plugin.Sculpt.ApplyStateToTarget(Plugin.Target, Plugin.ActiveState);
                    Plugin.FaceMorphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
                }
                if (ActiveCustomTab == CustomCreatorTab.Sculpt)
                {
                    Plugin.Sculpt.BindTarget(Plugin.Target);
                    RebuildCustomTabContent();
                }
                else if (ActiveCustomTab == CustomCreatorTab.None && _activeVanillaTab != null)
                {
                    RefreshVanillaExtension(_activeVanillaTab);
                }
            }
        }

        if (_quickMorphReapplyTimer > 0f)
        {
            _quickMorphReapplyTimer -= Time.unscaledDeltaTime;
            if (_quickMorphReapplyTimer <= 0f)
            {
                Plugin.Target.Refresh();
                Plugin.Morphs.ApplyAll(Plugin.Target, Plugin.ActiveState);
            }
        }

        // Toggle Active Sculpt Mode via SculptModeHotkey (default Tab) when on Sculpt tab
        if (ActiveCustomTab == CustomCreatorTab.Sculpt && !ColorPopover.IsOpen && !ViewportCam.IsTypingInput())
        {
            KeyCode sculptKey = Plugin.SculptModeHotkey?.Value ?? KeyCode.Tab;
            if (Input.GetKeyDown(sculptKey))
                ToggleActiveSculptMode();
            else if (_activeSculptMode && Input.GetKeyDown(KeyCode.Escape))
                SetActiveSculptMode(false);
        }

        if (ColorPopover.IsOpen && Input.GetKeyDown(KeyCode.Escape))
            ColorPopover.Close();

        // Tattoos tab: right-click a numbered layer slot to empty just that slot
        if (Input.GetMouseButtonDown(1) && !ColorPopover.IsOpen && ActiveCustomTab == CustomCreatorTab.None && _activeVanillaTab != null &&
            RuntimeCompat.Is<VCharacterCreatorTattoo>(_activeVanillaTab) &&
            _panels.TryGetTattooSlotAt(Input.mousePosition, CanvasCamera, out bool slotIsFace, out int slotIdx))
        {
            var st = Plugin.ActiveState;
            bool had = TattooSlots.IsOccupied(TattooSlots.Get(st, slotIsFace, slotIdx));
            TattooSlots.SetActive(slotIsFace, slotIdx);
            ColorPopover.Close();
            if (had)
            {
                Plugin.Target.Refresh();
                TattooSlots.ClearSlot(Plugin.Target, st, slotIsFace, slotIdx);
                ShowToast($"Cleared {(slotIsFace ? "face" : "body")} layer {slotIdx + 1}", 1.4f);
            }
            else TattooSlots.SyncCreatorIndex(Plugin.Target, st, slotIsFace);
            RefreshVanillaExtension(_activeVanillaTab);
        }

        // Separate General Undo/Redo (Ctrl+Z / Ctrl+Shift+Z) outside of Sculpt mode (throttled when idle, instant on mouse release)
        // (IsVanillaFaceResetting also spans an NPC studio look restore: never commit a half-restored look)
        bool undoBlocked = _waitingForPreviewBody || _pendingVanillaSnapshotRefresh || Plugin.Applier.IsApplying ||
                           IsVanillaFaceResetting ||
                           (_creatorModel?.HeroRenderer != null && _creatorModel.HeroRenderer.IsLoading);
        float undoNow = Time.unscaledTime;
        if (undoNow >= _nextUndoTickTime || Input.GetMouseButtonUp(0))
        {
            _nextUndoTickTime = undoNow + 0.10f;
            GeneralUndo.Tick(Plugin.Target, Plugin.ActiveState, undoBlocked);
        }

        if (ActiveCustomTab != CustomCreatorTab.Sculpt && !ViewportCam.IsTypingInput())
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Z))
            {
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (shift)
                    GeneralUndo.RedoAsync(Plugin.Target, this).Forget();
                else
                    GeneralUndo.UndoAsync(Plugin.Target, this).Forget();
            }
        }

        _menuAutoScroll.Update(); // before the camera: a middle press over a menu scrolls it instead of panning
        ViewportCam.Update(this);
        UpdateBodyPromptClipping();
        UpdateBrushPickerInput();

        if (_toastTimer > 0f)
        {
            _toastTimer -= Time.unscaledDeltaTime;
            if (_toastTimer <= 0f && _toastGo != null)
                _toastGo.SetActive(false);
        }
    }

    public void ToggleShowRaceMenu()
    {
        var existing = World.Any<CharacterCreator>();
        if (existing != null && !existing.HasBeenDiscarded)
        {
            // Ignore double-F8 while SaveAndClose is already running, and never force-close the New Game creator via F8
            if (RuntimeCompat.Same(existing, _suppressedCreator)) return;
            _fOnlyCharacterPanel ??= RuntimeCompat.Field(typeof(CharacterCreator), "_onlyCharacterPanel");
            bool isMidGame = _fOnlyCharacterPanel?.GetValue(existing) is bool onlyPanel && onlyPanel;
            if (!isMidGame) return;
            _suppressedCreator = existing;
            existing.SaveAndClose();
            return;
        }

        if (LoadingScreenUI.IsLoading) return;

        var hero = Hero.Current;
        if (hero == null || hero.HasBeenDiscarded || !hero.IsAlive)
        {
            Plugin.Log.LogWarning("[RaceMenu] Cannot open showracemenu: no live Hero in world.");
            return;
        }

        var uiState = UIStateStack.Instance?.State;
        if (uiState != null && !uiState.IsMapInteractive)
            return;

        try
        {
            var features = hero.BodyFeatures();
            if (features == null) return;
            var cc = new CharacterCreator(features, null, default, null, transitToCameraOnDiscard: true, onlyCharacterPanel: true);
            World.Add(cc);
            Plugin.Log.LogInfo("[RaceMenu] Opened native CharacterCreator (showracemenu mode).");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[RaceMenu] Failed opening native CharacterCreator: {ex}");
        }
    }

    private Camera CanvasCamera =>
        (_parentCanvas != null && _parentCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            ? _parentCanvas.worldCamera
            : null;

    public bool IsPointerOverLeftColumn(Vector2 screenPos)
    {
        var cam = CanvasCamera;
        if (_customContentHost != null && _customContentHost.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(_customContentHost, screenPos, cam))
            return true;

        var ch = RuntimeCompat.As<RectTransform>(_creatorView?.ContentHost);
        if (ch != null && ch.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(ch, screenPos, cam))
            return true;

        var th = RuntimeCompat.As<RectTransform>(_creatorView?.TabButtonsHost);
        if (th != null && th.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(th, screenPos, cam))
            return true;

        return false;
    }

    public bool IsPointerOverUI()
    {
        if (!IsAttached) return false;
        if (IsActiveSculptMode) return false; // In Active Sculpt Mode, left UI is dimmed & non-blocking so full screen is sculptable!
        Vector2 mp = Input.mousePosition;
        if (ColorPopover.ContainsScreenPoint(mp)) return true;
        return IsPointerOverLeftColumn(mp);
    }

    public void ShowToast(string message, float duration = 2.4f)
    {
        if (_toastLabel == null || _toastGo == null) return;
        _toastLabel.text = message;
        _toastTimer = duration;
        _toastGo.SetActive(true);
    }

    private void BuildToast(RectTransform rootRt)
    {
        var img = NativeUIStyle.CreatePanel("RM_Toast", rootRt, NativeUIStyle.InkBg, borderColor: NativeUIStyle.BorderHairline);
        _toastGo = img.gameObject;
        var rt = img.rectTransform;
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.anchoredPosition = new Vector2(0f, 24f);
        rt.sizeDelta = new Vector2(400f, 28f);
        _toastLabel = NativeUIStyle.CreateText("Txt", rt, "", 13f, NativeUIStyle.TextSelected, TextAlignmentOptions.Center);
        NativeUIStyle.StretchFill(_toastLabel.rectTransform, 10f, 10f, 2f, 2f);
        _toastGo.SetActive(false);
    }

    private void SaveScrollPos(string key, ScrollRect sr)
    {
        if (sr != null) _scrollPositions[key] = sr.verticalNormalizedPosition;
    }

    private void RestoreScrollPos(string key, ScrollRect sr)
    {
        if (sr != null && _scrollPositions.TryGetValue(key, out float p))
        {
            Canvas.ForceUpdateCanvases();
            sr.verticalNormalizedPosition = Mathf.Clamp01(p);
        }
    }
}
