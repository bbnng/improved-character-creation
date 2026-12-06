using System;
using System.Collections.Generic;
using System.Reflection;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.UI.HeroCreator.ViewComponents;
using Awaken.TG.Main.UI.RawImageRendering;
using DG.Tweening;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

using RacemenuAvalon.Core;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Universal viewport camera controls + ZBrush Active Sculpt Mode navigation (v1.7.0):
/// - Standard Mode (all tabs): Scroll Zoom, LMB/RMB Rotate, MMB Pan, R Reset.
/// - Active Sculpt Mode (Tab on Sculpt tab):
///     * LMB: Sculpt only (never rotates!). Shift+LMB: Quick Smooth.
///     * RMB drag: Rotate character.
///     * Alt + RMB drag: Pan camera.
///     * Alt + RMB press -> release Alt while still holding RMB -> drag: Zoom smoothly in/out (exact ZBrush gesture!).
///     * S + RMB drag: Interactive real-time Brush Radius resize (scales 2D circle cursor live!).
/// - Bottom-right legend sits on a subtle dark translucent pill for legibility over any skin tone.
/// </summary>
public sealed class ViewportCameraController
{
    private enum SculptRmbMode
    {
        None,
        Rotate,
        ZBrushPan,
        ZBrushZoom,
        BrushResize,
        LightRotate
    }

    private sealed class CapturedLight
    {
        public Light Light;
        public Vector3 InitialOffsetFromPivot;
        public Quaternion InitialWorldRot;
    }

    private sealed class CapturedSkyRotation
    {
        public object RotationParam;
        public FieldInfo ValueField;
        public FieldInfo OverrideField;
        public float InitialValue;
        public bool InitialOverride;
    }

    private CharacterCreator _creator;
    private VCharacterCreator _creatorView;
    private Canvas _canvas;
    private VHeroRenderer _vHeroRenderer;
    private Transform _camTransform;
    private Transform _bodyTarget;
    private Transform _headTarget;
    private RotatableObject _rotatable;

    private bool _manualActive;
    private float _targetZoomT;
    private float _currentZoomT;
    private float _zoomVel;
    private Vector2 _targetPan;
    private Vector2 _currentPan;
    private Vector2 _panVel;
    private bool _draggingRotate;
    private bool _draggingRotateWithRmb;
    private bool _draggingLight;
    private bool _draggingPan;
    private Vector3 _lastMouse;
    private bool _isPointerOverViewport;

    // ZBrush-style Shift cardinal view snap (hold RMB first -> press/hold Shift)
    private bool _snapActive;
    private float _rawYaw;
    private float _snappedYaw;

    // Substance Painter-style light rotation (hold Shift first -> press/hold RMB + drag)
    private float _lightYaw;
    private Vector3 _lightPivot;
    private bool _lightsCaptured;
    private readonly List<CapturedLight> _capturedLights = new List<CapturedLight>();
    private readonly List<CapturedSkyRotation> _capturedSkies = new List<CapturedSkyRotation>();

    // ZBrush Sculpt Mode RMB state machine
    private SculptRmbMode _sculptRmbMode = SculptRmbMode.None;
    private Vector2 _brushResizeAnchorScreen;
    private float _brushResizeStartRadius;

    private CanvasGroup _legendGroup;
    private CanvasGroup _sculptLegendGroup;
    private GameObject _standardLegend;
    private GameObject _sculptLegend;
    private bool _showingSculptLegend;

    private static FieldInfo _fCameraTransform;
    private static FieldInfo _fViewTargets;
    private static FieldInfo _fRotatable;
    private static FieldInfo _fCameraSequence;
    private static FieldInfo _fShadowSettings;
    private static FieldInfo _fMaxShadowDistance;
    private static MethodInfo _mMaxShadowGet;
    private float _shadowDistBody = -1f, _shadowDistHead = -1f, _lastShadowDist = -1f;
    private static MethodInfo _mViewTargetsGet;

    private static readonly List<RaycastResult> RaycastScratch = new List<RaycastResult>(16);

    public bool IsPointerOverViewport => _isPointerOverViewport;
    public bool IsResizingBrush => _sculptRmbMode == SculptRmbMode.BrushResize;
    public bool IsZBrushNavigating =>
        _sculptRmbMode == SculptRmbMode.Rotate ||
        _sculptRmbMode == SculptRmbMode.ZBrushPan ||
        _sculptRmbMode == SculptRmbMode.ZBrushZoom ||
        _sculptRmbMode == SculptRmbMode.LightRotate;
    public Vector2 BrushResizeAnchorScreen => _brushResizeAnchorScreen;
    public Quaternion CharacterRotation => _rotatable != null ? _rotatable.transform.rotation : Quaternion.identity;

    public void Attach(CharacterCreator creator, VCharacterCreator view, Transform uiRoot)
    {
        Detach();
        _creator = creator;
        _creatorView = view;
        _canvas = uiRoot.GetComponentInParent<Canvas>();
        if (_creator == null) return;

        BindHeroRendererFields();
        BuildLegendBar(uiRoot);
    }

    public void Detach()
    {
        RestoreStudioLights();
        if (_rotatable != null)
            _rotatable.SetCanRotate(true);

        if (_legendGroup != null)
        {
            UnityEngine.Object.Destroy(_legendGroup.gameObject);
            _legendGroup = null;
        }
        if (_sculptLegendGroup != null)
        {
            UnityEngine.Object.Destroy(_sculptLegendGroup.gameObject);
            _sculptLegendGroup = null;
        }
        _standardLegend = null;
        _sculptLegend = null;
        _creator = null;
        _creatorView = null;
        _canvas = null;
        _vHeroRenderer = null;
        _shadowDistBody = _shadowDistHead = _lastShadowDist = -1f;
        _camTransform = null;
        _bodyTarget = null;
        _headTarget = null;
        _rotatable = null;
        _manualActive = false;
        _draggingRotate = false;
        _draggingRotateWithRmb = false;
        _draggingLight = false;
        _draggingPan = false;
        _snapActive = false;
        _sculptRmbMode = SculptRmbMode.None;
    }

