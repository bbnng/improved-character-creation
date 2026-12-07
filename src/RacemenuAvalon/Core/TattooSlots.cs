using System;
using System.Collections.Generic;
using Awaken.TG.Assets;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Heroes.CharacterCreators;
using RacemenuAvalon.Engines;
using UnityEngine;

namespace RacemenuAvalon.Core;

/// <summary>
/// The 10 fixed Tattoo &amp; Overlay slots per zone (Face / Body), stored as <see cref="OverlayLayer"/>s with a
/// <see cref="OverlayLayer.SlotIndex"/> in <see cref="RaceMenuState.FaceOverlays"/> / <see cref="RaceMenuState.BodyOverlays"/>.
///
/// Ownership model: while a zone has at least one occupied slot, <see cref="OverlayEngine"/> owns that zone's
/// <c>_TattooMaskMap</c> completely (every slot, vanilla ones included, is composited by it) and the vanilla
/// <see cref="TattooFeature"/> of that zone is kept from writing the material (see the ApplyModifications prefix).
/// A zone with no occupied slot is left to vanilla.
///
/// The Character Creator's own face/body tattoo index is kept in sync with the ACTIVE slot (its vanilla tattoo, or 0):
/// that drives the vanilla grid highlight, gives a save made with this mod a sensible vanilla fallback, and keeps the
/// invariant "zone empty => vanilla index 0" so an empty zone never shows a stale vanilla tattoo.
/// </summary>
public static class TattooSlots
{
    public const int SlotCount = 10;
    public static readonly Color FallbackInk = new Color(0.14f, 0.12f, 0.11f, 1f);

    private const string VanillaFacePrefix = "vanilla:face_tattoo:";
    private const string VanillaBodyPrefix = "vanilla:body_tattoo:";
    private const string RefPrefix = "tattooref:";

    // ------------------------------------------------------------------ UI state (shared by hero creator & NPC studio)
    private static int _activeFace, _activeBody;

    public static int GetActive(bool isFace) => isFace ? _activeFace : _activeBody;

    public static void SetActive(bool isFace, int slot)
    {
        slot = Mathf.Clamp(slot, 0, SlotCount - 1);
        if (isFace) _activeFace = slot; else _activeBody = slot;
    }

    /// <summary>True while the vanilla creator grid is handling a real tile click (CCGridSelectOption.Select). Frame-stamped
    /// so a click that threw before the postfix can never make a later programmatic index change look like a click.</summary>
    internal static bool GridClickActive
    {
        get => _gridClickFrame >= 0 && _gridClickFrame == Time.frameCount;
        set => _gridClickFrame = value ? Time.frameCount : -1;
    }
    private static int _gridClickFrame = -1;

    /// <summary>True while we call CharacterCreator.SetFace/BodyTattooIndex ourselves (highlight sync).</summary>
    internal static bool PassThrough;

    // ------------------------------------------------------------------ asset ids
    public static string VanillaId(bool isFace, int index) => (isFace ? VanillaFacePrefix : VanillaBodyPrefix) + index;

    /// <summary>Parses <c>vanilla:face_tattoo:N</c> / <c>vanilla:body_tattoo:N</c> (and the asset registry's
    /// <c>vanilla:FaceTattoo:None:N</c> form).</summary>
    public static bool TryParseVanilla(string id, out bool isFace, out int index)
    {
        isFace = false;
        index = -1;
        if (string.IsNullOrEmpty(id) || !id.StartsWith("vanilla:", StringComparison.OrdinalIgnoreCase)) return false;
        string rest;
        if (id.StartsWith(VanillaFacePrefix, StringComparison.OrdinalIgnoreCase)) { isFace = true; rest = id.Substring(VanillaFacePrefix.Length); }
        else if (id.StartsWith(VanillaBodyPrefix, StringComparison.OrdinalIgnoreCase)) { rest = id.Substring(VanillaBodyPrefix.Length); }
        else
        {
            var parts = id.Split(':');
            if (parts.Length < 4) return false;
            if (string.Equals(parts[1], nameof(CustomAssetCategory.FaceTattoo), StringComparison.OrdinalIgnoreCase)) isFace = true;
            else if (!string.Equals(parts[1], nameof(CustomAssetCategory.BodyTattoo), StringComparison.OrdinalIgnoreCase)) return false;
            rest = parts[parts.Length - 1];
        }
        return int.TryParse(rest, out index) && index >= 0;
    }

