using System;
using System.Collections.Generic;
using Awaken.TG.Assets;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

/// <summary>
/// Game tattoo textures for the Tattoo &amp; Overlay slots: the Character Creator's face / body tattoos
/// (<c>vanilla:face_tattoo:N</c>) and a character's own non-creator tattoo (<c>tattooref:...</c>).
///
/// The masks are Addressables (<see cref="ARAssetReference"/>, loaded exactly like FaceTattooFeature does, on our own
/// reference copy so the game's handles are never touched) and use the game's mask layout: ink coverage in BLUE with
/// R = G = 0 and A = 1. Blitting that with UI/Default would paint an opaque rectangle (A = 1), so each mask is converted
/// ONCE into a coverage texture (1, 1, 1, B) - the same layout as custom overlays - and cached. Loads are polled (no
/// awaiting of game UniTasks) so the same code runs on Mono and IL2CPP.
/// </summary>
public static class VanillaTattooTextures
{
    private const int MaxResolution = 2048;
    private const int MaxCachedCoverage = 12;

    private sealed class Entry
    {
        public string Key;
        public bool IsNormal;
        public ARAssetReference Ref;
        public ARAsyncOperationHandle<Texture> Handle;
        public bool Loading;
        public bool Streaming;
        public int StreamFrames;
        public bool Failed;
        public bool WantCoverage;
        public Texture Source;
        public Texture2D Coverage;
        public float LastUsed;
    }

    private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private static readonly List<Action> Waiters = new List<Action>();
    private static bool _pumping;

    /// <summary>Coverage texture (white RGB, coverage in alpha) for a game tattoo id. Null while loading / on failure.</summary>
    public static Texture2D GetCoverage(string assetId, out bool pending)
    {
        pending = false;
        var e = Resolve(assetId, normal: false);
        if (e == null) return null;
        e.LastUsed = Time.unscaledTime;
        e.WantCoverage = true;
        if (e.Coverage != null) return e.Coverage;
        if (e.Failed) return null;
        if (e.Loading || e.Streaming)
        {
            pending = true;
            return null;
        }
        if (e.Source != null)
        {
            var t2d = RuntimeCompat.As<Texture2D>(e.Source);
            if (t2d != null && t2d.streamingMipmaps && t2d.loadedMipmapLevel > 0)
            {
                BeginMipStream(e, t2d);
                pending = true;
                return null;
            }
            e.Coverage = BuildCoverage(e.Source, e.Key);
            if (e.Coverage == null) e.Failed = true;
            TrimCache();
            return e.Coverage;
        }
        pending = true;
        return null;
    }

    /// <summary>The tattoo's own normal map (raw), when it has one. Null while loading / none.</summary>
    public static Texture GetNormal(string assetId, out bool pending)
    {
        pending = false;
        var e = Resolve(assetId, normal: true);
        if (e == null || e.Failed) return null;
        e.LastUsed = Time.unscaledTime;
        if (e.Source != null) return e.Source;
        pending = e.Loading;
        return null;
    }

    /// <summary>Runs <paramref name="onReady"/> once every pending load has finished (success or failure).</summary>
    public static void WhenLoaded(Action onReady)
    {
        if (onReady == null) return;
        Waiters.Add(onReady);
        StartPump();
    }

    public static bool IsTattooCoverage(Texture t)
    {
        if (t == null) return false;
        foreach (var kv in Cache)
            if (kv.Value.Coverage == t) return true;
        return false;
    }