    public void SetSculptLegend(bool sculptMode)
    {
        _showingSculptLegend = sculptMode;
        _sculptRmbMode = SculptRmbMode.None;
        _draggingRotate = false;
        _draggingRotateWithRmb = false;
        _draggingLight = false;
        _draggingPan = false;
        _snapActive = false;
        if (_standardLegend != null) _standardLegend.SetActive(!sculptMode);
        if (_sculptLegend != null) _sculptLegend.SetActive(sculptMode);
    }

    public void OnVanillaTabFramed(HeroRenderer.Target target)
    {
        if (!EnsureBound()) return;
        // Once our controller owns the camera, switching tabs keeps the user's zoom/pan exactly where it was.
        // Only the very first framing (creator just opened) follows the tab's preset.
        if (_manualActive)
        {
            KillVanillaTween();
            return;
        }
        bool headFrame = target == HeroRenderer.Target.CCHead || target == HeroRenderer.Target.Head;
        FramePreset(faceCloseUp: headFrame);
    }

    /// <summary>True when this controller drives the creator camera, so vanilla tab tweens must not move it.</summary>
    public bool OwnsCamera(VHeroRenderer renderer) =>
        renderer != null && _manualActive && RuntimeCompat.Same(renderer, _vHeroRenderer) &&
        _creator != null && !_creator.HasBeenDiscarded;

    /// <summary>Called right after vanilla VHeroRenderer.SetViewTarget queued its camera tween (before it ever updates).</summary>
    public void SuppressVanillaCameraMove() => KillVanillaTween();

    public void FramePreset(bool faceCloseUp)
    {
        if (!EnsureBound()) return;
        SyncFromCurrentCameraIfNeeded();
        KillVanillaTween();
        _manualActive = true;
        _targetZoomT = faceCloseUp ? 1.0f : 0.0f;
        _targetPan = Vector2.zero;
    }

    public void ResetCamera()
    {
        if (!EnsureBound()) return;
        KillVanillaTween();
        _manualActive = true;
        _targetZoomT = _showingSculptLegend ? 1.0f : 0.0f;
        _targetPan = Vector2.zero;
        if (_rotatable != null)
            _rotatable.transform.localRotation = Quaternion.identity;
        ResetStudioLights();
    }

    public bool IsTypingInput()
    {
        var es = EventSystem.current;
        if (es != null && es.currentSelectedGameObject != null)
        {
            var selInput = es.currentSelectedGameObject.GetComponentInParent<TMP_InputField>();
            if (selInput != null && selInput.isFocused) return true;
        }
        return false;
    }

    public void Update(NativeRaceMenuHost host)
    {
        if (_creator == null || _creator.HasBeenDiscarded) return;
        if (!EnsureBound()) return;

        bool activeSculpt = host.IsActiveSculptMode;

        // Disable vanilla VRotator during Active Sculpt Mode or active mouse drag so vanilla never double-rotates
        if (_rotatable != null)
        {
            bool blockVanillaMouse = activeSculpt || Input.GetMouseButton(0) || Input.GetMouseButton(1);
            if (_rotatable.Rotatable == blockVanillaMouse)
                _rotatable.SetCanRotate(!blockVanillaMouse);
        }

        bool typing = IsTypingOrOnNameTab(host);
        bool popoverOpen = host.ColorPopover.IsOpen;

        _isPointerOverViewport = activeSculpt || (!popoverOpen && CheckPointerOverViewport(host));

        if (_legendGroup != null && !activeSculpt)
        {
            float targetAlpha = _isPointerOverViewport ? 1.0f : 0.62f;
            if (Mathf.Abs(_legendGroup.alpha - targetAlpha) > 0.001f)
                _legendGroup.alpha = Mathf.MoveTowards(_legendGroup.alpha, targetAlpha, Time.unscaledDeltaTime * 4.5f);
        }
        if (_sculptLegendGroup != null && activeSculpt)
        {
            float targetAlpha = host.IsBrushPickerOpen ? 0.35f : 0.94f;
            if (Mathf.Abs(_sculptLegendGroup.alpha - targetAlpha) > 0.001f)
                _sculptLegendGroup.alpha = Mathf.MoveTowards(_sculptLegendGroup.alpha, targetAlpha, Time.unscaledDeltaTime * 6f);
        }

        if (!typing && !popoverOpen)
        {
            if (Input.GetKeyDown(KeyCode.R))
            {
                ResetCamera();
                host.ShowToast("Camera & Light Reset", 1.3f);
            }
        }

        if (activeSculpt)
        {
            if (host.IsBrushPickerOpen)
                _sculptRmbMode = SculptRmbMode.None;
            else
                UpdateZBrushSculptControls();
        }
        else
        {
            _sculptRmbMode = SculptRmbMode.None;
            UpdateStandardViewportControls();
        }

        if (_manualActive)
        {
            float dt = Mathf.Max(0.0001f, Time.unscaledDeltaTime);
            _currentZoomT = Mathf.SmoothDamp(_currentZoomT, _targetZoomT, ref _zoomVel, 0.09f, Mathf.Infinity, dt);
            _currentPan.x = Mathf.SmoothDamp(_currentPan.x, _targetPan.x, ref _panVel.x, 0.08f, Mathf.Infinity, dt);
            _currentPan.y = Mathf.SmoothDamp(_currentPan.y, _targetPan.y, ref _panVel.y, 0.08f, Mathf.Infinity, dt);

            ApplyCameraPose();
        }
    }

