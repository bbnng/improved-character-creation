using System;
using System.Collections.Generic;
using Awaken.Kandra;
using Awaken.TG.Main.Character.Features;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// 10-slot Face &amp; Body Tattoo / Overlay compositor (RaceMenu IOverlayInterface equivalent) built on the skin shader's
/// own tattoo ink system (<c>TG/Character/RealSkin</c>: <c>_TattooMaskMap</c> R/G/B/A drive <c>_TattooColorA/B/C/D</c> +
/// <c>_TattooEmissiveA..D</c>, verified from the game's TattooFeature and its masks).
///
/// While a zone has any occupied slot this engine owns its mask slot completely: every slot (vanilla creator tattoos,
/// a character's own tattoo, custom disk tattoos and overlays) is drawn on the GPU - moved / scaled / rotated in UV space
/// over a cleared canvas, so nothing outside a quad is ever drawn (no edge smearing) - into one RenderTexture whose
/// R, G and B channels are three ink groups (A stays 1 with Channel D transparent, exactly like the game's masks).
/// Slots with the same ink + glow + blend mode share a channel; more than 3 distinct inks merge the closest groups.
/// Blend modes are resolved against the character's skin tone (Multiply darkens, Screen / Additive lighten).
/// The vanilla TattooFeature of an owned zone is kept off the material (HarmonyPatches ApplyModifications prefix).
/// Emptying a zone puts the slot back the way vanilla leaves it and releases the RenderTexture (no leaks).
/// </summary>
public sealed class OverlayEngine
{
    public const int MaxLayersPerZone = TattooSlots.SlotCount;
    private const int MinCompositeResolution = 1024;
    private const int MaxCompositeResolution = 2048;
    private const int InkChannels = 3; // R, G, B (Channel D / alpha stays 1 + transparent, as in every vanilla mask)

    private static readonly int TattooWyrdlookId = Shader.PropertyToID("_TattooWyrdlook");
    private static readonly int TattooMaskMapId = Shader.PropertyToID("_TattooMaskMap");
    private static readonly int TattooNormalMapId = Shader.PropertyToID("_TattooNormalMap");
    private static readonly int[] ColorIds = { Shader.PropertyToID("_TattooColorA"), Shader.PropertyToID("_TattooColorB"), Shader.PropertyToID("_TattooColorC"), Shader.PropertyToID("_TattooColorD") };
    private static readonly int[] EmissiveIds = { Shader.PropertyToID("_TattooEmissiveA"), Shader.PropertyToID("_TattooEmissiveB"), Shader.PropertyToID("_TattooEmissiveC"), Shader.PropertyToID("_TattooEmissiveD") };
    private static readonly int ColorMaskId = Shader.PropertyToID("_ColorMask");

    // ColorWriteMask bits used by UI/Default's "ColorMask [_ColorMask]"
    private const int MaskR = 8, MaskG = 4, MaskB = 2;
    private static readonly int[] ChannelMaskBits = { MaskR, MaskG, MaskB };

    private sealed class Zone
    {
        public RenderTexture Rt;
        public bool IsFace;
        public bool Active;          // composite currently assigned to the materials
        public bool[] UsedChannel = new bool[4];
        public Color[] Ink = new Color[4];
        public float[] Emissive = new float[4];
        public Texture Normal;       // normal map of an untransformed slot (or null)
        public bool RefreshQueued;
        public int LastCompositeSig;
        public bool LastHadIslands;
    }

    private readonly Zone _face = new Zone { IsFace = true };
    private readonly Zone _body = new Zone();
    private Material _blit;

    private Zone Z(bool isFace) => isFace ? _face : _body;

    public bool IsZoneActive(bool isFace) => Z(isFace).Active;

    /// <summary>True when the slots currently own tattoo channel <paramref name="channel"/> (0=A .. 3=D) on that zone.</summary>
    public bool OwnsChannel(bool isFace, int channel) => Z(isFace).Active && Z(isFace).UsedChannel[channel];

    /// <summary>The zone has an occupied slot: the engine (not the vanilla TattooFeature) draws its mask.</summary>
    public static bool OwnsZone(RaceMenuState state, bool isFace) => TattooSlots.HasAny(state, isFace);

    public bool IsCompositeTexture(Texture t) => t != null && (t == _face.Rt || t == _body.Rt);

