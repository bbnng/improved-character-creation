using System;
using UnityEngine;
using UnityEngine.UI;

using RacemenuAvalon.Core;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Smooth open / close for a collapsible body inside a layout (category dropdowns, bone rows, option groups).
/// The body's height is driven through a LayoutElement override from 0 to its natural height (ease-in-out), its children keep
/// their full size and are clipped by a RectMask2D (a clean reveal, no squashed rows), the content fades in, and the
/// header chevron rotates. Children heights are frozen for the ~0.2s of the tween, so per frame only the parent chain is
/// re-laid out; when idle the component disables itself and leaves no override, mask or extra cost behind.
/// </summary>
public sealed class CollapseAnimator : MonoBehaviour
{
#if IL2CPP
    public CollapseAnimator(System.IntPtr ptr) : base(ptr) { }
#endif
    private const float ExpandTime = 0.24f;
    private const float CollapseTime = 0.18f;
    private const float MaxStep = 1f / 30f; // a hitch never makes the tween skip ahead

    private RectTransform _rt;
    private LayoutElement _le;
    private bool _leAdded;
    private bool _leEnabled0;
    private float _leMin0, _lePref0, _leFlex0;
    private HorizontalOrVerticalLayoutGroup _group;
    private bool _groupCtrlH0;
    private RectMask2D _mask;
    private CanvasGroup _cg;
    private RectTransform _chevron;

    private bool _inited;
    private bool _animating;
    private bool _overriding;
    private bool _needsHide;
    private bool _skipFrame;
    private float _from, _to, _t, _dur, _natural, _h;
    private Action _onCollapsed;

    public bool Expanded { get; private set; }

    /// <summary>Attaches (or reuses) the animator on a collapsible body and sets its initial state instantly.</summary>
    public static CollapseAnimator Attach(GameObject body, RectTransform chevron, bool expanded)
    {
        var a = body.GetComponent<CollapseAnimator>();
        if (a == null) a = body.AddComponent<CollapseAnimator>();
        a.Init();
        a._chevron = chevron;
        a.Expanded = expanded;
        body.SetActive(expanded);
        a.SetChevron(expanded ? 1f : 0f);
        a.enabled = false;
        return a;
    }

    private void Init()
    {
        if (_inited) return;
        _inited = true;
        _rt = RuntimeCompat.As<RectTransform>(transform);
        _group = GetComponent<HorizontalOrVerticalLayoutGroup>();
        if (_group != null) _groupCtrlH0 = _group.childControlHeight;
        _le = GetComponent<LayoutElement>();
        if (_le == null)
        {
            _le = gameObject.AddComponent<LayoutElement>();
            _le.enabled = false;
            _leAdded = true;
        }
        _leEnabled0 = _le.enabled;
        _leMin0 = _le.minHeight;
        _lePref0 = _le.preferredHeight;
        _leFlex0 = _le.flexibleHeight;
    }

    /// <summary>
    /// Opens / closes the body. <paramref name="onCollapsed"/> runs once the close finishes (not if it is reversed first).
    /// Falls back to an instant switch when the body's parent is hidden (nothing to animate).
    /// </summary>
    public void SetExpanded(bool expand, bool animate = true, Action onCollapsed = null)
    {
        Init();
        _onCollapsed = expand ? null : onCollapsed;
        if (expand == Expanded && !_animating)
        {
            if (!expand && !gameObject.activeSelf) InvokeCollapsed();
            return;
        }
        Expanded = expand;

        var parent = RuntimeCompat.As<RectTransform>(_rt.parent);
        if (!animate || parent == null || !parent.gameObject.activeInHierarchy)
        {
            Snap();
            return;
        }

        if (expand)
        {
            float start = _animating ? _h : 0f;
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            if (!_overriding)
            {
                MatchParentWidth(parent);
                // Natural height at the real width (children laid out once, then frozen for the tween)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_rt);
                _natural = Mathf.Max(0f, LayoutUtility.GetPreferredHeight(_rt));
                BeginOverride();
            }
            _from = start;
            _to = _natural;
        }
        else
        {
            if (!_overriding)
            {
                _natural = _rt.rect.height;
                BeginOverride();
            }
            _from = _animating ? _h : _natural;
            _to = 0f;
        }

        float frac = _natural > 1f ? Mathf.Abs(_to - _from) / _natural : 1f;
        _dur = (expand ? ExpandTime : CollapseTime) * Mathf.Clamp(frac, 0.35f, 1f);
        _t = 0f;
        _animating = true;
        // The click frame is usually long (rows activated + laid out): don't let its delta time advance the tween
        _skipFrame = true;
        enabled = true;
        Apply(_from);
    }

