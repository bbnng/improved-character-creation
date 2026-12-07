using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Awaken.Kandra;
using Awaken.TG.Assets;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Fights.NPCs;
using Awaken.TG.Main.Heroes.CharacterCreators;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RacemenuAvalon.Core;
using UnityEngine;

namespace RacemenuAvalon.Engines;

public enum CustomAssetCategory
{
    Hair,
    Beard,
    Eyes,
    Eyebrows,
    FaceTattoo,
    BodyTattoo,
    FaceSkin,
    BodySkin,
    FaceOverlay,
    BodyOverlay
}

public enum AssetSourceKind
{
    VanillaTemplate,
    CustomTexture,
    CustomObjMesh,
    CustomAssetBundle
}

public sealed class AssetEntry
{
    public string Id;
    public string DisplayName;
    public string PackName;
    public string Author;
    public CustomAssetCategory Category;
    public AssetSourceKind Source;
    public Gender GenderFilter; // Gender.None = unisex / any
    public int VanillaIndex = -1;
    public string FilePath;
    public string NormalMapPath;    // optional companion _normal.png
    public string PreviewImagePath; // optional companion _thumb.png / _preview.png / _icon.png
    // Mesh companions (hair / beard) and skin companions
    public string DiffusePath, AlphaPath, MaskPath, RootPath, IdPath, FlowPath;
    public PackItemMeta Meta;
    public string Stamp = "";       // file size + write time (cache invalidation)
}

[Serializable]
public sealed class PackManifest
{
    public string name;
    public string author;
    public string version;
    public string defaultGender; // "Any", "Male", "Female"
    public Dictionary<string, PackItemMeta> items;
}

/// <summary>Per-item pack.json metadata. Every field is optional.</summary>
[Serializable]
public sealed class PackItemMeta
{
    public string displayName;
    public string gender;   // "Any", "Male", "Female"
    public string preview;  // thumbnail file name
    public string normal;   // normal map file name
    // Hair / beard / skin companions (file names next to the asset)
    public string diffuse, alpha, mask, root, id, flow;
    // Hair / beard placement
    public bool? autoFit;   // default: true for .obj, false for .bundle
    public bool? conform;   // follow head shape / face sliders / sculpts (default true)
    public string units;    // auto | m | cm | mm
    public string upAxis;   // auto | y | z
    public string forward;  // auto | +z | -z
    public string space;    // .bundle: auto | bone (Head-bone local) | head (exported head .obj / bind space)
    public JToken offset;   // [x,y,z] metres, character space (+X right, +Y up, +Z toward the face)
    public JToken rotation; // [x,y,z] degrees
    public JToken scale;    // number or [x,y,z]
    public string material; // auto | hair (native game hair shader) | lit (HDRP/Lit)
    public string cover;    // auto | short | long | none  (hide under helmets / hoods like vanilla hair)
    // Textures
    public string maskMode; // tattoos & overlays: auto | alpha | luminance | inverse | channels | background | packed
    public bool? tintable;  // eyes: true = tinted by Eye Color (grayscale irises), false = keep the texture colours
}

/// <summary>
/// Discovers, indexes, previews and applies vanilla CharacterCreatorTemplate assets (incl. cross-gender) and custom
/// mod-pack Hairs, Beards, Eyes, Eyebrows, Tattoos, Skins and Overlays. Shader property names / channel layouts are the
/// ones the game itself uses (TattooFeature, EyebrowFeature, SkinTexturesFeature, EyeColorFeature, CharacterHairColor).
/// </summary>
public sealed class CustomAssetRegistry
{
    private readonly string _rootDir;
    private readonly string _thumbCacheDir;
    private readonly Dictionary<CustomAssetCategory, List<AssetEntry>> _catalog = new Dictionary<CustomAssetCategory, List<AssetEntry>>();
    private readonly Dictionary<string, AssetEntry> _byId = new Dictionary<string, AssetEntry>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Texture2D> _textureCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Texture2D> _processedCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _irisColorful = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Texture2D> _thumbCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ObjMeshIO.ObjData> _objCache = new Dictionary<string, ObjMeshIO.ObjData>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FittedMesh> _fitCache = new Dictionary<string, FittedMesh>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AssetBundle> _bundleCache = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedThumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private bool _vanillaHarvested;
    private int _thumbFrame = -1;

    private static readonly int DiffuseMapId = Shader.PropertyToID("_DiffuseMap");
    private static readonly int NormalMapId = Shader.PropertyToID("_NormalMap");
    private static readonly int MaskMapId = Shader.PropertyToID("_MaskMap");
    private static readonly int IrisBaseColorId = Shader.PropertyToID("_Iris_BaseColor");
    private static readonly int IrisTintId = Shader.PropertyToID("_Iris_Tint");
    private static readonly int TattooWyrdlookId = Shader.PropertyToID("_TattooWyrdlook");
    private static readonly int TattooMaskMapId = Shader.PropertyToID("_TattooMaskMap");
    private static readonly int TattooNormalMapId = Shader.PropertyToID("_TattooNormalMap");
    private static readonly int[] TattooColorIds = { Shader.PropertyToID("_TattooColorA"), Shader.PropertyToID("_TattooColorB"), Shader.PropertyToID("_TattooColorC"), Shader.PropertyToID("_TattooColorD") };
    private static readonly int[] TattooEmissiveIds = { Shader.PropertyToID("_TattooEmissiveA"), Shader.PropertyToID("_TattooEmissiveB"), Shader.PropertyToID("_TattooEmissiveC"), Shader.PropertyToID("_TattooEmissiveD") };

    public const int ThumbW = 128, ThumbH = 112;
    private const string ThumbVersion = "rm-thumb-v2";

    private sealed class FittedMesh
    {
        public Vector3[] Positions, Normals;
        public Vector2[] Uvs;
        public int[] Tris;
        public float[] SkinDist;
        public int[] AnchorHeadIdx, VAnchor;
        public float[] VWeight;
        public Vector3[][] AnchorBs;
        public Texture2D RootMap;
        public bool ExtendsBelowChin;
        public string Report;
    }

    public CustomAssetRegistry(string pluginDir)
    {
        _rootDir = pluginDir;
        _thumbCacheDir = Path.Combine(pluginDir, "Cache", "Thumbnails");
        foreach (CustomAssetCategory cat in Enum.GetValues(typeof(CustomAssetCategory)))
            _catalog[cat] = new List<AssetEntry>();
    }

    // =====================================================================================================
    // Catalog
    // =====================================================================================================
    public IReadOnlyList<AssetEntry> GetAssets(CustomAssetCategory category, Gender activeGender, bool allowCrossGender)
    {
        EnsureVanillaHarvested();
        var all = _catalog[category];
        if (allowCrossGender || activeGender == Gender.None)
            return all;
        return all.Where(a => a.GenderFilter == Gender.None || a.GenderFilter == activeGender).ToList();
    }

    public AssetEntry FindById(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        EnsureVanillaHarvested();
        return _byId.TryGetValue(id, out var entry) ? entry : null;
    }

    public static bool IsCustomId(string id) => !string.IsNullOrEmpty(id) && id.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Disk scan: only at startup and on the explicit "Rescan" button (never on menu open).</summary>
    public void ScanDiskAssets()
    {
        foreach (var list in _catalog.Values)
            list.RemoveAll(e => e.Source != AssetSourceKind.VanillaTemplate);
        foreach (var k in _byId.Where(kv => kv.Value.Source != AssetSourceKind.VanillaTemplate).Select(kv => kv.Key).ToList())
            _byId.Remove(k);
        ReleaseCaches();

        ScanFolderRoot(Path.Combine(_rootDir, "Assets"), "Custom");
        string packsDir = Path.Combine(_rootDir, "Packs");
        if (Directory.Exists(packsDir))
        {
            foreach (string packDir in Directory.GetDirectories(packsDir))
                ScanFolderRoot(packDir, Path.GetFileName(packDir));
        }

        int customCount = _byId.Values.Count(v => v.Source != AssetSourceKind.VanillaTemplate);
        Plugin.Log.LogInfo($"[Assets] Scanned disk assets: {customCount} custom items across Assets/ and Packs/.");
    }

    private void ReleaseCaches()
    {
        // GPU caches are keyed by file size + write time, so unchanged files keep their (possibly in-use) textures and
        // edited files simply get new entries: live materials never end up pointing at destroyed textures.
        _objCache.Clear();
        _failedThumbs.Clear();
        // Bundles stay loaded: unloading would break live instances.
    }

