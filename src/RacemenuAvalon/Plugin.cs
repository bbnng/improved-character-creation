using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
#if IL2CPP
using BepInEx.Unity.IL2CPP;
#endif
using HarmonyLib;
using RacemenuAvalon.Core;
using RacemenuAvalon.Engines;
using RacemenuAvalon.Persistence;
using RacemenuAvalon.UI.Native;
using UnityEngine;

namespace RacemenuAvalon;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
#if IL2CPP
public sealed class Plugin : BasePlugin
#else
public sealed class Plugin : BaseUnityPlugin
#endif
{
    public const string PluginGuid = "com.racemenu.avalon";
    public const string PluginName = "RaceMenu Avalon";
    public const string PluginVersion = "0.8.4";
    public const string DisplayVersion = "b0.8.4";

    public static Plugin Instance { get; private set; }
#if IL2CPP
    public static new ManualLogSource Log { get; private set; }
#else
    public static ManualLogSource Log { get; private set; }
#endif
    public static string PluginDir { get; private set; }

    // Config entries
    public static ConfigEntry<KeyCode> ToggleHotkey { get; private set; }
    public static ConfigEntry<KeyCode> SculptModeHotkey { get; private set; }
    public static ConfigEntry<float> SliderMultiplier { get; private set; }
    public static ConfigEntry<bool> AllowCrossGenderDefault { get; private set; }
    public static ConfigEntry<bool> LockNeckSeamDefault { get; private set; }

    // ---- Per-character runtime systems ----
    // The hero (in-world body + Character Creator + Inventory / Character Sheet previews) is HeroSession. Customized NPCs
    // own their own CharacterSession (state + engine instances). Everything below resolves to the CURRENT character
    // (see CharacterScope): the hero unless the NPC Editor is open or an NPC is being re-applied in a scoped block.
    public static CharacterSession HeroSession { get; } = new CharacterSession(CharacterSession.HeroKey, isHero: true, new RaceMenuState());
    public static CharacterSession Session => CharacterScope.Current;

    /// <summary>The current character's RaceMenu profile (hero unless an NPC is in scope). Assigning replaces it for that character.</summary>
    public static RaceMenuState ActiveState
    {
        get => CharacterScope.Current.State;
        set => CharacterScope.Current.State = value;
    }

    /// <summary>The hero's profile, regardless of which character is in scope (co-saves, hero hooks).</summary>
    public static RaceMenuState HeroState
    {
        get => HeroSession.State;
        set => HeroSession.State = value;
    }

    public static TargetContext Target => CharacterScope.Current.Target;
    public static MorphEngine Morphs => CharacterScope.Current.Morphs;
    public static ColorOverrideEngine Colors => CharacterScope.Current.Colors;
    public static BoneTransformEngine Bones => CharacterScope.Current.Bones;
    public static BodyMorphEngine BodyMorphs => CharacterScope.Current.BodyMorphs;
    public static FaceMorphEngine FaceMorphs => CharacterScope.Current.FaceMorphs;
    public static SculptEngine Sculpt => CharacterScope.Current.Sculpt;
    public static OverlayEngine Overlays => CharacterScope.Current.Overlays;

    // ---- Shared systems ----
    public static CustomAssetRegistry Assets { get; private set; }
    public static PresetManager Presets { get; private set; }
    public static CoSaveManager CoSave { get; private set; }
    public static HeroApplier Applier { get; private set; }
    public static NativeRaceMenuHost NativeUI { get; private set; }

    /// <summary>Optional companion add-on (<c>RacemenuAvalon.NpcEditor</c>), null when not installed.</summary>
    public static INpcAddon NpcAddon { get; private set; }

    /// <summary>Registers the companion NPC Editor add-on with RaceMenu Avalon's core pipeline.</summary>
    public static void RegisterNpcAddon(INpcAddon addon)
    {
        NpcAddon = addon;
    }

    private Harmony _harmony;

#if IL2CPP
    public override void Load()
    {
        Instance = this;
        Log = base.Log;
        Il2CppSupport.RegisterTypes();
        Initialize();
    }
#else
    private void Awake()
    {
        Instance = this;
        Log = Logger;
        Initialize();
    }
#endif

    private void Initialize()
    {
        PluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
        if (string.IsNullOrEmpty(PluginDir)) PluginDir = Path.Combine(Paths.PluginPath, "RacemenuAvalon");

        BindConfig();
        EnsureDirectories();

        HeroSession.DisplayName = "Hero";
        HeroSession.Morphs = new MorphEngine();
        HeroSession.Colors = new ColorOverrideEngine();
        HeroSession.Bones = new BoneTransformEngine();
        HeroSession.BodyMorphs = new BodyMorphEngine();
        HeroSession.FaceMorphs = new FaceMorphEngine();
        HeroSession.Sculpt = new SculptEngine();
        HeroSession.Overlays = new OverlayEngine();
        // Replacing a character's profile object (save load, preset load, new game) drops only THAT character's cached
        // GPU vertices; the engines re-upload whatever the new profile needs.
        HeroSession.StateReplaced += s => KandraGpu.ForgetOwner(s.Key);
        Assets = new CustomAssetRegistry(PluginDir);
        Presets = new PresetManager(Path.Combine(PluginDir, "Presets"), Path.Combine(PluginDir, "Sculpts"));
        CoSave = new CoSaveManager(Path.Combine(PluginDir, "CoSaves"));
        Applier = new HeroApplier();
        MeshIsolation.IsolationCompleted += r =>
        {
            if (NpcAddon != null && NpcAddon.OnRendererIsolated(r)) return; // a customized NPC's renderer
            using (CharacterScope.Hero())
                Applier.OnRendererIsolated(r);
        };
        NativeUI = new NativeRaceMenuHost();

        Assets.ScanDiskAssets();

        _harmony = new Harmony(PluginGuid);
        HarmonyPatches.Install(_harmony);

        var hostGo = new GameObject("RaceMenuAvalonHost");
        UnityEngine.Object.DontDestroyOnLoad(hostGo);
        hostGo.hideFlags = HideFlags.HideAndDontSave;
        hostGo.AddComponent<RaceMenuHostBehaviour>();

        Log.LogInfo($"{PluginName} {DisplayVersion} (Native UI) initialized! Open Character Creator or press {ToggleHotkey.Value} in-game.");
    }

#if IL2CPP
    public override bool Unload()
    {
        NpcAddon?.ForceClose();
        NativeUI?.Detach();
        _harmony?.UnpatchSelf();
        return true;
    }
#else
    private void OnDestroy()
    {
        NpcAddon?.ForceClose();
        NativeUI?.Detach();
        _harmony?.UnpatchSelf();
    }
#endif

    private void BindConfig()
    {
        ToggleHotkey = Config.Bind("General", "ToggleHotkey", KeyCode.F8,
            "Hotkey to open the native Character Creator with RaceMenu Avalon anywhere in-game (showracemenu).");
        SculptModeHotkey = Config.Bind("Sculpting", "SculptModeHotkey", KeyCode.Tab,
            "Hotkey to toggle active ZBrush-style Sculpt Mode while on the Sculpt tab.");
        SliderMultiplier = Config.Bind("Sliders", "SliderMultiplier", 2.5f,
            "Maximum range multiplier for morph sliders (matches Skyrim RaceMenu fSliderMultiplier).");
        AllowCrossGenderDefault = Config.Bind("Assets", "AllowCrossGenderDefault", false,
            "Allow selecting opposite-gender hairs, beards, eyebrows, and face skins by default.");
        LockNeckSeamDefault = Config.Bind("Sculpting", "LockNeckSeamDefault", true,
            "Automatically pin neck-ring vertices during 3D sculpting so no neck gap can form.");
    }

    private static void EnsureDirectories()
    {
        string[] dirs =
        {
            Path.Combine(PluginDir, "Presets"),
            Path.Combine(PluginDir, "CoSaves"),
            Path.Combine(PluginDir, "Sculpts"),
            Path.Combine(PluginDir, "Assets", "Hairs"),
            Path.Combine(PluginDir, "Assets", "Beards"),
            Path.Combine(PluginDir, "Assets", "Eyes"),
            Path.Combine(PluginDir, "Assets", "Eyebrows"),
            Path.Combine(PluginDir, "Assets", "FaceTattoos"),
            Path.Combine(PluginDir, "Assets", "BodyTattoos"),
            Path.Combine(PluginDir, "Assets", "FaceSkins"),
            Path.Combine(PluginDir, "Assets", "BodySkins"),
            Path.Combine(PluginDir, "Assets", "Overlays", "Face"),
            Path.Combine(PluginDir, "Assets", "Overlays", "Body"),
            Path.Combine(PluginDir, "Packs")
        };
        foreach (string d in dirs)
        {
            try { Directory.CreateDirectory(d); } catch { }
        }
    }
}