    /// <summary>A character's own tattoo that is not one of the creator's (NPC templates): its texture addresses.</summary>
    public static string RefId(bool isFace, ARAssetReference map, ARAssetReference normal) =>
        RefPrefix + (isFace ? "face" : "body") + "|" + (map?.Address ?? "") + "|" + (map?.SubObjectName ?? "") + "|" +
        (normal != null && normal.IsSet ? normal.Address ?? "" : "") + "|" + (normal != null && normal.IsSet ? normal.SubObjectName ?? "" : "");

    public static bool TryParseRef(string id, out bool isFace, out string address, out string sub, out string normalAddress, out string normalSub)
    {
        isFace = false;
        address = sub = normalAddress = normalSub = null;
        if (string.IsNullOrEmpty(id) || !id.StartsWith(RefPrefix, StringComparison.Ordinal)) return false;
        var p = id.Substring(RefPrefix.Length).Split('|');
        if (p.Length < 3 || string.IsNullOrEmpty(p[1])) return false;
        isFace = p[0] == "face";
        address = p[1];
        sub = string.IsNullOrEmpty(p[2]) ? null : p[2];
        if (p.Length >= 5 && !string.IsNullOrEmpty(p[3]))
        {
            normalAddress = p[3];
            normalSub = string.IsNullOrEmpty(p[4]) ? null : p[4];
        }
        return true;
    }

    /// <summary>Vanilla creator tattoo or a character's own game tattoo (loaded through Addressables, not from disk).</summary>
    public static bool IsGameTattooId(string id) =>
        TryParseVanilla(id, out _, out _) || (id != null && id.StartsWith(RefPrefix, StringComparison.Ordinal));

    // ------------------------------------------------------------------ slot access
    public static List<OverlayLayer> Zone(RaceMenuState s, bool isFace) => s == null ? null : (isFace ? s.FaceOverlays : s.BodyOverlays);

    public static bool IsOccupied(OverlayLayer l) => l != null && l.SlotIndex >= 0 && !string.IsNullOrEmpty(l.AssetId);

    public static OverlayLayer Get(RaceMenuState s, bool isFace, int slot)
    {
        var zone = Zone(s, isFace);
        if (zone == null) return null;
        for (int i = 0; i < zone.Count; i++)
            if (zone[i] != null && zone[i].SlotIndex == slot) return zone[i];
        return null;
    }

    public static bool HasAny(RaceMenuState s, bool isFace)
    {
        var zone = Zone(s, isFace);
        if (zone == null) return false;
        for (int i = 0; i < zone.Count; i++)
            if (IsOccupied(zone[i])) return true;
        return false;
    }

    /// <summary>
    /// Puts <paramref name="assetId"/> into <paramref name="slot"/>. A slot that already holds a layer keeps its colour,
    /// glow and transform (so comparing tattoos in one slot keeps its placement); a new one starts with <paramref name="defaultInk"/>.
    /// </summary>
    public static OverlayLayer Assign(RaceMenuState s, bool isFace, int slot, string assetId, Color defaultInk)
    {
        var zone = Zone(s, isFace);
        if (zone == null || slot < 0 || slot >= SlotCount || string.IsNullOrEmpty(assetId)) return null;
        var l = Get(s, isFace, slot);
        if (l == null)
        {
            defaultInk.a = 1f;
            l = new OverlayLayer { SlotIndex = slot, Color = defaultInk };
            zone.Add(l);
            SortZone(zone);
        }
        l.AssetId = assetId;
        l.Enabled = true;
        return l;
    }

    public static bool Clear(RaceMenuState s, bool isFace, int slot)
    {
        var zone = Zone(s, isFace);
        if (zone == null) return false;
        return zone.RemoveAll(l => l != null && l.SlotIndex == slot) > 0;
    }

    private static void SortZone(List<OverlayLayer> zone) => zone.Sort((a, b) => (a?.SlotIndex ?? 99).CompareTo(b?.SlotIndex ?? 99));

    private static int FirstFree(List<OverlayLayer> zone)
    {
        for (int s = 0; s < SlotCount; s++)
        {
            bool used = false;
            for (int i = 0; i < zone.Count; i++)
                if (zone[i] != null && zone[i].SlotIndex == s) { used = true; break; }
            if (!used) return s;
        }
        return -1;
    }