    private void ScanFolderRoot(string baseDir, string packName)
    {
        if (!Directory.Exists(baseDir)) return;
        string manifestPath = Path.Combine(baseDir, "pack.json");
        string manifestStamp = File.Exists(manifestPath) ? StampOf(manifestPath) : "";
        PackManifest manifest = TryLoadManifest(manifestPath);
        string resolvedPack = !string.IsNullOrWhiteSpace(manifest?.name) ? manifest.name.Trim() : packName;
        string author = manifest?.author?.Trim() ?? "";
        Gender defaultGender = ParseGender(manifest?.defaultGender, Gender.None);

        ScanMeshFolder(Path.Combine(baseDir, "Hairs"), CustomAssetCategory.Hair, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanMeshFolder(Path.Combine(baseDir, "Beards"), CustomAssetCategory.Beard, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "Eyes"), CustomAssetCategory.Eyes, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "Eyebrows"), CustomAssetCategory.Eyebrows, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "FaceTattoos"), CustomAssetCategory.FaceTattoo, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "BodyTattoos"), CustomAssetCategory.BodyTattoo, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "FaceSkins"), CustomAssetCategory.FaceSkin, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "BodySkins"), CustomAssetCategory.BodySkin, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "Overlays", "Face"), CustomAssetCategory.FaceOverlay, resolvedPack, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolder(Path.Combine(baseDir, "Overlays", "Body"), CustomAssetCategory.BodyOverlay, resolvedPack, author, defaultGender, manifest, manifestStamp);
    }

    private static PackManifest TryLoadManifest(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var m = JsonConvert.DeserializeObject<PackManifest>(File.ReadAllText(path));
            if (m?.items != null)
                m.items = new Dictionary<string, PackItemMeta>(m.items, StringComparer.OrdinalIgnoreCase);
            return m;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Failed to parse pack.json at {path}: {ex.Message}");
            return null;
        }
    }

    private static Gender ParseGender(string raw, Gender fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string l = raw.Trim().ToLowerInvariant();
        if (l == "male" || l == "m") return Gender.Male;
        if (l == "female" || l == "f") return Gender.Female;
        if (l == "any" || l == "both" || l == "unisex") return Gender.None;
        return fallback;
    }

    private static Gender InferGenderFromName(string baseName, Gender fallback)
    {
        if (string.IsNullOrEmpty(baseName)) return fallback;
        string l = baseName.ToLowerInvariant();
        if (l.EndsWith("_m") || l.EndsWith("_male") || l.EndsWith("-male")) return Gender.Male;
        if (l.EndsWith("_f") || l.EndsWith("_female") || l.EndsWith("-female")) return Gender.Female;
        return fallback;
    }

    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".tga" };

    private static string FindCompanion(string folder, string baseName, string metaName, params string[] suffixes)
    {
        if (!string.IsNullOrWhiteSpace(metaName))
        {
            string p = Path.Combine(folder, metaName.Trim());
            if (File.Exists(p)) return p;
        }
        foreach (string suf in suffixes)
        foreach (string ext in ImageExts)
        {
            string p = Path.Combine(folder, baseName + suf + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static bool IsHelperTextureName(string baseName)
    {
        string l = (baseName ?? "").ToLowerInvariant();
        string[] helpers = { "_normal", "_n", "_nrm", "_thumb", "_preview", "_icon", "_mask", "_roughness", "_metallic", "_alpha", "_root", "_id", "_flow" };
        foreach (var h in helpers) if (l.EndsWith(h)) return true;
        return false;
    }

    private static string StampOf(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return $"{fi.Length}-{fi.LastWriteTimeUtc.Ticks}";
        }
        catch { return "0"; }
    }

    private static PackItemMeta MetaFor(PackManifest manifest, string fileName, string name)
    {
        if (manifest?.items == null) return null;
        if (manifest.items.TryGetValue(fileName, out var meta)) return meta;
        return manifest.items.TryGetValue(name, out meta) ? meta : null;
    }

    private static string BuildEntryStamp(string mainPath, string manifestStamp, params string[] companionPaths)
    {
        var sb = new StringBuilder(64);
        sb.Append(StampOf(mainPath));
        if (!string.IsNullOrEmpty(manifestStamp)) sb.Append('|').Append(manifestStamp);
        if (companionPaths != null)
        {
            for (int i = 0; i < companionPaths.Length; i++)
                if (!string.IsNullOrEmpty(companionPaths[i])) sb.Append('|').Append(StampOf(companionPaths[i]));
        }
        return sb.ToString();
    }

    private void ScanMeshFolder(string folder, CustomAssetCategory cat, string packName, string author, Gender defaultGender, PackManifest manifest, string manifestStamp)
    {
        if (!Directory.Exists(folder)) return;
        ScanMeshFolderFlat(folder, cat, packName, author, defaultGender, manifest, manifestStamp);
        ScanMeshFolderFlat(Path.Combine(folder, "Male"), cat, packName, author, Gender.Male, manifest, manifestStamp);
        ScanMeshFolderFlat(Path.Combine(folder, "Female"), cat, packName, author, Gender.Female, manifest, manifestStamp);
    }

    private void ScanMeshFolderFlat(string folder, CustomAssetCategory cat, string packName, string author, Gender folderGender, PackManifest manifest, string manifestStamp)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.GetFiles(folder))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            AssetSourceKind kind;
            if (ext == ".obj") kind = AssetSourceKind.CustomObjMesh;
            else if (ext == ".bundle" || ext == ".unity3d") kind = AssetSourceKind.CustomAssetBundle;
            else continue;

            string fileName = Path.GetFileName(file);
            string name = Path.GetFileNameWithoutExtension(file);
            var meta = MetaFor(manifest, fileName, name);
            string niceName = !string.IsNullOrWhiteSpace(meta?.displayName) ? meta.displayName.Trim() : name.Replace('_', ' ');
            Gender g = ParseGender(meta?.gender, InferGenderFromName(name, folderGender));

            string prevPath = FindCompanion(folder, name, meta?.preview, "_thumb", "_preview", "_icon");
            string diffPath = FindCompanion(folder, name, meta?.diffuse, "", "_diffuse", "_albedo", "_basecolor", "_d");
            string alphaPath = FindCompanion(folder, name, meta?.alpha, "_alpha", "_opacity");
            string nrmPath = FindCompanion(folder, name, meta?.normal, "_normal", "_nrm", "_n");
            string maskPath = FindCompanion(folder, name, meta?.mask, "_mask");
            string rootPath = FindCompanion(folder, name, meta?.root, "_root");
            string idPath = FindCompanion(folder, name, meta?.id, "_id");
            string flowPath = FindCompanion(folder, name, meta?.flow, "_flow");

            Register(new AssetEntry
            {
                Id = $"custom:{packName}:{cat}:{name}",
                DisplayName = $"[{packName}] {niceName}",
                PackName = packName,
                Author = author,
                Category = cat,
                Source = kind,
                GenderFilter = g,
                FilePath = file,
                Meta = meta,
                Stamp = BuildEntryStamp(file, manifestStamp, prevPath, diffPath, alphaPath, nrmPath, maskPath, rootPath, idPath, flowPath),
                PreviewImagePath = prevPath,
                DiffusePath = diffPath,
                AlphaPath = alphaPath,
                NormalMapPath = nrmPath,
                MaskPath = maskPath,
                RootPath = rootPath,
                IdPath = idPath,
                FlowPath = flowPath
            });
        }
    }

    private void ScanTextureFolder(string folder, CustomAssetCategory cat, string packName, string author, Gender defaultGender, PackManifest manifest, string manifestStamp)
    {
        if (!Directory.Exists(folder)) return;
        ScanTextureFolderFlat(folder, cat, packName, author, defaultGender, manifest, manifestStamp);
        ScanTextureFolderFlat(Path.Combine(folder, "Male"), cat, packName, author, Gender.Male, manifest, manifestStamp);
        ScanTextureFolderFlat(Path.Combine(folder, "Female"), cat, packName, author, Gender.Female, manifest, manifestStamp);
    }

    private void ScanTextureFolderFlat(string folder, CustomAssetCategory cat, string packName, string author, Gender folderGender, PackManifest manifest, string manifestStamp)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.GetFiles(folder))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (Array.IndexOf(ImageExts, ext) < 0) continue;
            string fileName = Path.GetFileName(file);
            string name = Path.GetFileNameWithoutExtension(file);
            var meta = MetaFor(manifest, fileName, name);
            // Companion suffixes (_normal, _mask, _thumb ...) are helpers, unless pack.json lists the file as an item
            if (meta == null && IsHelperTextureName(name)) continue;
            // A file referenced as another item's companion is not an asset of its own
            if (manifest?.items != null && manifest.items.Values.Any(m => m != null && (string.Equals(m.normal, fileName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.preview, fileName, StringComparison.OrdinalIgnoreCase) || string.Equals(m.mask, fileName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.diffuse, fileName, StringComparison.OrdinalIgnoreCase) || string.Equals(m.alpha, fileName, StringComparison.OrdinalIgnoreCase))))
                continue;

            string niceName = !string.IsNullOrWhiteSpace(meta?.displayName) ? meta.displayName.Trim() : name.Replace('_', ' ');
            Gender g = ParseGender(meta?.gender, InferGenderFromName(name, folderGender));
            string nrmPath = FindCompanion(folder, name, meta?.normal, "_normal", "_nrm", "_n");
            string maskPath = FindCompanion(folder, name, meta?.mask, "_mask");
            string prevPath = FindCompanion(folder, name, meta?.preview, "_thumb", "_preview", "_icon");
            Register(new AssetEntry
            {
                Id = $"custom:{packName}:{cat}:{name}",
                DisplayName = $"[{packName}] {niceName}",
                PackName = packName,
                Author = author,
                Category = cat,
                Source = AssetSourceKind.CustomTexture,
                GenderFilter = g,
                FilePath = file,
                Meta = meta,
                Stamp = BuildEntryStamp(file, manifestStamp, nrmPath, maskPath, prevPath),
                NormalMapPath = nrmPath,
                MaskPath = maskPath,
                PreviewImagePath = prevPath
            });
        }
    }

    public void EnsureVanillaHarvested()
    {
        if (_vanillaHarvested) return;
        var tpl = TargetContext.GetTemplate();
        if (tpl == null) return;
        _vanillaHarvested = true;

        for (int i = 0; i < tpl.HairsCount; i++)
        {
            var m = tpl.Hair(Gender.Male, i);
            if (m.Asset != null && m.Asset.IsSet) Register(MakeVanilla(CustomAssetCategory.Hair, Gender.Male, i, $"Hair M #{i}"));
            var f = tpl.Hair(Gender.Female, i);
            if (f.Asset != null && f.Asset.IsSet) Register(MakeVanilla(CustomAssetCategory.Hair, Gender.Female, i, $"Hair F #{i}"));
        }
        for (int i = 0; i < tpl.BeardsCount; i++)
        {
            var m = tpl.Beard(Gender.Male, i);
            if (m.Asset != null && m.Asset.IsSet) Register(MakeVanilla(CustomAssetCategory.Beard, Gender.Male, i, $"Beard M #{i}"));
            var f = tpl.Beard(Gender.Female, i);
            if (f.Asset != null && f.Asset.IsSet) Register(MakeVanilla(CustomAssetCategory.Beard, Gender.Female, i, $"Beard F #{i}"));
        }
        for (int i = 0; i < tpl.EyebrowsCount; i++)
        {
            Register(MakeVanilla(CustomAssetCategory.Eyebrows, Gender.Male, i, $"Eyebrow M #{i}"));
            Register(MakeVanilla(CustomAssetCategory.Eyebrows, Gender.Female, i, $"Eyebrow F #{i}"));
        }
        for (int i = 0; i < tpl.FaceSkinCount; i++)
        {
            Register(MakeVanilla(CustomAssetCategory.FaceSkin, Gender.Male, i, $"Face Skin M #{i}"));
            Register(MakeVanilla(CustomAssetCategory.FaceSkin, Gender.Female, i, $"Face Skin F #{i}"));
        }
        for (int i = 0; i < tpl.FaceTattooCount; i++)
            Register(MakeVanilla(CustomAssetCategory.FaceTattoo, Gender.None, i, $"Face Tattoo #{i}"));
        for (int i = 0; i < tpl.BodyTattooCount; i++)
            Register(MakeVanilla(CustomAssetCategory.BodyTattoo, Gender.None, i, $"Body Tattoo #{i}"));

        Plugin.Log.LogInfo($"[Assets] Harvested vanilla CharacterCreatorTemplate: {tpl.HairsCount} hairs, {tpl.BeardsCount} beards, {tpl.EyebrowsCount} brows, {tpl.FaceSkinCount} face skins, {tpl.FaceTattooCount} face tats, {tpl.BodyTattooCount} body tats.");
    }

    private static AssetEntry MakeVanilla(CustomAssetCategory cat, Gender g, int index, string label) => new AssetEntry
    {
        Id = $"vanilla:{cat}:{g}:{index}",
        DisplayName = label,
        PackName = "Vanilla",
        Category = cat,
        Source = AssetSourceKind.VanillaTemplate,
        GenderFilter = g,
        VanillaIndex = index
    };

    private void Register(AssetEntry entry)
    {
        if (_byId.ContainsKey(entry.Id)) return;
        _byId[entry.Id] = entry;
        _catalog[entry.Category].Add(entry);
    }

    // =====================================================================================================
    // Texture loading & processing (all cached; never re-read from disk while the cache is warm)
    // =====================================================================================================
    private static Color32[] ReadPixels(string path, out int w, out int h)
    {
        w = h = 0;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
                return TgaDecoder.Decode(bytes, out w, out h);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!tex.LoadImage(bytes, false)) return null;
                w = tex.width; h = tex.height;
                return tex.GetPixels32();
            }
            finally { UnityEngine.Object.Destroy(tex); }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Failed to read image {path}: {ex.Message}");
            return null;
        }
    }

    private static Texture2D MakeTexture(Color32[] px, int w, int h, bool linear, string name, TextureWrapMode wrap = TextureWrapMode.Clamp, bool mips = true)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, mips, linear)
        {
            name = name,
            wrapMode = wrap,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        tex.SetPixels32(px);
        tex.Apply(mips, true);
        return tex;
    }

    /// <summary>Plain texture from disk (sRGB colour or linear data), cached.</summary>
    public Texture2D LoadTexture(string path, bool linear = false)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        string key = (linear ? "L|" : "S|") + path + "|" + StampOf(path);
        if (_textureCache.TryGetValue(key, out var cached) && cached != null) return cached;
        var px = ReadPixels(path, out int w, out int h);
        if (px == null) return null;
        var tex = MakeTexture(px, w, h, linear, Path.GetFileNameWithoutExtension(path), TextureWrapMode.Repeat);
        _textureCache[key] = tex;
        return tex;
    }

    private Texture2D GetProcessed(AssetEntry e, string kind, Func<Texture2D> build)
    {
        string key = kind + "|" + e.Id + "|" + e.Stamp;
        if (_processedCache.TryGetValue(key, out var t) && t != null) return t;
        t = build();
        if (t != null) _processedCache[key] = t;
        return t;
    }

    /// <summary>Tattoo mask in vanilla layout (ink in Blue = Channel C, alpha 1), auto-converted from any modder image.</summary>
    public Texture2D GetTattooMask(AssetEntry e) => GetProcessed(e, "tattoo", () =>
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        var mask = AssetTextureOps.ToTattooMask(px, w, h, e.Meta?.maskMode, out string used);
        Plugin.Log.LogInfo($"[Assets] Tattoo '{e.DisplayName}' -> Channel C mask ({used}, {w}x{h}).");
        return MakeTexture(mask, w, h, true, "RM_Tattoo_" + Path.GetFileNameWithoutExtension(e.FilePath));
    });

    /// <summary>Overlay coverage texture: white RGB, coverage in alpha (linear).</summary>
    public Texture2D GetOverlayCoverage(AssetEntry e) => GetProcessed(e, "overlay", () =>
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        var cov = AssetTextureOps.Coverage(px, w, h, e.Meta?.maskMode, out _);
        var o = new Color32[px.Length];
        for (int i = 0; i < o.Length; i++) o[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(cov[i] * 255f));
        return MakeTexture(o, w, h, true, "RM_Overlay_" + Path.GetFileNameWithoutExtension(e.FilePath));
    });

    /// <summary>
    /// Coverage texture (white RGB, coverage in alpha) of any custom disk tattoo or overlay for the Tattoo &amp; Overlay
    /// slots. Tattoos use the same coverage rule as their Channel C mask; a "packed" (expert RGBA) tattoo contributes its
    /// Channel C (Blue) ink.
    /// </summary>
    public Texture2D GetSlotCoverage(AssetEntry e)
    {
        if (e == null) return null;
        bool isTattoo = e.Category == CustomAssetCategory.FaceTattoo || e.Category == CustomAssetCategory.BodyTattoo;
        if (!isTattoo || !string.Equals(e.Meta?.maskMode, "packed", StringComparison.OrdinalIgnoreCase))
            return GetOverlayCoverage(e);
        return GetProcessed(e, "packedcov", () =>
        {
            var px = ReadPixels(e.FilePath, out int w, out int h);
            if (px == null) return null;
            for (int i = 0; i < px.Length; i++)
            {
                byte cov = px[i].b;
                px[i].r = 255; px[i].g = 255; px[i].b = 255; px[i].a = cov;
            }
            return MakeTexture(px, w, h, true, "RM_TattooCov_" + Path.GetFileNameWithoutExtension(e.FilePath));
        });
    }

    public Texture2D GetIrisTexture(AssetEntry e) => GetProcessed(e, "iris", () =>
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        AssetTextureOps.ProcessIris(px, w, h, out bool colorful);
        _irisColorful[e.Id] = e.Meta?.tintable != null ? !e.Meta.tintable.Value : colorful;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, false)
        {
            name = "RM_Iris_" + Path.GetFileNameWithoutExtension(e.FilePath),
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        tex.SetPixels32(px);
        tex.Apply(true, false);
        // Zero the border alpha on EVERY mip so the clamped iris sampling can never draw a '+' across the sclera
        for (int m = 0; m < tex.mipmapCount; m++)
        {
            int mw = Mathf.Max(1, w >> m), mh = Mathf.Max(1, h >> m);
            if (mw < 4 || mh < 4) break;
            var mp = tex.GetPixels32(m);
            AssetTextureOps.ClearBorderAlpha(mp, mw, mh, (m == 0 && mw >= 256 && mh >= 256) ? 2 : 1);
            tex.SetPixels32(mp, m);
        }
        tex.Apply(false, true);
        Plugin.Colors.MarkIrisTextureClean(tex);
        return tex;
    });

    public Texture2D GetEyebrowTexture(AssetEntry e) => GetProcessed(e, "brow", () =>
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        AssetTextureOps.ProcessEyebrow(px, w, h);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, false)
        {
            name = "RM_Brow_" + Path.GetFileNameWithoutExtension(e.FilePath),
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        tex.SetPixels32(px);
        tex.Apply(true, false);
        // Clear border alpha on every mip level so clamped brow UV tiling/offset never smears edges at distance
        for (int m = 0; m < tex.mipmapCount; m++)
        {
            int mw = Mathf.Max(1, w >> m), mh = Mathf.Max(1, h >> m);
            if (mw < 4 || mh < 4) break;
            var mp = tex.GetPixels32(m);
            AssetTextureOps.ClearBorderAlpha(mp, mw, mh, 1);
            tex.SetPixels32(mp, m);
        }
        tex.Apply(false, true);
        return tex;
    });

    private Texture2D GetHairDiffuse(AssetEntry e) => GetProcessed(e, "hairdiffuse", () =>
    {
        if (string.IsNullOrEmpty(e.DiffusePath)) return null;
        var px = ReadPixels(e.DiffusePath, out int w, out int h);
        if (px == null) return null;
        if (!string.IsNullOrEmpty(e.AlphaPath))
        {
            var ap = ReadPixels(e.AlphaPath, out int aw, out int ah);
            if (ap != null) AssetTextureOps.MergeAlpha(px, w, h, ap, aw, ah);
        }
        return MakeTexture(px, w, h, false, "RM_HairDiffuse_" + Path.GetFileNameWithoutExtension(e.DiffusePath), TextureWrapMode.Repeat);
    });

    // =====================================================================================================
    // Thumbnails (lazy, budgeted, memory + disk cached)
    // =====================================================================================================
    /// <summary>
    /// Returns a native-looking tile thumbnail, building at most one per frame so opening a tab never stalls.
    /// Order: modder _thumb image -> clay head/body render with the asset projected (or the fitted hair / beard) ->
    /// 2D composite with a contrast-safe backdrop. Returns false while the thumbnail is still queued.
    /// </summary>
    public bool TryGetThumbnail(AssetEntry entry, out Texture2D tex)
    {
        tex = null;
        if (entry == null || entry.Source == AssetSourceKind.VanillaTemplate) return true;
        // Eyes render as 2D iris discs and don't need HeadBindingCache at all
        var bind = entry.Category == CustomAssetCategory.Eyes ? null : HeadBindingCache.Get(Plugin.Target);
        string key = entry.Id + "|" + entry.Stamp + "|" + (bind?.MeshName ?? "-");
        if (_thumbCache.TryGetValue(key, out tex) && tex != null) return true;
        if (_failedThumbs.Contains(key)) return true;
        if (_thumbFrame == Time.frameCount) return false; // budget: one build per frame
        _thumbFrame = Time.frameCount;
        try
        {
            tex = BuildThumbnail(entry, bind, key);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Thumbnail for {entry.DisplayName} failed: {ex.Message}");
            tex = null;
        }
        if (tex != null) _thumbCache[key] = tex;
        else _failedThumbs.Add(key);
        return true;
    }

    /// <summary>Legacy synchronous accessor (thumbnail if ready, else null).</summary>
    public Texture2D GetPreviewTexture(AssetEntry entry) => TryGetThumbnail(entry, out var t) ? t : null;

    private string DiskThumbPath(string key, AssetEntry e)
    {
        string src = key + "|" + ThumbVersion + "|" + (e.PreviewImagePath ?? "") + "|" + StampOf(e.PreviewImagePath ?? "") + "|" + StampOf(e.DiffusePath ?? "");
        using var sha = SHA1.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(src));
        var sb = new StringBuilder(40);
        foreach (byte b in hash) sb.Append(b.ToString("x2"));
        return Path.Combine(_thumbCacheDir, sb + ".png");
    }

    private Texture2D BuildThumbnail(AssetEntry e, HeadBinding bind, string key)
    {
        // 1. Modder-supplied preview image (shown as-is, cropped/fit to the tile)
        if (!string.IsNullOrEmpty(e.PreviewImagePath))
        {
            var px = ReadPixels(e.PreviewImagePath, out int w, out int h);
            if (px != null)
                return MakeTexture(AssetTextureOps.ComposeTextureThumb(px, w, h, ThumbW, ThumbH, AssetTextureOps.ThumbStyle.Image), ThumbW, ThumbH, false, "RM_Thumb", TextureWrapMode.Clamp, false);
        }

        // 2. Disk cache
        string disk = DiskThumbPath(key, e);
        if (File.Exists(disk))
        {
            var px = ReadPixels(disk, out int w, out int h);
            if (px != null && w == ThumbW && h == ThumbH) return MakeTexture(px, w, h, false, "RM_Thumb", TextureWrapMode.Clamp, false);
        }

        Color32[] img = null;
        var head = bind?.Ref;
        switch (e.Category)
        {
            case CustomAssetCategory.Hair:
            case CustomAssetCategory.Beard:
                img = RenderMeshThumb(e, bind);
                break;
            case CustomAssetCategory.FaceTattoo:
            case CustomAssetCategory.FaceOverlay:
            case CustomAssetCategory.FaceSkin:
            case CustomAssetCategory.Eyebrows:
                if (head != null) img = RenderFaceTextureThumb(e, head);
                break;
            case CustomAssetCategory.BodyTattoo:
            case CustomAssetCategory.BodyOverlay:
            case CustomAssetCategory.BodySkin:
                var body = head != null ? HeadBindingCache.GetBody(Plugin.Target, head) : null;
                if (body != null) img = RenderBodyTextureThumb(e, body, head);
                break;
        }

        if (img == null && e.Source == AssetSourceKind.CustomTexture)
        {
            var px = ReadPixels(e.FilePath, out int w, out int h);
            if (px == null) return null;
            var style = e.Category switch
            {
                CustomAssetCategory.Eyes => AssetTextureOps.ThumbStyle.Iris,
                CustomAssetCategory.FaceTattoo or CustomAssetCategory.BodyTattoo => AssetTextureOps.ThumbStyle.Ink,
                CustomAssetCategory.FaceSkin or CustomAssetCategory.BodySkin => AssetTextureOps.ThumbStyle.Image,
                _ => AssetTextureOps.ThumbStyle.Auto
            };
            if (e.Category == CustomAssetCategory.Eyes) AssetTextureOps.ProcessIris(px, w, h, out _);
            img = AssetTextureOps.ComposeTextureThumb(px, w, h, ThumbW, ThumbH, style);
        }
        if (img == null) return null;

        var tex = MakeTexture(img, ThumbW, ThumbH, false, "RM_Thumb_" + e.Id, TextureWrapMode.Clamp, false);
        try
        {
            Directory.CreateDirectory(_thumbCacheDir);
            var tmp = new Texture2D(ThumbW, ThumbH, TextureFormat.RGBA32, false);
            tmp.SetPixels32(img);
            File.WriteAllBytes(disk, tmp.EncodeToPNG());
            UnityEngine.Object.Destroy(tmp);
        }
        catch { }
        return tex;
    }

    private static RasterLayer ClayLayer(HeadReference r, Func<byte, bool> kindFilter)
    {
        var L = new RasterLayer { Pos = r.Positions, Nrm = r.Normals, Uv = r.Uvs, Tris = r.Indices };
        if (kindFilter != null && r.Kinds != null && r.Kinds.Length == r.Positions.Length)
        {
            int tc = r.Indices.Length / 3;
            L.TriMask = new bool[tc];
            for (int t = 0; t < tc; t++)
            {
                int i0 = r.Indices[t * 3];
                L.TriMask[t] = i0 < r.Kinds.Length && kindFilter(r.Kinds[i0]);
            }
        }
        return L;
    }

    private Color32[] RenderFaceTextureThumb(AssetEntry e, HeadReference head)
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        var layers = new List<RasterLayer>();
        var skin = ClayLayer(head, k => k == HeadReference.KindSkin || k == HeadReference.KindEye);
        layers.Add(skin);
        switch (e.Category)
        {
            case CustomAssetCategory.FaceTattoo:
                skin.Mode = RasterLayerMode.ClayInk;
                skin.Tex = new RasterTexture(AssetTextureOps.ToTattooMask(px, w, h, e.Meta?.maskMode, out _), w, h);
                break;
            case CustomAssetCategory.FaceOverlay:
            {
                skin.Mode = RasterLayerMode.ClayInk;
                var cov = AssetTextureOps.Coverage(px, w, h, e.Meta?.maskMode, out _);
                var m = new Color32[px.Length];
                for (int i = 0; i < m.Length; i++) m[i] = new Color32(0, 0, (byte)(cov[i] * 255f), 255);
                skin.Tex = new RasterTexture(m, w, h);
                var st = AssetTextureOps.Analyze(px, w, h);
                if (st.HasAlpha && st.ContentLum > 0.12f)
                {
                    // Coloured makeup: show its own colour instead of generic ink
                    skin.Mode = RasterLayerMode.ClayOverlay;
                    skin.Tex = new RasterTexture(px, w, h);
                }
                break;
            }
            case CustomAssetCategory.FaceSkin:
                skin.Mode = RasterLayerMode.ClayAlbedo;
                skin.Tex = new RasterTexture(px, w, h);
                break;
            case CustomAssetCategory.Eyebrows:
            {
                AssetTextureOps.ProcessEyebrow(px, w, h);
                var brow = ClayLayer(head, k => k == HeadReference.KindBrow);
                brow.Mode = RasterLayerMode.HairStrands;
                brow.Tex = new RasterTexture(px, w, h);
                brow.Tint = new Color(0.30f, 0.24f, 0.19f, 1f);
                brow.AlphaClip = 0.25f;
                brow.DoubleSided = true;
                brow.UvScale = new Vector2(1.20f, 1.25f);   // vanilla brow material tiling
                brow.UvOffset = new Vector2(-0.15f, -0.20f);
                layers.Add(brow);
                break;
            }
        }
        // Frame the face (forehead to chin), slight 3/4 like the vanilla tattoo icons
        Vector3 mn = new Vector3(head.SkinCenter.x - 0.085f, head.ChinY - 0.02f, head.SkinMin.z);
        Vector3 mx = new Vector3(head.SkinCenter.x + 0.085f, head.SkullTopY - (e.Category == CustomAssetCategory.Eyebrows ? 0.05f : 0.0f), head.SkinMax.z);
        if (e.Category == CustomAssetCategory.Eyebrows) mn.y = head.NoseTipY - 0.01f;
        return ThumbnailRasterizer.Render(layers, ThumbW, ThumbH, head.ForwardSign, 14f, 4f, mn, mx, 0.03f);
    }

    private Color32[] RenderBodyTextureThumb(AssetEntry e, HeadReference body, HeadReference head)
    {
        var px = ReadPixels(e.FilePath, out int w, out int h);
        if (px == null) return null;
        var L = ClayLayer(body, null);
        if (e.Category == CustomAssetCategory.BodySkin) { L.Mode = RasterLayerMode.ClayAlbedo; L.Tex = new RasterTexture(px, w, h); }
        else
        {
            L.Mode = RasterLayerMode.ClayInk;
            L.Tex = new RasterTexture(AssetTextureOps.ToTattooMask(px, w, h, e.Meta?.maskMode, out _), w, h);
        }
        // Torso framing
        float top = head != null ? head.ChinY - 0.04f : body.SkinMax.y * 0.82f;
        Vector3 mn = new Vector3(body.SkinCenter.x - 0.26f, top - 0.62f, body.SkinMin.z);
        Vector3 mx = new Vector3(body.SkinCenter.x + 0.26f, top, body.SkinMax.z);
        return ThumbnailRasterizer.Render(new List<RasterLayer> { L }, ThumbW, ThumbH, body.ForwardSign, 0f, 0f, mn, mx, 0.03f);
    }

    private Color32[] RenderMeshThumb(AssetEntry e, HeadBinding bind)
    {
        bool isBeard = e.Category == CustomAssetCategory.Beard;
        Vector3[] pos; Vector3[] nrm; Vector2[] uv; int[] tris;
        if (e.Source == AssetSourceKind.CustomObjMesh)
        {
            // Thumbnails only need the fitted pose — skip anchor K-NN & head blendshape unpacking until the hair is actually equipped
            var fit = bind != null ? GetFitted(e, bind, needConformation: false) : null;
            if (fit != null) { pos = fit.Positions; nrm = fit.Normals; uv = fit.Uvs; tris = fit.Tris; }
            else
            {
                var raw = GetObj(e.FilePath);
                if (raw == null) return null;
                pos = raw.Positions; nrm = raw.Normals; uv = raw.Uvs; tris = raw.Triangles;
            }
        }
        else
        {
            if (!TryReadBundleGeometry(e, bind, out pos, out nrm, out uv, out tris)) return null;
        }
        if (pos == null || pos.Length == 0) return null;
        nrm ??= ComputeNormals(pos, tris);

        var layers = new List<RasterLayer>();
        HeadReference head = bind?.Ref;
        if (head != null)
            layers.Add(ClayLayer(head, k => k == HeadReference.KindSkin || k == HeadReference.KindEye));
        var hair = new RasterLayer { Pos = pos, Nrm = nrm, Uv = uv, Tris = tris, DoubleSided = true, Tint = new Color(0.40f, 0.31f, 0.23f, 1f) };
        int dw = 0, dh = 0;
        var diffusePx = e.DiffusePath != null ? ReadPixels(e.DiffusePath, out dw, out dh) : null;
        if (diffusePx != null && uv != null)
        {
            if (e.AlphaPath != null)
            {
                var ap = ReadPixels(e.AlphaPath, out int aw, out int ah);
                if (ap != null) AssetTextureOps.MergeAlpha(diffusePx, dw, dh, ap, aw, ah);
            }
            // Downsample big textures for fast sampling
            if (dw > 512 || dh > 512)
            {
                int nw = Mathf.Min(512, dw), nh = Mathf.Max(1, Mathf.RoundToInt(dh * (nw / (float)dw)));
                diffusePx = AssetTextureOps.Resample(diffusePx, dw, dh, nw, nh);
                dw = nw; dh = nh;
            }
            hair.Mode = RasterLayerMode.HairStrands;
            hair.Tex = new RasterTexture(diffusePx, dw, dh);
        }
        layers.Add(hair);

        HeadFit.Bounds(pos, out var mn, out var mx);
        if (head != null)
        {
            if (isBeard)
            {
                mn = Vector3.Min(mn, new Vector3(head.SkinCenter.x - 0.08f, head.ChinY - 0.03f, head.SkinMin.z));
                mx = Vector3.Max(mx, new Vector3(head.SkinCenter.x + 0.08f, head.EyeY, head.SkinMax.z));
            }
            else
            {
                mn = Vector3.Min(mn, new Vector3(head.SkinCenter.x - 0.09f, head.ChinY - 0.02f, head.SkinMin.z));
                mx = Vector3.Max(mx, new Vector3(head.SkinCenter.x + 0.09f, head.SkullTopY + 0.01f, head.SkinMax.z));
            }
        }
        return ThumbnailRasterizer.Render(layers, ThumbW, ThumbH, head?.ForwardSign ?? 1f, isBeard ? 22f : 32f, 6f, mn, mx, 0.05f);
    }

    private static Vector3[] ComputeNormals(Vector3[] pos, int[] tris)
    {
        var n = new Vector3[pos.Length];
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            int a = tris[t], b = tris[t + 1], c = tris[t + 2];
            if ((uint)a >= pos.Length || (uint)b >= pos.Length || (uint)c >= pos.Length) continue;
            Vector3 f = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            n[a] += f; n[b] += f; n[c] += f;
        }
        for (int i = 0; i < n.Length; i++) n[i] = n[i].sqrMagnitude > 1e-20f ? n[i].normalized : Vector3.up;
        return n;
    }

    // =====================================================================================================
    // Mesh data: OBJ parse + fit + conform anchors (cached per asset & head mesh)
    // =====================================================================================================
    private ObjMeshIO.ObjData GetObj(string path)
    {
        if (_objCache.TryGetValue(path, out var d) && d != null) return d;
        try { d = ObjMeshIO.LoadObjRaw(path); }
        catch (Exception ex) { Plugin.Log.LogWarning($"[Assets] OBJ parse failed {path}: {ex.Message}"); d = null; }
        if (d != null) _objCache[path] = d;
        return d;
    }

    private static Vector3 MetaVec(JToken t, Vector3 fallback)
    {
        try
        {
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if (t.Type == JTokenType.Float || t.Type == JTokenType.Integer) { float v = t.Value<float>(); return new Vector3(v, v, v); }
            if (t is JArray a && a.Count >= 3) return new Vector3(a[0].Value<float>(), a[1].Value<float>(), a[2].Value<float>());
            if (t is JObject o) return new Vector3(o.Value<float?>("x") ?? fallback.x, o.Value<float?>("y") ?? fallback.y, o.Value<float?>("z") ?? fallback.z);
        }
        catch { }
        return fallback;
    }

    private MeshFitOptions FitOptions(AssetEntry e, bool defaultAutoFit)
    {
        var m = e.Meta;
        return new MeshFitOptions
        {
            AutoFit = m?.autoFit ?? defaultAutoFit,
            IsBeard = e.Category == CustomAssetCategory.Beard,
            Units = m?.units ?? "auto",
            UpAxis = m?.upAxis ?? "auto",
            Forward = m?.forward ?? "auto",
            Offset = MetaVec(m?.offset, Vector3.zero),
            RotationEuler = MetaVec(m?.rotation, Vector3.zero),
            Scale = MetaVec(m?.scale, Vector3.one)
        };
    }

    private void EnsureConformation(FittedMesh f, HeadBinding bind)
    {
        if (f == null || bind?.Ref == null || f.AnchorHeadIdx != null) return;
        HeadFit.BuildAnchors(f.Positions, bind.Ref, out f.AnchorHeadIdx, out f.VAnchor, out f.VWeight, out f.SkinDist);
        f.AnchorBs = HeadBindingCache.ReadBlendshapeDeltas(bind.Mesh, f.AnchorHeadIdx);
    }

    private FittedMesh GetFitted(AssetEntry e, HeadBinding bind, bool needConformation)
    {
        string key = e.Id + "|" + e.Stamp + "|" + bind.MeshName;
        if (_fitCache.TryGetValue(key, out var f) && f != null)
        {
            if (needConformation) EnsureConformation(f, bind);
            return f;
        }
        var raw = GetObj(e.FilePath);
        if (raw == null || raw.Positions.Length == 0 || bind?.Ref == null) return null;
        var res = HeadFit.Fit(raw.Positions, raw.Normals, bind.Ref, FitOptions(e, true));
        f = BuildFitted(res.Positions, res.Normals ?? ComputeNormals(res.Positions, raw.Triangles), raw.Uvs, raw.Triangles, bind, needConformation);
        f.Report = res.Report;
        Plugin.Log.LogInfo($"[Assets] Fitted '{e.DisplayName}' onto '{bind.MeshName}': {res.Report}");
        _fitCache[key] = f;
        return f;
    }

    private static FittedMesh BuildFitted(Vector3[] pos, Vector3[] nrm, Vector2[] uv, int[] tris, HeadBinding bind, bool needConformation)
    {
        var f = new FittedMesh { Positions = pos, Normals = nrm, Uvs = uv, Tris = tris };
        HeadFit.Bounds(pos, out var mn, out _);
        f.ExtendsBelowChin = mn.y < bind.Ref.ChinY - 0.01f;
        if (needConformation)
        {
            HeadFit.BuildAnchors(pos, bind.Ref, out f.AnchorHeadIdx, out f.VAnchor, out f.VWeight, out f.SkinDist);
            f.AnchorBs = HeadBindingCache.ReadBlendshapeDeltas(bind.Mesh, f.AnchorHeadIdx);
        }
        return f;
    }

    /// <summary>Generated root-to-tip map (0 = scalp, 1 = tip) rasterized into the mesh's UV layout.</summary>
    private static Texture2D BuildRootMap(FittedMesh f)
    {
        if (f.Uvs == null || f.Tris == null) return null;
        const int S = 256;
        var sum = new float[S * S];
        var cnt = new float[S * S];
        var rv = HeadFit.RootValues(f.SkinDist);
        for (int t = 0; t + 2 < f.Tris.Length; t += 3)
        {
            int i0 = f.Tris[t], i1 = f.Tris[t + 1], i2 = f.Tris[t + 2];
            if ((uint)i0 >= f.Uvs.Length || (uint)i1 >= f.Uvs.Length || (uint)i2 >= f.Uvs.Length) continue;
            Vector2 a = f.Uvs[i0], b = f.Uvs[i1], c = f.Uvs[i2];
            Vector2 cen = (a + b + c) / 3f;
            Vector2 shift = new Vector2(Mathf.Floor(cen.x), Mathf.Floor(cen.y));
            a = (a - shift) * S; b = (b - shift) * S; c = (c - shift) * S;
            float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
            if (Mathf.Abs(area) < 1e-6f) continue;
            float inv = 1f / area;
            int x0 = Mathf.Max(0, (int)Mathf.Floor(Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), x1 = Mathf.Min(S - 1, (int)Mathf.Ceil(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int y0 = Mathf.Max(0, (int)Mathf.Floor(Mathf.Min(a.y, Mathf.Min(b.y, c.y)))), y1 = Mathf.Min(S - 1, (int)Mathf.Ceil(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float w0 = ((b.x - px) * (c.y - py) - (c.x - px) * (b.y - py)) * inv;
                float w1 = ((c.x - px) * (a.y - py) - (a.x - px) * (c.y - py)) * inv;
                float w2 = 1f - w0 - w1;
                if (w0 < -0.02f || w1 < -0.02f || w2 < -0.02f) continue;
                sum[y * S + x] += rv[i0] * w0 + rv[i1] * w1 + rv[i2] * w2;
                cnt[y * S + x] += 1f;
            }
        }
        var val = new float[S * S];
        var has = new bool[S * S];
        for (int i = 0; i < val.Length; i++) if (cnt[i] > 0f) { val[i] = sum[i] / cnt[i]; has[i] = true; }
        for (int it = 0; it < 4; it++) // dilate into the gutters
        {
            var nv = (float[])val.Clone(); var nh = (bool[])has.Clone();
            for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                int i = y * S + x;
                if (has[i]) continue;
                float s = 0; int n = 0;
                if (x > 0 && has[i - 1]) { s += val[i - 1]; n++; }
                if (x < S - 1 && has[i + 1]) { s += val[i + 1]; n++; }
                if (y > 0 && has[i - S]) { s += val[i - S]; n++; }
                if (y < S - 1 && has[i + S]) { s += val[i + S]; n++; }
                if (n > 0) { nv[i] = s / n; nh[i] = true; }
            }
            val = nv; has = nh;
        }
        var px32 = new Color32[S * S];
        for (int i = 0; i < px32.Length; i++)
        {
            byte g = (byte)Mathf.RoundToInt((has[i] ? val[i] : 0.5f) * 255f);
            px32[i] = new Color32(g, g, g, 255);
        }
        return MakeTexture(px32, S, S, true, "RM_HairRootMap", TextureWrapMode.Repeat);
    }

    // =====================================================================================================
    // Apply / remove
    // =====================================================================================================
    public async UniTask ApplyAssetAsync(TargetContext ctx, RaceMenuState state, AssetEntry entry)
    {
        if (ctx == null || !ctx.IsValid || entry == null) return;
        // NPCs: vanilla template parts would overwrite the NPC's own (saved) BodyFeatures for good - only disk assets,
        // which RaceMenu layers on top non-destructively, are offered there.
        if (ctx.IsNpc && entry.Source == AssetSourceKind.VanillaTemplate) return;
        switch (entry.Category)
        {
            case CustomAssetCategory.Hair:
                state.Assets.HairAssetId = entry.Id;
                await ApplyHairOrBeardAsync(ctx, state, entry, isBeard: false);
                break;
            case CustomAssetCategory.Beard:
                state.Assets.BeardAssetId = entry.Id;
                await ApplyHairOrBeardAsync(ctx, state, entry, isBeard: true);
                break;
            case CustomAssetCategory.Eyes:
                state.Assets.EyeTextureId = entry.Id;
                ApplyIris(ctx, state, entry);
                break;
            case CustomAssetCategory.Eyebrows:
                state.Assets.EyebrowAssetId = entry.Id;
                ApplyEyebrow(ctx, entry);
                break;
            case CustomAssetCategory.FaceSkin:
                state.Assets.FaceSkinAssetId = entry.Id;
                await ApplySkinAsync(ctx, entry, isFace: true);
                break;
            case CustomAssetCategory.BodySkin:
                state.Assets.BodySkinAssetId = entry.Id;
                await ApplySkinAsync(ctx, entry, isFace: false);
                break;
            case CustomAssetCategory.FaceTattoo:
                state.Assets.FaceTattooAssetId = entry.Id;
                ApplyTattoo(ctx, state, entry, isFace: true);
                break;
            case CustomAssetCategory.BodyTattoo:
                state.Assets.BodyTattooAssetId = entry.Id;
                ApplyTattoo(ctx, state, entry, isFace: false);
                break;
        }
    }

    /// <summary>Applies every saved selection (load, readiness re-apply, F8, preset load). Idempotent and cheap when nothing changed.</summary>
    public async UniTask ApplySelectedAsync(TargetContext ctx, RaceMenuState state)
    {
        var a = state?.Assets;
        if (a == null || ctx == null || !ctx.IsValid) return;
        await ApplyOrFallbackAsync(ctx, state, a.HairAssetId, CustomAssetCategory.Hair);
        await ApplyOrFallbackAsync(ctx, state, a.BeardAssetId, CustomAssetCategory.Beard);
        await ApplyOrFallbackAsync(ctx, state, a.EyeTextureId, CustomAssetCategory.Eyes);
        await ApplyOrFallbackAsync(ctx, state, a.EyebrowAssetId, CustomAssetCategory.Eyebrows);
        await ApplyOrFallbackAsync(ctx, state, a.FaceSkinAssetId, CustomAssetCategory.FaceSkin);
        await ApplyOrFallbackAsync(ctx, state, a.BodySkinAssetId, CustomAssetCategory.BodySkin);
        await ApplyOrFallbackAsync(ctx, state, a.FaceTattooAssetId, CustomAssetCategory.FaceTattoo);
        await ApplyOrFallbackAsync(ctx, state, a.BodyTattooAssetId, CustomAssetCategory.BodyTattoo);
    }

    private async UniTask ApplyOrFallbackAsync(TargetContext ctx, RaceMenuState state, string id, CustomAssetCategory cat)
    {
        if (string.IsNullOrEmpty(id)) return;
        var entry = FindById(id);
        if (entry != null)
        {
            await ApplyAssetAsync(ctx, state, entry);
            return;
        }
        // The pack was removed: never leave the character bald / blank - fall back to the saved vanilla part.
        if (IsCustomId(id) && (cat == CustomAssetCategory.Hair || cat == CustomAssetCategory.Beard) && !HasCustomMesh(ctx, cat == CustomAssetCategory.Beard))
        {
            Plugin.Log.LogWarning($"[Assets] Saved custom {cat} '{id}' is no longer installed; restoring the vanilla {cat}.");
            await RestoreVanillaHairOrBeardAsync(ctx, state, cat == CustomAssetCategory.Beard);
        }
    }

    /// <summary>Inventory / character-sheet HeroRenderer preview: mirrors every custom asset synchronously (no vanilla re-spawns).</summary>
    public void ApplySelectedToPreview(TargetContext ctx, RaceMenuState state)
    {
        var a = state?.Assets;
        if (a == null || ctx == null || !ctx.IsValid) return;
        try
        {
            ApplyCustomMeshToPreview(ctx, state, a.HairAssetId, isBeard: false);
            ApplyCustomMeshToPreview(ctx, state, a.BeardAssetId, isBeard: true);
            var eye = IsCustomId(a.EyeTextureId) ? FindById(a.EyeTextureId) : null;
            if (eye != null) ApplyIris(ctx, state, eye);
            var brow = IsCustomId(a.EyebrowAssetId) ? FindById(a.EyebrowAssetId) : null;
            if (brow != null) ApplyEyebrow(ctx, brow);
            var fs = IsCustomId(a.FaceSkinAssetId) ? FindById(a.FaceSkinAssetId) : null;
            if (fs != null) SetSkinTextures(ctx, fs, true);
            var bs = IsCustomId(a.BodySkinAssetId) ? FindById(a.BodySkinAssetId) : null;
            if (bs != null) SetSkinTextures(ctx, bs, false);
            var ft = IsCustomId(a.FaceTattooAssetId) ? FindById(a.FaceTattooAssetId) : null;
            if (ft != null) SetCustomTattooOnMaterials(ctx, state, ft, true, refreshOverlays: false);
            var bt = IsCustomId(a.BodyTattooAssetId) ? FindById(a.BodyTattooAssetId) : null;
            if (bt != null) SetCustomTattooOnMaterials(ctx, state, bt, false, refreshOverlays: false);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] Preview apply failed: {ex.Message}");
        }
    }

    private void ApplyCustomMeshToPreview(TargetContext ctx, RaceMenuState state, string id, bool isBeard)
    {
        if (!IsCustomId(id)) return;
        var e = FindById(id);
        if (e == null) return;
        HairMaterialFactory.CaptureFromTarget(ctx);
        HideVanillaMesh(ctx, isBeard);
        if (FindFollower(ctx, isBeard)?.AssetId == e.Id) return;
        RemoveCustomAttachedMesh(ctx, isBeard);
        AttachCustomMesh(ctx, state, e, isBeard);
    }

    /// <summary>Removes a custom selection and restores the vanilla part the creator / save points at.</summary>
    public async UniTask RemoveCustomAsync(TargetContext ctx, RaceMenuState state, CustomAssetCategory cat)
    {
        if (ctx == null || !ctx.IsValid || state == null) return;
        switch (cat)
        {
            case CustomAssetCategory.Hair:
            case CustomAssetCategory.Beard:
            {
                bool isBeard = cat == CustomAssetCategory.Beard;
                if (isBeard) state.Assets.BeardAssetId = ""; else state.Assets.HairAssetId = "";
                await RestoreVanillaHairOrBeardAsync(ctx, state, isBeard);
                break;
            }
            case CustomAssetCategory.Eyes:
                state.Assets.EyeTextureId = "";
                RestoreIris(ctx, state);
                break;
            case CustomAssetCategory.Eyebrows:
                state.Assets.EyebrowAssetId = "";
                RestoreVanillaEyebrow(ctx, state);
                break;
            case CustomAssetCategory.FaceSkin:
                state.Assets.FaceSkinAssetId = "";
                await RestoreVanillaSkinAsync(ctx, state, true);
                break;
            case CustomAssetCategory.BodySkin:
                state.Assets.BodySkinAssetId = "";
                await RestoreVanillaSkinAsync(ctx, state, false);
                break;
            case CustomAssetCategory.FaceTattoo:
                state.Assets.FaceTattooAssetId = "";
                ClearCustomTattooFromMaterials(ctx, true);
                RestoreVanillaTattoo(ctx, state, true);
                Plugin.Overlays.RefreshZoneDeferred(ctx, state, true);
                break;
            case CustomAssetCategory.BodyTattoo:
                state.Assets.BodyTattooAssetId = "";
                ClearCustomTattooFromMaterials(ctx, false);
                RestoreVanillaTattoo(ctx, state, false);
                Plugin.Overlays.RefreshZoneDeferred(ctx, state, false);
                break;
        }
    }

    public string GetActiveId(RaceMenuState state, CustomAssetCategory cat)
    {
        var a = state?.Assets;
        if (a == null) return "";
        return cat switch
        {
            CustomAssetCategory.Hair => a.HairAssetId,
            CustomAssetCategory.Beard => a.BeardAssetId,
            CustomAssetCategory.Eyes => a.EyeTextureId,
            CustomAssetCategory.Eyebrows => a.EyebrowAssetId,
            CustomAssetCategory.FaceSkin => a.FaceSkinAssetId,
            CustomAssetCategory.BodySkin => a.BodySkinAssetId,
            CustomAssetCategory.FaceTattoo => a.FaceTattooAssetId,
            CustomAssetCategory.BodyTattoo => a.BodyTattooAssetId,
            _ => ""
        } ?? "";
    }

    /// <summary>
    /// Vanilla Character Creator picked a part of this category: drop the custom one first so vanilla applies cleanly
    /// (also when the user re-clicks the vanilla tile that is still highlighted). Called from SetXxxIndex prefixes.
    /// </summary>
    public void OnVanillaPartSelected(CharacterCreator cc, CustomAssetCategory cat, int index, int currentIndex)
    {
        var state = Plugin.ActiveState;
        var ctx = Plugin.Target;
        if (state == null || cc == null) return;
        string id = GetActiveId(state, cat);
        if (string.IsNullOrEmpty(id)) return;
        ctx.Refresh();
        if (!ctx.IsValid) return;
        bool same = index == currentIndex;
        switch (cat)
        {
            case CustomAssetCategory.Hair:
            case CustomAssetCategory.Beard:
            {
                bool isBeard = cat == CustomAssetCategory.Beard;
                if (isBeard) state.Assets.BeardAssetId = ""; else state.Assets.HairAssetId = "";
                RemoveCustomAttachedMesh(ctx, isBeard);
                if (same) RestoreVanillaHairOrBeardAsync(ctx, state, isBeard).Forget();
                break;
            }
            case CustomAssetCategory.Eyebrows:
                state.Assets.EyebrowAssetId = "";
                if (same) RestoreVanillaEyebrow(ctx, state);
                break;
            case CustomAssetCategory.FaceSkin:
                state.Assets.FaceSkinAssetId = "";
                if (same) RestoreVanillaSkinAsync(ctx, state, true).Forget();
                break;
            case CustomAssetCategory.FaceTattoo:
            case CustomAssetCategory.BodyTattoo:
            {
                bool isFace = cat == CustomAssetCategory.FaceTattoo;
                if (isFace) state.Assets.FaceTattooAssetId = ""; else state.Assets.BodyTattooAssetId = "";
                ClearCustomTattooFromMaterials(ctx, isFace);
                if (same) RestoreVanillaTattoo(ctx, state, isFace);
                Plugin.Overlays.RefreshZoneDeferred(ctx, state, isFace);
                break;
            }
        }
    }

    /// <summary>Gender / preset / randomize in the creator: vanilla re-spawns every part, so custom parts are dropped.</summary>
    public void ClearAllCustomForVanillaReset(TargetContext ctx, RaceMenuState state)
    {
        if (state?.Assets == null) return;
        var a = state.Assets;
        bool hadIris = IsCustomId(a.EyeTextureId);
        bool hadFaceTat = IsCustomId(a.FaceTattooAssetId), hadBodyTat = IsCustomId(a.BodyTattooAssetId);
        a.HairAssetId = a.BeardAssetId = a.EyeTextureId = a.EyebrowAssetId = a.FaceSkinAssetId = a.BodySkinAssetId = a.FaceTattooAssetId = a.BodyTattooAssetId = "";
        if (ctx == null || !ctx.IsValid) return;
        RemoveCustomAttachedMesh(ctx, false);
        RemoveCustomAttachedMesh(ctx, true);
        if (hadIris) RestoreIris(ctx, state);
        if (hadFaceTat) ClearCustomTattooFromMaterials(ctx, true);
        if (hadBodyTat) ClearCustomTattooFromMaterials(ctx, false);
        if (hadFaceTat) Plugin.Overlays.RefreshZoneDeferred(ctx, state, true);
        if (hadBodyTat) Plugin.Overlays.RefreshZoneDeferred(ctx, state, false);
    }

    /// <summary>Rescan button: re-read packs and rebuild the custom parts on the target so edited files show at once.</summary>
    public async UniTask RescanAndReapplyAsync(TargetContext ctx, RaceMenuState state)
    {
        ScanDiskAssets();
        if (ctx == null || !ctx.IsValid || state == null) return;
        RemoveCustomAttachedMesh(ctx, false);
        RemoveCustomAttachedMesh(ctx, true);
        await ApplySelectedAsync(ctx, state);
        Plugin.Overlays.ApplyAll(ctx, state);
    }

    // ---------------------------------------------------------------------------------------------------- Hair / beard
    private async UniTask ApplyHairOrBeardAsync(TargetContext ctx, RaceMenuState state, AssetEntry entry, bool isBeard)
    {
        if (entry.Source == AssetSourceKind.VanillaTemplate)
        {
            RemoveCustomAttachedMesh(ctx, isBeard);
            var tpl = TargetContext.GetTemplate();
            if (tpl == null) return;
            Gender g = entry.GenderFilter != Gender.None ? entry.GenderFilter : ctx.CurrentGender;
            ARAssetReference asset = isBeard ? tpl.Beard(g, entry.VanillaIndex).Asset : tpl.Hair(g, entry.VanillaIndex).Asset;
            await SetVanillaMeshAsync(ctx, asset, isBeard);
            Plugin.Morphs.ApplyAll(ctx, state);
            Plugin.Colors.ApplyAll(ctx, state.Colors);
            return;
        }

        var existing = FindFollower(ctx, isBeard);
        var bind = HeadBindingCache.Get(ctx);
        if (existing != null && existing.AssetId == entry.Id && (bind == null || existing.HeadMeshName == bind.MeshName))
        {
            HideVanillaMesh(ctx, isBeard);
            ApplyHairColorsToFollower(ctx, state, existing);
            return;
        }

        // Capture a native hair material template BEFORE the vanilla hair goes away
        HairMaterialFactory.CaptureFromTarget(ctx);
        RemoveCustomAttachedMesh(ctx, isBeard);
        HideVanillaMesh(ctx, isBeard);
        AttachCustomMesh(ctx, state, entry, isBeard);
    }

    private static void HideVanillaMesh(TargetContext ctx, bool isBeard)
    {
        if (ctx != null && ctx.IsNpc)
        {
            // Never clear an NPC's saved Hair / Beard feature (it could not be restored after a save): hide its renderers.
            SetNpcVanillaHairHidden(ctx, isBeard, hidden: true);
            return;
        }
        var f = ctx.Features;
        if (f == null) return;
        if (isBeard) { if (f.Beard != null) f.Beard = null; }
        else if (f.Hair != null) f.Hair = null;
    }

    private static async UniTask SetVanillaMeshAsync(TargetContext ctx, ARAssetReference asset, bool isBeard)
    {
        var features = ctx.Features;
        if (features == null) return;
        var feature = asset != null && asset.IsSet ? new MeshFeature(asset) : null;
        features.MutableSetterAsyncLock = true;
        try
        {
            if (isBeard) features.Beard = await features.ChangeMutableFeatureAsync(features.Beard, feature);
            else features.Hair = await features.ChangeMutableFeatureAsync(features.Hair, feature);
        }
        finally
        {
            features.MutableSetterAsyncLock = false;
        }
    }

    /// <summary>
    /// Hides / shows the NPC's own (vanilla) hair or beard renderers without touching its saved BodyFeatures. The game
    /// respawns them visible after a reload / re-stream; the NPC apply pipeline hides them again while a custom part is worn.
    /// </summary>
    public static void SetNpcVanillaHairHidden(TargetContext ctx, bool isBeard, bool hidden)
    {
        if (ctx?.RootObject == null) return;
        try
        {
            foreach (var hc in ctx.RootObject.GetComponentsInChildren<HairController>(true))
            {
                if (hc == null || hc.IsBeard != isBeard) continue;
                if (hc.GetComponentInParent<RmCustomMeshFollower>() != null) continue;
                foreach (var kr in hc.GetComponentsInChildren<KandraRenderer>(true))
                    if (kr != null && kr.enabled == hidden) kr.enabled = !hidden;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Assets] NPC hair visibility toggle failed: {ex.Message}");
        }
    }

    /// <summary>Puts back everything an NPC wore before RaceMenu touched it (custom meshes removed, vanilla hair shown).</summary>
    public void RestoreNpcVanilla(TargetContext ctx)
    {
        if (ctx == null || !ctx.IsNpc) return;
        RemoveCustomAttachedMesh(ctx, isBeard: false);
        RemoveCustomAttachedMesh(ctx, isBeard: true);
        SetNpcVanillaHairHidden(ctx, isBeard: false, hidden: false);
        SetNpcVanillaHairHidden(ctx, isBeard: true, hidden: false);
        ClearCustomTattooFromMaterials(ctx, true);
        ClearCustomTattooFromMaterials(ctx, false);
    }

    private async UniTask RestoreVanillaHairOrBeardAsync(TargetContext ctx, RaceMenuState state, bool isBeard)
    {
        RemoveCustomAttachedMesh(ctx, isBeard);
        if (ctx.IsNpc)
        {
            SetNpcVanillaHairHidden(ctx, isBeard, hidden: false);
            return;
        }
        var tpl = TargetContext.GetTemplate();
        if (tpl == null || ctx.Features == null) return;
        Gender g = ctx.CurrentGender;
        int idx;
        var cc = ctx.ActiveCreator;
        if (cc != null) idx = isBeard ? cc.GetBeardIndex() : cc.GetHairIndex();
        else if (state?.Vanilla != null && state.Vanilla.Captured) idx = isBeard ? state.Vanilla.Beard : state.Vanilla.Hair;
        else return; // in-world without a captured vanilla selection: nothing to restore to
        int count = isBeard ? tpl.CalculateBeardsCount(g) : tpl.CalculateHairsCount(g);
        if (idx < 0 || idx >= count) return;
        var asset = isBeard ? tpl.Beard(g, idx).Asset : tpl.Hair(g, idx).Asset;
        await SetVanillaMeshAsync(ctx, asset, isBeard);
        if (state != null)
        {
            Plugin.Morphs.ApplyAll(ctx, state);
            Plugin.Colors.ApplyAll(ctx, state.Colors);
        }
    }

    public static RmCustomMeshFollower FindFollower(TargetContext ctx, bool isBeard)
    {
        if (ctx?.RootObject == null) return null;
        foreach (var f in ctx.RootObject.GetComponentsInChildren<RmCustomMeshFollower>(true))
            if (f != null && f.IsBeard == isBeard) return f;
        return null;
    }

    private static bool HasCustomMesh(TargetContext ctx, bool isBeard) => FindFollower(ctx, isBeard) != null;

    public void RemoveCustomAttachedMesh(TargetContext ctx, bool isBeard)
    {
        if (ctx?.RootObject == null) return;
        foreach (var f in ctx.RootObject.GetComponentsInChildren<RmCustomMeshFollower>(true))
        {
            if (f == null || f.IsBeard != isBeard) continue;
            f.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(f.gameObject);
        }
    }

    private void AttachCustomMesh(TargetContext ctx, RaceMenuState state, AssetEntry entry, bool isBeard)
    {
        var bind = HeadBindingCache.Get(ctx);
        var headRenderer = ctx.FindHeadRenderer();
        Transform headBone = null;
        if (bind != null && ctx.Rig?.bones != null && bind.HeadRigIndex >= 0 && bind.HeadRigIndex < ctx.Rig.bones.Length)
            headBone = ctx.Rig.bones[bind.HeadRigIndex];
        headBone ??= ctx.FindHeadBone();
        if (headBone == null) return;

        string prefix = isBeard ? "RM_CustomBeard_" : "RM_CustomHair_";
        var go = new GameObject(prefix + Path.GetFileNameWithoutExtension(entry.FilePath));
        go.SetActive(false);
        go.transform.SetParent(headBone, false);
        go.layer = headRenderer != null ? headRenderer.gameObject.layer : headBone.gameObject.layer;
        var follower = go.AddComponent<RmCustomMeshFollower>();
        follower.AssetId = entry.Id;
        follower.IsBeard = isBeard;
        follower.Rig = ctx.Rig;
        follower.HeadBone = headBone;
        follower.HeadRigIndex = bind?.HeadRigIndex ?? -1;
        follower.BindPose = bind?.HeadBindPose ?? Matrix4x4.identity;
        follower.HeadRenderer = headRenderer;
        follower.Features = ctx.Features;
        follower.HeadMeshName = bind?.MeshName;
        bool conform = entry.Meta?.conform ?? true;

        bool ok = entry.Source == AssetSourceKind.CustomObjMesh
            ? BuildObjParts(entry, bind, follower, conform)
            : BuildBundleParts(entry, bind, follower, conform);
        if (!ok)
        {
            UnityEngine.Object.Destroy(go);
            Plugin.Log.LogWarning($"[Assets] Could not attach {entry.DisplayName}.");
            return;
        }

        string cover = (entry.Meta?.cover ?? "auto").ToLowerInvariant();
        follower.CoverType = isBeard ? CoverType.Beard
            : cover == "none" ? CoverType.None
            : cover == "short" ? CoverType.ShortHair
            : cover == "long" ? CoverType.LongHair
            : (_lastFitBelowChin ? CoverType.LongHair : CoverType.ShortHair);
        if (isBeard && cover == "none") follower.CoverType = CoverType.None;

        go.SetActive(true);
        ApplyHairColorsToFollower(ctx, state, follower);
        Plugin.Log.LogInfo($"[Assets] Attached custom {(isBeard ? "beard" : "hair")}: {entry.DisplayName} ({follower.Parts.Count} part(s), conform={follower.CanConform}).");
    }

    private bool _lastFitBelowChin;

    private bool BuildObjParts(AssetEntry e, HeadBinding bind, RmCustomMeshFollower follower, bool conform)
    {
        Vector3[] pos, nrm; Vector2[] uv; int[] tris;
        FittedMesh fit = bind != null ? GetFitted(e, bind, needConformation: true) : null;
        if (fit != null) { pos = fit.Positions; nrm = fit.Normals; uv = fit.Uvs; tris = fit.Tris; }
        else
        {
            var raw = GetObj(e.FilePath);
            if (raw == null || raw.Positions.Length == 0) return false;
            pos = raw.Positions; nrm = raw.Normals ?? ComputeNormals(raw.Positions, raw.Triangles); uv = raw.Uvs; tris = raw.Triangles;
        }
        _lastFitBelowChin = fit?.ExtendsBelowChin ?? false;

        var mesh = new Mesh
        {
            name = "RM_" + Path.GetFileNameWithoutExtension(e.FilePath),
            indexFormat = pos.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
        };
        mesh.SetVertices(pos);
        if (nrm != null && nrm.Length == pos.Length) mesh.SetNormals(nrm);
        if (uv != null && uv.Length == pos.Length) mesh.SetUVs(0, uv);
        mesh.SetTriangles(tris, 0);
        if (nrm == null) mesh.RecalculateNormals();
        if (uv != null) mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        mesh.MarkDynamic();

        var partGo = new GameObject("Mesh");
        partGo.layer = follower.gameObject.layer;
        partGo.transform.SetParent(follower.transform, false);
        var mf = partGo.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = partGo.AddComponent<MeshRenderer>();

        // Native hair material + companions
        Texture root = null;
        if (!string.IsNullOrEmpty(e.RootPath)) root = LoadTexture(e.RootPath, true);
        else if (fit != null)
        {
            fit.RootMap ??= BuildRootMap(fit);
            root = fit.RootMap;
        }
        var diffuse = GetHairDiffuse(e);
        var mat = HairMaterialFactory.Create(e.Meta?.material, diffuse,
            LoadTexture(e.NormalMapPath, true), LoadTexture(e.MaskPath, true), LoadTexture(e.FlowPath, true), root, LoadTexture(e.IdPath, true), out bool native);
        if (mat != null)
        {
            mr.sharedMaterial = mat;
            follower.OwnedMaterials.Add(mat);
        }
        if (!native) Plugin.Log.LogInfo($"[Assets] {e.DisplayName}: using HDRP/Lit fallback material (no native hair template available).");

        var part = new RmCustomMeshFollower.Part { Filter = mf, Renderer = mr, Instance = mesh, BaseVerts = pos };
        if (conform && fit != null && bind != null)
        {
            part.VAnchor = fit.VAnchor;
            part.VWeight = fit.VWeight;
            follower.AnchorHeadIdx = fit.AnchorHeadIdx;
            follower.AnchorBsDeltas = fit.AnchorBs ?? Array.Empty<Vector3[]>();
        }
        follower.Parts.Add(part);
        follower.MarkConformDirty();
        return true;
    }

    private AssetBundle GetBundle(string path)
    {
        if (_bundleCache.TryGetValue(path, out var b) && b != null) return b;
        try { b = AssetBundle.LoadFromFile(path); }
        catch { b = null; }
        if (b == null) { Plugin.Log.LogWarning($"[Assets] Could not load AssetBundle: {path}"); return null; }
        _bundleCache[path] = b;
        return b;
    }

    private static GameObject PickPrefab(AssetBundle bundle)
    {
        var prefabs = bundle.LoadAllAssets<GameObject>();
        if (prefabs == null || prefabs.Length == 0) return null;
        return prefabs.FirstOrDefault(p => p.GetComponentInChildren<Renderer>(true) != null) ?? prefabs[0];
    }

    private bool TryReadBundleGeometry(AssetEntry e, HeadBinding bind, out Vector3[] pos, out Vector3[] nrm, out Vector2[] uv, out int[] tris)
    {
        pos = null; nrm = null; uv = null; tris = null;
        var bundle = GetBundle(e.FilePath);
        var prefab = bundle != null ? PickPrefab(bundle) : null;
        if (prefab == null) return false;
        var P = new List<Vector3>(); var N = new List<Vector3>(); var U = new List<Vector2>(); var T = new List<int>();
        foreach (var (mesh, m, _, _) in EnumerateBundleMeshes(prefab, e, bind))
        {
            if (mesh == null || !mesh.isReadable) continue;
            int b0 = P.Count;
            var v = mesh.vertices; var n = mesh.normals; var t = mesh.uv; var tr = mesh.triangles;
            Matrix4x4 nm = m.inverse.transpose;
            for (int i = 0; i < v.Length; i++)
            {
                P.Add(m.MultiplyPoint3x4(v[i]));
                N.Add(n != null && n.Length == v.Length ? nm.MultiplyVector(n[i]).normalized : Vector3.up);
                U.Add(t != null && t.Length == v.Length ? t[i] : Vector2.zero);
            }
            foreach (int k in tr) T.Add(b0 + k);
        }
        if (P.Count == 0) return false;
        pos = P.ToArray(); nrm = N.ToArray(); uv = U.ToArray(); tris = T.ToArray();
        return true;
    }

    /// <summary>Meshes of a bundle prefab with their matrix into head BIND space.</summary>
    private IEnumerable<(Mesh mesh, Matrix4x4 toBind, Material[] mats, string name)> EnumerateBundleMeshes(GameObject prefab, AssetEntry e, HeadBinding bind)
    {
        string space = (e.Meta?.space ?? "auto").ToLowerInvariant();
        Matrix4x4 bindInv = bind != null ? bind.HeadBindPose.inverse : Matrix4x4.identity;
        Matrix4x4 rootInv = prefab.transform.worldToLocalMatrix;
        foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
        {
            var r = mf.GetComponent<MeshRenderer>();
            if (mf.sharedMesh == null || r == null) continue;
            Matrix4x4 local = rootInv * mf.transform.localToWorldMatrix;
            bool bindSpace = space == "head" || space == "bind";
            yield return (mf.sharedMesh, bindSpace ? local : bindInv * local, r.sharedMaterials, mf.name);
        }
        foreach (var smr in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null) continue;
            // Pre-rigged meshes are authored in the character's model (bind) space
            bool boneSpace = space == "bone";
            Matrix4x4 local = rootInv * smr.transform.localToWorldMatrix;
            yield return (smr.sharedMesh, boneSpace ? bindInv * local : local, smr.sharedMaterials, smr.name);
        }
    }

    private bool BuildBundleParts(AssetEntry e, HeadBinding bind, RmCustomMeshFollower follower, bool conform)
    {
        var bundle = GetBundle(e.FilePath);
        var prefab = bundle != null ? PickPrefab(bundle) : null;
        if (prefab == null) return false;
        bool autoFit = e.Meta?.autoFit ?? false;
        var opts = FitOptions(e, false);
        int parts = 0;
        var allPos = new List<Vector3>();
        var partList = new List<(RmCustomMeshFollower.Part part, int start, int count)>();
        _lastFitBelowChin = false;
        foreach (var (srcMesh, toBind, mats, name) in EnumerateBundleMeshes(prefab, e, bind))
        {
            var partGo = new GameObject(name);
            partGo.layer = follower.gameObject.layer;
            partGo.transform.SetParent(follower.transform, false);
            var mf = partGo.AddComponent<MeshFilter>();
            var mr = partGo.AddComponent<MeshRenderer>();
            var clones = new Material[mats?.Length ?? 0];
            for (int i = 0; i < clones.Length; i++)
            {
                if (mats[i] == null) continue;
                clones[i] = new Material(mats[i]);
                HairMaterialFactory.DisableKandraKeyword(clones[i]);
                follower.OwnedMaterials.Add(clones[i]);
            }
            mr.sharedMaterials = clones;
            var part = new RmCustomMeshFollower.Part { Filter = mf, Renderer = mr };
            if (srcMesh.isReadable)
            {
                var inst = UnityEngine.Object.Instantiate(srcMesh);
                inst.name = "RM_" + srcMesh.name;
                var v = srcMesh.vertices;
                var bv = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++) bv[i] = toBind.MultiplyPoint3x4(v[i]);
                if (autoFit && bind?.Ref != null)
                {
                    var res = HeadFit.Fit(bv, null, bind.Ref, opts);
                    bv = res.Positions;
                    Plugin.Log.LogInfo($"[Assets] Fitted bundle part '{name}': {res.Report}");
                }
                else if (bind?.Ref != null)
                {
                    HeadFit.ApplyUserTransformOnly(bv, bind.Ref, opts); // pack.json offset / rotation / scale
                }
                inst.SetVertices(bv);
                inst.RecalculateNormals();
                inst.RecalculateTangents();
                inst.RecalculateBounds();
                inst.MarkDynamic();
                mf.sharedMesh = inst;
                part.Instance = inst;
                part.BaseVerts = bv;
                partList.Add((part, allPos.Count, bv.Length));
                allPos.AddRange(bv);
            }
            else
            {
                // Not readable: render as authored (no fit / conform), placed by its matrix in bind space
                mf.sharedMesh = srcMesh;
                partGo.transform.localPosition = toBind.GetColumn(3);
                Vector3 cz = toBind.GetColumn(2), cy = toBind.GetColumn(1);
                if (cz.sqrMagnitude > 1e-12f && cy.sqrMagnitude > 1e-12f) partGo.transform.localRotation = Quaternion.LookRotation(cz, cy);
                partGo.transform.localScale = new Vector3(((Vector3)toBind.GetColumn(0)).magnitude, cy.magnitude, cz.magnitude);
            }
            follower.Parts.Add(part);
            parts++;
        }
        if (parts == 0) return false;

        if (conform && bind?.Ref != null && allPos.Count > 0)
        {
            var all = allPos.ToArray();
            HeadFit.BuildAnchors(all, bind.Ref, out var anchorIdx, out var vA, out var vW, out _);
            follower.AnchorHeadIdx = anchorIdx;
            follower.AnchorBsDeltas = HeadBindingCache.ReadBlendshapeDeltas(bind.Mesh, anchorIdx);
            foreach (var (part, start, count) in partList)
            {
                part.VAnchor = new int[count * 3];
                part.VWeight = new float[count * 3];
                Array.Copy(vA, start * 3, part.VAnchor, 0, count * 3);
                Array.Copy(vW, start * 3, part.VWeight, 0, count * 3);
            }
            HeadFit.Bounds(all, out var mn, out _);
            _lastFitBelowChin = mn.y < bind.Ref.ChinY - 0.01f;
        }
        follower.MarkConformDirty();
        return true;
    }

    /// <summary>Hair / Beard Color (override or the vanilla colour config) on a custom mesh's materials.</summary>
    public void ApplyHairColorsToFollower(TargetContext ctx, RaceMenuState state, RmCustomMeshFollower f)
    {
        if (f == null) return;
        var colors = state?.Colors;
        HairColorOverride cfg = null;
        if (colors != null)
        {
            if (!f.IsBeard && colors.HairColor.Enabled) cfg = colors.HairColor;
            else if (f.IsBeard) cfg = colors.SyncBeardToHair && colors.HairColor.Enabled ? colors.HairColor : (colors.BeardColor.Enabled ? colors.BeardColor : null);
        }
        var vanilla = cfg == null ? HairMaterialFactory.GetVanillaHairConfig(ctx?.Features, f.IsBeard) : null;
        foreach (var m in f.Materials)
        {
            if (cfg != null) ColorOverrideEngine.ApplyHairPropertiesToMaterial(m, cfg);
            else if (vanilla != null)
            {
                if (m.shader != null && m.shader.name == HairMaterialFactory.RealHairShader) vanilla.data.ApplyTo(m, f.IsBeard);
                else
                {
                    var c = vanilla.data.diffuseColor.active ? vanilla.data.diffuseColor.value : vanilla.data.tint;
                    ColorOverrideEngine.ApplyLitHairColor(m, c);
                }
            }
        }
    }

    /// <summary>Re-applies hair / beard colours to every custom mesh on the target (called after any colour change).</summary>
    public void RefreshCustomHairColors(TargetContext ctx, RaceMenuState state)
    {
        if (ctx?.RootObject == null) return;
        foreach (var f in ctx.RootObject.GetComponentsInChildren<RmCustomMeshFollower>(true))
            ApplyHairColorsToFollower(ctx, state, f);
    }

    public void ApplyHairOverrideToCustom(TargetContext ctx, HairColorOverride cfg, bool isBeard)
    {
        if (ctx?.RootObject == null || cfg == null) return;
        foreach (var f in ctx.RootObject.GetComponentsInChildren<RmCustomMeshFollower>(true))
        {
            if (f == null || f.IsBeard != isBeard) continue;
            foreach (var m in f.Materials) ColorOverrideEngine.ApplyHairPropertiesToMaterial(m, cfg);
        }
    }

    /// <summary>Face sliders / sculpt changed: let custom meshes re-conform right away.</summary>
    public void NotifyHeadShapeChanged(TargetContext ctx)
    {
        if (ctx?.RootObject == null) return;
        foreach (var f in ctx.RootObject.GetComponentsInChildren<RmCustomMeshFollower>(true))
            f.MarkConformDirty();
    }

    // ---------------------------------------------------------------------------------------------------- Eyes
    private void ApplyIris(TargetContext ctx, RaceMenuState state, AssetEntry entry)
    {
        if (entry.Source == AssetSourceKind.VanillaTemplate) return;
        var tex = GetIrisTexture(entry);
        if (tex == null) return;
        foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes))
        {
            ApplyIrisToMaterial(mat, state, entry, tex);
            renderer.TexturesChanged();
        }
    }

    private void ApplyIrisToMaterial(Material mat, RaceMenuState state, AssetEntry entry, Texture2D tex)
    {
        if (mat == null || !mat.HasProperty(IrisBaseColorId)) return;
        mat.SetTexture(IrisBaseColorId, tex);
        // Coloured irises keep their own colours until the user picks an Eye Color (which then multiplies them)
        if (_irisColorful.TryGetValue(entry.Id, out bool colorful) && colorful && !(state?.Colors?.EyeColorEnabled ?? false) && mat.HasProperty(IrisTintId))
            mat.SetColor(IrisTintId, Color.white);
        if (state?.Colors != null && ColorOverrideEngine.HasCustomEyeShaderParams(state.Colors))
            Plugin.Colors.ApplyEyeShaderParamsToMaterial(mat, state.Colors);
    }

    /// <summary>Called after vanilla EyeColorFeature writes the eye material.</summary>
    public void OnEyeMaterialModified(Material mat, RaceMenuState state)
    {
        var e = IsCustomId(state?.Assets?.EyeTextureId) ? FindById(state.Assets.EyeTextureId) : null;
        if (e == null) return;
        var tex = GetIrisTexture(e);
        if (tex != null) ApplyIrisToMaterial(mat, state, e, tex);
    }

    private void RestoreIris(TargetContext ctx, RaceMenuState state)
    {
        foreach (var (renderer, idx, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyes))
        {
            var orig = renderer.rendererData.materials;
            if (orig != null && idx < orig.Length && orig[idx] != null && orig[idx].HasProperty(IrisBaseColorId))
                mat.SetTexture(IrisBaseColorId, orig[idx].GetTexture(IrisBaseColorId));
            if (mat.HasProperty(IrisTintId) && ctx.Features?.Eyes != null && !(state?.Colors?.EyeColorEnabled ?? false))
                mat.SetColor(IrisTintId, ctx.Features.Eyes.Color);
            renderer.TexturesChanged();
        }
        if (state?.Colors != null)
        {
            Plugin.Colors.ApplyEyeShaderParams(ctx, state.Colors, forceApply: true);
            if (state.Colors.EyeColorEnabled) Plugin.Colors.ApplyEyeColor(ctx, state.Colors.EyeColor, state.Colors.EyeEmissive);
        }
    }

    // ---------------------------------------------------------------------------------------------------- Eyebrows
    private void ApplyEyebrow(TargetContext ctx, AssetEntry entry)
    {
        if (entry.Source == AssetSourceKind.VanillaTemplate)
        {
            var tpl = TargetContext.GetTemplate();
            if (tpl == null) return;
            Gender g = entry.GenderFilter != Gender.None ? entry.GenderFilter : ctx.CurrentGender;
            ctx.Features.Eyebrows = new EyebrowFeature(tpl.Eyebrow(g, entry.VanillaIndex).Asset);
            return;
        }
        var tex = GetEyebrowTexture(entry);
        if (tex == null) return;
        foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(RendererMarkerMaterialType.Eyebrows))
        {
            if (!mat.HasProperty(DiffuseMapId)) continue;
            mat.SetTexture(DiffuseMapId, tex);
            renderer.TexturesChanged();
        }
    }

    /// <summary>Called after vanilla EyebrowFeature writes its texture (e.g. Hair Color change re-spawns brows).</summary>
    public void OnEyebrowMaterialModified(Material mat, RaceMenuState state)
    {
        var e = IsCustomId(state?.Assets?.EyebrowAssetId) ? FindById(state.Assets.EyebrowAssetId) : null;
        if (e == null || mat == null || !mat.HasProperty(DiffuseMapId)) return;
        var tex = GetEyebrowTexture(e);
        if (tex != null) mat.SetTexture(DiffuseMapId, tex);
    }

    private static void RestoreVanillaEyebrow(TargetContext ctx, RaceMenuState state)
    {
        if (ctx.IsNpc)
        {
            // Re-spawn the NPC's own eyebrow feature (identical copy): vanilla rewrites its texture on the material
            var nf = ctx.Features;
            if (nf?.Eyebrows != null) nf.Eyebrows = nf.Eyebrows.Copy();
            return;
        }
        var tpl = TargetContext.GetTemplate();
        if (tpl == null || ctx.Features == null) return;
        int idx = ctx.ActiveCreator != null ? ctx.ActiveCreator.GetEyebrowIndex() : (state?.Vanilla?.Captured ?? false ? state.Vanilla.Eyebrow : -1);
        Gender g = ctx.CurrentGender;
        if (idx < 0 || idx >= tpl.CalculateEyebrowsCount(g)) return;
        ctx.Features.Eyebrows = new EyebrowFeature(tpl.Eyebrow(g, idx).Asset);
    }

    // ---------------------------------------------------------------------------------------------------- Skins
    private async UniTask ApplySkinAsync(TargetContext ctx, AssetEntry entry, bool isFace)
    {
        if (entry.Source == AssetSourceKind.VanillaTemplate)
        {
            if (!isFace) return;
            var tpl = TargetContext.GetTemplate();
            if (tpl == null) return;
            Gender g = entry.GenderFilter != Gender.None ? entry.GenderFilter : ctx.CurrentGender;
            var f = ctx.Features;
            f.MutableSetterAsyncLock = true;
            try { f.FaceSkin = await f.ChangeMutableFeatureAsync(f.FaceSkin, RuntimeCompat.NewFaceSkin(tpl.FaceSkin(g, entry.VanillaIndex))); }
            finally { f.MutableSetterAsyncLock = false; }
            return;
        }
        SetSkinTextures(ctx, entry, isFace);
    }

    private void SetSkinTextures(TargetContext ctx, AssetEntry entry, bool isFace)
    {
        var albedo = LoadTexture(entry.FilePath, false);
        if (albedo == null) return;
        var normal = LoadTexture(entry.NormalMapPath, true);
        var mask = LoadTexture(entry.MaskPath, true);
        // Same marker the vanilla FaceSkinTexturesFeature / BodySkinTexturesFeature target
        var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;
        foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
        {
            SetSkinOnMaterial(mat, albedo, normal, mask);
            renderer.TexturesChanged();
        }
    }

    // Vanilla skin normal / mask per material, so a custom skin without those companions falls back to vanilla
    // (instead of keeping the previous custom skin's maps).
    private readonly Dictionary<Material, (Texture normal, Texture mask)> _skinVanillaMaps = new Dictionary<Material, (Texture, Texture)>();
    private readonly HashSet<Texture> _customSkinMaps = new HashSet<Texture>();

    private void SetSkinOnMaterial(Material mat, Texture albedo, Texture normal, Texture mask)
    {
        if (mat == null || !mat.HasProperty(DiffuseMapId)) return;
        Texture curN = mat.HasProperty(NormalMapId) ? mat.GetTexture(NormalMapId) : null;
        Texture curM = mat.HasProperty(MaskMapId) ? mat.GetTexture(MaskMapId) : null;
        _skinVanillaMaps.TryGetValue(mat, out var van);
        if (curN == null || !_customSkinMaps.Contains(curN)) van.normal = curN;
        if (curM == null || !_customSkinMaps.Contains(curM)) van.mask = curM;
        if (_skinVanillaMaps.Count > 32)
            foreach (var dead in _skinVanillaMaps.Keys.Where(k => k == null).ToList()) _skinVanillaMaps.Remove(dead);
        _skinVanillaMaps[mat] = van;
        if (normal != null) _customSkinMaps.Add(normal);
        if (mask != null) _customSkinMaps.Add(mask);

        mat.SetTexture(DiffuseMapId, albedo);
        if (mat.HasProperty(NormalMapId)) mat.SetTexture(NormalMapId, normal != null ? normal : van.normal);
        if (mat.HasProperty(MaskMapId)) mat.SetTexture(MaskMapId, mask != null ? mask : van.mask);
    }

    /// <summary>Called after a vanilla Face/Body SkinTexturesFeature writes its textures.</summary>
    public void OnSkinMaterialModified(Material mat, bool isFace, RaceMenuState state)
    {
        string id = isFace ? state?.Assets?.FaceSkinAssetId : state?.Assets?.BodySkinAssetId;
        var e = IsCustomId(id) ? FindById(id) : null;
        if (e == null) return;
        var albedo = LoadTexture(e.FilePath, false);
        if (albedo != null) SetSkinOnMaterial(mat, albedo, LoadTexture(e.NormalMapPath, true), LoadTexture(e.MaskPath, true));
    }

    private static async UniTask RestoreVanillaSkinAsync(TargetContext ctx, RaceMenuState state, bool isFace)
    {
        var f = ctx.Features;
        if (f == null) return;
        f.MutableSetterAsyncLock = true;
        try
        {
            if (isFace)
            {
                var tpl = TargetContext.GetTemplate();
                int idx = ctx.ActiveCreator != null ? ctx.ActiveCreator.GetFaceSkinIndex() : (!ctx.IsNpc && (state?.Vanilla?.Captured ?? false) ? state.Vanilla.FaceSkin : -1);
                if (tpl != null && idx >= 0 && idx < tpl.FaceSkinCount)
                    f.FaceSkin = await f.ChangeMutableFeatureAsync(f.FaceSkin, RuntimeCompat.NewFaceSkin(tpl.FaceSkin(ctx.CurrentGender, idx)));
                else if (f.FaceSkin != null)
                    f.FaceSkin = await f.ChangeMutableFeatureAsync(f.FaceSkin, f.FaceSkin.Copy());
            }
            else if (f.BodySkin != null)
            {
                f.BodySkin = await f.ChangeMutableFeatureAsync(f.BodySkin, f.BodySkin.Copy());
            }
        }
        finally
        {
            f.MutableSetterAsyncLock = false;
        }
    }

    // ---------------------------------------------------------------------------------------------------- Tattoos
    private void ApplyTattoo(TargetContext ctx, RaceMenuState state, AssetEntry entry, bool isFace)
    {
        if (entry.Source == AssetSourceKind.VanillaTemplate)
        {
            ClearCustomTattooFromMaterials(ctx, isFace);
            var tpl = TargetContext.GetTemplate();
            if (tpl == null) return;
            var col = isFace ? state.Colors.FaceTattooColor.ColorC : state.Colors.BodyTattooColor.ColorC;
            if (isFace)
            {
                var tat = tpl.FaceTattoos(entry.VanillaIndex);
                ctx.Features.FaceTattoo = tat.data != null ? RuntimeCompat.NewFaceTattoo(tat.data, col) : null;
            }
            else
            {
                var tat = tpl.BodyTattoos(entry.VanillaIndex);
                ctx.Features.BodyTattoo = tat.data != null ? RuntimeCompat.NewBodyTattoo(tat.data, col) : null;
            }
            return;
        }

        // Custom: release the vanilla tattoo feature (its cleanup clears the slot) and own the mask slot ourselves.
        // NPCs keep their saved tattoo feature (it could not be restored after a save); the custom mask is layered on the
        // material and re-applied by the NPC pipeline whenever the NPC respawns.
        if (!ctx.IsNpc)
        {
            if (isFace) { if (ctx.Features.FaceTattoo != null) ctx.Features.FaceTattoo = null; }
            else if (ctx.Features.BodyTattoo != null) ctx.Features.BodyTattoo = null;
        }
        SetCustomTattooOnMaterials(ctx, state, entry, isFace);
    }

    private void SetCustomTattooOnMaterials(TargetContext ctx, RaceMenuState state, AssetEntry entry, bool isFace, bool refreshOverlays = true)
    {
        var mask = GetTattooMask(entry);
        if (mask == null) return;
        var normal = LoadTexture(entry.NormalMapPath, true);
        var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;
        var tc = isFace ? state.Colors.FaceTattooColor : state.Colors.BodyTattooColor;
        Color ink = tc.Enabled ? (Color)tc.ColorC : DefaultTattooInk(ctx, isFace);
        ink.a = 1f;
        foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
        {
            if (!mat.HasProperty(TattooMaskMapId)) continue;
            mat.SetInt(TattooWyrdlookId, 1);
            mat.SetTexture(TattooMaskMapId, mask);
            if (mat.HasProperty(TattooNormalMapId)) mat.SetTexture(TattooNormalMapId, normal);
            // Vanilla Character Creator layout: ink in Channel C, A/B/D transparent
            for (int c = 0; c < 4; c++)
            {
                if (mat.HasProperty(TattooColorIds[c])) mat.SetColor(TattooColorIds[c], c == 2 ? ink : new Color(0f, 0f, 0f, 0f));
                if (mat.HasProperty(TattooEmissiveIds[c])) mat.SetFloat(TattooEmissiveIds[c], c == 2 && tc.Enabled ? tc.EmissiveC : 0f);
            }
            renderer.TexturesChanged();
        }
        // Overlay layers share this mask slot: re-composite them on top of the new base
        if (refreshOverlays)
            Plugin.Overlays.RefreshZone(ctx, state, isFace);
    }

    private static Color DefaultTattooInk(TargetContext ctx, bool isFace)
    {
        var cc = ctx.ActiveCreator;
        var tpl = TargetContext.GetTemplate();
        if (cc != null && tpl != null)
        {
            int idx = isFace ? cc.GetFaceTattooColorIndex() : cc.GetBodyTattooColorIndex();
            if (idx >= 0 && idx < tpl.TattooColorsCount) return RuntimeCompat.TattooColorAt(tpl, idx).tint;
        }
        return new Color(0.14f, 0.12f, 0.11f, 1f);
    }

    public bool IsCustomTattooTexture(Texture t)
    {
        if (t == null) return false;
        foreach (var kv in _processedCache)
            if (kv.Key.StartsWith("tattoo|", StringComparison.Ordinal) && kv.Value == t) return true;
        return false;
    }

    public void ClearCustomTattooFromMaterials(TargetContext ctx, bool isFace)
    {
        var marker = isFace ? RendererMarkerMaterialType.Face : RendererMarkerMaterialType.Body;
        foreach (var (renderer, _, mat) in ctx.GetInstancedMaterialsByMarker(marker))
        {
            if (!mat.HasProperty(TattooMaskMapId)) continue;
            var cur = mat.GetTexture(TattooMaskMapId);
            bool ours = IsCustomTattooTexture(cur) || Plugin.Overlays.IsCompositeTexture(cur);
            if (!ours) continue;
            // Exactly what vanilla TattooFeature.CleanupModification writes, so a new vanilla tattoo can apply
            mat.SetInt(TattooWyrdlookId, 0);
            mat.SetTexture(TattooMaskMapId, null);
            if (mat.HasProperty(TattooNormalMapId)) mat.SetTexture(TattooNormalMapId, null);
            for (int c = 0; c < 4; c++)
            {
                if (mat.HasProperty(TattooColorIds[c])) mat.SetColor(TattooColorIds[c], Color.white);
                if (mat.HasProperty(TattooEmissiveIds[c])) mat.SetFloat(TattooEmissiveIds[c], 0f);
            }
            renderer.TexturesChanged();
        }
        Plugin.Overlays.ForgetBase(isFace);
    }

    private static void RestoreVanillaTattoo(TargetContext ctx, RaceMenuState state, bool isFace)
    {
        if (ctx.IsNpc)
        {
            // Re-spawn the NPC's own tattoo (identical copy) so vanilla writes its mask back into the cleared slot
            var nf = ctx.Features;
            if (nf == null) return;
            if (isFace) { if (nf.FaceTattoo != null) nf.FaceTattoo = nf.FaceTattoo.Copy(); }
            else if (nf.BodyTattoo != null) nf.BodyTattoo = nf.BodyTattoo.Copy();
            return;
        }
        var tpl = TargetContext.GetTemplate();
        if (tpl == null || ctx.Features == null) return;
        var cc = ctx.ActiveCreator;
        int idx = cc != null ? (isFace ? cc.GetFaceTattooIndex() : cc.GetBodyTattooIndex())
            : (state?.Vanilla?.Captured ?? false ? (isFace ? state.Vanilla.FaceTattoo : state.Vanilla.BodyTattoo) : -1);
        int colIdx = cc != null ? (isFace ? cc.GetFaceTattooColorIndex() : cc.GetBodyTattooColorIndex())
            : (state?.Vanilla?.Captured ?? false ? (isFace ? state.Vanilla.FaceTattooColor : state.Vanilla.BodyTattooColor) : 0);
        Color col = colIdx >= 0 && colIdx < tpl.TattooColorsCount ? RuntimeCompat.TattooColorAt(tpl, colIdx).tint : new Color(0.14f, 0.12f, 0.11f, 1f);
        if (isFace)
        {
            if (idx < 0 || idx >= tpl.FaceTattooCount) { ctx.Features.FaceTattoo = null; return; }
            var tat = RuntimeCompat.FaceTattooAt(tpl, idx);
            ctx.Features.FaceTattoo = tat.data != null ? RuntimeCompat.NewFaceTattoo(tat.data, col) : null;
        }
        else
        {
            if (idx < 0 || idx >= tpl.BodyTattooCount) { ctx.Features.BodyTattoo = null; return; }
            var tat = RuntimeCompat.BodyTattooAt(tpl, idx);
            ctx.Features.BodyTattoo = tat.data != null ? RuntimeCompat.NewBodyTattoo(tat.data, col) : null;
        }
    }

    /// <summary>The mask texture a custom tattoo currently uses for the zone (overlay compositing base).</summary>
    public Texture2D GetActiveCustomTattooMask(RaceMenuState state, bool isFace)
    {
        string id = isFace ? state?.Assets?.FaceTattooAssetId : state?.Assets?.BodyTattooAssetId;
        var e = IsCustomId(id) ? FindById(id) : null;
        return e != null ? GetTattooMask(e) : null;
    }
}