    /// <summary>Kept for callers of the pre-slot API: there is no base mask any more.</summary>
    public void ForgetBase(bool isFace) { }

    public void ApplyAll(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;
        TattooSlots.Migrate(state); // a state that skipped Sanitize (defensive, idempotent)
        if (state.FaceOverlays.Count > 0 || _face.Active) ApplyZone(ctx, state.FaceOverlays, isFace: true);
        if (state.BodyOverlays.Count > 0 || _body.Active) ApplyZone(ctx, state.BodyOverlays, isFace: false);
    }

    /// <summary>Re-composite one zone (vanilla tattoo feature applied / cleaned up, body reloaded...).</summary>
    public void RefreshZone(TargetContext ctx, RaceMenuState state, bool isFace)
    {
        if (ctx == null || state == null) return;
        var layers = isFace ? state.FaceOverlays : state.BodyOverlays;
        if (layers.Count > 0 || Z(isFace).Active) ApplyZone(ctx, layers, isFace);
    }

    /// <summary>Re-composite a couple of frames later (after a vanilla tattoo swap has settled).</summary>
    public void RefreshZoneDeferred(TargetContext ctx, RaceMenuState state, bool isFace)
    {
        if (ctx == null || state == null) return;
        if ((isFace ? state.FaceOverlays : state.BodyOverlays).Count == 0 && !Z(isFace).Active) return;
        Deferred(ctx, state, isFace).Forget();
    }

    private async Cysharp.Threading.Tasks.UniTaskVoid Deferred(TargetContext ctx, RaceMenuState state, bool isFace)
    {
        await Cysharp.Threading.Tasks.UniTask.DelayFrame(2);
        if (ctx.IsValid) RefreshZone(ctx, state, isFace);
    }

    /// <summary>
    /// Vanilla TattooFeature only writes its mask while the slot is empty. When the zone is NOT owned by the slots but our
    /// stale composite still sits there, hand the slot back for that call.
    /// </summary>
    public void BeforeVanillaTattooApply(Material mat)
    {
        if (mat == null || !mat.HasProperty(TattooMaskMapId)) return;
        if (IsCompositeTexture(mat.GetTexture(TattooMaskMapId)))
            mat.SetTexture(TattooMaskMapId, null);
    }

    /// <summary>
    /// An owned zone's material was (re)initialized by a vanilla feature hook: put the current composite on it without
    /// re-compositing. Returns false when there is no live composite (caller should re-composite).
    /// </summary>
    public bool ReassertOnMaterial(bool isFace, Material mat, KandraRenderer renderer)
    {
        var zone = Z(isFace);
        if (!zone.Active || zone.Rt == null || !zone.Rt.IsCreated() || mat == null || !mat.HasProperty(TattooMaskMapId)) return false;
        WriteMaterial(zone, mat);
        renderer?.TexturesChanged();
        return true;
    }

    private struct Group
    {
        public Color Ink;
        public float Emissive;
        public OverlayBlendMode Mode;
        public Color Key;
        public List<(OverlayLayer layer, Texture2D tex)> Layers;
    }

