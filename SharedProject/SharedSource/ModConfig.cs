using System;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public sealed class ModConfig
{
    public const float MinLootRangeMeters = 10f;
    public const float MaxLootRangeMeters = 1000f;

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

    public float LootRangeMeters =>
        Math.Clamp(_lootRangeSetting?.Value ?? DefaultLootRangeMeters, MinLootRangeMeters, MaxLootRangeMeters);

    public float LowOxygenThresholdPercent =>
        Math.Clamp(_lowOxygenSetting?.Value ?? DefaultLowOxygenThresholdPercent, 10f, 80f);

    public float RetreatHealthThresholdPercent =>
        Math.Clamp(_retreatHealthSetting?.Value ?? DefaultRetreatHealthThresholdPercent, 20f, 95f);

    public float ThreatDetectionRangeMeters =>
        Math.Clamp(_threatRangeSetting?.Value ?? DefaultThreatDetectionRangeMeters, 5f, 150f);

    public bool ShowStatusOverlay => _showOverlaySetting?.Value ?? DefaultShowStatusOverlay;

    public string ConfigHotkey
    {
        get
        {
            var val = _hotkeySetting?.Value;
            return string.IsNullOrWhiteSpace(val) ? DefaultConfigHotkey : val;
        }
    }

    public static ModConfig Instance { get; } = new();

    public float ThreatDetectionRangeDisplayUnits => ThreatDetectionRangeMeters / Math.Max(0.0001f, Physics.DisplayToRealWorldRatio);

    public static void Initialize(ISettingsService? settingsService)
    {
        if (settingsService != null)
        {
            _lootRangeSetting = new FloatSetting(new Identifier("lootRangeMeters"), DefaultLootRangeMeters, "Loot Range (meters)")
            {
                Range = new Vector2(MinLootRangeMeters, MaxLootRangeMeters),
                StepValue = 10f,
                UseSlider = true,
                LabelFunc = v => $"{v:0} m",
                ToolTip = "Maximum distance in meters from the submarine to search for dead monsters, loose items and wrecks to loot.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _threatRangeSetting = new FloatSetting(new Identifier("threatDetectionRangeMeters"), DefaultThreatDetectionRangeMeters, "Retreat Threat Range (meters)")
            {
                Range = new Vector2(5f, 150f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0} m",
                ToolTip = "Retreat to the submarine if a live hostile monster is within this distance.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _lowOxygenSetting = new FloatSetting(new Identifier("lowOxygenThresholdPercent"), DefaultLowOxygenThresholdPercent, "Low Oxygen Retreat (%)")
            {
                Range = new Vector2(10f, 80f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0}%",
                ToolTip = "Retreat to the submarine when best available oxygen drops below this percentage.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

            _retreatHealthSetting = new FloatSetting(new Identifier("retreatHealthThresholdPercent"), DefaultRetreatHealthThresholdPercent, "Retreat Health (%)")
            {
                Range = new Vector2(20f, 95f),
                StepValue = 5f,
                UseSlider = true,
                LabelFunc = v => $"{v:0}%",
                ToolTip = "Retreat to the submarine when the bot's health falls below this percentage.",
                SyncMode = SettingSyncMode.NoSync,
                ShowInUI = true
            };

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
                Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Failed to load mod settings: {ex.Message}", Color.Orange);
            }
        }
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