    private void Update()
    {
        if (_needsHide)
        {
            _needsHide = false;
            if (!Expanded)
            {
                gameObject.SetActive(false);
                InvokeCollapsed();
                return;
            }
        }
        if (!_animating)
        {
            enabled = false;
            return;
        }

        if (_skipFrame)
        {
            _skipFrame = false;
            return;
        }
        _t += Mathf.Min(Time.unscaledDeltaTime, MaxStep) / Mathf.Max(0.01f, _dur);
        float k = Mathf.Clamp01(_t);
        float e = 0.5f - 0.5f * Mathf.Cos(Mathf.PI * k); // ease-in-out: no jolt on the first frame, soft landing
        Apply(Mathf.Lerp(_from, _to, e));
        if (k >= 1f) Snap();
    }

    private void OnDisable()
    {
        // Hidden mid-tween (tab switch, panel closed): settle instantly; a pending close is finished on the next show
        if (!_animating) return;
        _animating = false;
        EndOverride();
        SetChevron(Expanded ? 1f : 0f);
        if (!Expanded) _needsHide = true;
    }

    private void Snap()
    {
        _animating = false;
        EndOverride();
        SetChevron(Expanded ? 1f : 0f);
        if (Expanded)
        {
            if (!gameObject.activeSelf) gameObject.SetActive(true);
        }
        else if (gameObject.activeSelf)
        {
            gameObject.SetActive(false);
            InvokeCollapsed();
        }
        else InvokeCollapsed();
        enabled = false;
    }

    private void InvokeCollapsed()
    {
        var cb = _onCollapsed;
        _onCollapsed = null;
        cb?.Invoke();
    }

    private void MatchParentWidth(RectTransform parent)
    {
        // A body that was never shown still has its creation width; size it like the layout will before measuring
        var pg = parent.GetComponent<HorizontalOrVerticalLayoutGroup>();
        if (RuntimeCompat.Is<VerticalLayoutGroup>(pg) && pg.childControlWidth && pg.childForceExpandWidth)
        {
            float w = parent.rect.width - pg.padding.horizontal;
            if (w > 1f && Mathf.Abs(_rt.rect.width - w) > 0.5f)
                _rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
        }
    }

    private void BeginOverride()
    {
        _overriding = true;
        if (_group != null) _group.childControlHeight = false; // children keep their full height: reveal, not squash
        if (_mask == null) _mask = gameObject.AddComponent<RectMask2D>();
        _mask.enabled = true;
        if (_cg == null) _cg = gameObject.AddComponent<CanvasGroup>();
        _le.enabled = true;
        _le.flexibleHeight = 0f;
    }

    private void EndOverride()
    {
        if (!_overriding) return;
        _overriding = false;
        if (_group != null) _group.childControlHeight = _groupCtrlH0;
        if (_mask != null) _mask.enabled = false;
        if (_cg != null) _cg.alpha = 1f;
        _le.minHeight = _leMin0;
        _le.preferredHeight = _lePref0;
        _le.flexibleHeight = _leFlex0;
        _le.enabled = _leEnabled0 && !_leAdded;
        if (RuntimeCompat.As<RectTransform>(_rt.parent) is { } p) LayoutRebuilder.MarkLayoutForRebuild(p);
    }

    private void Apply(float h)
    {
        _h = h;
        _le.minHeight = h;
        _le.preferredHeight = h;
        float p = _natural > 1f ? Mathf.Clamp01(h / _natural) : 1f;
        if (_cg != null) _cg.alpha = p * p;
        SetChevron(p);
    }

    private void SetChevron(float openness)
    {
        if (_chevron != null) _chevron.localRotation = Quaternion.Euler(0f, 0f, -90f * openness);
    }
}
