using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Cysharp.Threading.Tasks;
using RacemenuAvalon.Core;
using RacemenuAvalon.Engines;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RacemenuAvalon.UI.Native;

/// <summary>
/// Builds the unified, zero-duplication native uGUI extensions for all 6 editable tabs:
/// - Persists collapsible section open/closed state in _expanded across rebuilds.
/// - Always reads Plugin.ActiveState live inside closures (never captures a stale state object).
/// - Face/Body morph sliders use MorphEngine.GetDefaultWeight() as default tick & Reset target.
/// - Popover Revert restores vanilla cleanly when override started disabled.
/// - Q6/Q8: Two-click Delete confirmation for presets, hides Beard options on female heroes unless Cross-Gender is enabled.
/// - Tattoos tab: Face / Body Tattoo Layers (10 slots per zone, see TattooSlots) replace the vanilla tattoo colour grids.
/// </summary>
public sealed class NativePanels
{
    private int _faceTabIndex; // 0..6 = FaceSliderCategory, 7 = Vanilla Blends
    private bool _extendedRange;
    private string _boneSearch = "";
    private string _expandedBoneKey = "";
    private bool _mirrorIndividualBones = true;
    private string _presetNameInput = "MyHero";
    private string _sculptExportName = "MySculptedHead";

    // Persistent collapsible states across rebuilds
    private readonly Dictionary<string, bool> _expanded = new Dictionary<string, bool>();

    // Q6: Two-click delete confirmation for presets
    private string _armedDeletePresetPath;
    private float _armedDeleteExpiresAt;

    // Scoped presets: new presets are strictly Face or Body (legacy Full presets remain loadable as Full / Face / Body).
    private PresetScope _presetSaveScope = PresetScope.Face;
    private PresetScope? _presetListFilter;

    private bool IsExpanded(string key) => _expanded.TryGetValue(key, out bool v) && v;
    private void SetExpanded(string key, bool v) => _expanded[key] = v;

