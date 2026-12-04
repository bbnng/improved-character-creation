using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using RacemenuAvalon.Core;
using RacemenuAvalon.Engines;
using RacemenuAvalon.Persistence;
using RacemenuAvalon.UI.Native;
using UnityEngine;

namespace RacemenuAvalon;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.racemenu.avalon";
    public const string PluginName = "RaceMenu Avalon";
    public const string PluginVersion = "0.8.0";
    public const string DisplayVersion = "b0.8";

    public static Plugin Instance { get; private set; }
    public static ManualLogSource Log { get; private set; }
    public static string PluginDir { get; private set; }

    // Config entries
    public static ConfigEntry<KeyCode> ToggleHotkey { get; private set; }
    public static ConfigEntry<KeyCode> SculptModeHotkey { get; private set; }
    public static ConfigEntry<float> SliderMultiplier { get; private set; }
    public static ConfigEntry<bool> AllowCrossGenderDefault { get; private set; }
    public static ConfigEntry<bool> LockNeckSeamDefault { get; private set; }

    // Core runtime systems
    public static RaceMenuState ActiveState { get; set; } = new RaceMenuState();
    public static TargetContext Target { get; private set; } = new TargetContext();
    public static MorphEngine Morphs { get; private set; }
    public static ColorOverrideEngine Colors { get; private set; }
    public static BoneTransformEngine Bones { get; private set; }
    public static BodyMorphEngine BodyMorphs { get; private set; }
    public static FaceMorphEngine FaceMorphs { get; private set; }
    public static SculptEngine Sculpt { get; private set; }
    public static OverlayEngine Overlays { get; private set; }
    public static CustomAssetRegistry Assets { get; private set; }
    public static PresetManager Presets { get; private set; }
    public static CoSaveManager CoSave { get; private set; }
    public static HeroApplier Applier { get; private set; }
    public static NativeRaceMenuHost NativeUI { get; private set; }

    private Harmony _harmony;

    private void Awake()
    {
        Instance = this;
        Log = Logger;
        PluginDir = Path.GetDirectoryName(Info.Location) ?? Path.Combine(Paths.PluginPath, "RacemenuAvalon");

        BindConfig();
        EnsureDirectories();

        Morphs = new MorphEngine();
        Colors = new ColorOverrideEngine();
        Bones = new BoneTransformEngine();
        BodyMorphs = new BodyMorphEngine();
        FaceMorphs = new FaceMorphEngine();
        Sculpt = new SculptEngine();
        Overlays = new OverlayEngine();
        Assets = new CustomAssetRegistry(PluginDir);
        Presets = new PresetManager(Path.Combine(PluginDir, "Presets"), Path.Combine(PluginDir, "Sculpts"));
        CoSave = new CoSaveManager(Path.Combine(PluginDir, "CoSaves"));
        Applier = new HeroApplier();
        NativeUI = new NativeRaceMenuHost();

        Assets.ScanDiskAssets();

        _harmony = new Harmony(PluginGuid);
        HarmonyPatches.Install(_harmony);

        var hostGo = new GameObject("RaceMenuAvalonHost");
        DontDestroyOnLoad(hostGo);
        hostGo.hideFlags = HideFlags.HideAndDontSave;
        hostGo.AddComponent<RaceMenuHostBehaviour>();

        Log.LogInfo($"{PluginName} {DisplayVersion} (Native UI) initialized! Open Character Creator or press {ToggleHotkey.Value} in-game.");
    }

    private void OnDestroy()
    {
        NativeUI?.Detach();
        _harmony?.UnpatchSelf();
    }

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
    private void Update()
    {
        try
        {
            if (Input.GetKeyDown(Plugin.ToggleHotkey.Value))
            {
                Plugin.NativeUI.ToggleShowRaceMenu();
            }

            Plugin.NativeUI.Update();
            Plugin.Sculpt.Update();
            Plugin.Applier.UpdateDeferredReapply();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Host.Update] {ex}");
        }
    }

    private void LateUpdate()
    {
        // Bone transforms now run directly inside RigManager.CollectBoneMatrices / UnlockBuffer prefixes
        // so they execute at the exact PreLateUpdate Kandra stage and never drift or desync SculptEngine!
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