    // ------------------------------------------------------------------ resolve & load
    private static Entry Resolve(string assetId, bool normal)
    {
        if (string.IsNullOrEmpty(assetId)) return null;
        ARAssetReference src = null;
        string key;
        if (TattooSlots.TryParseVanilla(assetId, out bool isFace, out int idx))
        {
            key = (normal ? "n|" : "m|") + (isFace ? "face|" : "body|") + idx;
            if (Cache.TryGetValue(key, out var hit)) return hit;
            try
            {
                var tpl = TargetContext.GetTemplate();
                int count = tpl == null ? 0 : (isFace ? tpl.FaceTattooCount : tpl.BodyTattooCount);
                if (idx <= 0 || idx >= count) return null;
                var data = isFace ? RuntimeCompat.FaceTattooAt(tpl, idx).data : RuntimeCompat.BodyTattooAt(tpl, idx).data;
                if (data == null) return null;
                src = normal ? data.TattooNormal : data.Tattoo;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Tattoos] Template lookup for '{assetId}' failed: {ex.Message}");
                return null;
            }
        }
        else if (TattooSlots.TryParseRef(assetId, out _, out string addr, out string sub, out string nAddr, out string nSub))
        {
            string a = normal ? nAddr : addr, s = normal ? nSub : sub;
            if (string.IsNullOrEmpty(a)) return null;
            key = (normal ? "n|" : "m|") + "ref|" + a + "|" + s;
            if (Cache.TryGetValue(key, out var hit)) return hit;
            try { src = string.IsNullOrEmpty(s) ? new ARAssetReference(a) : new ARAssetReference(a, s); }
            catch { return null; }
        }
        else return null;

