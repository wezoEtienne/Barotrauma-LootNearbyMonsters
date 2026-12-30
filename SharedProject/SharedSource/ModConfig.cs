using System;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// The settings of the mod, with their defaults for when the game's settings service isn't available.
/// </summary>
public sealed class ModConfig
{
    public const float MinLootRangeMeters = 10f;
    public const float MaxLootRangeMeters = 1000f;
    private const float MinLowOxygenThresholdPercent = 10f;
    private const float MaxLowOxygenThresholdPercent = 80f;
    private const float MinRetreatHealthThresholdPercent = 20f;
    private const float MaxRetreatHealthThresholdPercent = 95f;
    private const float MinThreatDetectionRangeMeters = 5f;
    private const float MaxThreatDetectionRangeMeters = 150f;

    private const float DefaultLootRangeMeters = 150f;
    private const float DefaultLowOxygenThresholdPercent = 35f;
    private const float DefaultRetreatHealthThresholdPercent = 65f;
    private const float DefaultThreatDetectionRangeMeters = 25f;
    private const bool DefaultShowStatusOverlay = true;
    private const string DefaultConfigHotkey = "F8";

    private static FloatSetting? _lootRangeSetting;
    private static FloatSetting? _threatRangeSetting;
    private static FloatSetting? _lowOxygenSetting;
    private static FloatSetting? _retreatHealthSetting;
    private static BooleanSetting? _showOverlaySetting;
    private static StringSetting? _hotkeySetting;

    public static ModConfig Instance { get; } = new();

    // ------------------------------------------------------------------
    // VALUES
    // ------------------------------------------------------------------
    public float LootRangeMeters =>
        Math.Clamp(_lootRangeSetting?.Value ?? DefaultLootRangeMeters, MinLootRangeMeters, MaxLootRangeMeters);

    public float LowOxygenThresholdPercent =>
        Math.Clamp(_lowOxygenSetting?.Value ?? DefaultLowOxygenThresholdPercent, MinLowOxygenThresholdPercent, MaxLowOxygenThresholdPercent);

    public float RetreatHealthThresholdPercent =>
        Math.Clamp(_retreatHealthSetting?.Value ?? DefaultRetreatHealthThresholdPercent, MinRetreatHealthThresholdPercent, MaxRetreatHealthThresholdPercent);

    public float ThreatDetectionRangeMeters =>
        Math.Clamp(_threatRangeSetting?.Value ?? DefaultThreatDetectionRangeMeters, MinThreatDetectionRangeMeters, MaxThreatDetectionRangeMeters);

    public float ThreatDetectionRangeDisplayUnits => SubmarineHelper.MetersToDisplay(ThreatDetectionRangeMeters);

    public bool ShowStatusOverlay => _showOverlaySetting?.Value ?? DefaultShowStatusOverlay;

    public string ConfigHotkey
    {
        get
        {
            var hotkey = _hotkeySetting?.Value;
            return string.IsNullOrWhiteSpace(hotkey) ? DefaultConfigHotkey : hotkey;
        }
    }

    // ------------------------------------------------------------------
    // REGISTRATION
    // ------------------------------------------------------------------
    public static void Initialize(ISettingsService? settingsService)
    {
        if (settingsService == null) return;

        _lootRangeSetting = CreateSlider(
            "lootRangeMeters", "Loot Range (meters)", DefaultLootRangeMeters,
            MinLootRangeMeters, MaxLootRangeMeters, step: 10f, unit: " m",
            toolTip: "Maximum distance in meters from the submarine to search for dead monsters, loose items and wrecks to loot.");

        _threatRangeSetting = CreateSlider(
            "threatDetectionRangeMeters", "Retreat Threat Range (meters)", DefaultThreatDetectionRangeMeters,
            MinThreatDetectionRangeMeters, MaxThreatDetectionRangeMeters, step: 5f, unit: " m",
            toolTip: "Retreat to the submarine if a live hostile monster is within this distance.");

        _lowOxygenSetting = CreateSlider(
            "lowOxygenThresholdPercent", "Low Oxygen Retreat (%)", DefaultLowOxygenThresholdPercent,
            MinLowOxygenThresholdPercent, MaxLowOxygenThresholdPercent, step: 5f, unit: "%",
            toolTip: "Retreat to the submarine when best available oxygen drops below this percentage.");

        _retreatHealthSetting = CreateSlider(
            "retreatHealthThresholdPercent", "Retreat Health (%)", DefaultRetreatHealthThresholdPercent,
            MinRetreatHealthThresholdPercent, MaxRetreatHealthThresholdPercent, step: 5f, unit: "%",
            toolTip: "Retreat to the submarine when the bot's health falls below this percentage.");

        _showOverlaySetting = new BooleanSetting(new Identifier("showStatusOverlay"), DefaultShowStatusOverlay, "Show live bot status overlay")
        {
            ToolTip = "Show a compact HUD status card while a bot is executing Loot Nearby Monsters.",
            SyncMode = SettingSyncMode.NoSync,
            ShowInUI = true
        };

        _hotkeySetting = new StringSetting(new Identifier("configHotkey"), DefaultConfigHotkey, "Mod Settings Hotkey")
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
            Plugin.Log($"Failed to load mod settings: {ex.Message}", Color.Orange);
        }
    }

    private static FloatSetting CreateSlider(
        string identifier, string label, float defaultValue, float min, float max, float step, string unit, string toolTip)
    {
        return new FloatSetting(new Identifier(identifier), defaultValue, label)
        {
            Range = new Vector2(min, max),
            StepValue = step,
            UseSlider = true,
            LabelFunc = v => $"{v:0}{unit}",
            ToolTip = toolTip,
            SyncMode = SettingSyncMode.NoSync,
            ShowInUI = true
        };
    }

    public static void ResetServiceReferences()
    {
        _lootRangeSetting = null;
        _threatRangeSetting = null;
        _lowOxygenSetting = null;
        _retreatHealthSetting = null;
        _showOverlaySetting = null;
        _hotkeySetting = null;
    }
}