    public void ApplyZone(TargetContext ctx, List<OverlayLayer> layers, bool isFace)
    {
        if (ctx == null || !ctx.IsValid) return;
        var zone = Z(isFace);
        var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;

        // Collect occupied, enabled slots in slot order (slot 1 is drawn first = bottom-most inside its channel)
        var active = new List<(OverlayLayer layer, Texture2D tex)>();
        var ordered = new List<OverlayLayer>();
        if (layers != null)
            foreach (var l in layers)
                if (TattooSlots.IsOccupied(l)) ordered.Add(l);
        ordered.Sort((a, b) => a.SlotIndex.CompareTo(b.SlotIndex));

        bool anyOccupied = ordered.Count > 0;
        bool anyPending = false;
        foreach (var l in ordered)
        {
            if (!l.Enabled || l.Opacity * l.Color.a <= 0.001f) continue;
            var tex = ResolveCoverage(l.AssetId, out bool pending);
            if (pending) anyPending = true;
            if (tex != null) active.Add((l, tex));
        }
        if (anyPending) QueueRefreshWhenLoaded(ctx, isFace);

        if (!anyOccupied)
        {
            Restore(ctx, isFace, respawnVanilla: true);
            return;
        }
        if (active.Count == 0)
        {
            // First load of game tattoo textures: keep whatever is drawn now; the load callback composites.
            if (anyPending) return;
            // Every slot is hidden / missing: owned but empty
            Restore(ctx, isFace, respawnVanilla: false);
            return;
        }

        int res = MinCompositeResolution;
        foreach (var (_, tex) in active) res = Mathf.Max(res, Mathf.Max(tex.width, tex.height));
        res = Mathf.Clamp(res, MinCompositeResolution, MaxCompositeResolution);

        var mats = ctx.GetInstancedMaterialsByMarker(marker);
        int compositeSig = ComputeZoneSignature(ctx, active, res, out bool anyTransformed);

        // Fast path: composite RT + ink channels are already up to date for this exact layer/skin signature.
        // Skip 2048x2048 GPU compositing and GenerateMips(); only bind the existing RT onto materials that don't have it yet
        // (e.g. newly spawned Inventory previews or FPP <-> TPP body reloads).
        if (zone.Active && zone.Rt != null && zone.Rt.IsCreated() && zone.Rt.width == res &&
            !anyPending && compositeSig == zone.LastCompositeSig && (!anyTransformed || zone.LastHadIslands))
        {
            var curNormal = PickNormal(ordered, out bool fastNormalPending);
            if (fastNormalPending) QueueRefreshWhenLoaded(ctx, isFace);
            if (!fastNormalPending && ReferenceEquals(curNormal, zone.Normal))
            {
                foreach (var (renderer, _, mat) in mats)
                {
                    if (!mat.HasProperty(TattooMaskMapId)) continue;
                    if (mat.GetTexture(TattooMaskMapId) == zone.Rt) continue;
                    WriteMaterial(zone, mat);
                    renderer.TexturesChanged();
                }
                return;
            }
        }

        var groups = BuildGroups(ctx, active, InkChannels);

        if (zone.Rt == null || zone.Rt.width != res || !zone.Rt.IsCreated())
        {
            ReleaseRt(zone);
            zone.Rt = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = isFace ? "RM_FaceTattooComposite" : "RM_BodyTattooComposite",
                useMipMap = true,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave
            };
            zone.Rt.Create();
        }

        // A moved / scaled / rotated slot is drawn island by island (see DrawIslands): needs the zone's UV island mesh
        UvIslandSet islands = null;
        if (anyTransformed)
            islands = UvIslands.Get(mats, TattooMaskMapId, isFace ? "Face" : "Body");

        if (!Composite(zone, groups, islands))
        {
            Plugin.Log.LogWarning("[Overlays] GPU compositing unavailable (UI/Default shader not found).");
            return;
        }

        Array.Clear(zone.UsedChannel, 0, 4);
        for (int c = 0; c < 4; c++)
        {
            bool used = c < groups.Count;
            zone.UsedChannel[c] = used;
            zone.Ink[c] = used ? groups[c].Ink : new Color(0f, 0f, 0f, 0f);
            zone.Emissive[c] = used ? groups[c].Emissive : 0f;
        }
        zone.Normal = PickNormal(ordered, out bool normalPending);
        if (normalPending) QueueRefreshWhenLoaded(ctx, isFace);