    // ------------------------------------------------------------------ colours & names
    /// <summary>The creator's tattoo colour for this zone (vanilla's default ink), or the stock dark ink.</summary>
    public static Color DefaultInk(TargetContext ctx, bool isFace)
    {
        try
        {
            var cc = ctx?.ActiveCreator;
            var tpl = cc != null ? cc.Template : null;
            if (cc != null && tpl != null)
            {
                int idx = isFace ? cc.GetFaceTattooColorIndex() : cc.GetBodyTattooColorIndex();
                if (idx >= 0 && idx < tpl.TattooColorsCount)
                {
                    var c = RuntimeCompat.TattooColorAt(tpl, idx).tint;
                    c.a = 1f;
                    return c;
                }
            }
        }
        catch { }
        return FallbackInk;
    }

    private static bool TemplateAvailable()
    {
        try { return TargetContext.GetTemplate() != null; }
        catch { return false; }
    }

    private static Color? TemplateInk(VanillaCreatorSelection v, bool isFace)
    {
        if (v == null || !v.Captured) return null;
        int idx = isFace ? v.FaceTattooColor : v.BodyTattooColor;
        if (idx < 0) return null;
        try
        {
            var tpl = TargetContext.GetTemplate();
            if (tpl == null || idx >= tpl.TattooColorsCount) return null;
            var c = RuntimeCompat.TattooColorAt(tpl, idx).tint;
            c.a = 1f;
            return c;
        }
        catch { return null; }
    }

    /// <summary>Short display name of a slot's content (UI / toasts).</summary>
    public static string Describe(string assetId)
    {
        if (string.IsNullOrEmpty(assetId)) return "Empty";
        if (TryParseVanilla(assetId, out bool face, out int idx)) return $"{(face ? "Face" : "Body")} Tattoo {idx}";
        if (assetId.StartsWith(RefPrefix, StringComparison.Ordinal)) return "Original Tattoo";
        var e = Plugin.Assets?.FindById(assetId);
        return e != null ? e.DisplayName : "Missing Asset";
    }

