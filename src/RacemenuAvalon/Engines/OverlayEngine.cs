using System;
using System.Collections.Generic;
using Awaken.TG.Main.Character.Features;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Multi-layer Face & Body Overlay compositor (RaceMenu IOverlayInterface equivalent) built on the skin shader's own
/// 4-channel tattoo ink system (<c>TG/Character/RealSkin</c>: <c>_TattooMaskMap</c> R/G/B/A drive
/// <c>_TattooColorA/B/C/D</c> + <c>_TattooEmissiveA..D</c>, verified from the game's TattooFeature and its masks).
///
/// The Character Creator tattoo lives in Channel C (Blue); overlay layers are composited on the GPU into the free
/// channels R (A) and G (B) - and Blue too while no tattoo is worn. Layers with the same ink colour + blend mode share a
/// channel ("ink group"); blend modes are resolved against the character's skin tone (Multiply darkens, Screen /
/// Additive lighten). Disabling or removing every layer restores the exact original tattoo slot, and the composite
/// RenderTexture is released (no leaks).
/// </summary>
public sealed class OverlayEngine
{
    public const int MaxLayersPerZone = 8;
    private const int CompositeResolutionNoBase = 1024;
    private const int MaxCompositeResolution = 2048;

    private static readonly int TattooWyrdlookId = Shader.PropertyToID("_TattooWyrdlook");
    private static readonly int TattooMaskMapId = Shader.PropertyToID("_TattooMaskMap");
    private static readonly int TattooNormalMapId = Shader.PropertyToID("_TattooNormalMap");
    private static readonly int[] ColorIds = { Shader.PropertyToID("_TattooColorA"), Shader.PropertyToID("_TattooColorB"), Shader.PropertyToID("_TattooColorC"), Shader.PropertyToID("_TattooColorD") };
    private static readonly int[] EmissiveIds = { Shader.PropertyToID("_TattooEmissiveA"), Shader.PropertyToID("_TattooEmissiveB"), Shader.PropertyToID("_TattooEmissiveC"), Shader.PropertyToID("_TattooEmissiveD") };
    private static readonly int ColorMaskId = Shader.PropertyToID("_ColorMask");

    // ColorWriteMask bits used by UI/Default's "ColorMask [_ColorMask]"
    private const int MaskR = 8, MaskG = 4, MaskB = 2, MaskA = 1;

    private sealed class Zone
    {
        public RenderTexture Rt;
        public Texture BaseMask;    // the tattoo mask under the overlays (vanilla or custom), null = none
        public bool Active;         // composite currently assigned to the materials
        public bool[] UsedChannel = new bool[4];
    }

    private readonly Zone _face = new Zone();
    private readonly Zone _body = new Zone();
    private Material _blit;

    private Zone Z(bool isFace) => isFace ? _face : _body;

    public bool IsZoneActive(bool isFace) => Z(isFace).Active;

    /// <summary>True when overlays currently own tattoo channel <paramref name="channel"/> (0=A .. 3=D) on that zone.</summary>
    public bool OwnsChannel(bool isFace, int channel) => Z(isFace).Active && Z(isFace).UsedChannel[channel];

    public bool IsCompositeTexture(Texture t) => t != null && (t == _face.Rt || t == _body.Rt);

    public void ForgetBase(bool isFace) => Z(isFace).BaseMask = null;