public sealed class RaceMenuHostBehaviour : MonoBehaviour
{
#if IL2CPP
    public RaceMenuHostBehaviour(IntPtr ptr) : base(ptr) { }
#endif

    private static void SafeStep(string tag, Action action)
    {
        try { action(); }
        catch (Exception ex) { Plugin.Log.LogError($"[Host.Update.{tag}] {ex}"); }
    }

    private void Update()
    {
#if IL2CPP
        SafeStep("UniTask", Cysharp.Threading.Tasks.UniTaskShim.Tick);
#endif
        SafeStep("MeshIsolation", MeshIsolation.Tick);
        SafeStep("Hotkey", () =>
        {
            if (Input.GetKeyDown(Plugin.ToggleHotkey.Value) && Plugin.NpcAddon?.ActiveCreatorSession == null)
            {
                using (CharacterScope.Hero())
                    Plugin.NativeUI.ToggleShowRaceMenu();
            }
        });
        // The UI, the sculpt brush and its HUD work on the current character (Hero, or the NPC open in CharacterCreator)
        SafeStep("NpcAddon", () => Plugin.NpcAddon?.Tick());
        SafeStep("NativeUI", Plugin.NativeUI.Update);
        SafeStep("Sculpt", Plugin.Sculpt.Update);
        SafeStep("SculptHud", Plugin.NativeUI.UpdateSculptModeHud);
        SafeStep("Applier", () =>
        {
            using (CharacterScope.Hero())
                Plugin.Applier.UpdateDeferredReapply();
        });
        SafeStep("KandraGpu", KandraGpu.Tick);
    }

    private void LateUpdate()
    {
        // Bone transforms run directly inside RigManager.CollectBoneMatrices / UnlockBuffer prefixes (exact Kandra stage).
    }

    private void OnDestroy()
    {
        // Hand any weapon socket we shifted back to the game in its vanilla place.
        try
        {
            using (CharacterScope.Hero())
                Plugin.Bones?.ReleaseHeldItemAnchors();
        }
        catch { }
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        Plugin.NativeUI?.OnApplicationFocusChanged(hasFocus);
    }

    private void OnRenderObject()
    {
        try
        {
            Plugin.Sculpt.OnRenderObject();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Host.OnRenderObject] {ex}");
        }
    }
}