    // ------------------------------------------------------------------ migration (old saves / presets / NPC profiles)
    /// <summary>
    /// Idempotent upgrade into the slot system, run by <see cref="RaceMenuState.Sanitize"/> (every co-save, preset and NPC
    /// profile load, and both sides of every scoped merge):
    /// 1) the legacy single tattoo (custom <c>Assets.Face/BodyTattooAssetId</c>, or the captured vanilla index when the zone
    ///    has no slot yet) becomes the lowest free slot, with its colour override (or vanilla colour) and glow;
    /// 2) overlay layers saved before slots existed (SlotIndex -1) take the next free slots in their old order.
    /// </summary>
    public static void Migrate(RaceMenuState s)
    {
        if (s == null) return;
        try
        {
            MigrateZone(s, isFace: true);
            MigrateZone(s, isFace: false);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"[TattooSlots] Migration failed: {ex.Message}");
        }
    }

    private static void MigrateZone(RaceMenuState s, bool isFace)
    {
        var zone = Zone(s, isFace);
        if (zone == null) return;
        zone.RemoveAll(l => l == null || string.IsNullOrEmpty(l.AssetId));

        var a = s.Assets;
        var v = s.Vanilla;
        var tc = isFace ? s.Colors?.FaceTattooColor : s.Colors?.BodyTattooColor;
        string legacyId = isFace ? a?.FaceTattooAssetId : a?.BodyTattooAssetId;
        bool hasPlaced = zone.Exists(l => l.SlotIndex >= 0);

        string tattooId = null;
        bool fromCustom = false;
        if (!string.IsNullOrEmpty(legacyId))
        {
            if (TryParseVanilla(legacyId, out bool vf, out int vi))
            {
                if (vf == isFace && vi > 0) tattooId = VanillaId(isFace, vi);
            }
            else
            {
                tattooId = legacyId;
                fromCustom = true;
            }
        }
        else if (!hasPlaced && v != null && v.Captured)
        {
            int vi = isFace ? v.FaceTattoo : v.BodyTattoo;
            if (vi > 0) tattooId = VanillaId(isFace, vi);
        }

        // The vanilla ink colour comes from the creator template: before the game has loaded it (an NPC profile read at
        // start-up) leave this zone in its legacy form - it is still drawn the old way - and migrate on a later call
        // (every Sanitize and OverlayEngine.ApplyAll runs this again).
        bool wantsTemplateInk = tattooId != null && !(tc != null && tc.Enabled) && v != null && v.Captured &&
                                (isFace ? v.FaceTattooColor : v.BodyTattooColor) >= 0;
        if (wantsTemplateInk && !TemplateAvailable()) return;

        if (tattooId != null && !zone.Exists(l => l.SlotIndex >= 0 && l.AssetId == tattooId))
        {
            int slot = FirstFree(zone);
            if (slot >= 0)
            {
                Color ink = tc != null && tc.Enabled ? (Color)tc.ColorC : TemplateInk(v, isFace) ?? FallbackInk;
                ink.a = 1f;
                zone.Add(new OverlayLayer
                {
                    SlotIndex = slot,
                    AssetId = tattooId,
                    Color = ink,
                    Emissive = tc != null && tc.Enabled ? tc.EmissiveC : 0f
                });
            }
        }

        if (!string.IsNullOrEmpty(legacyId) && a != null)
        {
            if (isFace) a.FaceTattooAssetId = ""; else a.BodyTattooAssetId = "";
            // The custom tattoo replaced the vanilla one: the creator index should not bring that vanilla tattoo back
            if (fromCustom && v != null && v.Captured)
            {
                if (isFace) v.FaceTattoo = 0; else v.BodyTattoo = 0;
            }
        }
        // Colour overrides now live on each slot
        if (tc != null && tc.Enabled) tc.Enabled = false;

        // Unslotted legacy overlays: next free slots, old order kept; layers beyond slot 10 are dropped
        for (int i = 0; i < zone.Count; i++)
        {
            var l = zone[i];
            if (l.SlotIndex >= 0) continue;
            int slot = FirstFree(zone);
            if (slot < 0)
            {
                Plugin.Log?.LogWarning($"[TattooSlots] Dropped legacy {(isFace ? "face" : "body")} overlay '{l.AssetId}' (all {SlotCount} slots in use).");
                zone.RemoveAt(i--);
                continue;
            }
            l.SlotIndex = slot;
        }
        SortZone(zone);
    }

    // ------------------------------------------------------------------ seeding from the live character (creator / NPC studio)
    private static System.Reflection.FieldInfo _fConfig;

    /// <summary>
    /// A zone with no slot yet but a vanilla tattoo on the character (preset, randomize, an old save, an NPC's own tattoo):
    /// put that tattoo into slot 1 so the slots always show what is really drawn. Only inside a Character Creator.
    /// </summary>
    public static bool EnsureSeeded(TargetContext ctx, RaceMenuState s, bool isFace)
    {
        if (s == null || ctx == null || !ctx.IsValid || ctx.ActiveCreator == null) return false;
        if (HasAny(s, isFace)) return false;
        TattooFeature feature = isFace ? ctx.Features?.FaceTattoo : ctx.Features?.BodyTattoo;
        if (feature == null) return false;
        if (!TryDescribeFeature(feature, isFace, out string id, out Color ink, out float glow)) return false;
        var zone = Zone(s, isFace);
        zone.RemoveAll(l => l == null || l.SlotIndex == 0);
        ink.a = 1f;
        zone.Add(new OverlayLayer { SlotIndex = 0, AssetId = id, Color = ink, Emissive = glow });
        SortZone(zone);
        Plugin.Log.LogInfo($"[TattooSlots] Seeded {(isFace ? "face" : "body")} slot 1 from the character's tattoo ({Describe(id)}).");
        return true;
    }

    private static bool TryDescribeFeature(TattooFeature feature, bool isFace, out string id, out Color ink, out float glow)
    {
        id = null;
        ink = FallbackInk;
        glow = 0f;
        try
        {
            _fConfig ??= RuntimeCompat.Field(typeof(TattooFeature), "_config");
            if (_fConfig == null) return false;
            var cfg = (TattooConfig)_fConfig.GetValue(feature);
            var map = isFace ? cfg.Face : cfg.Torso;
            if (map == null || !map.IsSet) return false;
            ink = cfg.colorC;
            glow = cfg.emissiveC;

            var tpl = TargetContext.GetTemplate();
            int count = tpl == null ? 0 : (isFace ? tpl.FaceTattooCount : tpl.BodyTattooCount);
            for (int i = 1; i < count; i++)
            {
                var data = isFace ? RuntimeCompat.FaceTattooAt(tpl, i).data : RuntimeCompat.BodyTattooAt(tpl, i).data;
                var r = data != null ? data.Tattoo : null;
                if (r != null && string.Equals(r.Address, map.Address, StringComparison.Ordinal) &&
                    string.Equals(r.SubObjectName ?? "", map.SubObjectName ?? "", StringComparison.Ordinal))
                {
                    id = VanillaId(isFace, i);
                    return true;
                }
            }
            id = RefId(isFace, map, isFace ? cfg.FaceNormal : cfg.TorsoNormal);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[TattooSlots] Could not read the character's tattoo: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ creator sync
    /// <summary>Creator tattoo index := the active slot's vanilla tattoo (0 for an empty / custom slot).</summary>
    public static void SyncCreatorIndex(TargetContext ctx, RaceMenuState s, bool isFace)
    {
        var cc = ctx?.ActiveCreator;
        if (cc == null || cc.HasBeenDiscarded || s == null) return;
        try
        {
            int want = 0;
            var l = Get(s, isFace, GetActive(isFace));
            if (IsOccupied(l) && TryParseVanilla(l.AssetId, out bool f, out int idx) && f == isFace) want = idx;
            var tpl = cc.Template;
            int count = tpl == null ? 0 : (isFace ? tpl.FaceTattooCount : tpl.BodyTattooCount);
            if (want >= count) want = 0;

            int cur = isFace ? cc.GetFaceTattooIndex() : cc.GetBodyTattooIndex();
            if (cur != want)
            {
                PassThrough = true;
                try
                {
                    if (isFace) cc.SetFaceTattooIndex(want);
                    else cc.SetBodyTattooIndex(want);
                }
                finally { PassThrough = false; }
            }

            // An emptied zone must not keep a tattoo the creator index doesn't know about (an NPC's own tattoo)
            if (want == 0 && !HasAny(s, isFace) && ctx.Features != null)
            {
                if (isFace) { if (ctx.Features.FaceTattoo != null) ctx.Features.FaceTattoo = null; }
                else if (ctx.Features.BodyTattoo != null) ctx.Features.BodyTattoo = null;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[TattooSlots] Creator sync failed: {ex.Message}");
        }
    }

    public static void SyncCreatorIndices(TargetContext ctx, RaceMenuState s)
    {
        SyncCreatorIndex(ctx, s, isFace: true);
        SyncCreatorIndex(ctx, s, isFace: false);
    }

    // ------------------------------------------------------------------ edits (UI + vanilla grid)
    /// <summary>Puts <paramref name="assetId"/> into the zone's active slot and re-composites. Other slots are untouched.</summary>
    public static void AssignActive(TargetContext ctx, RaceMenuState s, bool isFace, string assetId)
    {
        if (ctx == null || s == null || string.IsNullOrEmpty(assetId)) return;
        EnsureSeeded(ctx, s, isFace);
        Assign(s, isFace, GetActive(isFace), assetId, DefaultInk(ctx, isFace));
        SyncCreatorIndex(ctx, s, isFace);
        Plugin.Overlays.ApplyZone(ctx, Zone(s, isFace), isFace);
    }

    /// <summary>Empties one slot (the other 9 stay) and re-composites.</summary>
    public static void ClearSlot(TargetContext ctx, RaceMenuState s, bool isFace, int slot)
    {
        if (ctx == null || s == null) return;
        EnsureSeeded(ctx, s, isFace);
        Clear(s, isFace, slot);
        // Sync first: an emptied zone drops the vanilla feature before the composite is released (no flash of it)
        SyncCreatorIndex(ctx, s, isFace);
        Plugin.Overlays.ApplyZone(ctx, Zone(s, isFace), isFace);
    }

    /// <summary>
    /// A vanilla Face / Body Tattoo tile was clicked: assign it to the active slot (None = clear only the active slot).
    /// Returns true when the click was consumed (vanilla SetFace/BodyTattooIndex must not run).
    /// </summary>
    internal static bool HandleVanillaTileClick(CharacterCreator cc, bool isFace, int index)
    {
        if (!GridClickActive || PassThrough || cc == null) return false;
        GridClickActive = false;
        var ui = Plugin.NativeUI;
        if (ui == null || !ui.IsAttached) return false;
        try
        {
            var ctx = Plugin.Target;
            if (ctx == null || !ctx.Refresh() || ctx.ActiveCreator == null) return false;
            var s = Plugin.ActiveState;
            int slot = GetActive(isFace);
            if (index <= 0)
            {
                ClearSlot(ctx, s, isFace, slot);
                ui.ShowToast($"Cleared {(isFace ? "face" : "body")} layer {slot + 1}", 1.4f);
            }
            else
            {
                AssignActive(ctx, s, isFace, VanillaId(isFace, index));
                ui.ShowToast($"{(isFace ? "Face" : "Body")} layer {slot + 1}: {Describe(VanillaId(isFace, index))}", 1.4f);
            }
            ui.RefreshActiveVanillaTabIfOpen();
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[TattooSlots] Tile click failed: {ex}");
            return false;
        }
    }
}
