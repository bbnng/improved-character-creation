using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using RacemenuAvalon.Core;

namespace RacemenuAvalon.Persistence;

public sealed class PresetSummary
{
    public string Name;
    public string FilePath;
    public DateTime LastModified;
    public int MorphCount;
    public int SculptVertCount;
    public int OverlayCount;
}

/// <summary>
/// Manages saving, loading, deleting, renaming, and browsing RaceMenu Avalon presets (.rmpreset.json)
/// and exported sculpted head meshes (.obj).
/// </summary>
public sealed class PresetManager
{
    public string PresetsDir { get; }
    public string SculptsDir { get; }

    private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
    {
        Formatting = Formatting.Indented,
        NullValueHandling = NullValueHandling.Ignore
    };

    public PresetManager(string presetsDir, string sculptsDir)
    {
        PresetsDir = presetsDir;
        SculptsDir = sculptsDir;
        Directory.CreateDirectory(PresetsDir);
        Directory.CreateDirectory(SculptsDir);
    }

    public List<PresetSummary> ListPresets()
    {
        var list = new List<PresetSummary>();
        if (!Directory.Exists(PresetsDir)) return list;

        foreach (string file in Directory.GetFiles(PresetsDir, "*.json"))
        {
            try
            {
                var info = new FileInfo(file);
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.EndsWith(".rmpreset", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - ".rmpreset".Length);

                var summary = new PresetSummary
                {
                    Name = name,
                    FilePath = file,
                    LastModified = info.LastWriteTime
                };

                var data = JsonConvert.DeserializeObject<RaceMenuState>(File.ReadAllText(file), JsonSettings);
                if (data != null)
                {
                    summary.MorphCount = (data.Morphs?.Count ?? 0) + (data.FaceMorphs?.Count ?? 0) + (data.MuscleMorphs?.Count ?? 0);
                    summary.OverlayCount = (data.FaceOverlays?.Count ?? 0) + (data.BodyOverlays?.Count ?? 0);
                    if (data.Sculpts != null)
                    {
                        foreach (var s in data.Sculpts.Values)
                            summary.SculptVertCount += s.VertexDeltas?.Count ?? 0;
                    }
                }
                list.Add(summary);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Presets] Skipped unreadable preset {file}: {ex.Message}");
            }
        }

        return list.OrderByDescending(p => p.LastModified).ToList();
    }

    public List<string> ListSculptObjs()
    {
        if (!Directory.Exists(SculptsDir)) return new List<string>();
        return Directory.GetFiles(SculptsDir, "*.obj")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    public bool SavePreset(string rawName, RaceMenuState state, out string savedPath)
    {
        savedPath = null;
        string safe = SanitizeName(rawName);
        if (string.IsNullOrEmpty(safe)) safe = "Preset_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");

        state.PresetName = safe;
        state.CreatedUtc = DateTime.UtcNow.ToString("O");

        savedPath = Path.Combine(PresetsDir, safe + ".rmpreset.json");
        try
        {
            string json = JsonConvert.SerializeObject(state, JsonSettings);
            File.WriteAllText(savedPath, json);
            Plugin.Log.LogInfo($"[Presets] Saved preset '{safe}' to {savedPath}");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Presets] Save failed: {ex}");
            return false;
        }
    }

    public RaceMenuState LoadPreset(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
        try
        {
            string json = File.ReadAllText(filePath);
            var state = JsonConvert.DeserializeObject<RaceMenuState>(json, JsonSettings);
            if (state != null)
                Plugin.Log.LogInfo($"[Presets] Loaded preset '{state.PresetName}' from {filePath}");
            return state;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[Presets] Load failed ({filePath}): {ex}");
            return null;
        }
    }

    public bool DeletePreset(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
        try
        {
            File.Delete(filePath);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[Presets] Delete failed: {ex.Message}");
            return false;
        }
    }

    public static string SanitizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray());
        return cleaned.Trim();
    }
}