    public void ApplyAll(TargetContext ctx, RaceMenuState state)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;
        if (state.FaceOverlays.Count > 0 || _face.Active) ApplyZone(ctx, state.FaceOverlays, isFace: true);
        if (state.BodyOverlays.Count > 0 || _body.Active) ApplyZone(ctx, state.BodyOverlays, isFace: false);
    }

    /// <summary>Re-composite after the base tattoo of a zone changed (vanilla tattoo spawned / released, custom tattoo applied).</summary>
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
    /// Vanilla TattooFeature only writes its mask while the slot is empty. If our composite sits there, hand the slot back
    /// for that call (the ApplyModifications postfix re-composites the overlays on top of the new tattoo).
    /// </summary>
    public void BeforeVanillaTattooApply(Material mat)
    {
        if (mat == null || !mat.HasProperty(TattooMaskMapId)) return;
        if (IsCompositeTexture(mat.GetTexture(TattooMaskMapId)))
            mat.SetTexture(TattooMaskMapId, null);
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
        var mats = ctx.GetInstancedMaterialsByMarker(marker);

        // Track the base tattoo mask under the composite.
        // Do NOT wipe zone.BaseMask if a preview's async vanilla TattooFeature hasn't applied yet, or if a custom tattoo is equipped.
        Texture customBase = Plugin.Assets?.GetActiveCustomTattooMask(Plugin.ActiveState, isFace);
        bool hasVanillaFeature = isFace ? ctx.Features?.FaceTattoo != null : ctx.Features?.BodyTattoo != null;
        foreach (var (_, _, mat) in mats)
        {
            if (!mat.HasProperty(TattooMaskMapId)) continue;
            var cur = mat.GetTexture(TattooMaskMapId);
            if (cur != null && cur != zone.Rt) zone.BaseMask = cur;
            else if (cur == null)
            {
                if (customBase != null) zone.BaseMask = customBase;
                else if (!hasVanillaFeature) zone.BaseMask = null;
            }
            break;
        }

        // Collect enabled layers
        var active = new List<(OverlayLayer layer, Texture2D tex)>();
        if (layers != null)
        {
            foreach (var l in layers)
            {
                if (l == null || !l.Enabled || string.IsNullOrEmpty(l.AssetId) || l.Opacity * l.Color.a <= 0.001f) continue;
                var entry = Plugin.Assets.FindById(l.AssetId);
                if (entry == null || string.IsNullOrEmpty(entry.FilePath)) continue;
                var tex = Plugin.Assets.GetOverlayCoverage(entry);
                if (tex != null) active.Add((l, tex));
            }
        }

        if (active.Count == 0)
        {
            Restore(ctx, isFace);
            return;
        }

        // Free ink channels: R (A) and G (B); Blue (C) as well while no tattoo is worn
        var channels = new List<int> { 0, 1 };
        if (zone.BaseMask == null) channels.Add(2);
        var groups = BuildGroups(ctx, active, channels.Count);

        int res = zone.BaseMask != null ? Mathf.Clamp(Mathf.Max(zone.BaseMask.width, zone.BaseMask.height), 512, MaxCompositeResolution) : CompositeResolutionNoBase;
        if (zone.Rt == null || zone.Rt.width != res)
        {
            ReleaseRt(zone);
            zone.Rt = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = isFace ? "RM_FaceOverlayComposite" : "RM_BodyOverlayComposite",
                useMipMap = true,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave
            };
            zone.Rt.Create();
        }

        if (!Composite(zone, groups, channels))
        {
            Plugin.Log.LogWarning("[Overlays] GPU compositing unavailable (UI/Default shader not found).");
            return;
        }

        Array.Clear(zone.UsedChannel, 0, 4);
        for (int g = 0; g < groups.Count; g++) zone.UsedChannel[channels[g]] = true;

        foreach (var (renderer, _, mat) in mats)
        {
            if (!mat.HasProperty(TattooMaskMapId)) continue;
            mat.SetInt(TattooWyrdlookId, 1);
            mat.SetTexture(TattooMaskMapId, zone.Rt);
            if (zone.BaseMask == null && mat.HasProperty(TattooNormalMapId)) mat.SetTexture(TattooNormalMapId, null);
            for (int c = 0; c < 4; c++)
            {
                if (c == 2 && zone.BaseMask != null) continue; // Channel C belongs to the tattoo (its colour stays untouched)
                int g = channels.IndexOf(c);
                bool used = g >= 0 && g < groups.Count;
                if (mat.HasProperty(ColorIds[c])) mat.SetColor(ColorIds[c], used ? groups[g].Ink : new Color(0f, 0f, 0f, 0f));
                if (mat.HasProperty(EmissiveIds[c])) mat.SetFloat(EmissiveIds[c], used ? groups[g].Emissive : 0f);
            }
            renderer.TexturesChanged();
        }
        zone.Active = true;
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
        // More ink colours than free channels: merge the two closest groups (layer order inside a channel is kept)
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
            groups[bi] = a;
            groups.RemoveAt(bj);
        }
        return groups;
    }

    private static float ColorDist(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);

    private bool Composite(Zone zone, List<Group> groups, List<int> channels)
    {
        if (_blit == null)
        {
            var sh = Shader.Find("UI/Default");
            if (sh == null) return false;
            _blit = new Material(sh) { name = "RM_OverlayBlit", hideFlags = HideFlags.HideAndDontSave };
        }
        var prev = RenderTexture.active;
        try
        {
            if (zone.BaseMask != null)
            {
                // Copy BaseMask verbatim via Graphics.Blit so its Blue channel is NEVER multiplied by BaseMask.a
                // (UI/Default uses Blend SrcAlpha OneMinusSrcAlpha, which would erase tattoos whose mask alpha < 1).
                Graphics.Blit(zone.BaseMask, zone.Rt);
                RenderTexture.active = zone.Rt;
                GL.PushMatrix();
                GL.LoadOrtho();
                // Zero R and G (free overlay channels) and force A = 1 (Channel D unused), leaving B untouched!
                DrawSolidQuad(new Color(0f, 0f, 0f, 1f), MaskR | MaskG | MaskA);
            }
            else
            {
                RenderTexture.active = zone.Rt;
                GL.PushMatrix();
                GL.LoadOrtho();
                GL.Clear(true, true, new Color(0f, 0f, 0f, 1f)); // vanilla mask layout: alpha stays 1, Channel D unused
            }
            int[] maskBits = { MaskR, MaskG, MaskB };
            for (int g = 0; g < groups.Count; g++)
            {
                int bit = maskBits[channels[g]];
                foreach (var (layer, tex) in groups[g].Layers)
                {
                    float sx = Mathf.Max(0.05f, layer.ScaleX), sy = Mathf.Max(0.05f, layer.ScaleY);
                    float rad = layer.Rotation * Mathf.Deg2Rad, cs = Mathf.Cos(rad), sn = Mathf.Sin(rad);
                    Vector2 c = new Vector2(0.5f + layer.OffsetX, 0.5f + layer.OffsetY);
                    Vector2 Corner(float u, float v)
                    {
                        float x = (u - 0.5f) * sx, y = (v - 0.5f) * sy;
                        return c + new Vector2(x * cs - y * sn, x * sn + y * cs);
                    }
                    DrawQuad(tex, Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 1), Mathf.Clamp01(layer.Opacity) * Mathf.Clamp01(layer.Color.a), bit);
                }
            }
            GL.PopMatrix();
        }
        finally
        {
            RenderTexture.active = prev;
        }
        zone.Rt.GenerateMips();
        return true;
    }

    private void DrawSolidQuad(Color col, int colorMask)
    {
        _blit.mainTexture = Texture2D.whiteTexture;
        _blit.SetFloat(ColorMaskId, colorMask);
        _blit.SetPass(0);
        GL.Begin(GL.QUADS);
        GL.Color(col);
        GL.TexCoord2(0f, 0f); GL.Vertex3(0f, 0f, 0f);
        GL.TexCoord2(1f, 0f); GL.Vertex3(1f, 0f, 0f);
        GL.TexCoord2(1f, 1f); GL.Vertex3(1f, 1f, 0f);
        GL.TexCoord2(0f, 1f); GL.Vertex3(0f, 1f, 0f);
        GL.End();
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

    /// <summary>Puts the zone's tattoo slot back exactly as it was before any overlay (base tattoo or empty).</summary>
    public void Restore(TargetContext ctx, bool isFace)
    {
        var zone = Z(isFace);
        if (!zone.Active && zone.Rt == null) return;
        if (ctx != null && ctx.IsValid)
        {
            var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;
            foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
            {
                if (!mat.HasProperty(TattooMaskMapId) || mat.GetTexture(TattooMaskMapId) != zone.Rt) continue;
                if (zone.BaseMask != null)
                {
                    mat.SetInt(TattooWyrdlookId, 1);
                    mat.SetTexture(TattooMaskMapId, zone.BaseMask);
                    for (int c = 0; c < 4; c++)
                    {
                        if (c == 2) continue;
                        if (mat.HasProperty(ColorIds[c])) mat.SetColor(ColorIds[c], new Color(0f, 0f, 0f, 0f));
                        if (mat.HasProperty(EmissiveIds[c])) mat.SetFloat(EmissiveIds[c], 0f);
                    }
                }
                else
                {
                    // Vanilla TattooFeature.CleanupModification values
                    mat.SetInt(TattooWyrdlookId, 0);
                    mat.SetTexture(TattooMaskMapId, null);
                    for (int c = 0; c < 4; c++)
                    {
                        if (mat.HasProperty(ColorIds[c])) mat.SetColor(ColorIds[c], Color.white);
                        if (mat.HasProperty(EmissiveIds[c])) mat.SetFloat(EmissiveIds[c], 0f);
                    }
                }
                renderer.TexturesChanged();
            }
        }
        zone.Active = false;
        Array.Clear(zone.UsedChannel, 0, 4);
        ReleaseRt(zone);
    }

    private static void ReleaseRt(Zone zone)
    {
        if (zone.Rt == null) return;
        zone.Rt.Release();
        UnityEngine.Object.Destroy(zone.Rt);
        zone.Rt = null;
    }
}