    // =========================================================================
    // TAB 1: BODY EXTENSION (replaces vanilla Skin Color in-place + Proportions & Bones)
    // =========================================================================
    public void BuildInlineSkinColorControl(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        SerializableColor displayCol = Plugin.Colors.GetDisplaySkinColor(ctx, state.Colors);
        NativeUIStyle.CreateSectionHeader(host, "Skin Color");
        var colorRow = NativeUIStyle.CreateFixedRow(host, 30f, 8f);
        string hex = displayCol.ToHex();
        var chipBtn = NativeUIStyle.CreateColorChip(colorRow.transform, hex, displayCol, state.Colors.SkinColorEnabled, (anchor, swatch) =>
        {
            var cur = Plugin.ActiveState;
            SerializableColor liveCol = Plugin.Colors.GetDisplaySkinColor(ctx, cur.Colors);
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            owner.ColorPopover.Open("Skin Tone", anchor, owner.LeftColumnAnchor, liveCol, cur.Colors.SkinColorEnabled,
                (col, _) =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.SkinColorEnabled = true;
                    s.Colors.SkinColor = col;
                    swatch.color = new Color(col.r, col.g, col.b, 1f);
                    if (lblTxt != null) lblTxt.text = col.ToHex();
                    Plugin.Colors.ApplySkinColor(ctx, col);
                },
                onRevert: () =>
                {
                    Plugin.ActiveState.Colors.SkinColorEnabled = false;
                    ctx.Features?.SkinColor?.Spawn();
                    owner.RefreshVanillaExtension(tabView);
                },
                presetSwatches: Plugin.Colors.GetVanillaSkinPresets());
        }, height: 30f);
        if (chipBtn != null)
        {
            var lbl = chipBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (lbl != null) lbl.color = NativeUIStyle.TextMuted;
        }
    }

    public void BuildBodyExtension(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;

        AppendCustomAssetSection(host, "Custom Body Skins", CustomAssetCategory.BodySkin, state.Assets.BodySkinAssetId, ctx, owner, tabView);

        // Proportions — cleanly organized into 5 anatomical sub-groups
        NativeUIStyle.CreateSectionHeader(host, "Proportions", "Reset", () =>
        {
            Plugin.Bones.ResetAll(Plugin.ActiveState);
            owner.RefreshVanillaExtension(tabView);
            owner.ShowToast("Reset body proportions");
        });

        void AddPropSubHeader(RectTransform targetParent, string label, bool first = false)
        {
            var wrap = NativeUIStyle.CreateRect("PropGrp_" + label, targetParent);
            var wrapLe = wrap.gameObject.AddComponent<LayoutElement>();
            float h = first ? 22f : 28f;
            wrapLe.minHeight = h;
            wrapLe.preferredHeight = h;
            wrapLe.flexibleHeight = 0f;

            var row = NativeUIStyle.CreateFixedRow(wrap, 20f, 8f, forceExpandWidth: false);
            var rowRt = row.GetComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0f, 0f);
            rowRt.anchorMax = new Vector2(1f, 0f);
            rowRt.pivot = new Vector2(0.5f, 0f);
            rowRt.anchoredPosition = new Vector2(0f, 1f);
            rowRt.sizeDelta = new Vector2(0f, 20f);

            var lbl = NativeUIStyle.CreateText("Lbl", row.transform, label, 11.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft, uppercaseTracked: true);
            // The tracked caps line is taller than the old 16 px row, and TMP's Ellipsis mode then hid the WHOLE label
            // (only the rule showed). Let the label overflow vertically instead of truncating.
            lbl.overflowMode = TextOverflowModes.Overflow;
            var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
            lblLe.flexibleWidth = 0f;
            lblLe.preferredHeight = 20f;
            lblLe.flexibleHeight = 0f;

            var ruleWrap = NativeUIStyle.CreateRect("RuleWrap", row.transform);
            var rwLe = ruleWrap.gameObject.AddComponent<LayoutElement>();
            rwLe.flexibleWidth = 1f;
            rwLe.preferredHeight = 20f;
            rwLe.flexibleHeight = 0f;

            var rule = NativeUIStyle.CreatePanel("Rule", ruleWrap, new Color(0.55f, 0.52f, 0.46f, 0.16f));
            rule.raycastTarget = false;
            rule.rectTransform.anchorMin = new Vector2(0f, 0.5f);
            rule.rectTransform.anchorMax = new Vector2(1f, 0.5f);
            rule.rectTransform.sizeDelta = new Vector2(0f, 1f);
            rule.rectTransform.anchoredPosition = Vector2.zero;
        }

        void AddBoneProportion(string groupId)
        {
            ProportionGroup found = null;
            foreach (var candidate in BoneTransformEngine.StandardProportions)
            {
                if (string.Equals(candidate.Id, groupId, StringComparison.Ordinal))
                {
                    found = candidate;
                    break;
                }
            }
            if (found == null || Plugin.Bones.FindMatchingBones(found).Count == 0) return;
            var g = found;
            float cur = Plugin.Bones.GetGroupUniformScale(state, g);
            bool reMorph = g.Id == "Waist" || g.Id == "UpperArms" || g.Id == "Forearms" || g.Id == "Thighs" || g.Id == "Calves";   // these sliders have a body-morph taper that follows them
            NativeUIStyle.CreateSliderRow(host, g.Label, 0.50f, 1.75f, cur, 1.0f,
                v =>
                {
                    Plugin.Bones.SetGroupScale(Plugin.ActiveState, g, v);
                    if (reMorph) Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState);
                }, displayAsPercentInt: true);
        }

        // 1. General
        AddPropSubHeader(host, "General", first: true);
        NativeUIStyle.CreateSliderRow(host, "Overall Height", 0.70f, 1.35f, state.OverallHeight, 1.0f,
            v => Plugin.ActiveState.OverallHeight = v, displayAsPercentInt: true);
        NativeUIStyle.CreateSliderRow(host, "Body Weight / Fat", -0.50f, 1.00f, state.BodyFat, 0.0f,
            v =>
            {
                Plugin.ActiveState.BodyFat = v;
                Plugin.Bones.ApplyBodyFatBlendshape(ctx, v);
                Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState);   // fat also thickens the upper arms (taper)
            }, displayAsPercentInt: true);

        // 2. Head & Neck
        AddPropSubHeader(host, "Head & Neck");
        AddBoneProportion("Head");
        AddBoneProportion("Neck");

        // 3. Torso
        AddPropSubHeader(host, "Torso");
        NativeUIStyle.CreateSliderRow(host, "Chest / Upper Torso", 0.50f, 1.75f, state.UpperTorsoSize, 1.0f,
            v => { Plugin.ActiveState.UpperTorsoSize = v; Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState); }, displayAsPercentInt: true);
        NativeUIStyle.CreateSliderRow(host, "Chest / Bust Size", 0.50f, 1.75f, state.ChestBustSize, 1.0f,
            v => { Plugin.ActiveState.ChestBustSize = v; Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState); }, displayAsPercentInt: true);
        AddBoneProportion("Waist");

        // 4. Shoulders & Arms
        AddPropSubHeader(host, "Shoulders & Arms");
        AddBoneProportion("Shoulders");
        NativeUIStyle.CreateSliderRow(host, "Deltoids / Shoulders", 0.50f, 1.75f, state.DeltoidSize, 1.0f,
            v => { Plugin.ActiveState.DeltoidSize = v; Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState); }, displayAsPercentInt: true);
        AddBoneProportion("UpperArms");
        AddBoneProportion("Forearms");
        AddBoneProportion("Hands");

        // 5. Hips & Legs
        AddPropSubHeader(host, "Hips & Legs");
        AddBoneProportion("Pelvis");
        NativeUIStyle.CreateSliderRow(host, "Glutes", 0.50f, 1.75f, state.GlutesSize, 1.0f,
            v => { Plugin.ActiveState.GlutesSize = v; Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState); }, displayAsPercentInt: true);
        AddBoneProportion("Thighs");
        AddBoneProportion("Calves");
        AddBoneProportion("Feet");

        // Collapsible Individual Bones & Granular Muscles (inline click-to-expand dropdowns — zero scroll jump!)
        var advBody = CreateSubContainer(host, "AdvBonesBody");
        NativeUIStyle.CreateCollapsibleHeader(host, "Individual Bones", advBody.gameObject, IsExpanded("adv_bones"), v => SetExpanded("adv_bones", v));
        advBody.SetAsLastSibling();

        var search = NativeUIStyle.CreateInputField(advBody, "Filter muscle or bone name...", _boneSearch, null, 26f);

        var toolsRow = NativeUIStyle.CreateFixedRow(advBody, 26f, 8f, forceExpandWidth: false);
        TextMeshProUGUI mirrorBtnLbl = null;
        var mirrorBtn = NativeUIStyle.CreateButton("MirrorBonesBtn", toolsRow.transform,
            _mirrorIndividualBones ? "Mirror L/R: On" : "Mirror L/R: Off", null, 24f, 12.5f, selected: _mirrorIndividualBones);
        mirrorBtn.gameObject.GetComponent<LayoutElement>().minWidth = 128f;
        mirrorBtn.gameObject.GetComponent<LayoutElement>().preferredWidth = 128f;
        mirrorBtnLbl = mirrorBtn.transform.Find("Label")?.GetComponent<TextMeshProUGUI>();
        mirrorBtn.onClick.AddListener(() =>
        {
            _mirrorIndividualBones = !_mirrorIndividualBones;
            if (mirrorBtnLbl != null)
                mirrorBtnLbl.text = _mirrorIndividualBones ? "Mirror L/R: On" : "Mirror L/R: Off";
            // Swap the WHOLE selected look (fill, bone-white frame, corner tick, label) - previously the white frame
            // and corner stayed on after switching Mirror off.
            NativeUIStyle.SetButtonSelected(mirrorBtn, _mirrorIndividualBones);
        });

        var spacer = NativeUIStyle.CreateRect("Spacer", toolsRow.transform);
        spacer.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        var boneListBox = CreateSubContainer(advBody, "BoneListBox");
        var rows = new Dictionary<string, BoneRowRefs>(StringComparer.Ordinal);

        void ApplyRowVisual(BoneRowRefs r, bool open)
        {
            bool mod = r.IsModified != null && r.IsModified();
            if (r.Bg != null) r.Bg.color = open ? NativeUIStyle.RowHover : NativeUIStyle.BandBg;
            if (r.Lbl != null)
            {
                r.Lbl.text = mod ? (r.Name + " *") : r.Name;
                r.Lbl.color = (open || mod) ? NativeUIStyle.TextSelected : NativeUIStyle.TextPrimary;
            }
        }

        // Live "*" modified marker for a row (and its mirror) - no list rebuild, no scroll jump
        void RefreshRowLabel(string key)
        {
            if (string.IsNullOrEmpty(key) || !rows.TryGetValue(key, out var r)) return;
            ApplyRowVisual(r, string.Equals(_expandedBoneKey, key, StringComparison.Ordinal));
        }

        void RebuildLayouts(RectTransform parent)
        {
            if (parent != null) LayoutRebuilder.ForceRebuildLayoutImmediate(parent);
            LayoutRebuilder.ForceRebuildLayoutImmediate(boneListBox);
            LayoutRebuilder.ForceRebuildLayoutImmediate(advBody);
            LayoutRebuilder.ForceRebuildLayoutImmediate(host);
        }

        // In-place refresh of an OPEN dropdown (used by per-row Reset): keeps the scroll position exactly where it was
        void RepopulateRow(string key)
        {
            if (string.IsNullOrEmpty(key) || !rows.TryGetValue(key, out var r)) return;
            if (r.Drop != null && r.Drop.gameObject.activeSelf && r.Populate != null)
            {
                for (int c = r.Drop.childCount - 1; c >= 0; c--)
                    UnityEngine.Object.DestroyImmediate(r.Drop.GetChild(c).gameObject);
                r.Populate(r.Drop);
                RebuildLayouts(r.Parent);
            }
            RefreshRowLabel(key);
        }

        void RebuildBoneList()
        {
            // Preserve the outer scroll position across full rebuilds (search / Reset All)
            var scroll = boneListBox.GetComponentInParent<ScrollRect>();
            Vector2 savedScroll = (scroll != null && scroll.content != null) ? scroll.content.anchoredPosition : Vector2.zero;

            rows.Clear();
            for (int i = boneListBox.childCount - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(boneListBox.GetChild(i).gameObject);

            string q = (_boneSearch ?? "").Trim();
            bool searching = !string.IsNullOrEmpty(q);

            void CloseAllDropdownsExcept(string keepKey)
            {
                foreach (var kvp in rows)
                {
                    if (kvp.Key == keepKey) continue;
                    var r = kvp.Value;
                    if (r.Drop != null && r.Anim != null && r.Anim.Expanded)
                    {
                        var drop = r.Drop;
                        r.Anim.SetExpanded(false, true, () => ClearChildren(drop));
                    }
                    ApplyRowVisual(r, false);
                }
            }

            void AddExpandableRow(RectTransform parent, string key, string displayName, Func<bool> isModified, Action<RectTransform> populateDrop)
            {
                bool isOpen = string.Equals(_expandedBoneKey, key, StringComparison.Ordinal);
                bool isModifiedNow = isModified();

                var rowImg = NativeUIStyle.CreatePanel("IB_" + key, parent, isOpen ? NativeUIStyle.RowHover : NativeUIStyle.BandBg,
                    borderColor: NativeUIStyle.BorderHairline);
                var rowLe = rowImg.gameObject.AddComponent<LayoutElement>();
                rowLe.minHeight = 25f; rowLe.preferredHeight = 25f; rowLe.flexibleHeight = 0f;

                var hlg = rowImg.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.padding = new RectOffset(8, 8, 0, 0);
                hlg.spacing = 6f;
                hlg.childAlignment = TextAnchor.MiddleLeft;
                hlg.childControlWidth = true;
                hlg.childControlHeight = true;
                hlg.childForceExpandWidth = false;
                hlg.childForceExpandHeight = false;

                var chev = NativeUIStyle.CreateRect("Chev", rowImg.transform).gameObject.AddComponent<Image>();
                chev.sprite = NativeIcons.ChevronRight; // rotated to "down" by the CollapseAnimator
                chev.color = NativeUIStyle.TextMuted;
                chev.raycastTarget = false;
                var chevLe = chev.gameObject.AddComponent<LayoutElement>();
                chevLe.minWidth = 12f; chevLe.preferredWidth = 12f;
                chevLe.minHeight = 12f; chevLe.preferredHeight = 12f;

                string labelText = isModifiedNow ? (displayName + " *") : displayName;
                var lbl = NativeUIStyle.CreateText("Lbl", rowImg.transform, labelText, 12.5f,
                    (isOpen || isModifiedNow) ? NativeUIStyle.TextSelected : NativeUIStyle.TextPrimary, TextAlignmentOptions.MidlineLeft);
                var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
                lblLe.flexibleWidth = 1f; lblLe.preferredHeight = 22f;

                // Inline dropdown container directly beneath this button!
                var dropCard = NativeUIStyle.CreatePanel("Drop_" + key, parent, new Color(0.055f, 0.055f, 0.060f, 0.96f), borderColor: NativeUIStyle.BorderHairline);
                dropCard.raycastTarget = false;
                var dropRt = dropCard.rectTransform;
                var dvlg = dropCard.gameObject.AddComponent<VerticalLayoutGroup>();
                dvlg.padding = new RectOffset(10, 8, 6, 8);
                dvlg.spacing = 3f;
                dvlg.childControlWidth = true;
                dvlg.childControlHeight = true;
                dvlg.childForceExpandWidth = true;
                dvlg.childForceExpandHeight = false;
                var dropAnim = CollapseAnimator.Attach(dropRt.gameObject, chev.rectTransform, isOpen);

                var refs = new BoneRowRefs
                {
                    Parent = parent,
                    Bg = rowImg,
                    Chev = chev,
                    Lbl = lbl,
                    Drop = dropRt,
                    Anim = dropAnim,
                    Populate = populateDrop,
                    Name = displayName,
                    IsModified = isModified
                };
                rows[key] = refs;

                if (isOpen)
                    populateDrop(dropRt);

                var btn = rowImg.gameObject.AddComponent<Button>();
                NativeUIStyle.ConfigureHoverColors(btn);
                btn.onClick.AddListener(() =>
                {
                    bool currentlyOpen = string.Equals(_expandedBoneKey, key, StringComparison.Ordinal);
                    if (currentlyOpen)
                    {
                        _expandedBoneKey = "";
                        dropAnim.SetExpanded(false, true, () => ClearChildren(dropRt)); // controls destroyed once hidden
                        ApplyRowVisual(refs, false);
                    }
                    else
                    {
                        CloseAllDropdownsExcept(key);
                        _expandedBoneKey = key;
                        ClearChildren(dropRt);
                        populateDrop(dropRt);
                        dropAnim.SetExpanded(true);
                        ApplyRowVisual(refs, true);
                    }
                });
            }

            MuscleMorphEntry GetOrCreateMuscle(RaceMenuState st, string mId)
            {
                if (!st.MuscleMorphs.TryGetValue(mId, out var me) || me == null)
                {
                    me = new MuscleMorphEntry();
                    st.MuscleMorphs[mId] = me;
                }
                return me;
            }

            void ApplyMuscleEdit(MuscleRegionDef def, Action<MuscleMorphEntry> mutate)
            {
                var st = Plugin.ActiveState;
                var me = GetOrCreateMuscle(st, def.Id);
                mutate(me);
                if (me.IsIdentity) st.MuscleMorphs.Remove(def.Id);

                bool mirrored = _mirrorIndividualBones && !string.IsNullOrEmpty(def.MirrorId);
                if (mirrored)
                {
                    var mir = GetOrCreateMuscle(st, def.MirrorId);
                    mutate(mir);
                    if (mir.IsIdentity) st.MuscleMorphs.Remove(def.MirrorId);
                }
                Plugin.BodyMorphs.ApplyAll(ctx, st);
                RefreshRowLabel("m:" + def.Id);
                if (mirrored) RefreshRowLabel("m:" + def.MirrorId);
            }

            void ApplyBoneEdit(string rawBone, Action<BoneTransformEntry, bool> mutate)
            {
                var st = Plugin.ActiveState;
                var be = Plugin.Bones.GetOrCreateBoneEntry(st, rawBone);
                mutate(be, false);
                if (be.IsIdentity) st.BoneTransforms.Remove(rawBone);

                string mirName = _mirrorIndividualBones ? Plugin.Bones.FindMirrorBone(rawBone) : null;
                if (!string.IsNullOrEmpty(mirName))
                {
                    var mb = Plugin.Bones.GetOrCreateBoneEntry(st, mirName);
                    mutate(mb, true);
                    if (mb.IsIdentity) st.BoneTransforms.Remove(mirName);
                }
                RefreshRowLabel("b:" + rawBone);
                if (!string.IsNullOrEmpty(mirName)) RefreshRowLabel("b:" + mirName);
                if (BoneTransformEngine.HasGirthTaper(rawBone))
                    Plugin.BodyMorphs.ApplyAll(ctx, st);
            }

            // -----------------------------------------------------------------
            // PART A: GRANULAR ANATOMICAL MUSCLE GROUPS (47 realistic muscles!)
            // -----------------------------------------------------------------
            var muscleCatOrder = new[]
            {
                "Neck & Traps",
                "Shoulders",
                "Chest & Back",
                "Core & Waist",
                "Arms",
                "Hips & Glutes",
                "Legs"
            };

            bool anyMuscleMatch = false;
            foreach (string cat in muscleCatOrder)
            {
                var matching = new List<MuscleRegionDef>();
                foreach (var def in BodyMorphEngine.MuscleCatalog)
                {
                    if (!string.Equals(def.Category, cat, StringComparison.Ordinal)) continue;
                    if (searching &&
                        def.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        def.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        def.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    matching.Add(def);
                }
                if (matching.Count == 0) continue;

                if (!anyMuscleMatch)
                {
                    anyMuscleMatch = true;
                    AddPropSubHeader(boneListBox, "Muscles & Anatomy", first: true);
                }

                string catKey = "ib_mcat_" + cat;
                bool startOpen = searching || IsExpanded(catKey);
                var catBody = CreateSubContainer(boneListBox, "MCat_" + cat);
                NativeUIStyle.CreateCollapsibleHeader(boneListBox, $"{cat} ({matching.Count})", catBody.gameObject, startOpen, v =>
                {
                    if (!searching) SetExpanded(catKey, v);
                });
                catBody.SetAsLastSibling();

                foreach (var def in matching)
                {
                    var d = def;
                    string rowKey = "m:" + d.Id;

                    AddExpandableRow(catBody, rowKey, d.DisplayName,
                        () => Plugin.ActiveState.MuscleMorphs.TryGetValue(d.Id, out var curM) && curM != null && !curM.IsIdentity,
                        dropRt =>
                    {
                        var st = Plugin.ActiveState;
                        var m = (st.MuscleMorphs.TryGetValue(d.Id, out var ex) && ex != null) ? ex : new MuscleMorphEntry();

                        var hdr = NativeUIStyle.CreateFixedRow(dropRt, 20f, 6f, forceExpandWidth: false);
                        var info = NativeUIStyle.CreateText("Info", hdr.transform,
                            !string.IsNullOrEmpty(d.MirrorId) ? "Muscle Controls (L/R Mirrorable)" : "Muscle Controls",
                            11.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft);
                        info.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                        NativeUIStyle.CreateTextLink("ResetM", hdr.transform, "Reset", () =>
                        {
                            Plugin.ActiveState.MuscleMorphs.Remove(d.Id);
                            bool mir = _mirrorIndividualBones && !string.IsNullOrEmpty(d.MirrorId);
                            if (mir) Plugin.ActiveState.MuscleMorphs.Remove(d.MirrorId);
                            Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState);
                            RepopulateRow(rowKey);                       // in place: zero scroll jump
                            if (mir) RefreshRowLabel("m:" + d.MirrorId);
                        }, 12f);

                        NativeUIStyle.CreateSliderRow(dropRt, "Size / Mass", 0.50f, 1.75f, m.Size, 1.0f,
                            v => ApplyMuscleEdit(d, e => e.Size = v), displayAsPercentInt: true);
                        NativeUIStyle.CreateSliderRow(dropRt, "Width", 0.50f, 1.75f, m.Width, 1.0f,
                            v => ApplyMuscleEdit(d, e => e.Width = v), displayAsPercentInt: true);
                        NativeUIStyle.CreateSliderRow(dropRt, "Depth", 0.50f, 1.75f, m.Depth, 1.0f,
                            v => ApplyMuscleEdit(d, e => e.Depth = v), displayAsPercentInt: true);
                        NativeUIStyle.CreateSliderRow(dropRt, "Vertical Shift", -0.04f, 0.04f, m.Lift, 0.0f,
                            v => ApplyMuscleEdit(d, e => e.Lift = v), false, "F3");
                    });
                }
            }

            // -----------------------------------------------------------------
            // PART B: ALL SKELETON BONES (BOTH LEFT & RIGHT, RENAMED & GROUPED!)
            // -----------------------------------------------------------------
            var bonesByCat = new Dictionary<string, List<(string raw, string friendly)>>(StringComparer.Ordinal);
            foreach (string raw in Plugin.Bones.AvailableBones)
            {
                string friendly = BoneTransformEngine.GetFriendlyBoneName(raw);
                string cat = BoneTransformEngine.GetBoneCategory(raw);
                if (searching &&
                    friendly.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    raw.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    cat.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (!bonesByCat.TryGetValue(cat, out var list))
                {
                    list = new List<(string raw, string friendly)>();
                    bonesByCat[cat] = list;
                }
                list.Add((raw, friendly));
            }

            bool anyBoneMatch = false;
            foreach (string cat in BoneTransformEngine.BoneCategoryOrder)
            {
                if (!bonesByCat.TryGetValue(cat, out var list) || list.Count == 0) continue;
                list.Sort((a, b) => string.Compare(a.friendly, b.friendly, StringComparison.OrdinalIgnoreCase));

                if (!anyBoneMatch)
                {
                    anyBoneMatch = true;
                    AddPropSubHeader(boneListBox, "Skeleton Bones", first: !anyMuscleMatch);
                }

                string catKey = "ib_bcat_" + cat;
                bool startOpen = searching || IsExpanded(catKey);
                var catBody = CreateSubContainer(boneListBox, "BCat_" + cat);
                NativeUIStyle.CreateCollapsibleHeader(boneListBox, $"{cat} ({list.Count})", catBody.gameObject, startOpen, v =>
                {
                    if (!searching) SetExpanded(catKey, v);
                });
                catBody.SetAsLastSibling();

                foreach (var item in list)
                {
                    string rawBone = item.raw;
                    string friendly = item.friendly;
                    string rowKey = "b:" + rawBone;

                    AddExpandableRow(catBody, rowKey, friendly,
                        () => Plugin.ActiveState.BoneTransforms.TryGetValue(rawBone, out var curB) && curB != null && !curB.IsIdentity,
                        dropRt =>
                    {
                        var st = Plugin.ActiveState;
                        var e = (st.BoneTransforms.TryGetValue(rawBone, out var ex) && ex != null) ? ex : new BoneTransformEntry();

                        var hdr = NativeUIStyle.CreateFixedRow(dropRt, 20f, 6f, forceExpandWidth: false);
                        var info = NativeUIStyle.CreateText("Info", hdr.transform, $"Rig Bone: {rawBone}", 11.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft);
                        info.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                        NativeUIStyle.CreateTextLink("ResetB", hdr.transform, "Reset", () =>
                        {
                            Plugin.ActiveState.BoneTransforms.Remove(rawBone);
                            string mir = _mirrorIndividualBones ? Plugin.Bones.FindMirrorBone(rawBone) : null;
                            if (!string.IsNullOrEmpty(mir)) Plugin.ActiveState.BoneTransforms.Remove(mir);
                            if (BoneTransformEngine.HasGirthTaper(rawBone))
                                Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState);
                            RepopulateRow(rowKey);                       // in place: zero scroll jump
                            if (!string.IsNullOrEmpty(mir)) RefreshRowLabel("b:" + mir);
                        }, 12f);

                        // Scale acts on the bone's LOCAL axes; label each with its anatomical role on this rig
                        NativeUIStyle.CreateSliderRow(dropRt, Plugin.Bones.DescribeScaleAxis(rawBone, 0), 0.25f, 2.5f, e.Scale.x, 1f,
                            v => ApplyBoneEdit(rawBone, (b, _) => b.Scale = new SerializableVector3(v, b.Scale.y, b.Scale.z)), displayAsPercentInt: true);
                        NativeUIStyle.CreateSliderRow(dropRt, Plugin.Bones.DescribeScaleAxis(rawBone, 1), 0.25f, 2.5f, e.Scale.y, 1f,
                            v => ApplyBoneEdit(rawBone, (b, _) => b.Scale = new SerializableVector3(b.Scale.x, v, b.Scale.z)), displayAsPercentInt: true);
                        NativeUIStyle.CreateSliderRow(dropRt, Plugin.Bones.DescribeScaleAxis(rawBone, 2), 0.25f, 2.5f, e.Scale.z, 1f,
                            v => ApplyBoneEdit(rawBone, (b, _) => b.Scale = new SerializableVector3(b.Scale.x, b.Scale.y, v)), displayAsPercentInt: true);
                        // Offsets are in the character's frame (X = sideways, mirrored for L/R; Y = up; Z = forward)
                        NativeUIStyle.CreateSliderRow(dropRt, "Offset X (Side)", -0.25f, 0.25f, e.PositionOffset.x, 0f,
                            v => ApplyBoneEdit(rawBone, (b, isMir) => b.PositionOffset = new SerializableVector3(isMir ? -v : v, b.PositionOffset.y, b.PositionOffset.z)), false, "F3");
                        NativeUIStyle.CreateSliderRow(dropRt, "Offset Y (Up)", -0.25f, 0.25f, e.PositionOffset.y, 0f,
                            v => ApplyBoneEdit(rawBone, (b, _) => b.PositionOffset = new SerializableVector3(b.PositionOffset.x, v, b.PositionOffset.z)), false, "F3");
                        NativeUIStyle.CreateSliderRow(dropRt, "Offset Z (Fwd)", -0.25f, 0.25f, e.PositionOffset.z, 0f,
                            v => ApplyBoneEdit(rawBone, (b, _) => b.PositionOffset = new SerializableVector3(b.PositionOffset.x, b.PositionOffset.y, v)), false, "F3");
                    });
                }
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(boneListBox);
            LayoutRebuilder.ForceRebuildLayoutImmediate(advBody);

            if (scroll != null && scroll.content != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
                scroll.velocity = Vector2.zero;
                float vpH = scroll.viewport != null ? scroll.viewport.rect.height : 0f;
                float maxY = Mathf.Max(0f, scroll.content.rect.height - vpH);
                scroll.content.anchoredPosition = new Vector2(savedScroll.x, Mathf.Clamp(savedScroll.y, 0f, maxY));
            }
        }

        NativeUIStyle.CreateTextLink("ResetAllIndiv", toolsRow.transform, "Reset All", () =>
        {
            Plugin.ActiveState.BoneTransforms.Clear();
            Plugin.ActiveState.MuscleMorphs.Clear();
            Plugin.BodyMorphs.ApplyAll(ctx, Plugin.ActiveState);
            _expandedBoneKey = "";
            RebuildBoneList();
            owner.ShowToast("Reset individual muscles & bones");
        }, 12.5f);

        search.onValueChanged.AddListener(val => { _boneSearch = val; RebuildBoneList(); });
        RebuildBoneList();
    }

    private sealed class BoneRowRefs
    {
        public RectTransform Parent;
        public Image Bg;
        public Image Chev;
        public TextMeshProUGUI Lbl;
        public RectTransform Drop;
        public CollapseAnimator Anim;
        public Action<RectTransform> Populate;
        public string Name;
        public Func<bool> IsModified;
    }

    // =========================================================================
    // TAB 2: FACE EXTENSION (replaces vanilla Eye Color in-place + Eye Iris/Pupil + Face Shape)
    // =========================================================================
    public void BuildInlineEyeColorControl(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        SerializableColor displayCol = Plugin.Colors.GetDisplayEyeColor(ctx, state.Colors);
        NativeUIStyle.CreateSectionHeader(host, "Eye Color & Iris",
            "Reset Iris", () =>
            {
                var c = Plugin.ActiveState.Colors;
                c.IrisSize = 1.0f;
                c.PupilSize = 1.0f;
                c.LimbalRingSize = 1.0f;
                c.LimbalRingIntensity = 1.0f;
                Plugin.Colors.ApplyEyeShaderParams(ctx, c, forceApply: true);
                owner.RefreshVanillaExtension(tabView);
                owner.ShowToast("Reset iris & pupil");
            });
        var colorRow = NativeUIStyle.CreateFixedRow(host, 30f, 8f);
        string hex = displayCol.ToHex();
        var chipBtn = NativeUIStyle.CreateColorChip(colorRow.transform, hex, displayCol, state.Colors.EyeColorEnabled, (anchor, swatch) =>
        {
            var cur = Plugin.ActiveState;
            SerializableColor liveCol = Plugin.Colors.GetDisplayEyeColor(ctx, cur.Colors);
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            owner.ColorPopover.Open("Eye Color", anchor, owner.LeftColumnAnchor, liveCol, cur.Colors.EyeColorEnabled,
                (col, glow) =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.EyeColorEnabled = true;
                    s.Colors.EyeColor = col;
                    s.Colors.EyeEmissive = glow;
                    swatch.color = new Color(col.r, col.g, col.b, 1f);
                    if (lblTxt != null) lblTxt.text = col.ToHex();
                    Plugin.Colors.ApplyEyeColor(ctx, col, glow);
                },
                onRevert: () =>
                {
                    Plugin.ActiveState.Colors.EyeColorEnabled = false;
                    Plugin.ActiveState.Colors.EyeEmissive = 0f;
                    Plugin.Colors.RevertEyeColor(ctx); // vanilla tint AND glow baseline (Spawn() left the glow on)
                    Plugin.Colors.ApplyEyeShaderParams(ctx, Plugin.ActiveState.Colors);
                    owner.RefreshVanillaExtension(tabView);
                },
                extraLabel: "Glow", extraMin: 0f, extraMax: Engines.ColorOverrideEngine.MaxEyeGlow, extraInitial: cur.Colors.EyeEmissive,
                presetSwatches: Plugin.Colors.GetVanillaEyePresets());
        }, height: 30f);
        if (chipBtn != null)
        {
            var lbl = chipBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (lbl != null) lbl.color = NativeUIStyle.TextMuted;
        }

        // Native eye shader Iris Size, Pupil Size & Limbal Ring sliders (Mat_BaseHuman_EyesCC)
        NativeUIStyle.CreateSliderRow(host, "Iris Size", 0.55f, 1.55f, state.Colors.IrisSize, 1.0f,
            v => { Plugin.ActiveState.Colors.IrisSize = v; Plugin.Colors.ApplyEyeShaderParams(ctx, Plugin.ActiveState.Colors, forceApply: true); },
            displayAsPercentInt: true);
        NativeUIStyle.CreateSliderRow(host, "Pupil Size", 0.00f, 2.00f, state.Colors.PupilSize, 1.0f,
            v => { Plugin.ActiveState.Colors.PupilSize = v; Plugin.Colors.ApplyEyeShaderParams(ctx, Plugin.ActiveState.Colors, forceApply: true); },
            displayAsPercentInt: true);
        NativeUIStyle.CreateSliderRow(host, "Limbal Ring Size", 0.25f, 2.00f, state.Colors.LimbalRingSize, 1.0f,
            v => { Plugin.ActiveState.Colors.LimbalRingSize = v; Plugin.Colors.ApplyEyeShaderParams(ctx, Plugin.ActiveState.Colors, forceApply: true); },
            displayAsPercentInt: true);
        NativeUIStyle.CreateSliderRow(host, "Limbal Ring Intensity", 0.00f, 1.80f, state.Colors.LimbalRingIntensity, 1.0f,
            v => { Plugin.ActiveState.Colors.LimbalRingIntensity = v; Plugin.Colors.ApplyEyeShaderParams(ctx, Plugin.ActiveState.Colors, forceApply: true); },
            displayAsPercentInt: true);
    }

    public void BuildFaceExtension(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;

        AppendCustomAssetSection(host, "Custom Eyes", CustomAssetCategory.Eyes, state.Assets.EyeTextureId, ctx, owner, tabView);
        AppendCustomAssetSection(host, "Custom Eyebrows", CustomAssetCategory.Eyebrows, state.Assets.EyebrowAssetId, ctx, owner, tabView);
        AppendCustomAssetSection(host, "Custom Face Skins", CustomAssetCategory.FaceSkin, state.Assets.FaceSkinAssetId, ctx, owner, tabView);

        const int BlendsTabIndex = 7;

        NativeUIStyle.CreateSectionHeader(host, "Face Shape",
            "Randomize", () =>
            {
                if (_faceTabIndex == BlendsTabIndex)
                    Plugin.Morphs.Randomize(ctx, Plugin.ActiveState, MorphCategory.All, 0.45f);
                else
                    Plugin.FaceMorphs.RandomizeCategory(ctx, Plugin.ActiveState, (FaceSliderCategory)_faceTabIndex, 0.45f);
                owner.RefreshVanillaExtension(tabView);
                owner.ShowToast("Randomized face shape");
            },
            "Reset", () =>
            {
                if (_faceTabIndex == BlendsTabIndex)
                {
                    foreach (var cat in new[] { MorphCategory.HeadAndFace, MorphCategory.Eyes, MorphCategory.Brow, MorphCategory.Nose, MorphCategory.MouthAndLips, MorphCategory.JawAndChin, MorphCategory.CheeksAndEars })
                        Plugin.Morphs.ResetCategory(ctx, Plugin.ActiveState, cat);
                }
                else
                {
                    Plugin.FaceMorphs.ResetCategory(ctx, Plugin.ActiveState, (FaceSliderCategory)_faceTabIndex);
                }
                owner.RefreshVanillaExtension(tabView);
                owner.ShowToast("Reset face region");
            });

        (string label, int tabIdx)[] tabs =
        {
            ("Face", (int)FaceSliderCategory.Face),
            ("Brow", (int)FaceSliderCategory.Brow),
            ("Eyes", (int)FaceSliderCategory.Eyes),
            ("Nose", (int)FaceSliderCategory.Nose),
            ("Cheeks", (int)FaceSliderCategory.CheeksAndEars),
            ("Mouth", (int)FaceSliderCategory.Mouth),
            ("Jaw", (int)FaceSliderCategory.JawAndChin),
            ("Blends", BlendsTabIndex)
        };

        if (_faceTabIndex < 0 || _faceTabIndex > BlendsTabIndex)
            _faceTabIndex = 0;

        var regionRow = NativeUIStyle.CreateFixedRow(host, 24f, 10f, forceExpandWidth: false);
        var slidersContainer = CreateSubContainer(host, "FaceSlidersList");

        void AddFaceSubHeader(string title, bool first = false)
        {
            if (!first)
            {
                var gap = RuntimeCompat.NewGameObject("FSubGap", typeof(RectTransform), typeof(LayoutElement));
                gap.transform.SetParent(slidersContainer, false);
                var gLe = gap.GetComponent<LayoutElement>();
                gLe.minHeight = 6f;
                gLe.preferredHeight = 6f;
                gLe.flexibleHeight = 0f;
            }
            var sh = NativeUIStyle.CreateFixedRow(slidersContainer, 20f, 8f, forceExpandWidth: false);
            var t = NativeUIStyle.CreateText("FSub_" + title, sh.transform, title, 11.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.MidlineLeft, uppercaseTracked: true);
            t.overflowMode = TextOverflowModes.Overflow;
            var tLe = t.gameObject.AddComponent<LayoutElement>();
            tLe.flexibleWidth = 0f;
            tLe.preferredHeight = 20f;
            tLe.flexibleHeight = 0f;

            var ruleWrap = NativeUIStyle.CreateRect("RuleWrap", sh.transform);
            var rwLe = ruleWrap.gameObject.AddComponent<LayoutElement>();
            rwLe.flexibleWidth = 1f;
            rwLe.preferredHeight = 20f;
            rwLe.flexibleHeight = 0f;

            var rule = NativeUIStyle.CreatePanel("Rule", ruleWrap, new Color(0.55f, 0.52f, 0.46f, 0.16f));
            rule.raycastTarget = false;
            rule.rectTransform.anchorMin = new Vector2(0f, 0.5f);
            rule.rectTransform.anchorMax = new Vector2(1f, 0.5f);
            rule.rectTransform.sizeDelta = new Vector2(0f, 1f);
            rule.rectTransform.anchoredPosition = Vector2.zero;
        }

        void PopulateSliders()
        {
            for (int i = slidersContainer.childCount - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(slidersContainer.GetChild(i).gameObject);

            var curState = Plugin.ActiveState;

            if (_faceTabIndex == BlendsTabIndex)
            {
                float lim = GetMorphLimit();
                (string hdr, MorphCategory cat)[] blendGroups =
                {
                    ("Face Presets", MorphCategory.HeadAndFace),
                    ("Eye Presets", MorphCategory.Eyes),
                    ("Brow Presets", MorphCategory.Brow),
                    ("Nose Presets", MorphCategory.Nose),
                    ("Mouth Presets", MorphCategory.MouthAndLips),
                    ("Jaw & Chin Presets", MorphCategory.JawAndChin),
                    ("Ear & Cheek Presets", MorphCategory.CheeksAndEars)
                };

                int total = 0;
                bool firstGroup = true;
                foreach (var (hdr, cat) in blendGroups)
                {
                    var items = Plugin.Morphs.DiscoveredMorphs.Where(m => m.Category == cat).ToList();
                    if (items.Count == 0) continue;
                    AddFaceSubHeader(hdr, first: firstGroup);
                    firstGroup = false;
                    foreach (var m in items)
                    {
                        total++;
                        string shapeName = m.Name;
                        float def = Plugin.Morphs.GetDefaultWeight(shapeName);
                        float cur = Plugin.Morphs.GetMorph(ctx, curState, shapeName);
                        NativeUIStyle.CreateSliderRow(slidersContainer, m.DisplayName, -lim, lim, cur, def,
                            v => Plugin.Morphs.SetMorph(ctx, Plugin.ActiveState, shapeName, v), displayAsPercentInt: true);
                    }
                }
                if (total == 0)
                    NativeUIStyle.CreateText("None", slidersContainer, "No vanilla blendshapes found on this head.", 13f, NativeUIStyle.TextMuted, TextAlignmentOptions.Center);
                return;
            }

            var activeCat = (FaceSliderCategory)_faceTabIndex;
            float range = _extendedRange ? 1.5f : 1.0f;

            void AddSliderById(string id)
            {
                FaceSliderDef def = null;
                for (int i = 0; i < FaceMorphEngine.SliderCatalog.Length; i++)
                {
                    if (FaceMorphEngine.SliderCatalog[i].Id == id) { def = FaceMorphEngine.SliderCatalog[i]; break; }
                }
                if (def == null) return;
                float cur = Plugin.FaceMorphs.GetSlider(curState, def.Id);
                NativeUIStyle.CreateSliderRow(slidersContainer, def.DisplayName, -range, range, cur, 0f,
                    v => Plugin.FaceMorphs.SetSlider(ctx, Plugin.ActiveState, def.Id, v), displayAsPercentInt: true);
            }

            switch (activeCat)
            {
                case FaceSliderCategory.Face:
                    AddFaceSubHeader("Overall Face", first: true);
                    AddSliderById("face_width");
                    AddSliderById("face_length");
                    AddFaceSubHeader("Forehead & Skull");
                    AddSliderById("forehead_height");
                    AddSliderById("forehead_depth");
                    AddSliderById("temple_width");
                    AddSliderById("cranium_size");
                    break;

                case FaceSliderCategory.Brow:
                    AddFaceSubHeader("Brow Ridge & Shape", first: true);
                    AddSliderById("brow_height");
                    AddSliderById("brow_depth");
                    AddSliderById("brow_width");
                    AddSliderById("brow_arch");
                    AddSliderById("brow_tilt");
                    AddFaceSubHeader("Brow Soft Tissue");
                    {
                        // 0..100%: 0 = only the eyebrow hair moves, 100% = the skin under it moves fully (default 50%)
                        string bsfId = FaceMorphEngine.BrowSkinFollowId;
                        float curF = FaceMorphEngine.BrowSkinFollowFromStored(Plugin.FaceMorphs.GetSlider(curState, bsfId));
                        NativeUIStyle.CreateSliderRow(slidersContainer, "Brow Skin Follow", 0f, 1f, curF, 0.5f,
                            v => Plugin.FaceMorphs.SetSlider(ctx, Plugin.ActiveState, bsfId, FaceMorphEngine.BrowSkinFollowToStored(v)),
                            displayAsPercentInt: true);
                    }
                    break;

                case FaceSliderCategory.Eyes:
                    AddFaceSubHeader("Eye Position & Size", first: true);
                    AddSliderById("eye_size");
                    AddSliderById("eye_spacing");
                    AddSliderById("eye_vert_pos");
                    AddSliderById("eye_depth");
                    AddSliderById("eye_socket_depth");
                    AddFaceSubHeader("Eyelids & Tilt");
                    AddSliderById("eye_width");
                    AddSliderById("eye_height");
                    AddSliderById("eye_tilt");
                    AddSliderById("eyelid_upper");
                    AddSliderById("eyelid_lower");
                    break;

                case FaceSliderCategory.Nose:
                    AddFaceSubHeader("Overall Nose", first: true);
                    AddSliderById("nose_length");
                    AddSliderById("nose_height");
                    AddSliderById("nose_depth");
                    AddSliderById("nose_width");
                    AddFaceSubHeader("Bridge & Ridge");
                    AddSliderById("nose_bridge_width");
                    AddSliderById("nose_bridge_depth");
                    AddSliderById("nose_ridge_curve");
                    AddFaceSubHeader("Tip & Nostrils");
                    AddSliderById("nose_tip_height");
                    AddSliderById("nose_tip_size");
                    AddSliderById("nose_tip_depth");
                    AddSliderById("nostril_width");
                    AddSliderById("nostril_height");
                    break;

                case FaceSliderCategory.CheeksAndEars:
                    AddFaceSubHeader("Cheekbones & Cheeks", first: true);
                    AddSliderById("cheekbone_height");
                    AddSliderById("cheekbone_width");
                    AddSliderById("cheekbone_depth");
                    AddSliderById("cheek_fullness");
                    AddFaceSubHeader("Ears");
                    AddSliderById("ear_size");
                    AddSliderById("ear_protrusion");
                    AddSliderById("ear_height");
                    AddSliderById("ear_point");
                    break;

                case FaceSliderCategory.Mouth:
                    AddFaceSubHeader("Mouth Position & Width", first: true);
                    AddSliderById("mouth_height");
                    AddSliderById("mouth_width");
                    AddSliderById("mouth_depth");
                    AddSliderById("mouth_corner_height");
                    AddFaceSubHeader("Lips");
                    AddSliderById("lip_upper_fullness");
                    AddSliderById("lip_lower_fullness");
                    AddSliderById("lip_thickness");
                    AddSliderById("mouth_pout");
                    break;

                case FaceSliderCategory.JawAndChin:
                    AddFaceSubHeader("Jawline", first: true);
                    AddSliderById("jaw_width");
                    AddSliderById("jaw_height");
                    AddSliderById("jaw_depth");
                    AddSliderById("jaw_definition");
                    AddFaceSubHeader("Chin");
                    AddSliderById("chin_height");
                    AddSliderById("chin_width");
                    AddSliderById("chin_depth");
                    AddSliderById("chin_cleft");
                    break;
            }
        }

        var regionButtons = new List<(int idx, TextMeshProUGUI txt)>();
        foreach (var (lbl, tabIdx) in tabs)
        {
            int captured = tabIdx;
            var btn = NativeUIStyle.CreateTextLink("FReg_" + captured, regionRow.transform, lbl, () =>
            {
                _faceTabIndex = captured;
                foreach (var rb in regionButtons)
                    rb.txt.color = rb.idx == _faceTabIndex ? NativeUIStyle.TextSelected : NativeUIStyle.TextMuted;
                PopulateSliders();
            }, 13f, active: _faceTabIndex == captured);
            regionButtons.Add((captured, btn.GetComponent<TextMeshProUGUI>()));
        }

        PopulateSliders();

        // Compact footer link to reset all parametric face sliders across all categories at once
        var footRow = NativeUIStyle.CreateFixedRow(host, 24f, 8f, forceExpandWidth: false);
        var spacer = RuntimeCompat.NewGameObject("Sp", typeof(RectTransform), typeof(LayoutElement));
        spacer.transform.SetParent(footRow.transform, false);
        spacer.GetComponent<LayoutElement>().flexibleWidth = 1f;
        NativeUIStyle.CreateTextLink("ResetAllFace", footRow.transform, "Reset All Face Sliders", () =>
        {
            Plugin.FaceMorphs.ResetAll(ctx, Plugin.ActiveState);
            foreach (var cat in new[] { MorphCategory.HeadAndFace, MorphCategory.Eyes, MorphCategory.Brow, MorphCategory.Nose, MorphCategory.MouthAndLips, MorphCategory.JawAndChin, MorphCategory.CheeksAndEars })
                Plugin.Morphs.ResetCategory(ctx, Plugin.ActiveState, cat);
            owner.RefreshVanillaExtension(tabView);
            owner.ShowToast("Reset all face sliders");
        }, 12f);
    }

    // =========================================================================
    // TAB 3: HAIR EXTENSION (replaces vanilla Hair & Beard Color in-place + Custom Hairs/Beards)
    // =========================================================================
    public void BuildInlineHairColorControl(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        Plugin.Colors.SeedHairOverrideFromVanilla(ctx, state.Colors.HairColor, isBeard: false);

        void ApplyHair()
        {
            var s = Plugin.ActiveState;
            s.Colors.HairColor.Enabled = true;
            Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.HairColor, isBeard: false);
            if (s.Colors.SyncBeardToHair) Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.HairColor, isBeard: true);
        }

        NativeUIStyle.CreateSectionHeader(host, "Hair & Eyebrow Color");
        var swatchRow = NativeUIStyle.CreateFixedRow(host, 30f, 6f, forceExpandWidth: false);

        Image hairSwatchRef = null;
        TextMeshProUGUI hairLblRef = null;
        Image browSwatchRef = null;
        TextMeshProUGUI browLblRef = null;
        Image rootSwatchRef = null;
        Image tipSwatchRef = null;
        Image scalpSwatchRef = null;
        Image hlASwatchRef = null;
        Image hlBSwatchRef = null;
        Image specSwatchRef = null;
        Action<bool> updateDyeLinkVisual = null;

        void SyncDyeSwatches()
        {
            var hc = Plugin.ActiveState.Colors.HairColor;
            if (rootSwatchRef != null) rootSwatchRef.color = new Color(hc.RootColor.r, hc.RootColor.g, hc.RootColor.b, 1f);
            if (tipSwatchRef != null) tipSwatchRef.color = new Color(hc.EndColor.r, hc.EndColor.g, hc.EndColor.b, 1f);
            if (scalpSwatchRef != null) scalpSwatchRef.color = new Color(hc.ScalpColor.r, hc.ScalpColor.g, hc.ScalpColor.b, 1f);
            if (hlASwatchRef != null) hlASwatchRef.color = new Color(hc.HighlightAColor.r, hc.HighlightAColor.g, hc.HighlightAColor.b, 1f);
            if (hlBSwatchRef != null) hlBSwatchRef.color = new Color(hc.HighlightBColor.r, hc.HighlightBColor.g, hc.HighlightBColor.b, 1f);
            if (specSwatchRef != null) specSwatchRef.color = new Color(hc.SpecularTint.r, hc.SpecularTint.g, hc.SpecularTint.b, 1f);
        }

        void OnManualDyeChannelEdited()
        {
            var s = Plugin.ActiveState;
            s.Colors.HairDyeChannelsDirty = true;
            if (s.Colors.SyncDyeChannelsToHair)
            {
                s.Colors.SyncDyeChannelsToHair = false;
                updateDyeLinkVisual?.Invoke(false);
            }
        }

        SerializableColor hairCol = Plugin.Colors.GetDisplayHairColor(ctx, state.Colors, isBeard: false);
        string hairHex = hairCol.ToHex();
        var hairBtn = NativeUIStyle.CreateColorChip(swatchRow.transform, $"Hair  {hairHex}", hairCol, state.Colors.HairColor.Enabled, (anchor, sw) =>
        {
            var cur = Plugin.ActiveState;
            Plugin.Colors.SeedHairOverrideFromVanilla(ctx, cur.Colors.HairColor, isBeard: false);
            SerializableColor liveCol = Plugin.Colors.GetDisplayHairColor(ctx, cur.Colors, isBeard: false);
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            bool applyingHairPreset = false;
            var hairPresets = Plugin.Colors.GetVanillaHairPresets(data =>
            {
                applyingHairPreset = true;
                var s = Plugin.ActiveState;
                ColorOverrideEngine.ApplyVanillaHairDataToOverride(data, s.Colors.HairColor, isBeard: false, applyDyeChannels: s.Colors.SyncDyeChannelsToHair);
                if (s.Colors.SyncDyeChannelsToHair)
                {
                    s.Colors.HairDyeChannelsDirty = false;
                    SyncDyeSwatches();
                }
                else
                {
                    s.Colors.HairDyeChannelsDirty = true;
                }
            });
            owner.ColorPopover.Open("Hair Base Color", anchor, owner.LeftColumnAnchor, liveCol, cur.Colors.HairColor.Enabled,
                (col, _) =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.HairColor.DiffuseColor = col;
                    if (!applyingHairPreset)
                    {
                        if (s.Colors.SyncDyeChannelsToHair)
                        {
                            ColorOverrideEngine.DeriveDyeChannelsFromBase(s.Colors.HairColor, col);
                            s.Colors.HairDyeChannelsDirty = false;
                            SyncDyeSwatches();
                        }
                        else
                        {
                            s.Colors.HairDyeChannelsDirty = true;
                        }
                    }
                    applyingHairPreset = false;
                    sw.color = new Color(col.r, col.g, col.b, 1f);
                    if (lblTxt != null) lblTxt.text = "Hair  " + col.ToHex();
                    ApplyHair();

                    if (s.Colors.SyncEyebrowToHair)
                    {
                        s.Colors.EyebrowColorEnabled = true;
                        s.Colors.EyebrowColor = col;
                        Plugin.Colors.ApplyEyebrowColor(ctx, col);
                        if (browSwatchRef != null) browSwatchRef.color = new Color(col.r, col.g, col.b, 1f);
                        if (browLblRef != null) browLblRef.text = "Brows  " + col.ToHex();
                    }
                },
                onRevert: () =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.HairColor.Enabled = false;
                    s.Colors.HairDyeChannelsDirty = false;
                    RestoreVanillaHairOrBeardColor(ctx, isBeard: false);
                    if (s.Colors.SyncEyebrowToHair)
                    {
                        s.Colors.EyebrowColorEnabled = false;
                        ctx.Features?.Eyebrows?.Spawn();
                    }
                    if (s.Colors.SyncBeardToHair)
                    {
                        if (s.Colors.BeardColor.Enabled) Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.BeardColor, isBeard: true);
                        else RestoreVanillaHairOrBeardColor(ctx, isBeard: true);
                    }
                    owner.RefreshVanillaExtension(tabView);
                },
                presetSwatches: hairPresets);
        }, height: 30f);
        if (hairBtn != null)
        {
            var hairLe = hairBtn.GetComponent<LayoutElement>();
            hairLe.minWidth = 0f;
            hairLe.preferredWidth = 0f;
            hairLe.flexibleWidth = 1f;
            hairSwatchRef = hairBtn.transform.Find("Swatch")?.GetComponent<Image>();
            hairLblRef = hairBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (hairLblRef != null) hairLblRef.color = NativeUIStyle.TextPrimary;
        }

        // Borderless chain-link toggle button between Hair Color and Eyebrow Color (dims when disabled)
        NativeIcons.EnsureBuilt();
        Color linkOnCol = NativeUIStyle.TextSelected;
        Color linkOffCol = new Color(NativeUIStyle.TextMuted.r, NativeUIStyle.TextMuted.g, NativeUIStyle.TextMuted.b, 0.32f);

        var linkPanel = NativeUIStyle.CreatePanel("LinkHairBrow", swatchRow.transform, new Color(0f, 0f, 0f, 0f));
        var linkLe = linkPanel.gameObject.AddComponent<LayoutElement>();
        linkLe.minWidth = 30f;
        linkLe.preferredWidth = 30f;
        linkLe.flexibleWidth = 0f;
        linkLe.minHeight = 30f;
        linkLe.preferredHeight = 30f;
        linkLe.flexibleHeight = 0f;

        var linkIconRt = NativeUIStyle.CreateRect("Icon", linkPanel.transform);
        linkIconRt.anchorMin = new Vector2(0.5f, 0.5f);
        linkIconRt.anchorMax = new Vector2(0.5f, 0.5f);
        linkIconRt.pivot = new Vector2(0.5f, 0.5f);
        linkIconRt.sizeDelta = new Vector2(22f, 22f);
        var linkIconImg = linkIconRt.gameObject.AddComponent<Image>();
        linkIconImg.sprite = NativeIcons.LinkChain;
        linkIconImg.color = state.Colors.SyncEyebrowToHair ? linkOnCol : linkOffCol;
        linkIconImg.raycastTarget = false;

        void UpdateLinkVisual(bool linked)
        {
            linkIconImg.color = linked ? linkOnCol : linkOffCol;
        }

        var linkBtn = linkPanel.gameObject.AddComponent<Button>();
        linkBtn.transition = Selectable.Transition.None;
        linkBtn.onClick.AddListener(() =>
        {
            var s = Plugin.ActiveState;
            s.Colors.SyncEyebrowToHair = !s.Colors.SyncEyebrowToHair;
            UpdateLinkVisual(s.Colors.SyncEyebrowToHair);
            if (s.Colors.SyncEyebrowToHair)
            {
                SerializableColor targetCol = Plugin.Colors.GetDisplayHairColor(ctx, s.Colors, isBeard: false);
                s.Colors.EyebrowColorEnabled = true;
                s.Colors.EyebrowColor = targetCol;
                Plugin.Colors.ApplyEyebrowColor(ctx, targetCol);
                if (browSwatchRef != null) browSwatchRef.color = new Color(targetCol.r, targetCol.g, targetCol.b, 1f);
                if (browLblRef != null) browLblRef.text = "Brows  " + targetCol.ToHex();
                owner.ShowToast("Linked Hair & Eyebrow colors", 1.3f);
            }
            else
            {
                owner.ShowToast("Unlinked Hair & Eyebrow colors", 1.3f);
            }
        });

        SerializableColor browCol = Plugin.Colors.GetDisplayEyebrowColor(ctx, state.Colors);
        string browHex = browCol.ToHex();
        var browBtn = NativeUIStyle.CreateColorChip(swatchRow.transform, $"Brows  {browHex}", browCol, state.Colors.EyebrowColorEnabled, (anchor, swatch) =>
        {
            var cur = Plugin.ActiveState;
            SerializableColor liveCol = Plugin.Colors.GetDisplayEyebrowColor(ctx, cur.Colors);
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            owner.ColorPopover.Open("Eyebrow Color", anchor, owner.LeftColumnAnchor, liveCol, cur.Colors.EyebrowColorEnabled,
                (col, _) =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.EyebrowColorEnabled = true;
                    s.Colors.EyebrowColor = col;
                    swatch.color = new Color(col.r, col.g, col.b, 1f);
                    if (lblTxt != null) lblTxt.text = "Brows  " + col.ToHex();
                    Plugin.Colors.ApplyEyebrowColor(ctx, col);

                    if (s.Colors.SyncEyebrowToHair)
                    {
                        Plugin.Colors.SeedHairOverrideFromVanilla(ctx, s.Colors.HairColor, isBeard: false);
                        s.Colors.HairColor.DiffuseColor = col;
                        if (s.Colors.SyncDyeChannelsToHair)
                        {
                            ColorOverrideEngine.DeriveDyeChannelsFromBase(s.Colors.HairColor, col);
                            s.Colors.HairDyeChannelsDirty = false;
                            SyncDyeSwatches();
                        }
                        else
                        {
                            s.Colors.HairDyeChannelsDirty = true;
                        }
                        ApplyHair();
                        if (hairSwatchRef != null) hairSwatchRef.color = new Color(col.r, col.g, col.b, 1f);
                        if (hairLblRef != null) hairLblRef.text = "Hair  " + col.ToHex();
                    }
                },
                onRevert: () =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.EyebrowColorEnabled = false;
                    ctx.Features?.Eyebrows?.Spawn();
                    if (s.Colors.SyncEyebrowToHair)
                    {
                        s.Colors.HairColor.Enabled = false;
                        RestoreVanillaHairOrBeardColor(ctx, isBeard: false);
                    }
                    owner.RefreshVanillaExtension(tabView);
                },
                presetSwatches: Plugin.Colors.GetVanillaHairPresets());
        }, height: 30f);
        if (browBtn != null)
        {
            var browLe = browBtn.GetComponent<LayoutElement>();
            browLe.minWidth = 0f;
            browLe.preferredWidth = 0f;
            browLe.flexibleWidth = 1f;
            browSwatchRef = browBtn.transform.Find("Swatch")?.GetComponent<Image>();
            browLblRef = browBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (browLblRef != null) browLblRef.color = NativeUIStyle.TextPrimary;
        }

        // Collapsible Advanced Dye (7 channels, remembers state!) with centered vertical Hair<->Dye link button
        var dyeBody = CreateSubContainer(host, "AdvancedDyeBody");
        var dyeHdrRt = NativeUIStyle.CreateCollapsibleHeader(host, "Advanced Dye Channels", dyeBody.gameObject, IsExpanded("adv_dye"), v => SetExpanded("adv_dye", v));
        dyeBody.SetAsLastSibling();

        // Borderless vertical chain-link toggle centered in the Advanced Dye Channels bar (dims when disabled)
        var dyeLinkPanel = NativeUIStyle.CreatePanel("LinkHairDye", dyeHdrRt, new Color(0f, 0f, 0f, 0f));
        var dyeLinkLe = dyeLinkPanel.gameObject.AddComponent<LayoutElement>();
        dyeLinkLe.ignoreLayout = true;
        var dyeLinkRt = dyeLinkPanel.rectTransform;
        dyeLinkRt.anchorMin = new Vector2(0.5f, 0.5f);
        dyeLinkRt.anchorMax = new Vector2(0.5f, 0.5f);
        dyeLinkRt.pivot = new Vector2(0.5f, 0.5f);
        dyeLinkRt.anchoredPosition = Vector2.zero;
        dyeLinkRt.sizeDelta = new Vector2(30f, 26f);

        var dyeLinkIconRt = NativeUIStyle.CreateRect("Icon", dyeLinkPanel.transform);
        dyeLinkIconRt.anchorMin = new Vector2(0.5f, 0.5f);
        dyeLinkIconRt.anchorMax = new Vector2(0.5f, 0.5f);
        dyeLinkIconRt.pivot = new Vector2(0.5f, 0.5f);
        dyeLinkIconRt.sizeDelta = new Vector2(22f, 22f);
        dyeLinkIconRt.localRotation = Quaternion.Euler(0f, 0f, 90f);
        var dyeLinkIconImg = dyeLinkIconRt.gameObject.AddComponent<Image>();
        dyeLinkIconImg.sprite = NativeIcons.LinkChain;
        dyeLinkIconImg.color = state.Colors.SyncDyeChannelsToHair ? linkOnCol : linkOffCol;
        dyeLinkIconImg.raycastTarget = false;

        updateDyeLinkVisual = linked =>
        {
            dyeLinkIconImg.color = linked ? linkOnCol : linkOffCol;
        };

        var dyeLinkBtn = dyeLinkPanel.gameObject.AddComponent<Button>();
        dyeLinkBtn.transition = Selectable.Transition.None;
        dyeLinkBtn.onClick.AddListener(() =>
        {
            var s = Plugin.ActiveState;
            s.Colors.SyncDyeChannelsToHair = !s.Colors.SyncDyeChannelsToHair;
            updateDyeLinkVisual(s.Colors.SyncDyeChannelsToHair);
            if (s.Colors.SyncDyeChannelsToHair)
            {
                // Only re-derive and apply if dye channels or hair base were actually diverged while unlinked;
                // toggling off -> on without editing anything leaves the current hair untouched!
                if (s.Colors.HairColor.Enabled && s.Colors.HairDyeChannelsDirty)
                {
                    SerializableColor baseCol = Plugin.Colors.GetDisplayHairColor(ctx, s.Colors, isBeard: false);
                    s.Colors.HairColor.DiffuseColor = baseCol;
                    ColorOverrideEngine.DeriveDyeChannelsFromBase(s.Colors.HairColor, baseCol);
                    s.Colors.HairDyeChannelsDirty = false;
                    SyncDyeSwatches();
                    ApplyHair();
                }
                owner.ShowToast("Linked Hair & Dye Channels", 1.3f);
            }
            else
            {
                owner.ShowToast("Unlinked Hair & Dye Channels", 1.3f);
            }
        });

        var d1 = NativeUIStyle.CreateFixedRow(dyeBody, 28f, 4f);
        rootSwatchRef = AddDyeChip(d1.transform, "Root", () => Plugin.ActiveState.Colors.HairColor.RootColor, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.RootColor = c; ApplyHair(); }, ctx, owner, tabView);
        tipSwatchRef = AddDyeChip(d1.transform, "Tip", () => Plugin.ActiveState.Colors.HairColor.EndColor, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.EndColor = c; ApplyHair(); }, ctx, owner, tabView);
        scalpSwatchRef = AddDyeChip(d1.transform, "Scalp", () => Plugin.ActiveState.Colors.HairColor.ScalpColor, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.ScalpColor = c; ApplyHair(); }, ctx, owner, tabView);

        var d2 = NativeUIStyle.CreateFixedRow(dyeBody, 28f, 4f);
        hlASwatchRef = AddDyeChip(d2.transform, "Highlight A", () => Plugin.ActiveState.Colors.HairColor.HighlightAColor, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.HighlightAColor = c; ApplyHair(); }, ctx, owner, tabView);
        hlBSwatchRef = AddDyeChip(d2.transform, "Highlight B", () => Plugin.ActiveState.Colors.HairColor.HighlightBColor, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.HighlightBColor = c; ApplyHair(); }, ctx, owner, tabView);
        specSwatchRef = AddDyeChip(d2.transform, "Specular", () => Plugin.ActiveState.Colors.HairColor.SpecularTint, c => { OnManualDyeChannelEdited(); Plugin.ActiveState.Colors.HairColor.SpecularTint = c; ApplyHair(); }, ctx, owner, tabView);

        NativeUIStyle.CreateSliderRow(dyeBody, "Diffuse Strength", 0f, 2f, state.Colors.HairColor.DiffuseStrength, 1f,
            v => { Plugin.ActiveState.Colors.HairColor.DiffuseStrength = v; ApplyHair(); }, displayAsPercentInt: true);
    }

    public void BuildInlineBeardColorControl(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        Plugin.Colors.SeedHairOverrideFromVanilla(ctx, state.Colors.BeardColor, isBeard: true);
        SerializableColor displayCol = Plugin.Colors.GetDisplayHairColor(ctx, state.Colors, isBeard: true);
        NativeUIStyle.CreateSectionHeader(host, "Beard Color");
        var colorRow = NativeUIStyle.CreateFixedRow(host, 30f, 8f);
        string hex = displayCol.ToHex();
        var chipBtn = NativeUIStyle.CreateColorChip(colorRow.transform, hex, displayCol, state.Colors.BeardColor.Enabled, (anchor, sw) =>
        {
            var cur = Plugin.ActiveState;
            Plugin.Colors.SeedHairOverrideFromVanilla(ctx, cur.Colors.BeardColor, isBeard: true);
            SerializableColor liveCol = Plugin.Colors.GetDisplayHairColor(ctx, cur.Colors, isBeard: true);
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            bool applyingBeardPreset = false;
            var beardPresets = Plugin.Colors.GetVanillaHairPresets(data =>
            {
                applyingBeardPreset = true;
                ColorOverrideEngine.ApplyVanillaHairDataToOverride(data, Plugin.ActiveState.Colors.BeardColor, isBeard: true, applyDyeChannels: true);
            });
            owner.ColorPopover.Open("Beard Base Color", anchor, owner.LeftColumnAnchor, liveCol, cur.Colors.BeardColor.Enabled,
                (col, _) =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.SyncBeardToHair = false;
                    s.Colors.BeardColor.Enabled = true;
                    s.Colors.BeardColor.DiffuseColor = col;
                    if (!applyingBeardPreset)
                        ColorOverrideEngine.DeriveDyeChannelsFromBase(s.Colors.BeardColor, col);
                    applyingBeardPreset = false;
                    sw.color = new Color(col.r, col.g, col.b, 1f);
                    if (lblTxt != null) lblTxt.text = col.ToHex();
                    Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.BeardColor, isBeard: true);
                },
                onRevert: () =>
                {
                    Plugin.ActiveState.Colors.BeardColor.Enabled = false;
                    RestoreVanillaHairOrBeardColor(ctx, isBeard: true);
                    owner.RefreshVanillaExtension(tabView);
                },
                presetSwatches: beardPresets);
        }, height: 30f);
        if (chipBtn != null)
        {
            var lbl = chipBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (lbl != null) lbl.color = NativeUIStyle.TextMuted;
        }

        NativeUIStyle.CreateCycleRow(host, "Beard Follows Hair Color", new[] { "Off", "On" }, state.Colors.SyncBeardToHair ? 1 : 0, idx =>
        {
            var s = Plugin.ActiveState;
            s.Colors.SyncBeardToHair = (idx == 1);
            if (s.Colors.SyncBeardToHair && s.Colors.HairColor.Enabled)
                Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.HairColor, isBeard: true);
        });
    }

    public void BuildHairExtension(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        bool showBeards = ctx.CurrentGender == Gender.Male || state.Assets.AllowCrossGender; // Q8

        AppendCustomAssetSection(host, "Custom & Extra Hairs", CustomAssetCategory.Hair, state.Assets.HairAssetId, ctx, owner, tabView, includeCrossGenderVanilla: state.Assets.AllowCrossGender);
        if (showBeards)
            AppendCustomAssetSection(host, "Custom & Extra Beards", CustomAssetCategory.Beard, state.Assets.BeardAssetId, ctx, owner, tabView, includeCrossGenderVanilla: state.Assets.AllowCrossGender);
    }

    private static void RestoreVanillaHairOrBeardColor(TargetContext ctx, bool isBeard)
    {
        Plugin.Colors?.RevertHairOrBeardColor(ctx, isBeard);
    }

    private static Image AddDyeChip(
        Transform parent,
        string label,
        Func<SerializableColor> getter,
        Action<SerializableColor> setter,
        TargetContext ctx,
        NativeRaceMenuHost owner,
        VCharacterCreatorTab tabView)
    {
        var btn = NativeUIStyle.CreateColorChip(parent, label, getter(), false, (anchor, sw) =>
        {
            owner.ColorPopover.Open($"Hair {label}", anchor, owner.LeftColumnAnchor, getter(), Plugin.ActiveState.Colors.HairColor.Enabled,
                (col, _) =>
                {
                    sw.color = new Color(col.r, col.g, col.b, 1f);
                    setter(col);
                },
                onRevert: () =>
                {
                    var s = Plugin.ActiveState;
                    s.Colors.HairColor.Enabled = false;
                    s.Colors.HairDyeChannelsDirty = false;
                    RestoreVanillaHairOrBeardColor(ctx, isBeard: false);
                    if (s.Colors.SyncBeardToHair)
                    {
                        if (s.Colors.BeardColor.Enabled) Plugin.Colors.ApplyHairOrBeardColor(ctx, s.Colors.BeardColor, isBeard: true);
                        else RestoreVanillaHairOrBeardColor(ctx, isBeard: true);
                    }
                    owner.RefreshVanillaExtension(tabView);
                },
                presetSwatches: Plugin.Colors.GetVanillaHairPresets());
        }, height: 28f);
        return btn != null ? btn.transform.Find("Swatch")?.GetComponent<Image>() : null;
    }

    // =========================================================================
    // TAB 4: TATTOOS - "Face / Body Tattoo Layers" (replace the vanilla Tattoo Color grids in place)
    //   Colour & glow chip (active slot) -> 10 numbered slots -> Horizontal -> Vertical
    //   (+ a collapsed "Transform & Opacity" disclosure). Vanilla tiles, the None tile and the custom tattoo / overlay
    //   tiles all write the ACTIVE slot only; right-click a slot to empty it.
    // =========================================================================
    private const float TattooSlotCellSize = 44f;
    private readonly List<(RectTransform rt, bool isFace, int slot)> _tattooSlotCells = new List<(RectTransform, bool, int)>();

    public void BuildInlineTattooLayersControl(RectTransform host, bool isFace, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        string zone = isFace ? "Face" : "Body";
        var state = Plugin.ActiveState;
        _tattooSlotCells.RemoveAll(c => c.rt == null || c.isFace == isFace);

        // A tattoo the character already wears (preset, randomize, old save, an NPC's own) shows up as slot 1
        if (TattooSlots.EnsureSeeded(ctx, state, isFace))
        {
            TattooSlots.SetActive(isFace, 0);
            TattooSlots.SyncCreatorIndex(ctx, state, isFace);
            Plugin.Overlays.ApplyZone(ctx, TattooSlots.Zone(state, isFace), isFace);
        }

        OverlayLayer Cur() => TattooSlots.Get(Plugin.ActiveState, isFace, TattooSlots.GetActive(isFace));
        void Edit(Action<OverlayLayer> change)
        {
            var l = Cur();
            if (!TattooSlots.IsOccupied(l)) return;
            change(l);
            Plugin.Overlays.ApplyZone(ctx, TattooSlots.Zone(Plugin.ActiveState, isFace), isFace);
        }

        int active = TattooSlots.GetActive(isFace);
        var layer = Cur();
        bool has = TattooSlots.IsOccupied(layer);

        NativeUIStyle.CreateSectionHeader(host, $"{zone} Tattoo Layers");

        // 1. Colour & glow of the active slot
        string ChipLabel(OverlayLayer l, int slot) => TattooSlots.IsOccupied(l)
            ? $"{l.Color.ToHex()}   Layer {slot + 1}: {TattooSlots.Describe(l.AssetId)}"
            : $"Layer {slot + 1}: empty - pick a tattoo above";
        SerializableColor shown = has ? layer.Color : (SerializableColor)TattooSlots.DefaultInk(ctx, isFace);
        var colorRow = NativeUIStyle.CreateFixedRow(host, 30f, 8f);
        var chipBtn = NativeUIStyle.CreateColorChip(colorRow.transform, ChipLabel(layer, active), shown, false, (anchor, sw) =>
        {
            int slot = TattooSlots.GetActive(isFace);
            var l = Cur();
            if (!TattooSlots.IsOccupied(l))
            {
                owner.ShowToast($"Pick a tattoo for {zone.ToLowerInvariant()} layer {slot + 1} first");
                return;
            }
            var lblTxt = anchor.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            owner.ColorPopover.Open($"{zone} Layer {slot + 1} Color", anchor, owner.LeftColumnAnchor, l.Color, false, (col, glow) =>
            {
                col.a = 1f;
                Edit(cl => { cl.Color = col; cl.Emissive = glow; });
                sw.color = new Color(col.r, col.g, col.b, 1f);
                if (lblTxt != null) lblTxt.text = ChipLabel(Cur(), slot);
                SetSlotCellInk(isFace, slot, col);
            },
            onRevert: () =>
            {
                Edit(cl => { cl.Color = TattooSlots.DefaultInk(ctx, isFace); cl.Emissive = 0f; });
                owner.RefreshVanillaExtension(tabView);
            },
            extraLabel: "Glow", extraMin: 0f, extraMax: 5f, extraInitial: l.Emissive,
            presetSwatches: Plugin.Colors.GetVanillaTattooPresets());
        }, height: 30f);
        if (chipBtn != null)
        {
            var lbl = chipBtn.transform.Find("Lbl")?.GetComponent<TextMeshProUGUI>();
            if (lbl != null) lbl.color = NativeUIStyle.TextMuted;
        }

        // 2. Ten numbered slots: selected = bone frame + corner tick, occupied = ink swatch bar
        var cellsRow = NativeUIStyle.CreateFixedRow(host, TattooSlotCellSize, 4f);
        cellsRow.childAlignment = TextAnchor.MiddleCenter;
        for (int s = 0; s < TattooSlots.SlotCount; s++)
        {
            int slot = s;
            var l = TattooSlots.Get(state, isFace, slot);
            bool occupied = TattooSlots.IsOccupied(l);
            bool selected = slot == active;

            var cell = NativeUIStyle.CreatePanel("TattooSlot_" + (slot + 1), cellsRow.transform,
                selected ? NativeUIStyle.RowHover : NativeUIStyle.BandBg,
                selected ? NativeUIStyle.BorderSelected : NativeUIStyle.BorderHairline);
            var le = cell.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 28f;
            le.preferredWidth = TattooSlotCellSize;
            le.flexibleWidth = 1f;
            le.minHeight = TattooSlotCellSize;
            le.preferredHeight = TattooSlotCellSize;
            le.flexibleHeight = 0f;

            var btn = cell.gameObject.AddComponent<Button>();
            NativeUIStyle.ConfigureHoverColors(btn);
            btn.onClick.AddListener(() =>
            {
                if (TattooSlots.GetActive(isFace) == slot) return;
                TattooSlots.SetActive(isFace, slot);
                TattooSlots.SyncCreatorIndex(ctx, Plugin.ActiveState, isFace);
                owner.ColorPopover.Close();
                owner.RefreshVanillaExtension(tabView);
            });

            var num = NativeUIStyle.CreateText("Num", cell.transform, (slot + 1).ToString(), 15f,
                selected ? NativeUIStyle.TextSelected : occupied ? NativeUIStyle.TextPrimary : NativeUIStyle.TextMuted,
                TextAlignmentOptions.Center);
            NativeUIStyle.StretchFill(num.rectTransform, 0f, 0f, 2f, occupied ? 9f : 2f);

            if (occupied)
            {
                // Ink swatch bar (light track so even near-black ink reads as "filled")
                var track = NativeUIStyle.CreatePanel("InkTrack", cell.transform,
                    new Color(NativeUIStyle.TextMuted.r, NativeUIStyle.TextMuted.g, NativeUIStyle.TextMuted.b, 0.6f));
                track.raycastTarget = false;
                track.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                track.rectTransform.anchorMin = new Vector2(0f, 0f);
                track.rectTransform.anchorMax = new Vector2(1f, 0f);
                track.rectTransform.pivot = new Vector2(0.5f, 0f);
                track.rectTransform.sizeDelta = new Vector2(-14f, 6f);
                track.rectTransform.anchoredPosition = new Vector2(0f, 5f);
                var ink = NativeUIStyle.CreatePanel("Ink", track.transform, new Color(l.Color.r, l.Color.g, l.Color.b, l.Enabled ? 1f : 0.35f));
                ink.raycastTarget = false;
                NativeUIStyle.StretchFill(ink.rectTransform, 1f, 1f, 1f, 1f);
            }
            if (selected) NativeUIStyle.AddSelectedCorner(cell.rectTransform, 9f);
            _tattooSlotCells.Add((cell.rectTransform, isFace, slot));
        }

        // 3. Position of the active slot on the face / body UVs (+ = right / up on the texture)
        var hs = NativeUIStyle.CreateSliderRow(host, "Horizontal", -0.5f, 0.5f, has ? layer.OffsetX : 0f, 0f, v => Edit(l => l.OffsetX = v));
        var vs = NativeUIStyle.CreateSliderRow(host, "Vertical", -0.5f, 0.5f, has ? layer.OffsetY : 0f, 0f, v => Edit(l => l.OffsetY = v));
        hs.interactable = has;
        vs.interactable = has;

        // 4. Scale / rotation / opacity / blend: tucked away, collapsed by default
        string key = isFace ? "tattoo_xform_face" : "tattoo_xform_body";
        var xform = CreateSubContainer(host, "TattooTransform_" + zone);
        NativeUIStyle.CreateCollapsibleHeader(host, "Transform & Opacity", xform.gameObject, IsExpanded(key), v => SetExpanded(key, v));
        xform.SetAsLastSibling();
        var sc = NativeUIStyle.CreateSliderRow(xform, "Scale", 0.1f, 3f, has ? layer.ScaleX : 1f, 1f, v => Edit(l => { l.ScaleX = v; l.ScaleY = v; }));
        var rot = NativeUIStyle.CreateSliderRow(xform, "Rotation", -180f, 180f, has ? layer.Rotation : 0f, 0f, v => Edit(l => l.Rotation = v), false, "F0");
        var op = NativeUIStyle.CreateSliderRow(xform, "Opacity", 0f, 1f, has ? layer.Opacity : 1f, 1f, v => Edit(l => l.Opacity = v));
        sc.interactable = has;
        rot.interactable = has;
        op.interactable = has;
        int blendChildBefore = xform.childCount;
        NativeUIStyle.CreateCycleRow(xform, "Blend Mode", Enum.GetNames(typeof(OverlayBlendMode)), has ? (int)layer.BlendMode : 0,
            bi => Edit(l => l.BlendMode = (OverlayBlendMode)bi));
        if (!has && xform.childCount > blendChildBefore)
        {
            foreach (var b in xform.GetChild(blendChildBefore).GetComponentsInChildren<Button>(true))
                b.interactable = false;
        }
    }

    private void SetSlotCellInk(bool isFace, int slot, Color col)
    {
        foreach (var c in _tattooSlotCells)
        {
            if (c.rt == null || c.isFace != isFace || c.slot != slot) continue;
            var ink = c.rt.Find("InkTrack/Ink")?.GetComponent<Image>();
            if (ink != null) ink.color = new Color(col.r, col.g, col.b, 1f);
        }
    }

    /// <summary>The tattoo slot cell under <paramref name="screenPos"/> (right-click = empty that slot).</summary>
    public bool TryGetTattooSlotAt(Vector2 screenPos, Camera cam, out bool isFace, out int slot)
    {
        isFace = false;
        slot = -1;
        foreach (var c in _tattooSlotCells)
        {
            if (c.rt == null || !c.rt.gameObject.activeInHierarchy) continue;
            var sr = c.rt.GetComponentInParent<ScrollRect>();
            if (sr != null)
            {
                var vp = sr.viewport != null ? sr.viewport : RuntimeCompat.As<RectTransform>(sr.transform);
                if (vp != null && !RectTransformUtility.RectangleContainsScreenPoint(vp, screenPos, cam)) continue;
            }
            if (!RectTransformUtility.RectangleContainsScreenPoint(c.rt, screenPos, cam)) continue;
            isFace = c.isFace;
            slot = c.slot;
            return true;
        }
        return false;
    }

    public void BuildTattoosExtension(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        // Custom disk tattoos AND overlays (makeup, scars, paint: Assets/Overlays/Face|Body) share one grid per zone;
        // a click puts the asset into the active slot. Hidden while no such asset is installed.
        AppendTattooSlotAssetSection(host, "Custom Face Tattoos", isFace: true, ctx, owner, tabView);
        AppendTattooSlotAssetSection(host, "Custom Body Tattoos", isFace: false, ctx, owner, tabView);
    }

    private static void AppendTattooSlotAssetSection(RectTransform host, string title, bool isFace, TargetContext ctx,
        NativeRaceMenuHost owner, VCharacterCreatorTab tabView)
    {
        var state = Plugin.ActiveState;
        var items = GetCustomDiskAssets(isFace ? CustomAssetCategory.FaceTattoo : CustomAssetCategory.BodyTattoo, ctx, state);
        items.AddRange(GetCustomDiskAssets(isFace ? CustomAssetCategory.FaceOverlay : CustomAssetCategory.BodyOverlay, ctx, state));
        if (items.Count == 0) return;

        var cur = TattooSlots.Get(state, isFace, TattooSlots.GetActive(isFace));
        string activeId = TattooSlots.IsOccupied(cur) ? cur.AssetId : null;

        NativeUIStyle.CreateSectionHeader(host, title);
        NativeUIStyle.CreateAssetTileGrid(host, items, activeId, entry =>
        {
            int slot = TattooSlots.GetActive(isFace);
            TattooSlots.AssignActive(ctx, Plugin.ActiveState, isFace, entry.Id);
            owner.ShowToast($"{(isFace ? "Face" : "Body")} layer {slot + 1}: {entry.DisplayName}", 1.4f);
            owner.RefreshVanillaExtension(tabView);
        });
    }

    // =========================================================================
    // TAB 5: SCULPT
    // =========================================================================
    public void BuildSculptTab(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner)
    {
        var sc = Plugin.Sculpt;
        string hk = Plugin.SculptModeHotkey?.Value.ToString().ToUpperInvariant() ?? "TAB";

        // Prominent Active Sculpt Mode toggle button (ZBrush workflow)
        var modeRow = NativeUIStyle.CreateFixedRow(host, 34f, 6f);
        string modeLabel = owner.IsActiveSculptMode
            ? $"EXIT SCULPT MODE  [{hk}]"
            : $"ENTER SCULPT MODE  [{hk}]";
        NativeUIStyle.CreateButton("ToggleSculptMode", modeRow.transform, modeLabel, () =>
        {
            owner.ToggleActiveSculptMode();
        }, 34f, 14.5f, selected: true, uppercase: true);

        NativeUIStyle.CreateText("ZBrushHint", host,
            "LMB Sculpt | Alt+LMB Invert | Shift+LMB Smooth | Ctrl+LMB Mask | B Brushes | X Symmetry | S+RMB Size",
            11.5f, NativeUIStyle.TextMuted, TextAlignmentOptions.Center);

        NativeUIStyle.CreateSectionHeader(host, "Sculpt Brushes",
            "Undo", () => { sc.Undo(); owner.RebuildCustomTabContent(); },
            "Reset", () => { sc.ResetSculpt(); owner.RebuildCustomTabContent(); owner.ShowToast("Reset sculpt edits"); });

        string meshStatTxt = sc.BodyVertexCount > 0
            ? $"Head: {sc.ActiveVertexCount} verts | Body: {sc.BodyVertexCount} verts  ({sc.ModifiedVertexCount} sculpted, {sc.UndoCount} undo)"
            : $"Head Mesh: {sc.ActiveVertexCount} vertices  ({sc.ModifiedVertexCount} sculpted, {sc.UndoCount} undo)";
        NativeUIStyle.CreateText("MeshStats", host, meshStatTxt, 12.5f, NativeUIStyle.TextMuted);

        var targetRow = NativeUIStyle.CreateFixedRow(host, 28f, 5f);
        void AddTargetBtn(string label, SculptTargetMode mode)
        {
            NativeUIStyle.CreateButton("Tgt_" + mode, targetRow.transform, label, () =>
            {
                sc.TargetMode = mode;
                owner.RebuildCustomTabContent();
                owner.ShowToast($"Sculpt Target: {label}", 1.1f);
            }, 28f, 12.5f, selected: sc.TargetMode == mode);
        }
        AddTargetBtn("Both (Head + Body)", SculptTargetMode.Both);
        AddTargetBtn("Head Only", SculptTargetMode.HeadOnly);
        AddTargetBtn("Body Only", SculptTargetMode.BodyOnly);

        var r1 = NativeUIStyle.CreateFixedRow(host, 30f, 5f);
        AddBrushBtn(r1.transform, "Inflate", SculptBrushType.Inflate, owner);
        AddBrushBtn(r1.transform, "Deflate", SculptBrushType.Deflate, owner);
        AddBrushBtn(r1.transform, "Smooth", SculptBrushType.Smooth, owner);
        AddBrushBtn(r1.transform, "Move", SculptBrushType.Move, owner);

        var r2 = NativeUIStyle.CreateFixedRow(host, 30f, 5f);
        AddBrushBtn(r2.transform, "Pinch", SculptBrushType.Pinch, owner);
        AddBrushBtn(r2.transform, "Flatten", SculptBrushType.Flatten, owner);
        AddBrushBtn(r2.transform, "Mask +", SculptBrushType.MaskAdd, owner);
        AddBrushBtn(r2.transform, "Mask -", SculptBrushType.MaskSubtract, owner);

        NativeUIStyle.CreateSectionHeader(host, "Brush Settings");
        NativeUIStyle.CreateSliderRow(host, "Brush Radius", 0.005f, 0.20f, sc.BrushRadius, 0.035f, v => sc.BrushRadius = v, false, "F3");
        NativeUIStyle.CreateSliderRow(host, "Brush Strength", 0.001f, 0.04f, sc.BrushStrength, Engines.SculptEngine.DefaultBrushStrength(sc.ActiveBrush), v => sc.BrushStrength = v, false, "F3");

        NativeUIStyle.CreateCycleRow(host, "X-Axis Symmetry", new[] { "Off", "On" }, sc.SymmetryX ? 1 : 0, i => sc.SymmetryX = i == 1);
        NativeUIStyle.CreateCycleRow(host, "Lock Neck Seam", new[] { "Off", "On" }, sc.LockNeckSeam ? 1 : 0, i => sc.LockNeckSeam = i == 1);
        NativeUIStyle.CreateCycleRow(host, "Live Normals", new[] { "Off", "On" }, sc.RecalculateNormals ? 1 : 0, i => sc.RecalculateNormals = i == 1);
        NativeUIStyle.CreateCycleRow(host, "Wireframe Overlay", new[] { "Off", "On" }, sc.ShowWireframe ? 1 : 0, i => sc.ShowWireframe = i == 1);
        NativeUIStyle.CreateCycleRow(host, "Show Mask", new[] { "Off", "On" }, sc.ShowMask ? 1 : 0, i => sc.ShowMask = i == 1);

        var maskRow = NativeUIStyle.CreateFixedRow(host, 28f, 6f);
        NativeUIStyle.CreateButton("RedoBtn", maskRow.transform, $"Redo ({sc.RedoCount})", () => { sc.Redo(); owner.RebuildCustomTabContent(); }, 28f, 13.5f);
        NativeUIStyle.CreateButton("ClrMaskBtn", maskRow.transform, "Clear Mask", () => { sc.ClearMask(); owner.ShowToast("Cleared sculpt mask"); }, 28f, 13.5f);
        NativeUIStyle.CreateButton("InvMaskBtn", maskRow.transform, "Invert Mask", () => { sc.InvertMask(); owner.ShowToast("Inverted sculpt mask"); }, 28f, 13.5f);

        // Collapsible Mesh File (remembers expanded state)
        var objBody = CreateSubContainer(host, "HeadObjBody");
        NativeUIStyle.CreateCollapsibleHeader(host, "Mesh File (.OBJ Export / Import)", objBody.gameObject, IsExpanded("sculpt_obj"), v => SetExpanded("sculpt_obj", v));
        objBody.SetAsLastSibling();

        var expRow = NativeUIStyle.CreateFixedRow(objBody, 28f, 6f, forceExpandWidth: false);
        NativeUIStyle.CreateInputField(expRow.transform, "Filename...", _sculptExportName, v => _sculptExportName = v, 28f);
        var expBtn = NativeUIStyle.CreateButton("ExpObj", expRow.transform, "Export .OBJ", () =>
        {
            string safe = Persistence.PresetManager.SanitizeName(_sculptExportName);
            if (string.IsNullOrEmpty(safe)) safe = "HeadExport";
            string path = Path.Combine(Plugin.Presets.SculptsDir, safe + ".obj");
            owner.ShowToast(sc.ExportActiveHeadObj(path) ? $"Exported {safe}.obj" : "Bind head mesh first");
            owner.RebuildCustomTabContent();
        }, 28f, 13.5f, selected: true);
        expBtn.GetComponent<LayoutElement>().minWidth = 104f;
        expBtn.GetComponent<LayoutElement>().preferredWidth = 104f;

        foreach (string objPath in Plugin.Presets.ListSculptObjs())
        {
            string p = objPath;
            NativeUIStyle.CreateButton("Imp_" + Path.GetFileName(p), objBody, "Import: " + Path.GetFileName(p), () =>
            {
                try
                {
                    if (!File.Exists(p))
                    {
                        owner.ShowToast("OBJ file no longer exists on disk");
                        owner.RebuildCustomTabContent();
                        return;
                    }
                    sc.ImportHeadObj(p, out string msg);
                    owner.ShowToast(msg);
                    owner.RebuildCustomTabContent();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[Sculpt] OBJ import failed ({p}): {ex.Message}");
                    owner.ShowToast("OBJ import failed: " + ex.Message);
                }
            }, 26f, 13f);
        }
    }

    private static void AddBrushBtn(Transform parent, string label, SculptBrushType brush, NativeRaceMenuHost owner)
    {
        NativeUIStyle.CreateButton("Br_" + brush, parent, label, () =>
        {
            Plugin.Sculpt.ActiveBrush = brush;
            owner.RebuildCustomTabContent();
        }, 30f, 13f, selected: Plugin.Sculpt.ActiveBrush == brush);
    }

    // =========================================================================
    // TAB 6: PRESETS
    // =========================================================================
    public void BuildPresetsTab(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner)
    {
        // ---- Save: Face / Body scope selector + name + one-click save (no new Full presets) ----
        NativeUIStyle.CreateSectionHeader(host, "Save Preset");
        if (_presetSaveScope == PresetScope.Full)
            _presetSaveScope = PresetScope.Face;

        var scopeRow = NativeUIStyle.CreateFixedRow(host, 26f, 5f);
        foreach (var sc in new[] { PresetScope.Face, PresetScope.Body })
        {
            var scope = sc;
            NativeUIStyle.CreateButton("SaveScope_" + scope, scopeRow.transform, ScopeLabel(scope), () =>
            {
                if (_presetSaveScope == scope) return;
                _presetSaveScope = scope;
                owner.RebuildCustomTabContent();
            }, 26f, 13f, selected: _presetSaveScope == scope);
        }

        var saveRow = NativeUIStyle.CreateFixedRow(host, 28f, 6f, forceExpandWidth: false);
        NativeUIStyle.CreateInputField(saveRow.transform, "Preset name...", _presetNameInput, v => _presetNameInput = v, 28f);
        string saveLabel = "Save " + ScopeLabel(_presetSaveScope);
        var saveBtn = NativeUIStyle.CreateButton("SavePreset", saveRow.transform, saveLabel, () =>
        {
            var cur = Plugin.ActiveState; // always reads live ActiveState
            var scope = _presetSaveScope;
            Plugin.Applier.CaptureVanillaSelections(ctx, cur);
            Plugin.Sculpt.SyncDeltasToActiveState();
            if (scope != PresetScope.Body)
                Plugin.Morphs.CaptureAllForPreset(ctx, cur);
            if (Plugin.Presets.SavePreset(_presetNameInput, cur, scope, out string savedPath))
            {
                string savedName = Path.GetFileNameWithoutExtension(savedPath ?? "");
                if (savedName.EndsWith(".rmpreset", StringComparison.OrdinalIgnoreCase))
                    savedName = savedName.Substring(0, savedName.Length - ".rmpreset".Length);
                if (string.IsNullOrEmpty(savedName)) savedName = Persistence.PresetManager.SanitizeName(_presetNameInput);
                owner.ShowToast($"Saved {ScopeLabel(scope).ToLowerInvariant()} preset '{savedName}'");
                owner.RebuildCustomTabContent();
            }
            else
            {
                owner.ShowToast("Save failed - see BepInEx log");
            }
        }, 28f, 13.5f, selected: true);
        saveBtn.GetComponent<LayoutElement>().minWidth = 96f;
        saveBtn.GetComponent<LayoutElement>().preferredWidth = 96f;

        NativeUIStyle.CreateText("SaveScopeHint", host, ScopeHint(_presetSaveScope), 12f, NativeUIStyle.TextMuted);

        // ---- Saved presets: filter bar + rows ----
        var presets = Plugin.Presets.ListPresets();
        NativeUIStyle.CreateSectionHeader(host, $"Saved Presets ({presets.Count})", "Reset All", () =>
        {
            ResetAllCustomizationsAsync(ctx, owner).Forget();
        });

        int CountOf(PresetScope sc) { int n = 0; foreach (var p in presets) if (p.Scope == sc) n++; return n; }
        int legacyCount = CountOf(PresetScope.Full);
        // No "All" tab: the list always shows one kind (Face by default; Legacy only while old full presets exist)
        if (!_presetListFilter.HasValue || (_presetListFilter == PresetScope.Full && legacyCount == 0))
            _presetListFilter = PresetScope.Face;

        var filterRow = NativeUIStyle.CreateFixedRow(host, 26f, 5f);
        void AddFilter(string label, PresetScope? filter, int count)
        {
            NativeUIStyle.CreateButton("Filter_" + label, filterRow.transform, $"{label} ({count})", () =>
            {
                if (_presetListFilter == filter) return;
                _presetListFilter = filter;
                owner.RebuildCustomTabContent();
            }, 26f, 13f, selected: _presetListFilter == filter);
        }
        AddFilter("Face", PresetScope.Face, CountOf(PresetScope.Face));
        AddFilter("Body", PresetScope.Body, CountOf(PresetScope.Body));
        if (legacyCount > 0)
            AddFilter("Legacy", PresetScope.Full, legacyCount);

        var shown = _presetListFilter.HasValue ? presets.Where(p => p.Scope == _presetListFilter.Value).ToList() : presets;
        if (shown.Count == 0)
        {
            string empty = presets.Count == 0
                ? "No presets saved yet. Stored in BepInEx/plugins/RacemenuAvalon/Presets/"
                : $"No {ScopeLabel(_presetListFilter ?? PresetScope.Face)} presets saved yet.";
            NativeUIStyle.CreateText("NoPresets", host, empty, 13f, NativeUIStyle.TextMuted, TextAlignmentOptions.Center);
        }
        else
        {
            foreach (var p in shown)
                BuildPresetRow(host, ctx, owner, p);
        }

        // Collapsible Options (remembers expanded state, non-truncating option labels)
        var optBody = CreateSubContainer(host, "PresetOptionsBody");
        NativeUIStyle.CreateCollapsibleHeader(host, "RaceMenu Options", optBody.gameObject, IsExpanded("preset_opts"), v => SetExpanded("preset_opts", v));
        optBody.SetAsLastSibling();

        string extLabel = $"Extended (x{Plugin.SliderMultiplier.Value:F1})";
        NativeUIStyle.CreateCycleRow(optBody, "Slider Range", new[] { "Normal", extLabel }, _extendedRange ? 1 : 0, i =>
        {
            _extendedRange = (i == 1);
            owner.ShowToast(_extendedRange ? $"Extended slider range ({extLabel})" : "Normal slider range");
        });

        NativeUIStyle.CreateCycleRow(optBody, "Cross-Gender Parts", new[] { "Off", "On" }, Plugin.ActiveState.Assets.AllowCrossGender ? 1 : 0, i =>
        {
            Plugin.ActiveState.Assets.AllowCrossGender = (i == 1);
            owner.ShowToast(Plugin.ActiveState.Assets.AllowCrossGender ? "Cross-gender hairs & beards unlocked" : "Standard gender filter");
        });

        NativeUIStyle.CreateButton("RescanBtn", optBody, "Rescan Mod Assets & Packs Folders", () =>
        {
            Plugin.Assets.RescanAndReapplyAsync(Plugin.Target, Plugin.ActiveState).Forget();
            owner.ShowToast("Rescanned Assets/ and Packs/ folders");
        }, 28f, 13.5f);
    }

    private static string ScopeLabel(PresetScope scope) => scope switch
    {
        PresetScope.Face => "Face",
        PresetScope.Body => "Body",
        _ => "Full"
    };

    private static string ScopeHint(PresetScope scope) => scope switch
    {
        PresetScope.Face => "Face only: head shape & sliders, head sculpt, hair, beard, eyes, brows, face paint.",
        PresetScope.Body => "Body only: height, fat, muscles, body sculpt & bones, skin tone, body tattoo.",
        _ => "Everything: face, body, hair, colors, overlays, sculpts and bones."
    };

    /// <summary>
    /// One saved preset: [scope badge] name over a muted content line, then its load buttons and delete.
    /// Full presets get Load + compact Face / Body (load just that half of any full preset); Face / Body presets get a
    /// single "Load Face" / "Load Body" that never touches the other half.
    /// </summary>
    private void BuildPresetRow(RectTransform host, TargetContext ctx, NativeRaceMenuHost owner, Persistence.PresetSummary preset)
    {
        var row = NativeUIStyle.CreateFixedRow(host, 38f, 5f, forceExpandWidth: false);

        // Preset name (the old two-line name block collapsed to zero height inside the fixed row, so only the
        // [Face] / [Full] badge stayed visible)
        var nameTxt = NativeUIStyle.CreateText("Name", row.transform, preset.Name, 14f, NativeUIStyle.TextPrimary,
            TextAlignmentOptions.MidlineLeft);
        var nameLe = nameTxt.gameObject.AddComponent<LayoutElement>();
        nameLe.minWidth = 60f;
        nameLe.flexibleWidth = 1f;
        nameLe.preferredHeight = 22f;

        void AddLoad(string label, PresetScope loadScope, float width, bool primary)
        {
            var b = NativeUIStyle.CreateButton($"Load{loadScope}_" + preset.Name, row.transform, label,
                () => LoadPresetAs(ctx, owner, preset, loadScope), 26f, 13f, selected: primary);
            var le = b.GetComponent<LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.flexibleWidth = 0f;
        }

        switch (preset.Scope)
        {
            case PresetScope.Face:
                AddLoad("Load Face", PresetScope.Face, 86f, true);
                break;
            case PresetScope.Body:
                AddLoad("Load Body", PresetScope.Body, 86f, true);
                break;
            default:
                AddLoad("Load", PresetScope.Full, 52f, true);
                AddLoad("Face", PresetScope.Face, 44f, false);
                AddLoad("Body", PresetScope.Body, 44f, false);
                break;
        }

        // Q6 + N8: Two-click confirmation ("Delete?" for 2.5 seconds — re-arms if expired!)
        bool isArmed = _armedDeletePresetPath == preset.FilePath && Time.unscaledTime < _armedDeleteExpiresAt;
        if (isArmed)
        {
            var confirmB = NativeUIStyle.CreateButton("ConfirmDel_" + preset.Name, row.transform, "Delete?", () =>
            {
                if (Time.unscaledTime >= _armedDeleteExpiresAt)
                {
                    _armedDeleteExpiresAt = Time.unscaledTime + 2.5f;
                    owner.ShowToast("Confirmation expired - click again to delete");
                    owner.RebuildCustomTabContent();
                    return;
                }
                _armedDeletePresetPath = null;
                Plugin.Presets.DeletePreset(preset.FilePath);
                owner.ShowToast($"Deleted '{preset.Name}'");
                owner.RebuildCustomTabContent();
            }, 26f, 12f, selected: true);
            confirmB.GetComponent<LayoutElement>().minWidth = 64f;
            confirmB.GetComponent<LayoutElement>().preferredWidth = 64f;
        }
        else
        {
            NativeUIStyle.CreateIconButton("Del_" + preset.Name, row.transform, NativeIcons.CloseX, () =>
            {
                _armedDeletePresetPath = preset.FilePath;
                _armedDeleteExpiresAt = Time.unscaledTime + 2.5f;
                owner.RebuildCustomTabContent();
            }, 22f);
        }
    }

    /// <summary>
    /// Loads <paramref name="preset"/> as <paramref name="loadScope"/> (Hero creator and NPC Editor alike). A Face / Body
    /// file only holds its own half, so it is always loaded as that half and can never wipe the other one.
    /// </summary>
    private static void LoadPresetAs(TargetContext ctx, NativeRaceMenuHost owner, Persistence.PresetSummary preset, PresetScope loadScope)
    {
        var loaded = Plugin.Presets.LoadPreset(preset.FilePath);
        if (loaded == null)
        {
            owner.ShowToast($"Could not read '{preset.Name}' - see BepInEx log");
            owner.RebuildCustomTabContent();
            return;
        }
        if (loaded.Scope != PresetScope.Full) loadScope = loaded.Scope;

        // Scoped loads keep the live gender: flag head/hair indices or sculpts saved on the other gender's meshes.
        var cc = ctx?.ActiveCreator;
        bool otherGender = loadScope != PresetScope.Full && cc != null && !cc.HasBeenDiscarded &&
                           loaded.Vanilla != null && loaded.Vanilla.Captured && loaded.Vanilla.Gender >= 0 &&
                           loaded.Vanilla.Gender != cc.GetGenderIndex();

        Plugin.Applier.ApplyPresetScopeAsync(ctx, loaded, loadScope).Forget();

        string what = loadScope switch
        {
            PresetScope.Face => "face of ",
            PresetScope.Body => "body of ",
            _ => ""
        };
        owner.ShowToast($"Loaded {what}'{preset.Name}'" + (otherGender ? " (saved on the other gender)" : ""));
        owner.RebuildCustomTabContent(); // rebuild immediately so Save/UI reflect loaded state
    }

    // =========================================================================
    // HELPERS
    // =========================================================================
    private float GetMorphLimit() => _extendedRange ? Mathf.Max(1f, Plugin.SliderMultiplier.Value) : 1f;

    private static void ClearChildren(RectTransform rt)
    {
        if (rt == null) return;
        for (int c = rt.childCount - 1; c >= 0; c--)
            UnityEngine.Object.DestroyImmediate(rt.GetChild(c).gameObject);
    }

    private static RectTransform CreateSubContainer(Transform parent, string name)
    {
        var rt = NativeUIStyle.CreateRect(name, parent);
        var vlg = rt.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(4, 0, 2, 4);
        vlg.spacing = 4f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;
        var csf = rt.gameObject.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return rt;
    }

    private static List<AssetEntry> GetCustomDiskAssets(CustomAssetCategory cat, TargetContext ctx, RaceMenuState state, bool includeCrossGenderVanilla = false)
    {
        bool allowCross = state?.Assets?.AllowCrossGender ?? false;
        var all = Plugin.Assets.GetAssets(cat, ctx.CurrentGender, allowCrossGender: true);
        var list = new List<AssetEntry>();
        foreach (var e in all)
        {
            if (e.Source != AssetSourceKind.VanillaTemplate)
            {
                if (allowCross || e.GenderFilter == Gender.None || e.GenderFilter == ctx.CurrentGender)
                    list.Add(e);
            }
            else if (includeCrossGenderVanilla && !ctx.IsNpc && e.GenderFilter != Gender.None && e.GenderFilter != ctx.CurrentGender)
            {
                list.Add(e);
            }
        }
        return list;
    }

    private static void AppendCustomAssetSection(
        RectTransform host, string headerTitle, CustomAssetCategory cat, string activeId,
        TargetContext ctx, NativeRaceMenuHost owner, VCharacterCreatorTab tabView,
        bool includeCrossGenderVanilla = false)
    {
        var items = GetCustomDiskAssets(cat, ctx, Plugin.ActiveState, includeCrossGenderVanilla);
        if (items.Count == 0) return;

        bool customActive = !string.IsNullOrEmpty(activeId) && items.Any(e => string.Equals(e.Id, activeId, StringComparison.OrdinalIgnoreCase));
        async UniTaskVoid RemoveAsync()
        {
            await Plugin.Assets.RemoveCustomAsync(ctx, Plugin.ActiveState, cat);
            owner.ShowToast("Restored the vanilla selection");
            owner.RefreshVanillaExtension(tabView);
        }
        async UniTaskVoid ApplyAsync(AssetEntry entry)
        {
            await Plugin.Assets.ApplyAssetAsync(ctx, Plugin.ActiveState, entry);
            owner.RefreshVanillaExtension(tabView);
        }

        NativeUIStyle.CreateSectionHeader(host, headerTitle);
        NativeUIStyle.CreateAssetTileGrid(host, items, activeId, entry =>
        {
            // Clicking the active tile again removes it (back to the vanilla part)
            if (string.Equals(Plugin.Assets.GetActiveId(Plugin.ActiveState, cat), entry.Id, StringComparison.OrdinalIgnoreCase))
            {
                RemoveAsync().Forget();
                return;
            }
            owner.ShowToast($"Applied {entry.DisplayName}");
            ApplyAsync(entry).Forget();
        }, onVanilla: customActive ? () => RemoveAsync().Forget() : (Action)null);
    }

    private static async UniTaskVoid ResetAllCustomizationsAsync(TargetContext ctx, NativeRaceMenuHost owner)
    {
        try
        {
            var cur = Plugin.ActiveState;
            var prevColors = cur.Colors?.Clone();
            var prevAssets = cur.Assets?.Clone();

            cur.ResetToDefaults();

            // Remove any equipped custom assets so vanilla hair/beard/eyes/skin/tattoos return immediately
            if (prevAssets != null && ctx != null && ctx.IsValid)
            {
                if (!string.IsNullOrEmpty(prevAssets.HairAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.Hair);
                if (!string.IsNullOrEmpty(prevAssets.BeardAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.Beard);
                if (!string.IsNullOrEmpty(prevAssets.EyeTextureId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.Eyes);
                if (!string.IsNullOrEmpty(prevAssets.EyebrowAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.Eyebrows);
                if (!string.IsNullOrEmpty(prevAssets.FaceSkinAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.FaceSkin);
                if (!string.IsNullOrEmpty(prevAssets.BodySkinAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.BodySkin);
                if (!string.IsNullOrEmpty(prevAssets.FaceTattooAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.FaceTattoo);
                if (!string.IsNullOrEmpty(prevAssets.BodyTattooAssetId)) await Plugin.Assets.RemoveCustomAsync(ctx, cur, CustomAssetCategory.BodyTattoo);
                ctx.Refresh();
            }

            Plugin.Bones.ResetAll(cur);
            // Clear BOTH head and body sculpt deltas unconditionally regardless of active Sculpt TargetMode
            Plugin.Sculpt.ClearAllSculptsForVanillaReset();
            Plugin.Morphs.ResetCategory(ctx, cur, MorphCategory.All);
            Plugin.BodyMorphs.ForceRestoreBase(ctx);
            Plugin.FaceMorphs.ResetAll(ctx, cur);
            // Tattoo slots are gone: point the creator's tattoo index at "None" first, so releasing the composite does
            // not bring a vanilla tattoo back
            TattooSlots.SetActive(true, 0);
            TattooSlots.SetActive(false, 0);
            TattooSlots.SyncCreatorIndices(ctx, cur);
            Plugin.Overlays.ApplyAll(ctx, cur);
            GeneralUndoHistory.RevertDisabledColors(ctx, prevColors, cur.Colors);
            Plugin.Colors.RevertEyeColor(ctx);
            Plugin.Colors.ApplyEyeShaderParams(ctx, cur.Colors, forceApply: true);

            // NPC Editor: "Reset All" also puts the NPC's ORIGINAL vanilla look back on the studio (hair, face skin, head
            // shape, skin / eye colors, prefab-baked textures). Clearing only the RaceMenu deltas would leave a loaded
            // preset's vanilla hair / face skin / head shape on the NPC.
            var cc = ctx?.ActiveCreator;
            bool npcStudio = cc != null && !cc.HasBeenDiscarded && Plugin.NpcAddon != null && Plugin.NpcAddon.IsNpcCreator(cc);
            if (npcStudio)
            {
                await Plugin.NpcAddon.ResetStudioToOriginalAsync(cc);
                ctx.Refresh();
                if (ctx.IsValid)
                {
                    Plugin.Morphs.ApplyAll(ctx, Plugin.ActiveState);
                    Plugin.Assets.NotifyHeadShapeChanged(ctx);
                }
            }

            owner.RebuildCustomTabContent();
            owner.ShowToast(npcStudio ? "Restored this NPC's original look" : "Reset all RaceMenu customizations");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[NativePanels] ResetAll failed: {ex.Message}");
            owner.ShowToast("Reset failed: " + ex.Message);
        }
    }
}
