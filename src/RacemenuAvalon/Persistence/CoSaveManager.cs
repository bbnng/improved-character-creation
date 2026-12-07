using System;
using System.IO;
using Newtonsoft.Json;
using RacemenuAvalon.Core;

namespace RacemenuAvalon.Persistence;

/// <summary>
/// Persists extended RaceMenu Avalon character data (morphs, custom colors, bone proportions,
/// multi-layer overlays, custom assets, and 3D sculpts) alongside Fall of Avalon save slots.
///
/// Keying rules:
/// - Primary key is <c>SaveSlot.SaveFileName</c> (<c>file_&lt;name&gt;.json</c>), which is stable across restarts even when
///   <c>SaveSlot.EnsureIdIsValid()</c> reassigns <c>SaveSlot.ID</c>.
/// - Legacy <c>slot_&lt;id&gt;.json</c> and <c>hero_&lt;guid&gt;.json</c> files remain readable as fallbacks, with an optional
///   HeroId sanity check so one character's appearance can never bleed onto another.
/// - Slot and hero files are written ONLY on real game saves; creator close / preset load write only <c>latest.json</c>.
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

    public static bool IsValidHeroKey(string heroId) =>
        !string.IsNullOrEmpty(heroId) &&
        !string.Equals(heroId, "00000000-0000-0000-0000-000000000000", StringComparison.Ordinal);

    /// <summary>Clears cached slot/hero keys on New Game so no previous save can ever be overwritten.</summary>
    public void ResetKeys()
    {
        CurrentSlotKey = null;
        CurrentHeroKey = null;
    }

    /// <summary>Writes only <c>latest.json</c> (used on creator close / preset load so unsaved edits never overwrite a save slot).</summary>
    public void SaveLatestOnly(RaceMenuState state)
    {
        if (state == null) return;
        WriteFileAtomic(Path.Combine(CoSavesDir, "latest.json"), state);
    }

    /// <summary>Saves co-save files for a genuine game save, keyed by stable <paramref name="saveFileName"/> and <paramref name="heroId"/>.</summary>
    public void SaveForSlot(string saveFileName, string legacySlotId, string heroId, RaceMenuState state)
    {
        if (state == null) return;
        string primaryKey = !string.IsNullOrEmpty(saveFileName) ? saveFileName : legacySlotId;
        if (!string.IsNullOrEmpty(primaryKey)) CurrentSlotKey = primaryKey;
        if (IsValidHeroKey(heroId))
        {
            CurrentHeroKey = heroId;
            state.CoSaveHeroId = heroId;
        }

        if (!string.IsNullOrEmpty(primaryKey))
            WriteFileAtomic(Path.Combine(CoSavesDir, "file_" + PresetManager.SanitizeName(primaryKey) + ".json"), state);

        if (IsValidHeroKey(heroId))
            WriteFileAtomic(Path.Combine(CoSavesDir, "hero_" + PresetManager.SanitizeName(heroId) + ".json"), state);

        WriteFileAtomic(Path.Combine(CoSavesDir, "latest.json"), state);
    }

    /// <summary>Loads co-save data by stable <paramref name="saveFileName"/>, falling back to legacy <c>slot_&lt;id&gt;.json</c> and <c>hero_&lt;guid&gt;.json</c>.</summary>
    public RaceMenuState LoadForSlot(string saveFileName, string legacySlotId, string heroId)
    {
        string primaryKey = !string.IsNullOrEmpty(saveFileName) ? saveFileName : legacySlotId;
        CurrentSlotKey = primaryKey;
        CurrentHeroKey = IsValidHeroKey(heroId) ? heroId : null;

        if (!string.IsNullOrEmpty(primaryKey))
        {
            string filePath = Path.Combine(CoSavesDir, "file_" + PresetManager.SanitizeName(primaryKey) + ".json");
            var s = ReadFileValidated(filePath, heroId);
            if (s != null) return s;
        }

        // One-time backwards-compatibility fallback for pre-b0.8.3 slot_<ID>.json files
        if (!string.IsNullOrEmpty(legacySlotId))
        {
            string legacyPath = Path.Combine(CoSavesDir, "slot_" + PresetManager.SanitizeName(legacySlotId) + ".json");
            var s = ReadFileValidated(legacyPath, heroId);
            if (s != null) return s;
        }

        if (IsValidHeroKey(heroId))
        {
            string heroPath = Path.Combine(CoSavesDir, "hero_" + PresetManager.SanitizeName(heroId) + ".json");
            var h = ReadFileValidated(heroPath, heroId);
            if (h != null) return h;
        }

        return null;
    }

    internal static void WriteFileAtomic(string path, RaceMenuState state)
    {
        try
        {
            string json = JsonConvert.SerializeObject(state, JsonSettings);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); return; }
                catch { File.Delete(path); }
            }
            File.Move(tmp, path);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[CoSave] Failed writing {path}: {ex.Message}");
        }
    }

    private static RaceMenuState ReadFileValidated(string path, string expectedHeroId)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonConvert.DeserializeObject<RaceMenuState>(File.ReadAllText(path), JsonSettings);
            if (state == null) return null;
            if (IsValidHeroKey(expectedHeroId) && IsValidHeroKey(state.CoSaveHeroId) &&
                !string.Equals(state.CoSaveHeroId, expectedHeroId, StringComparison.OrdinalIgnoreCase))
            {
                Plugin.Log.LogWarning($"[CoSave] Ignored {Path.GetFileName(path)}: stored HeroId '{state.CoSaveHeroId}' != save HeroId '{expectedHeroId}'.");
                return null;
            }
            state.Sanitize();
            return state;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[CoSave] Failed reading {path}: {ex.Message}");
            return null;
        }
    }
}
