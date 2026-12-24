using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public sealed class ModConfig
{
    public const float MinLootRangeMeters = 10f;
    public const float MaxLootRangeMeters = 1000f;

    private static ISettingsService? _settingsService;
    private static FloatSetting? _lootRangeSetting;
    private static FloatSetting? _threatRangeSetting;
    private static FloatSetting? _lowOxygenSetting;
    private static FloatSetting? _retreatHealthSetting;
    private static BooleanSetting? _showOverlaySetting;
    private static StringSetting? _hotkeySetting;

    public static ISettingsService? SettingsService => _settingsService;

    private float _lootRangeMeters = 150f;
    private float _lowOxygenThresholdPercent = 35f;
    private float _retreatHealthThresholdPercent = 65f;
    private float _threatDetectionRangeMeters = 25f;
    private bool _showStatusOverlay = true;
    private string _configHotkey = "F8";

    public float LootRangeMeters
    {
        get => Math.Clamp(_lootRangeSetting?.Value ?? _lootRangeMeters, MinLootRangeMeters, MaxLootRangeMeters);
        set
        {
            var clamped = Math.Clamp(value, MinLootRangeMeters, MaxLootRangeMeters);
            _lootRangeMeters = clamped;
            if (_lootRangeSetting != null) _lootRangeSetting.Set(clamped);
        }
    }

    public float LowOxygenThresholdPercent
    {
        get => Math.Clamp(_lowOxygenSetting?.Value ?? _lowOxygenThresholdPercent, 10f, 80f);
        set
        {
            var clamped = Math.Clamp(value, 10f, 80f);
            _lowOxygenThresholdPercent = clamped;
            if (_lowOxygenSetting != null) _lowOxygenSetting.Set(clamped);
        }
    }

    public float RetreatHealthThresholdPercent
    {
        get => Math.Clamp(_retreatHealthSetting?.Value ?? _retreatHealthThresholdPercent, 20f, 95f);
        set
        {
            var clamped = Math.Clamp(value, 20f, 95f);
            _retreatHealthThresholdPercent = clamped;
            if (_retreatHealthSetting != null) _retreatHealthSetting.Set(clamped);
        }
    }

    public float ThreatDetectionRangeMeters
    {
        get => Math.Clamp(_threatRangeSetting?.Value ?? _threatDetectionRangeMeters, 5f, 150f);
        set
        {
            var clamped = Math.Clamp(value, 5f, 150f);
            _threatDetectionRangeMeters = clamped;
            if (_threatRangeSetting != null) _threatRangeSetting.Set(clamped);
        }
    }

    public bool ShowStatusOverlay
    {
        get => _showOverlaySetting?.Value ?? _showStatusOverlay;
        set
        {
            _showStatusOverlay = value;
            if (_showOverlaySetting != null) _showOverlaySetting.Set(value);
        }
    }

    public string ConfigHotkey
    {
        get
        {
            var val = _hotkeySetting?.Value ?? _configHotkey;
            return string.IsNullOrWhiteSpace(val) ? "F8" : val;
        }
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "F8" : value.Trim();
            _configHotkey = normalized;
            if (_hotkeySetting != null) _hotkeySetting.Set(normalized);
        }
    }

    private static ModConfig? _instance;
    public static ModConfig Instance => _instance ??= new ModConfig();

    public static event Action<ModConfig>? OnConfigChanged;

    [JsonIgnore]
    public float LootRangeDisplayUnits => LootRangeMeters / Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);

    [JsonIgnore]
    public float ThreatDetectionRangeDisplayUnits => ThreatDetectionRangeMeters / Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);

    public static string LegacyConfigFilePath
    {
        get
        {
            try
            {
                var asmDir = Path.GetDirectoryName(typeof(ModConfig).Assembly.Location);
                if (!string.IsNullOrEmpty(asmDir))
                {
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
                // Ignore
            }
            return Path.Combine(Environment.CurrentDirectory, "LootNearbyMonsters.config.json");
        }
    }

    public static ModConfig Initialize(ISettingsService? settingsService)
    {
        var config = new ModConfig();
        TryLoadLegacyDefaults(config);

        _settingsService = settingsService;
        if (settingsService != null)
        {
            _lootRangeSetting = new FloatSetting(new Identifier("lootRangeMeters"), config._lootRangeMeters, "Loot Range (meters)")
            {
                Range = new Vector2(MinLootRangeMeters, MaxLootRangeMeters),
                StepValue = 10f,
                UseSlider = true,
                LabelFunc = v => $"{v:0} m",
                ToolTip = "Maximum distance in meters from the submarine to search for dead monsters to loot.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _threatRangeSetting = new FloatSetting(new Identifier("threatDetectionRangeMeters"), config._threatDetectionRangeMeters, "Retreat Threat Range (meters)")
            {
                Range = new Vector2(5f, 150f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0} m",
                ToolTip = "Retreat to the submarine if a live hostile monster is within this distance.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _lowOxygenSetting = new FloatSetting(new Identifier("lowOxygenThresholdPercent"), config._lowOxygenThresholdPercent, "Low Oxygen Retreat (%)")
            {
                Range = new Vector2(10f, 80f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0}%",
                ToolTip = "Retreat to the submarine when best available oxygen drops below this percentage.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _retreatHealthSetting = new FloatSetting(new Identifier("retreatHealthThresholdPercent"), config._retreatHealthThresholdPercent, "Retreat Health (%)")
            {
                Range = new Vector2(20f, 95f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0}%",
                ToolTip = "Retreat to the submarine when the bot's health falls below this percentage.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _showOverlaySetting = new BooleanSetting(new Identifier("showStatusOverlay"), config._showStatusOverlay, "Show live bot status overlay")
            {
                ToolTip = "Show a compact HUD status card while a bot is executing Loot Nearby Monsters.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _hotkeySetting = new StringSetting(new Identifier("configHotkey"), config._configHotkey, "Mod Settings Hotkey")
            {
                ToolTip = "Keyboard key (e.g. F8) to open the Loot Nearby Monsters settings tab directly.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            settingsService.RegisterSetting(_lootRangeSetting);
            settingsService.RegisterSetting(_threatRangeSetting);
            settingsService.RegisterSetting(_lowOxygenSetting);
            settingsService.RegisterSetting(_retreatHealthSetting);
            settingsService.RegisterSetting(_showOverlaySetting);
            settingsService.RegisterSetting(_hotkeySetting);

            try
            {
                settingsService.Load();
            }
            catch (Exception ex)
            {
                Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to load mod settings: {ex.Message}", Color.Orange);
            }
        }

        _instance = config;
        return config;
    }

    private static void TryLoadLegacyDefaults(ModConfig config)
    {
        try
        {
            var path = LegacyConfigFilePath;
            if (!File.Exists(path)) return;
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("LootRangeMeters", out var r) && r.TryGetSingle(out var rv)) config._lootRangeMeters = Math.Clamp(rv, MinLootRangeMeters, MaxLootRangeMeters);
            if (root.TryGetProperty("LowOxygenThresholdPercent", out var o) && o.TryGetSingle(out var ov)) config._lowOxygenThresholdPercent = Math.Clamp(ov, 10f, 80f);
            if (root.TryGetProperty("RetreatHealthThresholdPercent", out var h) && h.TryGetSingle(out var hv)) config._retreatHealthThresholdPercent = Math.Clamp(hv, 20f, 95f);
            if (root.TryGetProperty("ThreatDetectionRangeMeters", out var t) && t.TryGetSingle(out var tv)) config._threatDetectionRangeMeters = Math.Clamp(tv, 5f, 150f);
            if (root.TryGetProperty("ShowStatusOverlay", out var s) && (s.ValueKind == JsonValueKind.True || s.ValueKind == JsonValueKind.False)) config._showStatusOverlay = s.GetBoolean();
            if (root.TryGetProperty("ConfigHotkey", out var k) && k.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(k.GetString())) config._configHotkey = k.GetString()!;
        }
        catch
        {
            // Ignore legacy config read errors
        }
    }

    public void Save()
    {
        try
        {
            _settingsService?.Save();
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to save mod settings: {ex.Message}", Color.Orange);
        }

        OnConfigChanged?.Invoke(this);
    }

    public static void ResetServiceReferences()
    {
        _settingsService = null;
        _lootRangeSetting = null;
        _threatRangeSetting = null;
        _lowOxygenSetting = null;
        _retreatHealthSetting = null;
        _showOverlaySetting = null;
        _hotkeySetting = null;
    }
}
