using System;
using System.IO;
using Newtonsoft.Json;
using RacemenuAvalon.Core;

namespace RacemenuAvalon.Persistence;

/// <summary>
/// Persists extended RaceMenu Avalon character data (morphs, custom colors, bone proportions,
/// multi-layer overlays, custom assets, and 3D sculpts) alongside Fall of Avalon save slots.
/// </summary>
public sealed class CoSaveManager
{
    public string CoSavesDir { get; }
    public string CurrentSlotKey { get; private set; }
    public string CurrentHeroKey { get; private set; }

    private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
    {
        Formatting = Formatting.Indented,
        NullValueHandling = NullValueHandling.Ignore
    };

    public CoSaveManager(string coSavesDir)
    {
        CoSavesDir = coSavesDir;
        Directory.CreateDirectory(CoSavesDir);
    }

    private static bool IsValidHeroKey(string heroId) =>
        !string.IsNullOrEmpty(heroId) &&
        !string.Equals(heroId, "00000000-0000-0000-0000-000000000000", StringComparison.Ordinal);

    public void SaveForSlot(string slotId, string heroId, RaceMenuState state)
    {
        if (state == null) return;
        if (!string.IsNullOrEmpty(slotId)) CurrentSlotKey = slotId;
        if (IsValidHeroKey(heroId)) CurrentHeroKey = heroId;

        if (!string.IsNullOrEmpty(slotId))
            WriteFile(Path.Combine(CoSavesDir, "slot_" + PresetManager.SanitizeName(slotId) + ".json"), state);

        if (IsValidHeroKey(heroId))
            WriteFile(Path.Combine(CoSavesDir, "hero_" + PresetManager.SanitizeName(heroId) + ".json"), state);

        // Always keep a latest fallback for quick resume / CharacterCreator handoff
        WriteFile(Path.Combine(CoSavesDir, "latest.json"), state);
    }

    public RaceMenuState LoadForSlot(string slotId, string heroId)
    {
        CurrentSlotKey = slotId;
        if (IsValidHeroKey(heroId)) CurrentHeroKey = heroId;

        if (!string.IsNullOrEmpty(slotId))
        {
            string slotPath = Path.Combine(CoSavesDir, "slot_" + PresetManager.SanitizeName(slotId) + ".json");
            var s = ReadFile(slotPath);
            if (s != null) return s;
        }

        if (IsValidHeroKey(heroId))
        {
            string heroPath = Path.Combine(CoSavesDir, "hero_" + PresetManager.SanitizeName(heroId) + ".json");
            var h = ReadFile(heroPath);
            if (h != null) return h;
        }

        return null;
    }

    private static void WriteFile(string path, RaceMenuState state)
    {
        try
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(state, JsonSettings));
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[CoSave] Failed writing {path}: {ex.Message}");
        }
    }

    private static RaceMenuState ReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonConvert.DeserializeObject<RaceMenuState>(File.ReadAllText(path), JsonSettings);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[CoSave] Failed reading {path}: {ex.Message}");
            return null;
        }
    }
}