    /// <summary>
    /// Authentic ZBrush Active Sculpt Mode controls:
    /// - RMB drag: Rotate
    /// - Alt + RMB drag: Pan
    /// - Alt + RMB press -> release Alt while still holding RMB + drag: Zoom smoothly in/out
    /// - S + RMB drag: Interactive real-time Brush Radius resize
    /// - Scroll wheel: Bonus zoom
    /// - LMB: 100% reserved for SculptEngine (never rotates!)
    /// </summary>
    private void UpdateZBrushSculptControls()
    {
        _draggingRotate = false;

        // Bonus scroll wheel zoom
        float scroll = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) > 0.001f)
        {
            SyncFromCurrentCameraIfNeeded();
            KillVanillaTween();
            _manualActive = true;
            _targetZoomT = Mathf.Clamp(_targetZoomT + scroll * 0.085f, 0f, 1.55f);
        }

        // MMB pan bonus
        if (Input.GetMouseButtonDown(2) && !MiddleMouseAutoScroll.OwnsMiddleMouse)
        {
            SyncFromCurrentCameraIfNeeded();
            KillVanillaTween();
            _manualActive = true;
            _draggingPan = true;
            _lastMouse = Input.mousePosition;
        }
        if (Input.GetMouseButtonUp(2)) _draggingPan = false;
        if (_draggingPan && _sculptRmbMode == SculptRmbMode.None)
        {
            Vector3 delta = Input.mousePosition - _lastMouse;
            _lastMouse = Input.mousePosition;
            float scale = Mathf.Lerp(0.0020f, 0.00060f, Mathf.Clamp01(_currentZoomT));
            _targetPan.x = Mathf.Clamp(_targetPan.x - delta.x * scale, -0.50f, 0.50f);
            _targetPan.y = Mathf.Clamp(_targetPan.y - delta.y * scale, -0.70f, 0.40f);
        }

        bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool sHeld = Input.GetKey(KeyCode.S);

        if (Input.GetMouseButtonDown(1))
        {
            SyncFromCurrentCameraIfNeeded();
            KillVanillaTween();
            _lastMouse = Input.mousePosition;
            _snapActive = false;

            if (sHeld)
            {
                _sculptRmbMode = SculptRmbMode.BrushResize;
                _brushResizeAnchorScreen = Input.mousePosition;
                _brushResizeStartRadius = Plugin.Sculpt.BrushRadius;
            }
            else if (altHeld)
            {
                _manualActive = true;
                _sculptRmbMode = SculptRmbMode.ZBrushPan;
            }
            else if (shiftHeld)
            {
                // Substance Painter gesture: Shift held FIRST -> then press & drag RMB to rotate studio lights!
                EnsureStudioLightsCaptured();
                _sculptRmbMode = SculptRmbMode.LightRotate;
            }
            else
            {
                _sculptRmbMode = SculptRmbMode.Rotate;
                if (_rotatable != null)
                    _rawYaw = NormalizeAngle(_rotatable.transform.localEulerAngles.y);
            }
        }
        else if (Input.GetMouseButton(1) && _sculptRmbMode != SculptRmbMode.None)
        {
            Vector3 curMouse = Input.mousePosition;
            Vector3 delta = curMouse - _lastMouse;
            _lastMouse = curMouse;

            // Classic ZBrush gesture: Alt+RMB starts Pan; releasing Alt while STILL holding RMB transitions seamlessly into Zoom!
            if (_sculptRmbMode == SculptRmbMode.ZBrushPan && !altHeld)
                _sculptRmbMode = SculptRmbMode.ZBrushZoom;
            else if (_sculptRmbMode == SculptRmbMode.ZBrushZoom && altHeld)
                _sculptRmbMode = SculptRmbMode.ZBrushPan;

            switch (_sculptRmbMode)
            {
                case SculptRmbMode.Rotate:
                    UpdateCharacterRotateWithShiftSnap(delta.x, shiftHeld, sensitivity: 0.40f);
                    break;

                case SculptRmbMode.LightRotate:
                    RotateStudioLights(delta.x * 0.45f);
                    break;

                case SculptRmbMode.ZBrushPan:
                {
                    float scale = Mathf.Lerp(0.0020f, 0.00060f, Mathf.Clamp01(_currentZoomT));
                    _targetPan.x = Mathf.Clamp(_targetPan.x - delta.x * scale, -0.50f, 0.50f);
                    _targetPan.y = Mathf.Clamp(_targetPan.y - delta.y * scale, -0.70f, 0.40f);
                    break;
                }

                case SculptRmbMode.ZBrushZoom:
                {
                    // Authentic ZBrush zoom: drag DOWN (or left) to zoom IN, drag UP (or right) to zoom OUT!
                    float zoomDrag = -delta.y - delta.x * 0.35f;
                    _targetZoomT = Mathf.Clamp(_targetZoomT + zoomDrag * 0.0042f, 0f, 1.55f);
                    break;
                }

                case SculptRmbMode.BrushResize:
                {
                    float totalDrag = (curMouse.x - _brushResizeAnchorScreen.x) + (curMouse.y - _brushResizeAnchorScreen.y) * 0.5f;
                    float factor = Mathf.Pow(1.0065f, totalDrag);
                    Plugin.Sculpt.BrushRadius = Mathf.Clamp(_brushResizeStartRadius * factor, 0.004f, 0.22f);
                    break;
                }
            }
        }
        else if (Input.GetMouseButtonUp(1))
        {
            if (_sculptRmbMode == SculptRmbMode.Rotate && _snapActive && _rotatable != null)
                _rotatable.transform.localRotation = Quaternion.Euler(0f, _snappedYaw, 0f);
            _snapActive = false;
            _sculptRmbMode = SculptRmbMode.None;
        }
    }

    private void UpdateStandardViewportControls()
    {
        bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        if (_isPointerOverViewport)
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.001f)
            {
                SyncFromCurrentCameraIfNeeded();
                KillVanillaTween();
                _manualActive = true;

                float prevT = _targetZoomT;
                _targetZoomT = Mathf.Clamp(_targetZoomT + scroll * 0.085f, 0f, 1.35f);

                if (scroll > 0f && _targetZoomT > prevT)
                {
                    float normY = Mathf.Clamp01(Input.mousePosition.y / Mathf.Max(1f, Screen.height));
                    float desiredPanY = Mathf.Lerp(-0.48f, 0.22f, normY) * (1f - _targetZoomT * 0.55f);
                    _targetPan.y = Mathf.Clamp(Mathf.Lerp(_targetPan.y, desiredPanY, 0.25f), -0.65f, 0.35f);
                }
            }

            if (Input.GetMouseButtonDown(1))
            {
                _lastMouse = Input.mousePosition;
                if (shiftHeld)
                {
                    // Substance Painter gesture: Shift held FIRST -> then press & drag RMB to rotate studio lights!
                    _draggingLight = true;
                    _draggingRotate = false;
                    _draggingRotateWithRmb = false;
                    EnsureStudioLightsCaptured();
                }
                else
                {
                    _draggingRotate = true;
                    _draggingRotateWithRmb = true;
                    _snapActive = false;
                    if (_rotatable != null)
                        _rawYaw = NormalizeAngle(_rotatable.transform.localEulerAngles.y);
                }
            }
            else if (Input.GetMouseButtonDown(0))
            {
                _draggingRotate = true;
                _draggingRotateWithRmb = false;
                _snapActive = false;
                _lastMouse = Input.mousePosition;
                if (_rotatable != null)
                    _rawYaw = NormalizeAngle(_rotatable.transform.localEulerAngles.y);
            }

            if (Input.GetMouseButtonDown(2) && !MiddleMouseAutoScroll.OwnsMiddleMouse)
            {
                SyncFromCurrentCameraIfNeeded();
                KillVanillaTween();
                _manualActive = true;
                _draggingPan = true;
                _lastMouse = Input.mousePosition;
            }
        }

        if (Input.GetMouseButtonUp(1))
        {
            _draggingLight = false;
            if (_draggingRotateWithRmb)
            {
                if (_snapActive && _rotatable != null)
                    _rotatable.transform.localRotation = Quaternion.Euler(0f, _snappedYaw, 0f);
                _snapActive = false;
                _draggingRotateWithRmb = false;
                if (!Input.GetMouseButton(0)) _draggingRotate = false;
            }
        }
        if (Input.GetMouseButtonUp(0) && !Input.GetMouseButton(1))
        {
            _draggingRotate = false;
            _draggingRotateWithRmb = false;
            _snapActive = false;
        }
        if (Input.GetMouseButtonUp(2)) _draggingPan = false;

        if (_draggingLight)
        {
            Vector3 delta = Input.mousePosition - _lastMouse;
            _lastMouse = Input.mousePosition;
            RotateStudioLights(delta.x * 0.45f);
        }
        else if (_draggingRotate && _rotatable != null)
        {
            Vector3 delta = Input.mousePosition - _lastMouse;
            _lastMouse = Input.mousePosition;
            if (_draggingRotateWithRmb)
            {
                UpdateCharacterRotateWithShiftSnap(delta.x, shiftHeld, sensitivity: 0.38f);
            }
            else
            {
                _rawYaw = NormalizeAngle(_rawYaw - delta.x * 0.38f);
                _rotatable.transform.localRotation = Quaternion.Euler(0f, _rawYaw, 0f);
            }
        }

        if (_draggingPan)
        {
            Vector3 delta = Input.mousePosition - _lastMouse;
            _lastMouse = Input.mousePosition;
            float scale = Mathf.Lerp(0.0022f, 0.00075f, Mathf.Clamp01(_currentZoomT));
            _targetPan.x = Mathf.Clamp(_targetPan.x - delta.x * scale, -0.45f, 0.45f);
            _targetPan.y = Mathf.Clamp(_targetPan.y - delta.y * scale, -0.70f, 0.35f);
        }
    }

    /// <summary>
    /// ZBrush-style RMB character rotation with Shift cardinal view snapping:
    /// - Hold RMB to rotate freely.
    /// - While holding RMB, press & hold Shift to snap to the nearest 90-degree view (Front / Left / Back / Right).
    /// - Keep dragging with Shift+RMB held to snap cleanly from view to view; release RMB to stay locked in that view.
    /// </summary>
    private void UpdateCharacterRotateWithShiftSnap(float deltaX, bool shiftHeld, float sensitivity)
    {
        if (_rotatable == null) return;

        if (shiftHeld)
        {
            if (!_snapActive)
            {
                // Initial Shift press while rotating: snap to nearest 90-deg cardinal view and center _rawYaw on it
                _snapActive = true;
                _snapYawOffset = ComputeSnapYawOffset();
                _snappedYaw = SnapYawToView(_rawYaw);
                _rawYaw = _snappedYaw;
            }
            else if (Mathf.Abs(deltaX) > 0.001f)
            {
                // Dragging while holding Shift+RMB steps cleanly across 90-deg cardinal views
                _rawYaw -= deltaX * 0.55f;
                _snappedYaw = SnapYawToView(_rawYaw);
            }

            Quaternion targetRot = Quaternion.Euler(0f, _snappedYaw, 0f);
            float t = 1f - Mathf.Exp(-26f * Mathf.Max(0.0001f, Time.unscaledDeltaTime));
            _rotatable.transform.localRotation = Quaternion.Slerp(_rotatable.transform.localRotation, targetRot, t);
        }
        else
        {
            if (_snapActive)
            {
                // Released Shift while still holding RMB: resume free orbit smoothly from the snapped angle
                _snapActive = false;
                _rawYaw = NormalizeAngle(_snappedYaw);
            }

            if (Mathf.Abs(deltaX) > 0.001f)
                _rawYaw = NormalizeAngle(_rawYaw - deltaX * sensitivity);

            _rotatable.transform.localRotation = Quaternion.Euler(0f, _rawYaw, 0f);
        }
    }

    // Yaw of the character relative to the camera at local yaw 0. The creator camera looks at the hero from an angle,
    // so local yaw 0/90/180/270 are NOT the front/side/back views: snap in camera-relative yaw instead.
    private float _snapYawOffset;

    private float SnapYawToView(float localYaw)
    {
        float viewYaw = localYaw + _snapYawOffset;
        return Mathf.Round(viewYaw / 90f) * 90f - _snapYawOffset;
    }

    private float ComputeSnapYawOffset()
    {
        if (_rotatable == null || _camTransform == null) return 0f;
        Vector3 facing;
        if (Plugin.Bones == null || !Plugin.Bones.TryGetFacing(out facing))
            facing = _rotatable.transform.forward;
        Vector3 toViewer = -_camTransform.forward;
        facing.y = 0f;
        toViewer.y = 0f;
        if (facing.sqrMagnitude < 1e-6f || toViewer.sqrMagnitude < 1e-6f) return 0f;
        // +local yaw turns the hero clockwise seen from above, same sign as SignedAngle around +Y
        float facingVsViewer = Vector3.SignedAngle(toViewer, facing, Vector3.up);
        float curYaw = NormalizeAngle(_rotatable.transform.localEulerAngles.y);
        return NormalizeAngle(facingVsViewer - curYaw);
    }

    private static float NormalizeAngle(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg < -180f) deg += 360f;
        return deg;
    }

    private void EnsureStudioLightsCaptured()
    {
        if (_lightsCaptured && _capturedLights.Count > 0)
        {
            bool anyAlive = false;
            for (int i = 0; i < _capturedLights.Count; i++)
            {
                if (_capturedLights[i].Light != null) { anyAlive = true; break; }
            }
            if (anyAlive) return;
        }

        _capturedLights.Clear();
        _capturedSkies.Clear();
        _lightsCaptured = true;
        _lightYaw = 0f;
        _lightPivot = _rotatable != null
            ? _rotatable.transform.position
            : (_vHeroRenderer != null ? _vHeroRenderer.transform.position : Vector3.zero);

        var seen = new HashSet<Light>();
        Transform rotTf = _rotatable != null ? _rotatable.transform : null;

        void TryAddLight(Light l)
        {
            if (l == null || !l.enabled || !l.gameObject.activeInHierarchy || !seen.Add(l)) return;
            if (rotTf != null && l.transform.IsChildOf(rotTf)) return;
            _capturedLights.Add(new CapturedLight
            {
                Light = l,
                InitialOffsetFromPivot = l.transform.position - _lightPivot,
                InitialWorldRot = l.transform.rotation
            });
        }

        // 1. Lights inside VHeroRenderer's prefab hierarchy (studio key / fill / rim rig)
        if (_vHeroRenderer != null)
        {
            Transform root = _vHeroRenderer.transform.root;
            foreach (var l in root.GetComponentsInChildren<Light>(false))
                TryAddLight(l);

            // 2. Active lights in the same scene (directional or nearby within 25m of hero pedestal)
            var scene = _vHeroRenderer.gameObject.scene;
            if (scene.IsValid())
            {
                foreach (var rgo in scene.GetRootGameObjects())
                {
                    if (rgo == null) continue;
                    foreach (var l in rgo.GetComponentsInChildren<Light>(false))
                    {
                        if (l.type == LightType.Directional || (l.transform.position - _lightPivot).sqrMagnitude <= 625f)
                            TryAddLight(l);
                    }
                    CaptureHdriSkyVolumes(rgo);
                }
            }
        }

        // 3. Fallback: any active directional or nearby light in loaded scenes
        if (_capturedLights.Count == 0)
        {
            foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (l.type == LightType.Directional || (l.transform.position - _lightPivot).sqrMagnitude <= 625f)
                    TryAddLight(l);
            }
        }

        Plugin.Log.LogInfo($"[ViewportCam] Captured {_capturedLights.Count} studio light(s) and {_capturedSkies.Count} HDRI sky volume(s) for Shift+RMB light orbit.");
    }

    private void CaptureHdriSkyVolumes(GameObject rootGo)
    {
        try
        {
            var comps = rootGo.GetComponentsInChildren<Component>(false);
            for (int i = 0; i < comps.Length; i++)
            {
                var c = comps[i];
                if (c == null || c.GetType().Name != "Volume") continue;
                var profileProp = c.GetType().GetProperty("profile") ?? c.GetType().GetProperty("sharedProfile");
                object profile = profileProp?.GetValue(c);
                if (profile == null) continue;
                var compsField = profile.GetType().GetField("components");
                if (compsField?.GetValue(profile) is not System.Collections.IList vComps) continue;

                foreach (object vc in vComps)
                {
                    if (vc == null || vc.GetType().Name != "HDRISky") continue;
                    var rotField = vc.GetType().GetField("rotation");
                    object rotParam = rotField?.GetValue(vc);
                    if (rotParam == null) continue;
                    var valField = rotParam.GetType().GetField("m_Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var ovField = rotParam.GetType().GetField("overrideState", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (valField == null) continue;

                    float initVal = valField.GetValue(rotParam) is float fv ? fv : 0f;
                    bool initOv = ovField != null && ovField.GetValue(rotParam) is bool bv && bv;
                    _capturedSkies.Add(new CapturedSkyRotation
                    {
                        RotationParam = rotParam,
                        ValueField = valField,
                        OverrideField = ovField,
                        InitialValue = initVal,
                        InitialOverride = initOv
                    });
                }
            }
        }
        catch
        {
            // HDRP sky volume reflection is best-effort alongside direct Light orbiting
        }
    }

    private void RotateStudioLights(float deltaYaw)
    {
        if (!_lightsCaptured) EnsureStudioLightsCaptured();
        if (Mathf.Abs(deltaYaw) < 0.0001f) return;

        _lightYaw = (_lightYaw + deltaYaw) % 360f;
        ApplyStudioLightYaw();
    }

    private void ApplyStudioLightYaw()
    {
        Quaternion q = Quaternion.AngleAxis(_lightYaw, Vector3.up);
        for (int i = 0; i < _capturedLights.Count; i++)
        {
            var cl = _capturedLights[i];
            if (cl.Light == null) continue;
            Vector3 pos = _lightPivot + q * cl.InitialOffsetFromPivot;
            Quaternion rot = q * cl.InitialWorldRot;
            cl.Light.transform.SetPositionAndRotation(pos, rot);
        }

        for (int i = 0; i < _capturedSkies.Count; i++)
        {
            var sk = _capturedSkies[i];
            if (sk.RotationParam == null || sk.ValueField == null) continue;
            try
            {
                float v = (sk.InitialValue + _lightYaw) % 360f;
                if (v < 0f) v += 360f;
                sk.ValueField.SetValue(sk.RotationParam, v);
                sk.OverrideField?.SetValue(sk.RotationParam, true);
            }
            catch { }
        }
    }

    private void ResetStudioLights()
    {
        if (!_lightsCaptured) return;
        _lightYaw = 0f;
        ApplyStudioLightYaw();
    }

    private void RestoreStudioLights()
    {
        if (_lightsCaptured)
        {
            _lightYaw = 0f;
            for (int i = 0; i < _capturedLights.Count; i++)
            {
                var cl = _capturedLights[i];
                if (cl.Light == null) continue;
                cl.Light.transform.SetPositionAndRotation(_lightPivot + cl.InitialOffsetFromPivot, cl.InitialWorldRot);
            }
            for (int i = 0; i < _capturedSkies.Count; i++)
            {
                var sk = _capturedSkies[i];
                if (sk.RotationParam == null || sk.ValueField == null) continue;
                try
                {
                    sk.ValueField.SetValue(sk.RotationParam, sk.InitialValue);
                    sk.OverrideField?.SetValue(sk.RotationParam, sk.InitialOverride);
                }
                catch { }
            }
        }
        _capturedLights.Clear();
        _capturedSkies.Clear();
        _lightsCaptured = false;
    }

    private void ApplyCameraPose()
    {
        if (_camTransform == null || _bodyTarget == null || _headTarget == null) return;

        float baseT = Mathf.Clamp01(_currentZoomT);
        Vector3 pos = Vector3.Lerp(_bodyTarget.position, _headTarget.position, baseT);
        Quaternion rot = Quaternion.Slerp(_bodyTarget.rotation, _headTarget.rotation, baseT);

        if (_currentZoomT > 1.0f)
        {
            float extra = _currentZoomT - 1.0f;
            pos += (rot * Vector3.forward) * (extra * 0.85f);
        }

        pos += (rot * Vector3.right) * _currentPan.x + Vector3.up * _currentPan.y;

        _camTransform.position = pos;
        _camTransform.rotation = rot;

        ApplyShadowDistance(baseT);
    }

    /// <summary>
    /// Vanilla tweened HDRP max shadow distance between its Body and Head presets on tab switches; since tab switches
    /// no longer move the camera, blend it by our own zoom level instead (crisp face shadows when zoomed in).
    /// </summary>
    private void ApplyShadowDistance(float zoomT)
    {
        if (_vHeroRenderer == null) return;
        try
        {
            if (_shadowDistBody < 0f)
            {
                _fShadowSettings ??= RuntimeCompat.Field(typeof(VHeroRenderer), "_shadowSettings");
                _fMaxShadowDistance ??= RuntimeCompat.Field(typeof(VHeroRenderer), "maxShadowDistance");
                object msd = _fMaxShadowDistance?.GetValue(_vHeroRenderer);
                if (msd == null) return;
                _mMaxShadowGet ??= AccessTools.Method(msd.GetType(), "Get", new[] { typeof(HeroRenderer.Target) });
                if (_mMaxShadowGet == null) return;
                _shadowDistBody = (float)_mMaxShadowGet.Invoke(msd, new object[] { HeroRenderer.Target.CCBody });
                _shadowDistHead = (float)_mMaxShadowGet.Invoke(msd, new object[] { HeroRenderer.Target.CCHead });
            }

            float dist = Mathf.Lerp(_shadowDistBody, _shadowDistHead, zoomT);
            if (Mathf.Abs(dist - _lastShadowDist) < 0.01f) return;
            if (_fShadowSettings?.GetValue(_vHeroRenderer) is UnityEngine.Rendering.HighDefinition.HDShadowSettings ss && ss != null)
            {
                ss.maxShadowDistance.value = dist;
                _lastShadowDist = dist;
            }
        }
        catch
        {
            _shadowDistBody = _shadowDistHead = 0f; // never retry a broken lookup every frame
        }
    }

    private void SyncFromCurrentCameraIfNeeded()
    {
        if (_manualActive || _camTransform == null || _bodyTarget == null || _headTarget == null) return;
        float distBody = Vector3.Distance(_camTransform.position, _bodyTarget.position);
        float distHead = Vector3.Distance(_camTransform.position, _headTarget.position);
        float total = Mathf.Max(0.01f, distBody + distHead);
        _currentZoomT = _targetZoomT = Mathf.Clamp01(distBody / total);
        _currentPan = _targetPan = Vector2.zero;
    }

    private bool EnsureBound()
    {
        if (_camTransform != null && _bodyTarget != null && _headTarget != null)
        {
            if (_rotatable == null && _vHeroRenderer != null)
                _rotatable = _fRotatable?.GetValue(_vHeroRenderer) as RotatableObject;
            return true;
        }
        return BindHeroRendererFields();
    }

    private bool BindHeroRendererFields()
    {
        var hr = _creator?.HeroRenderer;
        if (hr == null) return false;
        _vHeroRenderer = hr.View<VHeroRenderer>();
        if (_vHeroRenderer == null) return false;

        _fCameraTransform ??= RuntimeCompat.Field(typeof(VHeroRenderer), "cameraTransform");
        _fViewTargets ??= RuntimeCompat.Field(typeof(VHeroRenderer), "viewTargets");
        _fRotatable ??= RuntimeCompat.Field(typeof(VHeroRenderer), "_rotatable");
        _fCameraSequence ??= RuntimeCompat.Field(typeof(VHeroRenderer), "_cameraSequence");

        _camTransform = _fCameraTransform?.GetValue(_vHeroRenderer) as Transform;
        _rotatable = _fRotatable?.GetValue(_vHeroRenderer) as RotatableObject;

        object vt = _fViewTargets?.GetValue(_vHeroRenderer);
        if (vt != null)
        {
            _mViewTargetsGet ??= AccessTools.Method(vt.GetType(), "Get", new[] { typeof(HeroRenderer.Target) });
            if (_mViewTargetsGet != null)
            {
                _bodyTarget = _mViewTargetsGet.Invoke(vt, new object[] { HeroRenderer.Target.CCBody }) as Transform;
                _headTarget = _mViewTargetsGet.Invoke(vt, new object[] { HeroRenderer.Target.CCHead }) as Transform;
            }
        }

        return _camTransform != null && _bodyTarget != null && _headTarget != null;
    }

    private void KillVanillaTween()
    {
        if (_vHeroRenderer == null || _fCameraSequence == null) return;
        var seq = _fCameraSequence.GetValue(_vHeroRenderer) as Sequence;
        seq?.Kill();
    }

    private bool CheckPointerOverViewport(NativeRaceMenuHost host)
    {
        Vector2 mp = Input.mousePosition;
        float sf = _canvas != null && _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
        if (mp.y > Screen.height - 74f * sf || mp.y < 68f * sf) return false;
        if (host.IsPointerOverLeftColumn(mp)) return false;

        var es = EventSystem.current;
        if (es != null)
        {
            RaycastScratch.Clear();
            var ped = new PointerEventData(es) { position = mp };
            es.RaycastAll(ped, RaycastScratch);
            for (int i = 0; i < RaycastScratch.Count; i++)
            {
                var go = RaycastScratch[i].gameObject;
                if (go == null) continue;
                if (go.GetComponentInParent<Selectable>() != null ||
                    go.GetComponentInParent<ScrollRect>() != null)
                    return false;
            }
        }

        return true;
    }

    private bool IsTypingOrOnNameTab(NativeRaceMenuHost host)
    {
        if (host.ActiveCustomTab == CustomCreatorTab.None &&
            _creator != null && _creator.CurrentType == CharacterCreatorTabType.Name)
            return true;

        return IsTypingInput();
    }

    private void BuildLegendBar(Transform uiRoot)
    {
        NativeIcons.EnsureBuilt();

        // 1. Standard Camera Legend (bottom-right compact horizontal bar for non-sculpt tabs)
        var barPanel = NativeUIStyle.CreatePanel("RM_ViewportLegend", uiRoot, new Color(0.043f, 0.043f, 0.047f, 0.72f), borderColor: NativeUIStyle.BorderHairline);
        barPanel.raycastTarget = false;
        var barRt = barPanel.rectTransform;
        barRt.anchorMin = new Vector2(1f, 0f);
        barRt.anchorMax = new Vector2(1f, 0f);
        barRt.pivot = new Vector2(1f, 0f);
        barRt.anchoredPosition = new Vector2(-36f, 72f);
        barRt.sizeDelta = new Vector2(0f, 30f);

        var csf = barRt.gameObject.AddComponent<ContentSizeFitter>();
        csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        csf.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        var outerHlg = barRt.gameObject.AddComponent<HorizontalLayoutGroup>();
        outerHlg.padding = new RectOffset(12, 12, 0, 0);
        outerHlg.spacing = 0f;
        outerHlg.childAlignment = TextAnchor.MiddleRight;
        outerHlg.childControlWidth = true;
        outerHlg.childControlHeight = true;
        outerHlg.childForceExpandWidth = false;
        outerHlg.childForceExpandHeight = false;

        _legendGroup = barRt.gameObject.AddComponent<CanvasGroup>();
        _legendGroup.alpha = 0.62f;
        _legendGroup.blocksRaycasts = false;
        _legendGroup.interactable = false;
        _standardLegend = barRt.gameObject;

        var stdRow = NativeUIStyle.CreateFixedRow(barRt, 28f, 14f, forceExpandWidth: false);
        stdRow.childAlignment = TextAnchor.MiddleRight;

        AddMouseHint(stdRow.transform, NativeIcons.MouseWheel, "Zoom");
        AddMouseHint(stdRow.transform, NativeIcons.MouseLMB, "Rotate");
        AddMouseHint(stdRow.transform, NativeIcons.MouseMMB, "Pan");
        AddKeyHint(stdRow.transform, "SHIFT+RMB", "Light", out _, out _);
        AddKeyHint(stdRow.transform, "R", "Reset", out _, out _);

        // 2. Sculpt Mode Controls Column (far-left neat vertical reference card on its own isolated sub-Canvas
        // so cursor/banner updates NEVER trigger uGUI mesh rebuilds of these 23 shortcut rows!)
        var scPanel = NativeUIStyle.CreatePanel("RM_SculptControlsHelp", uiRoot, new Color(0.043f, 0.043f, 0.047f, 0.76f), borderColor: NativeUIStyle.BorderHairline);
        scPanel.raycastTarget = false;
        var scRt = scPanel.rectTransform;
        var scCanvas = scRt.gameObject.AddComponent<Canvas>();
        scCanvas.overrideSorting = false;
        scRt.anchorMin = new Vector2(0f, 0.5f);
        scRt.anchorMax = new Vector2(0f, 0.5f);
        scRt.pivot = new Vector2(0f, 0.5f);
        scRt.anchoredPosition = new Vector2(18f, 0f);
        scRt.sizeDelta = new Vector2(226f, 0f);

        var scCsf = scRt.gameObject.AddComponent<ContentSizeFitter>();
        scCsf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        scCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var scVlg = scRt.gameObject.AddComponent<VerticalLayoutGroup>();
        scVlg.padding = new RectOffset(10, 10, 9, 9);
        scVlg.spacing = 3f;
        scVlg.childAlignment = TextAnchor.UpperLeft;
        scVlg.childControlWidth = true;
        scVlg.childControlHeight = true;
        scVlg.childForceExpandWidth = true;
        scVlg.childForceExpandHeight = false;

        _sculptLegendGroup = scRt.gameObject.AddComponent<CanvasGroup>();
        _sculptLegendGroup.alpha = 0.94f;
        _sculptLegendGroup.blocksRaycasts = false;
        _sculptLegendGroup.interactable = false;
        _sculptLegend = scRt.gameObject;

        string hk = Plugin.SculptModeHotkey?.Value.ToString().ToUpperInvariant() ?? "TAB";

        AddVerticalSectionHeader(scRt, "SCULPT", first: true);
        AddVerticalKeyRow(scRt, "LMB", "Sculpt");
        AddVerticalKeyRow(scRt, "ALT + LMB", "Invert Brush");
        AddVerticalKeyRow(scRt, "SHIFT + LMB", "Smooth");
        AddVerticalKeyRow(scRt, "HOLD B", "Brush Picker");
        AddVerticalKeyRow(scRt, "1 - 8", "Quick Brush");
        AddVerticalKeyRow(scRt, "S + RMB", "Brush Size");
        AddVerticalKeyRow(scRt, "[  /  ]", "Step Size");
        AddVerticalKeyRow(scRt, "X", "Symmetry");
        AddVerticalKeyRow(scRt, "CTRL + Z", "Undo");
        AddVerticalKeyRow(scRt, "CTRL+SHFT+Z", "Redo");

        AddVerticalSectionHeader(scRt, "MASK");
        AddVerticalKeyRow(scRt, "CTRL + LMB", "Paint Mask");
        AddVerticalKeyRow(scRt, "CTRL+ALT+LMB", "Erase Mask");
        AddVerticalKeyRow(scRt, "CTRL + BG", "Invert Mask");
        AddVerticalKeyRow(scRt, "CTRL+ALT+BG", "Clear Mask");

        AddVerticalSectionHeader(scRt, "VIEW & LIGHT");
        AddVerticalKeyRow(scRt, "RMB", "Orbit");
        AddVerticalKeyRow(scRt, "RMB + SHIFT", "Snap View");
        AddVerticalKeyRow(scRt, "SHIFT + RMB", "Rotate Light");
        AddVerticalKeyRow(scRt, "ALT + RMB", "Pan");
        AddVerticalKeyRow(scRt, "RMB (rel Alt)", "Zoom");
        AddVerticalKeyRow(scRt, "SCROLL", "Zoom");
        AddVerticalKeyRow(scRt, "MMB", "Pan");
        AddVerticalKeyRow(scRt, "R", "Reset View");

        AddVerticalSectionHeader(scRt, "MODE");
        AddVerticalKeyRow(scRt, hk + " / ESC", "Exit Sculpt");

        _sculptLegend.SetActive(false);
    }

    private static void AddVerticalSectionHeader(Transform parent, string title, bool first = false)
    {
        if (!first)
        {
            var rule = NativeUIStyle.CreateRect("Div_" + title, parent).gameObject.AddComponent<Image>();
            rule.color = NativeUIStyle.BorderHairline;
            rule.raycastTarget = false;
            var rLe = rule.gameObject.AddComponent<LayoutElement>();
            rLe.minHeight = 1f;
            rLe.preferredHeight = 1f;
        }

        var row = NativeUIStyle.CreateFixedRow(parent, first ? 16f : 18f, 0f, forceExpandWidth: true);
        row.padding = new RectOffset(0, 0, first ? 0 : 3, 1);
        var txt = NativeUIStyle.CreateText("Hdr_" + title, row.transform, title, 10f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft, uppercaseTracked: true);
        txt.overflowMode = TextOverflowModes.Overflow;
        txt.raycastTarget = false;
    }

    private static void AddVerticalKeyRow(Transform parent, string key, string label)
    {
        var row = NativeUIStyle.CreateFixedRow(parent, 19f, 8f, forceExpandWidth: false);
        row.childAlignment = TextAnchor.MiddleLeft;

        var capBg = NativeUIStyle.CreatePanel("Key_" + key, row.transform, new Color(0.08f, 0.08f, 0.09f, 0.92f), borderColor: NativeUIStyle.BorderHairline);
        capBg.raycastTarget = false;
        var capLe = capBg.gameObject.AddComponent<LayoutElement>();
        capLe.minWidth = 104f;
        capLe.preferredWidth = 104f;
        capLe.flexibleWidth = 0f;
        capLe.minHeight = 17f;
        capLe.preferredHeight = 17f;
        capLe.flexibleHeight = 0f;

        var keyTxt = NativeUIStyle.CreateText("K", capBg.transform, key, 10f, NativeUIStyle.TextSelected, TextAlignmentOptions.Center);
        keyTxt.textWrappingMode = TextWrappingModes.NoWrap;
        keyTxt.overflowMode = TextOverflowModes.Overflow;
        keyTxt.raycastTarget = false;
        NativeUIStyle.StretchFill(keyTxt.rectTransform, 3f, 3f, 0f, 0f);

        var lbl = NativeUIStyle.CreateText("L", row.transform, label, 11.5f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft);
        lbl.textWrappingMode = TextWrappingModes.NoWrap;
        lbl.overflowMode = TextOverflowModes.Ellipsis;
        lbl.raycastTarget = false;
        lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
    }

    private static void AddMouseHint(Transform parent, Sprite icon, string label)
    {
        var grp = NativeUIStyle.CreateFixedRow(parent, 24f, 5f, forceExpandWidth: false);
        grp.gameObject.GetComponent<LayoutElement>().flexibleWidth = 0f;

        var ic = NativeUIStyle.CreateRect("Icon", grp.transform).gameObject.AddComponent<Image>();
        ic.sprite = icon;
        ic.color = NativeUIStyle.TextPrimary;
        ic.preserveAspect = true;
        ic.raycastTarget = false;
        var icLe = ic.gameObject.AddComponent<LayoutElement>();
        icLe.minWidth = 18f; icLe.preferredWidth = 18f; icLe.flexibleWidth = 0f;
        icLe.minHeight = 18f; icLe.preferredHeight = 18f; icLe.flexibleHeight = 0f;

        var txt = NativeUIStyle.CreateText("Txt", grp.transform, label, 13f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft);
        txt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;
    }

    private static void AddKeyHint(Transform parent, string key, string label, out Image capBg, out TextMeshProUGUI keyTxt)
    {
        var grp = NativeUIStyle.CreateFixedRow(parent, 24f, 5f, forceExpandWidth: false);
        grp.gameObject.GetComponent<LayoutElement>().flexibleWidth = 0f;

        capBg = NativeUIStyle.CreatePanel("Key_" + key, grp.transform, new Color(0.08f, 0.08f, 0.09f, 0.92f), borderColor: NativeUIStyle.TextMuted);
        capBg.raycastTarget = false;
        var capLe = capBg.gameObject.AddComponent<LayoutElement>();
        float w = Mathf.Max(22f, key.Length * 7.8f + 10f);
        capLe.minWidth = w; capLe.preferredWidth = w; capLe.flexibleWidth = 0f;
        capLe.minHeight = 20f; capLe.preferredHeight = 20f; capLe.flexibleHeight = 0f;

        keyTxt = NativeUIStyle.CreateText("K", capBg.transform, key, 11f, NativeUIStyle.TextPrimary, TextAlignmentOptions.Center);
        NativeUIStyle.StretchFill(keyTxt.rectTransform, 3f, 3f, 1f, 1f);

        var lbl = NativeUIStyle.CreateText("L", grp.transform, label, 13f, NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft);
        lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;
    }
}
