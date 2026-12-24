using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public sealed class ModConfig
{
    public const float MinLootRangeMeters = 10f;
    public const float MaxLootRangeMeters = 1000f;

    public float LootRangeMeters { get; set; } = 150f;
    public float LowOxygenThresholdPercent { get; set; } = 35f;
    public float RetreatHealthThresholdPercent { get; set; } = 65f;
    public float ThreatDetectionRangeMeters { get; set; } = 25f;
    public bool ShowStatusOverlay { get; set; } = true;
    public string ConfigHotkey { get; set; } = "F8";

    private static ModConfig? _instance;
    public static ModConfig Instance => _instance ??= Load();

    public static event Action<ModConfig>? OnConfigChanged;

    public static string ConfigFilePath
    {
        get
        {
            try
            {
                var asmDir = Path.GetDirectoryName(typeof(ModConfig).Assembly.Location);
                if (!string.IsNullOrEmpty(asmDir))
                {
                    // Assembly sits in <ModDir>/<Platform>/<Target>/<Mod>.dll -> store config in <ModDir>/config.json
                    var dirInfo = new DirectoryInfo(asmDir);
                    if (dirInfo.Parent?.Parent != null)
                    {
                        return Path.Combine(dirInfo.Parent.Parent.FullName, "config.json");
                    }
                    return Path.Combine(asmDir, "config.json");
                }
            }
            catch
            {
                // Fallback below
            }
            return Path.Combine(Environment.CurrentDirectory, "LootNearbyMonsters.config.json");
        }
    }

    [JsonIgnore]
    public float LootRangeDisplayUnits => LootRangeMeters / Math.Max(0.0001f, Barotrauma.Physics.DisplayToRealWorldRatio);

    [JsonIgnore]
    public float ThreatDetectionRangeDisplayUnits => ThreatDetectionRangeMeters / Math.Max(0.0001f, Barotrauma.Physics.DisplayToRealWorldRatio);

    public void Clamp()
    {
        LootRangeMeters = Math.Clamp(LootRangeMeters, MinLootRangeMeters, MaxLootRangeMeters);
        LowOxygenThresholdPercent = Math.Clamp(LowOxygenThresholdPercent, 10f, 80f);
        RetreatHealthThresholdPercent = Math.Clamp(RetreatHealthThresholdPercent, 20f, 95f);
        ThreatDetectionRangeMeters = Math.Clamp(ThreatDetectionRangeMeters, 5f, 150f);
        if (string.IsNullOrWhiteSpace(ConfigHotkey))
        {
            ConfigHotkey = "F8";
        }
    }

    public static ModConfig Load()
    {
        var config = new ModConfig();
        try
        {
            var path = ConfigFilePath;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<ModConfig>(json);
                if (loaded != null)
                {
                    config = loaded;
                }
            }
            else
            {
                config.Clamp();
                config.Save();
            }
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to load config: {ex.Message}", Color.Orange);
        }

        config.Clamp();
        _instance = config;
        return config;
    }

    public void Save()
    {
        Clamp();
        try
        {
            var path = ConfigFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, JsonSerializer.Serialize(this, options));
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to save config: {ex.Message}", Color.Orange);
        }

        OnConfigChanged?.Invoke(this);
    }
}