        var e = new Entry { Key = key, IsNormal = normal, LastUsed = Time.unscaledTime };
        Cache[key] = e;
        if (src == null || !src.IsSet)
        {
            e.Failed = true;
            return e;
        }
        try
        {
            e.Ref = src.DeepCopy(); // our own one-use reference: the template's / feature's handles stay untouched
            e.Handle = e.Ref.LoadAsset<Texture>();
            e.Loading = true;
            StartPump();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Tattoos] Loading '{assetId}' failed: {ex.Message}");
            e.Failed = true;
        }
        return e;
    }

    private static void StartPump()
    {
        if (_pumping) return;
        _pumping = true;
        Pump().Forget();
    }

    private static void BeginMipStream(Entry e, Texture2D t2d)
    {
        try
        {
            t2d.ignoreMipmapLimit = true;
            t2d.requestedMipmapLevel = 0;
        }
        catch { }
        e.Streaming = true;
        e.StreamFrames = 0;
        StartPump();
    }

    private static async Cysharp.Threading.Tasks.UniTaskVoid Pump()
    {
        try
        {
            for (int frame = 0; frame < 3600; frame++)
            {
                await Cysharp.Threading.Tasks.UniTask.DelayFrame(1);
                bool anyPending = false;
                bool needTrim = false;
                foreach (var e in Cache.Values)
                {
                    if (e.Loading)
                    {
                        bool done;
                        try { done = e.Handle.IsDone; }
                        catch { done = true; }
                        if (!done) { anyPending = true; continue; }
                        e.Loading = false;
                        try { e.Source = e.Handle.Result; }
                        catch { e.Source = null; }
                        if (e.Source == null)
                        {
                            e.Failed = true;
                            Plugin.Log.LogWarning($"[Tattoos] Game tattoo texture '{e.Key}' could not be loaded.");
                            continue;
                        }
                        // Request full mip 0 from Unity's texture mipmap streamer before blitting the mask:
                        // an unattached Addressable Texture2D otherwise stays at a tiny (~64px) streaming mip!
                        if (!e.IsNormal)
                        {
                            var t2d = RuntimeCompat.As<Texture2D>(e.Source);
                            if (t2d != null && t2d.streamingMipmaps && t2d.loadedMipmapLevel > 0)
                            {
                                try
                                {
                                    t2d.ignoreMipmapLimit = true;
                                    t2d.requestedMipmapLevel = 0;
                                }
                                catch { }
                                e.Streaming = true;
                                e.StreamFrames = 0;
                                anyPending = true;
                            }
                        }
                    }
                    else if (e.Streaming)
                    {
                        e.StreamFrames++;
                        var t2d = RuntimeCompat.As<Texture2D>(e.Source);
                        bool ready = true;
                        int loadedMip = 0;
                        if (t2d != null && t2d.streamingMipmaps)
                        {
                            try
                            {
                                t2d.requestedMipmapLevel = 0;
                                loadedMip = t2d.loadedMipmapLevel;
                                ready = (t2d.IsRequestedMipmapLevelLoaded() && loadedMip == 0) || e.StreamFrames >= 90;
                            }
                            catch { ready = true; }
                        }
                        if (!ready) { anyPending = true; continue; }
                        e.Streaming = false;
                        if (e.Source != null && e.Coverage == null)
                        {
                            e.Coverage = BuildCoverage(e.Source, e.Key);
                            if (e.Coverage == null) e.Failed = true;
                            else Plugin.Log.LogInfo($"[Tattoos] Streamed '{e.Key}' ({e.Source.width}x{e.Source.height}, mip={loadedMip} in {e.StreamFrames}f -> {e.Coverage.width}x{e.Coverage.height}).");
                            needTrim = true;
                        }
                        if (t2d != null)
                        {
                            try { t2d.ClearRequestedMipmapLevel(); } catch { }
                        }
                    }
                }
                if (needTrim) TrimCache();
                if (anyPending) continue;

                var run = Waiters.ToArray();
                Waiters.Clear();
                foreach (var w in run)
                {
                    try { w(); }
                    catch (Exception ex) { Plugin.Log.LogWarning($"[Tattoos] Refresh after load failed: {ex.Message}"); }
                }
                if (Waiters.Count == 0) break;
            }
        }
        finally
        {
            _pumping = false;
            Waiters.Clear();
        }
    }

    // ------------------------------------------------------------------ conversion
    /// <summary>Game mask (coverage in Blue) -> (1, 1, 1, coverage) RGBA32, linear, clamped, at most 2048 px.</summary>
    private static Texture2D BuildCoverage(Texture src, string key)
    {
        if (src == null) return null;
        int w = src.width, h = src.height;
        int max = Mathf.Max(w, h);
        if (max > MaxResolution)
        {
            float k = MaxResolution / (float)max;
            w = Mathf.Max(4, Mathf.RoundToInt(w * k));
            h = Mathf.Max(4, Mathf.RoundToInt(h * k));
        }
        RenderTexture rt = null;
        var prev = RenderTexture.active;
        try
        {
            // Linear RT: stores exactly what the skin shader samples (an sRGB-flagged mask is decoded by the blit)
            rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, true)
            {
                name = "RM_TattooCoverage_" + key,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave
            };
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            Color32[] px = tex.GetPixels32();
            // Field writes only (no Color32 constructor per pixel: that is a native call on IL2CPP)
            for (int i = 0; i < px.Length; i++)
            {
                byte cov = px[i].b;
                px[i].r = 255;
                px[i].g = 255;
                px[i].b = 255;
                px[i].a = cov;
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Tattoos] Converting '{key}' to a coverage mask failed: {ex.Message}");
            return null;
        }
        finally
        {
            RenderTexture.active = prev;
            if (rt != null) RenderTexture.ReleaseTemporary(rt);
        }
    }

    /// <summary>Keeps at most <see cref="MaxCachedCoverage"/> converted masks. Composites are baked into each zone's
    /// RenderTexture, so dropping a coverage texture never changes what is on screen (it is rebuilt when needed).</summary>
    private static void TrimCache()
    {
        int n = 0;
        foreach (var e in Cache.Values) if (e.Coverage != null) n++;
        while (n > MaxCachedCoverage)
        {
            Entry oldest = null;
            foreach (var e in Cache.Values)
                if (e.Coverage != null && (oldest == null || e.LastUsed < oldest.LastUsed)) oldest = e;
            if (oldest == null) break;
            Release(oldest);
            Cache.Remove(oldest.Key);
            n--;
        }
    }

    private static void Release(Entry e)
    {
        if (e.Coverage != null) UnityEngine.Object.Destroy(e.Coverage);
        e.Coverage = null;
        e.Source = null;
        if (e.Ref != null && !e.Loading)
        {
            try { e.Ref.ReleaseAsset(); } catch { }
        }
        e.Ref = null;
    }
}
