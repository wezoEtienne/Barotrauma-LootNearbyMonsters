using System;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class ConfigWindow
{
    private static GUIFrame? _window;
    private static GUINumberInput? _rangeInput;
    private static GUINumberInput? _threatInput;
    private static GUINumberInput? _lowO2Input;
    private static GUINumberInput? _retreatHpInput;
    private static GUITickBox? _showOverlayBox;
    private static GUITextBlock? _monstersInRangeLabel;
    private static GUITextBlock? _feedbackLabel;
    private static double _feedbackClearTime = -1;

    public static bool IsOpen { get; private set; }

    public static void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    public static void Open()
    {
        EnsureCreated();
        RefreshValues();
        IsOpen = true;
    }

    public static void Close()
    {
        IsOpen = false;
    }

    public static void Dispose()
    {
        IsOpen = false;
        _window = null;
        _rangeInput = null;
        _threatInput = null;
        _lowO2Input = null;
        _retreatHpInput = null;
        _showOverlayBox = null;
        _monstersInRangeLabel = null;
        _feedbackLabel = null;
    }

    public static void AddToGUIUpdateList()
    {
        if (!IsOpen) return;
        EnsureCreated();
        _window?.AddToGUIUpdateList(order: 10);
    }

    public static void Update(float deltaTime)
    {
        if (!IsOpen || _window == null) return;

        // Close on Escape
        if (PlayerInput.KeyHit(Microsoft.Xna.Framework.Input.Keys.Escape))
        {
            Close();
            return;
        }

        if (_monstersInRangeLabel != null && Submarine.MainSub != null)
        {
            float previewRange = _rangeInput?.FloatValue ?? ModConfig.Instance.LootRangeMeters;
            int count = MonsterLootHelper.FindDeadMonstersInRange(Submarine.MainSub, previewRange).Count;
            _monstersInRangeLabel.Text = $"Dead monsters currently in range ({previewRange:0}m): {count}";
        }

        if (_feedbackLabel != null && _feedbackClearTime > 0 && Timing.TotalTime > _feedbackClearTime)
        {
            _feedbackLabel.Text = "";
            _feedbackClearTime = -1;
        }
    }

    private static void RefreshValues()
    {
        var cfg = ModConfig.Instance;
        if (_rangeInput != null) _rangeInput.FloatValue = cfg.LootRangeMeters;
        if (_threatInput != null) _threatInput.FloatValue = cfg.ThreatDetectionRangeMeters;
        if (_lowO2Input != null) _lowO2Input.FloatValue = cfg.LowOxygenThresholdPercent;
        if (_retreatHpInput != null) _retreatHpInput.FloatValue = cfg.RetreatHealthThresholdPercent;
        if (_showOverlayBox != null) _showOverlayBox.Selected = cfg.ShowStatusOverlay;
        if (_feedbackLabel != null) _feedbackLabel.Text = "";
    }

    private static void SaveValues()
    {
        var cfg = ModConfig.Instance;
        if (_rangeInput != null) cfg.LootRangeMeters = _rangeInput.FloatValue;
        if (_threatInput != null) cfg.ThreatDetectionRangeMeters = _threatInput.FloatValue;
        if (_lowO2Input != null) cfg.LowOxygenThresholdPercent = _lowO2Input.FloatValue;
        if (_retreatHpInput != null) cfg.RetreatHealthThresholdPercent = _retreatHpInput.FloatValue;
        if (_showOverlayBox != null) cfg.ShowStatusOverlay = _showOverlayBox.Selected;
        cfg.Save();
        RefreshValues();

        if (_feedbackLabel != null)
        {
            _feedbackLabel.Text = $"Saved! Loot range set to {cfg.LootRangeMeters:0.#}m.";
            _feedbackLabel.TextColor = Color.LightGreen;
            _feedbackClearTime = Timing.TotalTime + 3.0;
        }
    }

    private static void EnsureCreated()
    {
        if (_window != null) return;

        _window = new GUIFrame(
            new RectTransform(new Point(470, 400), GUI.Canvas, Anchor.Center),
            style: "GUIFrameListBox",
            color: new Color(18, 24, 30, 242));

        var layout = new GUILayoutGroup(
            new RectTransform(new Vector2(0.92f, 0.92f), _window.RectTransform, Anchor.Center))
        {
            Stretch = false,
            RelativeSpacing = 0.025f
        };

        // Header
        new GUITextBlock(
            new RectTransform(new Vector2(1f, 0.11f), layout.RectTransform),
            "Loot Nearby Monsters - Settings",
            textColor: Color.LightSteelBlue,
            font: GUIStyle.LargeFont,
            textAlignment: Alignment.Center);

        // Loot Range (meters)
        _rangeInput = CreateNumberRow(
            layout.RectTransform,
            "Loot Range (meters):",
            ModConfig.MinLootRangeMeters,
            ModConfig.MaxLootRangeMeters,
            ModConfig.Instance.LootRangeMeters,
            step: 10f);

        // Threat Detection Range (meters)
        _threatInput = CreateNumberRow(
            layout.RectTransform,
            "Retreat Threat Range (m):",
            5f,
            150f,
            ModConfig.Instance.ThreatDetectionRangeMeters,
            step: 5f);

        // Low Oxygen Retreat %
        _lowO2Input = CreateNumberRow(
            layout.RectTransform,
            "Low Oxygen Retreat (%):",
            10f,
            80f,
            ModConfig.Instance.LowOxygenThresholdPercent,
            step: 5f);

        // Retreat Health %
        _retreatHpInput = CreateNumberRow(
            layout.RectTransform,
            "Retreat Health (%):",
            20f,
            95f,
            ModConfig.Instance.RetreatHealthThresholdPercent,
            step: 5f);

        // Status overlay toggle
        _showOverlayBox = new GUITickBox(
            new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform),
            "Show live bot status overlay")
        {
            Selected = ModConfig.Instance.ShowStatusOverlay
        };

        // Live preview label
        _monstersInRangeLabel = new GUITextBlock(
            new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform),
            "Dead monsters currently in range: -",
            textColor: Color.LightGoldenrodYellow,
            textAlignment: Alignment.Center);

        // Feedback label
        _feedbackLabel = new GUITextBlock(
            new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform),
            "",
            textColor: Color.LightGreen,
            textAlignment: Alignment.Center);

        // Buttons row
        var btnRow = new GUILayoutGroup(
            new RectTransform(new Vector2(1f, 0.11f), layout.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.Center)
        {
            Stretch = true,
            RelativeSpacing = 0.04f
        };

        var saveBtn = new GUIButton(new RectTransform(new Vector2(0.36f, 0.9f), btnRow.RectTransform), "Save & Apply")
        {
            OnClicked = (_, _) =>
            {
                SaveValues();
                return true;
            }
        };

        var resetBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 0.9f), btnRow.RectTransform), "Reset")
        {
            OnClicked = (_, _) =>
            {
                var def = new ModConfig();
                if (_rangeInput != null) _rangeInput.FloatValue = def.LootRangeMeters;
                if (_threatInput != null) _threatInput.FloatValue = def.ThreatDetectionRangeMeters;
                if (_lowO2Input != null) _lowO2Input.FloatValue = def.LowOxygenThresholdPercent;
                if (_retreatHpInput != null) _retreatHpInput.FloatValue = def.RetreatHealthThresholdPercent;
                if (_showOverlayBox != null) _showOverlayBox.Selected = def.ShowStatusOverlay;
                return true;
            }
        };

        var closeBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 0.9f), btnRow.RectTransform), "Close")
        {
            OnClicked = (_, _) =>
            {
                Close();
                return true;
            }
        };

        // Footer hint
        new GUITextBlock(
            new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform),
            $"Toggle anytime with {ModConfig.Instance.ConfigHotkey} or console: lootconfig",
            textColor: Color.Gray,
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.Center);

        _ = saveBtn;
        _ = resetBtn;
        _ = closeBtn;
    }

    private static GUINumberInput CreateNumberRow(
        RectTransform parent,
        string label,
        float min,
        float max,
        float initial,
        float step)
    {
        var row = new GUILayoutGroup(
            new RectTransform(new Vector2(1f, 0.1f), parent),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            Stretch = true,
            RelativeSpacing = 0.02f
        };

        new GUITextBlock(
            new RectTransform(new Vector2(0.58f, 1f), row.RectTransform),
            label,
            textColor: Color.White,
            textAlignment: Alignment.CenterLeft);

        var input = new GUINumberInput(
            new RectTransform(new Vector2(0.40f, 0.9f), row.RectTransform),
            NumberType.Float)
        {
            MinValueFloat = min,
            MaxValueFloat = max,
            ValueStep = step,
            FloatValue = initial
        };

        return input;
    }
}
