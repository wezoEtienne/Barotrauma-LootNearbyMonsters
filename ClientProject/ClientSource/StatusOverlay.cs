using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class StatusOverlay
{
    private static GUIFrame? _panel;
    private static GUILayoutGroup? _rowsContainer;
    private static GUITextBlock? _headerTitle;
    private static double _lastRefreshTime = -1;

    public static void Dispose()
    {
        _panel = null;
        _rowsContainer = null;
        _headerTitle = null;
    }

    public static void AddToGUIUpdateList()
    {
        if (!ModConfig.Instance.ShowStatusOverlay) return;

        var entries = BotStatusTracker.GetVisibleEntries();
        if (entries.Count == 0)
        {
            return;
        }

        EnsureCreated();
        if (Timing.TotalTime - _lastRefreshTime >= 0.2)
        {
            _lastRefreshTime = Timing.TotalTime;
            RebuildRows(entries);
        }

        _panel?.AddToGUIUpdateList(order: 5);
    }

    private static void EnsureCreated()
    {
        if (_panel != null) return;

        _panel = new GUIFrame(
            new RectTransform(new Point(420, 48), GUI.Canvas, Anchor.TopRight)
            {
                AbsoluteOffset = new Point(18, 72)
            },
            style: "GUIToolTip",
            color: new Color(12, 18, 24, 215));

        var outer = new GUILayoutGroup(
            new RectTransform(new Vector2(0.95f, 0.92f), _panel.RectTransform, Anchor.Center))
        {
            Stretch = false,
            AbsoluteSpacing = 4
        };

        var headerRow = new GUILayoutGroup(
            new RectTransform(new Point(outer.Rect.Width, 24), outer.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            Stretch = true
        };

        _headerTitle = new GUITextBlock(
            new RectTransform(new Vector2(0.76f, 1f), headerRow.RectTransform),
            $"Loot Nearby Monsters ({ModConfig.Instance.LootRangeMeters:0}m)",
            textColor: Color.LightSteelBlue,
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.CenterLeft);

        new GUIButton(
            new RectTransform(new Vector2(0.24f, 0.95f), headerRow.RectTransform),
            "Config",
            style: "GUIButtonSmall")
        {
            OnClicked = (_, _) =>
            {
                ModSettingsLauncher.OpenModSettings();
                return true;
            }
        };

        _rowsContainer = new GUILayoutGroup(
            new RectTransform(new Point(outer.Rect.Width, 40), outer.RectTransform))
        {
            Stretch = false,
            AbsoluteSpacing = 4
        };
    }

    private static void RebuildRows(IReadOnlyList<BotStatusEntry> entries)
    {
        if (_panel == null || _rowsContainer == null) return;

        if (_headerTitle != null)
        {
            _headerTitle.Text = $"Loot Nearby Monsters ({ModConfig.Instance.LootRangeMeters:0}m)";
        }

        _rowsContainer.ClearChildren();

        int rowHeight = 44;
        int totalRowsHeight = Math.Max(rowHeight, entries.Count * (rowHeight + 4));
        _rowsContainer.RectTransform.NonScaledSize = new Point(_rowsContainer.RectTransform.NonScaledSize.X, totalRowsHeight);
        _panel.RectTransform.NonScaledSize = new Point(420, 44 + totalRowsHeight);

        foreach (var entry in entries)
        {
            var card = new GUIFrame(
                new RectTransform(new Point(_rowsContainer.Rect.Width, rowHeight), _rowsContainer.RectTransform),
                style: null,
                color: new Color(24, 34, 44, 190));

            var textLayout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.96f, 0.94f), card.RectTransform, Anchor.Center))
            {
                Stretch = false,
                AbsoluteSpacing = 1
            };

            Color stateColor = GetStateColor(entry.State);
            string topLine = $"{entry.Bot.Name} [{entry.State}]  |  Looted: {entry.MonstersLooted}  Left: {entry.MonstersRemaining}";
            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.45f), textLayout.RectTransform),
                topLine,
                textColor: stateColor,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft);

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.55f), textLayout.RectTransform),
                entry.StatusText,
                textColor: Color.White,
                font: GUIStyle.SmallFont,
                wrap: false,
                textAlignment: Alignment.CenterLeft);
        }
    }

    private static Color GetStateColor(BotLootState state) => state switch
    {
        BotLootState.Preparing => Color.Cyan,
        BotLootState.Scanning => Color.LightSkyBlue,
        BotLootState.MovingToTarget => Color.DeepSkyBlue,
        BotLootState.Looting => Color.LimeGreen,
        BotLootState.Returning => Color.Gold,
        BotLootState.Retreating => Color.OrangeRed,
        BotLootState.Storing => Color.Khaki,
        BotLootState.Completed => Color.LightGreen,
        _ => Color.White
    };
}