/// <summary>Minimal TGA decoder (uncompressed / RLE true-colour and grayscale, 8/24/32 bpp). Output row 0 = bottom.</summary>
internal static class TgaDecoder
{
    public static Color32[] Decode(byte[] d, out int w, out int h)
    {
        w = h = 0;
        if (d == null || d.Length < 18) return null;
        int idLen = d[0], cmapType = d[1], type = d[2];
        w = d[12] | (d[13] << 8);
        h = d[14] | (d[15] << 8);
        int bpp = d[16], desc = d[17];
        if (cmapType != 0 || w <= 0 || h <= 0) return null;
        bool rle = type == 10 || type == 11;
        bool gray = type == 3 || type == 11;
        if (!(type == 2 || type == 3 || type == 10 || type == 11)) return null;
        int bytes = bpp / 8;
        if (bytes < 1 || bytes > 4) return null;
        int pos = 18 + idLen;
        var px = new Color32[w * h];
        int n = 0;
        Color32 Read()
        {
            byte b0 = d[pos];
            Color32 c = gray ? new Color32(b0, b0, b0, 255)
                : bytes >= 3 ? new Color32(d[pos + 2], d[pos + 1], d[pos], bytes == 4 ? d[pos + 3] : (byte)255)
                : new Color32((byte)((d[pos + 1] >> 2 & 31) * 255 / 31), (byte)(((d[pos + 1] & 3) << 3 | d[pos] >> 5) * 255 / 31), (byte)((d[pos] & 31) * 255 / 31), 255);
            pos += bytes;
            return c;
        }
        try
        {
            while (n < px.Length)
            {
                if (!rle) { px[n++] = Read(); continue; }
                int hdr = d[pos++];
                int count = (hdr & 0x7F) + 1;
                if ((hdr & 0x80) != 0) { var c = Read(); for (int i = 0; i < count && n < px.Length; i++) px[n++] = c; }
                else for (int i = 0; i < count && n < px.Length; i++) px[n++] = Read();
            }
        }
        catch (IndexOutOfRangeException) { }
        bool topOrigin = (desc & 0x20) != 0;
        if (topOrigin)
        {
            for (int y = 0; y < h / 2; y++)
            for (int x = 0; x < w; x++)
            {
                int a = y * w + x, b = (h - 1 - y) * w + x;
                (px[a], px[b]) = (px[b], px[a]);
            }
        }
        return px;
    }
}