        foreach (var (renderer, _, mat) in mats)
        {
            if (!mat.HasProperty(TattooMaskMapId)) continue;
            WriteMaterial(zone, mat);
            renderer.TexturesChanged();
        }
        zone.Active = true;
        zone.LastHadIslands = islands != null && islands.Mesh != null;
        zone.LastCompositeSig = (!anyPending && !normalPending && (!anyTransformed || zone.LastHadIslands)) ? compositeSig : 0;
    }

    private static int ComputeZoneSignature(TargetContext ctx, List<(OverlayLayer layer, Texture2D tex)> active, int res, out bool anyTransformed)
    {
        anyTransformed = false;
        unchecked
        {
            int h = 17;
            h = h * 31 + res;
            bool needSkinColor = false;
            for (int i = 0; i < active.Count; i++)
            {
                var (l, tex) = active[i];
                if (!IsIdentity(l)) anyTransformed = true;
                if (l.BlendMode != OverlayBlendMode.Alpha) needSkinColor = true;
                h = h * 31 + l.SlotIndex;
                h = h * 31 + (l.AssetId?.GetHashCode() ?? 0);
                h = h * 31 + (tex != null ? tex.GetInstanceID() : 0);
                h = h * 31 + Mathf.RoundToInt(l.Color.r * 1000f);
                h = h * 31 + Mathf.RoundToInt(l.Color.g * 1000f);
                h = h * 31 + Mathf.RoundToInt(l.Color.b * 1000f);
                h = h * 31 + Mathf.RoundToInt(l.Color.a * 1000f);
                h = h * 31 + Mathf.RoundToInt(l.Opacity * 1000f);
                h = h * 31 + Mathf.RoundToInt(l.Emissive * 1000f);
                h = h * 31 + (int)l.BlendMode;
                h = h * 31 + Mathf.RoundToInt(l.OffsetX * 10000f);
                h = h * 31 + Mathf.RoundToInt(l.OffsetY * 10000f);
                h = h * 31 + Mathf.RoundToInt(l.ScaleX * 10000f);
                h = h * 31 + Mathf.RoundToInt(l.ScaleY * 10000f);
                h = h * 31 + Mathf.RoundToInt(l.Rotation * 1000f);
            }
            if (needSkinColor)
            {
                Color skin = Plugin.Colors.GetDisplaySkinColor(ctx, Plugin.ActiveState?.Colors);
                h = h * 31 + Mathf.RoundToInt(skin.r * 1000f);
                h = h * 31 + Mathf.RoundToInt(skin.g * 1000f);
                h = h * 31 + Mathf.RoundToInt(skin.b * 1000f);
            }
            return h == 0 ? 1 : h;
        }
    }

    private static void WriteMaterial(Zone zone, Material mat)
    {
        mat.SetInt(TattooWyrdlookId, 1);
        mat.SetTexture(TattooMaskMapId, zone.Rt);
        if (mat.HasProperty(TattooNormalMapId)) mat.SetTexture(TattooNormalMapId, zone.Normal);
        for (int c = 0; c < 4; c++)
        {
            if (mat.HasProperty(ColorIds[c])) mat.SetColor(ColorIds[c], zone.Ink[c]);
            if (mat.HasProperty(EmissiveIds[c])) mat.SetFloat(EmissiveIds[c], zone.Emissive[c]);
        }
    }

    /// <summary>Coverage texture (white RGB, coverage in alpha) of any slot asset.</summary>
    private static Texture2D ResolveCoverage(string assetId, out bool pending)
    {
        pending = false;
        if (TattooSlots.IsGameTattooId(assetId))
            return VanillaTattooTextures.GetCoverage(assetId, out pending);
        var entry = Plugin.Assets?.FindById(assetId);
        if (entry == null || string.IsNullOrEmpty(entry.FilePath)) return null;
        return Plugin.Assets.GetSlotCoverage(entry);
    }

    /// <summary>
    /// A tattoo's normal map can only line up with its ink while the slot is untransformed: the first such slot that has
    /// one supplies <c>_TattooNormalMap</c> (vanilla relief / scar tattoos keep their depth); otherwise none.
    /// </summary>
    private static Texture PickNormal(List<OverlayLayer> ordered, out bool pending)
    {
        pending = false;
        foreach (var l in ordered)
        {
            if (!l.Enabled || !IsIdentity(l)) continue;
            if (TattooSlots.IsGameTattooId(l.AssetId))
            {
                var n = VanillaTattooTextures.GetNormal(l.AssetId, out bool p);
                if (p) pending = true;
                if (n != null) return n;
            }
            else
            {
                var e = Plugin.Assets?.FindById(l.AssetId);
                if (e != null && !string.IsNullOrEmpty(e.NormalMapPath))
                {
                    var n = Plugin.Assets.LoadTexture(e.NormalMapPath, true);
                    if (n != null) return n;
                }
            }
        }
        return null;
    }

    /// <summary>Untransformed slot: drawn 1:1 over the whole UV square, exactly where vanilla TattooFeature puts it.</summary>
    private static bool IsIdentity(OverlayLayer l) =>
        Mathf.Abs(l.OffsetX) < 1e-4f && Mathf.Abs(l.OffsetY) < 1e-4f &&
        Mathf.Abs(l.ScaleX - 1f) < 1e-4f && Mathf.Abs(l.ScaleY - 1f) < 1e-4f && Mathf.Abs(l.Rotation) < 1e-3f;

    private void QueueRefreshWhenLoaded(TargetContext ctx, bool isFace)
    {
        var zone = Z(isFace);
        if (zone.RefreshQueued) return;
        zone.RefreshQueued = true;
        var session = CharacterScope.Current;
        VanillaTattooTextures.WhenLoaded(() =>
        {
            zone.RefreshQueued = false;
            if (session == null || session.Disposed || ctx == null || !ctx.IsValid) return;
            using (CharacterScope.Push(session))
                RefreshZone(ctx, session.State, isFace);
        });
    }

    private static List<Group> BuildGroups(TargetContext ctx, List<(OverlayLayer layer, Texture2D tex)> active, int maxGroups)
    {
        Color skin = Plugin.Colors.GetDisplaySkinColor(ctx, Plugin.ActiveState?.Colors);
        var groups = new List<Group>();
        foreach (var (l, tex) in active)
        {
            Color c = l.Color; c.a = 1f;
            Color ink = l.BlendMode switch
            {
                OverlayBlendMode.Multiply => new Color(skin.r * c.r, skin.g * c.g, skin.b * c.b, 1f),
                OverlayBlendMode.Screen => new Color(1f - (1f - skin.r) * (1f - c.r), 1f - (1f - skin.g) * (1f - c.g), 1f - (1f - skin.b) * (1f - c.b), 1f),
                OverlayBlendMode.Additive => new Color(Mathf.Clamp01(skin.r + c.r), Mathf.Clamp01(skin.g + c.g), Mathf.Clamp01(skin.b + c.b), 1f),
                _ => c
            };
            int match = -1;
            for (int g = 0; g < groups.Count; g++)
            {
                if (groups[g].Mode == l.BlendMode && ColorDist(groups[g].Key, c) < 0.02f && Mathf.Abs(groups[g].Emissive - l.Emissive) < 0.05f) { match = g; break; }
            }
            if (match < 0)
            {
                groups.Add(new Group { Ink = ink, Key = c, Mode = l.BlendMode, Emissive = l.Emissive, Layers = new List<(OverlayLayer, Texture2D)> { (l, tex) } });
            }
            else groups[match].Layers.Add((l, tex));
        }
        // More ink colours than channels: merge the two closest groups (slot order inside a channel is kept)
        while (groups.Count > maxGroups)
        {
            int bi = 0, bj = 1; float best = float.MaxValue;
            for (int i = 0; i < groups.Count; i++)
            for (int j = i + 1; j < groups.Count; j++)
            {
                float d = ColorDist(groups[i].Ink, groups[j].Ink);
                if (d < best) { best = d; bi = i; bj = j; }
            }
            var a = groups[bi]; var b = groups[bj];
            float wa = a.Layers.Count, wb = b.Layers.Count;
            a.Ink = (a.Ink * wa + b.Ink * wb) / (wa + wb); a.Ink.a = 1f;
            a.Emissive = Mathf.Max(a.Emissive, b.Emissive);
            a.Layers.AddRange(b.Layers);
            a.Layers.Sort((x, y) => x.layer.SlotIndex.CompareTo(y.layer.SlotIndex));
            groups[bi] = a;
            groups.RemoveAt(bj);
        }
        return groups;
    }

    private static float ColorDist(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);

    // UI/Default stencil block: Stencil { Ref [_Stencil] Comp [_StencilComp] Pass [_StencilOp] ReadMask/WriteMask }
    private static readonly int StencilRefId = Shader.PropertyToID("_Stencil");
    private static readonly int StencilCompId = Shader.PropertyToID("_StencilComp");
    private static readonly int StencilOpId = Shader.PropertyToID("_StencilOp");
    private static readonly int StencilReadMaskId = Shader.PropertyToID("_StencilReadMask");
    private static readonly int StencilWriteMaskId = Shader.PropertyToID("_StencilWriteMask");
    private static readonly int GuiZTestModeId = Shader.PropertyToID("unity_GUIZTestMode");
    private const int CompareEqual = 3, CompareAlways = 8;     // UnityEngine.Rendering.CompareFunction
    private const int StencilKeep = 0, StencilIncrSat = 3;     // UnityEngine.Rendering.StencilOp

    /// <summary>
    /// Draws every group into the zone's RenderTexture in UV space.
    ///
    /// Orientation: <c>GL.LoadOrtho()</c> maps (0,0) to UV (0,0) = the bottom row in Unity's texture convention on EVERY
    /// graphics API. Unity applies the D3D11 / Vulkan / Metal render-target Y flip itself (it inverts the device projection
    /// whenever a RenderTexture is the active target - the same flip Graphics.Blit and ReadPixels rely on), so the RT is
    /// sampled upright by the skin shader. Never feed <c>GL.GetGPUProjectionMatrix(m, true)</c> to
    /// <c>GL.LoadProjectionMatrix</c>: LoadProjectionMatrix already performs that conversion, so on D3D11 the flip is applied
    /// twice and every tattoo lands vertically mirrored (forehead ink on the chin).
    /// </summary>
    private bool Composite(Zone zone, List<Group> groups, UvIslandSet islands)
    {
        if (_blit == null)
        {
            var sh = Shader.Find("UI/Default");
            if (sh == null) return false;
            _blit = new Material(sh) { name = "RM_OverlayBlit", hideFlags = HideFlags.HideAndDontSave };
        }

        // Island-clipped drawing needs a stencil buffer: a pooled depth/stencil target only while some slot is transformed
        bool anyTransformed = false;
        if (islands != null && islands.Mesh != null)
            for (int g = 0; g < groups.Count && g < ChannelMaskBits.Length && !anyTransformed; g++)
                foreach (var (layer, _) in groups[g].Layers)
                    if (!IsIdentity(layer)) { anyTransformed = true; break; }

        var prev = RenderTexture.active;
        int prevGuiZTest = Shader.GetGlobalInt(GuiZTestModeId);
        RenderTexture stencil = null;
        try
        {
            if (anyTransformed)
            {
                // Use a color+24-bit depth/stencil format (D24_UNORM_S8_UINT on D3D11): RenderTextureFormat.Depth can
                // allocate depth-only without stencil bits on D3D11/HDRP.
                stencil = RenderTexture.GetTemporary(zone.Rt.width, zone.Rt.height, 24, RenderTextureFormat.ARGB32);
                if (stencil != null && !stencil.IsCreated()) stencil.Create();
            }
            if (stencil != null) Graphics.SetRenderTarget(zone.Rt.colorBuffer, stencil.depthBuffer);
            else RenderTexture.active = zone.Rt;

            // Force ZTest Always so UI/Default never depth-culls at z=0 against a Reversed-Z depth buffer on D3D11.
            Shader.SetGlobalInt(GuiZTestModeId, CompareAlways);

            GL.PushMatrix();
            GL.Viewport(new Rect(0f, 0f, zone.Rt.width, zone.Rt.height));
            GL.LoadOrtho(); // [0,1]^2 = UV space, upright on every API (see summary)
            GL.Clear(true, true, new Color(0f, 0f, 0f, 1f)); // game mask layout: alpha 1, Channel D unused
            ResetStencil();
            for (int g = 0; g < groups.Count && g < ChannelMaskBits.Length; g++)
            {
                int bit = ChannelMaskBits[g];
                foreach (var (layer, tex) in groups[g].Layers)
                {
                    float alpha = Mathf.Clamp01(layer.Opacity) * Mathf.Clamp01(layer.Color.a);
                    float sx = Mathf.Max(0.05f, layer.ScaleX), sy = Mathf.Max(0.05f, layer.ScaleY);
                    // Sideways UV layout (body): the character's width runs along V, so Scale X / Y swap texture axes too
                    if (!zone.IsFace && islands != null && Mathf.Abs(islands.UpUv.x) > Mathf.Abs(islands.UpUv.y))
                    {
                        float t = sx; sx = sy; sy = t;
                    }
                    float rad = layer.Rotation * Mathf.Deg2Rad, cs = Mathf.Cos(rad), sn = Mathf.Sin(rad);
                    // Texture point (u, v) lands at  c + R(rot) * S(sx, sy) * ((u, v) - 0.5),  c = (0.5 + OffsetX, 0.5 + OffsetY):
                    // +Horizontal = +U (image right), +Vertical = +V (image top = up on the character's face / chest).
                    float a00 = cs * sx, a01 = -sn * sy, a10 = sn * sx, a11 = cs * sy;
                    // Offsets are in the CHARACTER's frame: map Horizontal / Vertical through the measured UV up axis.
                    // The face texture is upright (up = +V, identity); the body texture is laid out sideways, so there
                    // Vertical must move along U - otherwise the two sliders appear swapped.
                    Vector2 off = new Vector2(layer.OffsetX, layer.OffsetY);
                    if (!zone.IsFace && islands != null)
                    {
                        Vector2 up = islands.UpUv, right = new Vector2(up.y, -up.x);
                        off = right * layer.OffsetX + up * layer.OffsetY;
                    }
                    float tx = 0.5f + off.x - 0.5f * (a00 + a01);
                    float ty = 0.5f + off.y - 0.5f * (a10 + a11);

                    if (stencil != null && !IsIdentity(layer))
                    {
                        DrawIslands(tex, islands, a00, a01, a10, a11, tx, ty, alpha, bit);
                        continue;
                    }
                    Vector2 Corner(float u, float v) => new Vector2(a00 * u + a01 * v + tx, a10 * u + a11 * v + ty);
                    DrawQuad(tex, Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 1), alpha, bit);
                }
            }
            GL.PopMatrix();
        }
        finally
        {
            Shader.SetGlobalInt(GuiZTestModeId, prevGuiZTest);
            ResetStencil();
            RenderTexture.active = prev;
            if (stencil != null) RenderTexture.ReleaseTemporary(stencil);
        }
        zone.Rt.GenerateMips();
        return true;
    }

    private void DrawQuad(Texture tex, Vector2 p00, Vector2 p10, Vector2 p11, Vector2 p01, float alpha, int colorMask)
    {
        _blit.mainTexture = tex;
        _blit.SetFloat(ColorMaskId, colorMask);
        _blit.SetPass(0);
        GL.Begin(GL.QUADS);
        GL.Color(new Color(1f, 1f, 1f, alpha));
        GL.TexCoord2(0f, 0f); GL.Vertex3(p00.x, p00.y, 0f);
        GL.TexCoord2(1f, 0f); GL.Vertex3(p10.x, p10.y, 0f);
        GL.TexCoord2(1f, 1f); GL.Vertex3(p11.x, p11.y, 0f);
        GL.TexCoord2(0f, 1f); GL.Vertex3(p01.x, p01.y, 0f);
        GL.End();
    }

    /// <summary>
    /// A moved / scaled / rotated slot, UV island by UV island: island i's OWN texture region (its triangles, texcoord = UV)
    /// is drawn at its transformed place and stencil-clipped to island i's own (unmoved) footprint. Ink therefore only ever
    /// moves within the island it was painted on - it can never slide across a UV gutter onto an unrelated island (back /
    /// arm / leg ink on the chest or neck); where it runs off its island's edge it simply ends there.
    ///
    /// Stencil per texel: 0 = free, 1 = claimed by the island being drawn, 2 = done. Per island: claim (0 -> 1, no colour),
    /// ink (1 -> 2, so overlapping draws never double-blend), seal (leftover 1 -> 2). Pass 0 uses the exact island
    /// triangles for everyone first; passes 1 and 2 then fill each island's border gutter (thin, then wider band) with the
    /// continued ink, so mip-mapped / bilinear sampling at the island edge never reveals an un-inked seam line.
    /// Mirrored (overlapping) islands: the first island to claim a texel owns it, so it is written exactly once.
    /// Cost: ~9 tiny draw calls per island (cached GPU mesh, no per-frame allocation).
    /// </summary>
    private void DrawIslands(Texture tex, UvIslandSet set, float a00, float a01, float a10, float a11, float tx, float ty, float alpha, int colorMask)
    {
        var mesh = set.Mesh;
        int n = set.Islands;
        var moved = Matrix4x4.identity;
        moved.m00 = a00; moved.m01 = a01; moved.m03 = tx;
        moved.m10 = a10; moved.m11 = a11; moved.m13 = ty;
        var still = Matrix4x4.identity;

        GL.Clear(true, false, new Color(0f, 0f, 0f, 0f)); // depth + stencil -> 0 (colour kept)
        _blit.mainTexture = tex;
        _blit.color = new Color(1f, 1f, 1f, alpha);
        _blit.SetFloat(StencilReadMaskId, 255f);
        _blit.SetFloat(StencilWriteMaskId, 255f);
        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                int footprint = pass == 0 ? set.Core(i) : pass == 1 ? set.Ring1(i) : set.Ring2(i);

                SetStencil(0, CompareEqual, StencilIncrSat, 0);           // claim free texels of this footprint
                Graphics.DrawMeshNow(mesh, still, footprint);

                SetStencil(1, CompareEqual, StencilIncrSat, colorMask);   // ink: this island's own texture, moved
                Graphics.DrawMeshNow(mesh, moved, set.Core(i));
                if (pass >= 1) Graphics.DrawMeshNow(mesh, moved, set.Ring1(i));
                if (pass >= 2) Graphics.DrawMeshNow(mesh, moved, set.Ring2(i));

                SetStencil(1, CompareEqual, StencilIncrSat, 0);           // seal what the moved ink didn't reach
                Graphics.DrawMeshNow(mesh, still, footprint);
            }
        }
        ResetStencil();
    }

    private void SetStencil(int reference, int compare, int op, int colorMask)
    {
        _blit.SetFloat(StencilRefId, reference);
        _blit.SetFloat(StencilCompId, compare);
        _blit.SetFloat(StencilOpId, op);
        _blit.SetFloat(ColorMaskId, colorMask);
        _blit.SetPass(0);
    }

    private void ResetStencil()
    {
        if (_blit == null) return;
        _blit.SetFloat(StencilRefId, 0f);
        _blit.SetFloat(StencilCompId, CompareAlways);
        _blit.SetFloat(StencilOpId, StencilKeep);
        _blit.SetFloat(StencilReadMaskId, 255f);
        _blit.SetFloat(StencilWriteMaskId, 255f);
        _blit.color = Color.white;
    }
    /// <summary>
    /// Puts the zone's tattoo slot back the way vanilla leaves an empty slot and frees the composite. With
    /// <paramref name="respawnVanilla"/> a vanilla tattoo feature still on the character (kept off the material while the
    /// slots owned the zone) is re-spawned so it draws itself again - in the creator the slots' sync has already set it
    /// to what the user wants (none, after clearing the last slot).
    /// </summary>
    public void Restore(TargetContext ctx, bool isFace, bool respawnVanilla = false)
    {
        var zone = Z(isFace);
        if (!zone.Active && zone.Rt == null) return;
        if (ctx != null && ctx.IsValid)
        {
            var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;
            foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
            {
                if (!mat.HasProperty(TattooMaskMapId) || mat.GetTexture(TattooMaskMapId) != zone.Rt) continue;
                // Vanilla TattooFeature.CleanupModification values
                mat.SetInt(TattooWyrdlookId, 0);
                mat.SetTexture(TattooMaskMapId, null);
                if (mat.HasProperty(TattooNormalMapId)) mat.SetTexture(TattooNormalMapId, null);
                for (int c = 0; c < 4; c++)
                {
                    if (mat.HasProperty(ColorIds[c])) mat.SetColor(ColorIds[c], Color.white);
                    if (mat.HasProperty(EmissiveIds[c])) mat.SetFloat(EmissiveIds[c], 0f);
                }
                renderer.TexturesChanged();
            }
            if (respawnVanilla && zone.Active) RespawnVanillaTattoo(ctx, isFace);
        }
        zone.Active = false;
        zone.Normal = null;
        zone.LastCompositeSig = 0;
        zone.LastHadIslands = false;
        Array.Clear(zone.UsedChannel, 0, 4);
        ReleaseRt(zone);
    }

    private static void RespawnVanillaTattoo(TargetContext ctx, bool isFace)
    {
        try
        {
            var f = ctx.Features;
            if (f == null) return;
            if (isFace) { if (f.FaceTattoo != null) f.FaceTattoo = f.FaceTattoo.Copy(); }
            else if (f.BodyTattoo != null) f.BodyTattoo = f.BodyTattoo.Copy();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Overlays] Re-spawning the vanilla tattoo failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Restores both zones on <paramref name="ctx"/> (when still alive) and frees the composite RenderTextures and blit
    /// material. Every character has its own OverlayEngine (see CharacterSession), so this only touches that character.
    /// </summary>
    public void ReleaseAll(TargetContext ctx)
    {
        try { Restore(ctx, isFace: true); } catch { }
        try { Restore(ctx, isFace: false); } catch { }
        ReleaseRt(_face);
        ReleaseRt(_body);
        if (_blit != null)
        {
            UnityEngine.Object.Destroy(_blit);
            _blit = null;
        }
    }

    private static void ReleaseRt(Zone zone)
    {
        if (zone.Rt == null) return;
        zone.Rt.Release();
        UnityEngine.Object.Destroy(zone.Rt);
        zone.Rt = null;
    }
}
