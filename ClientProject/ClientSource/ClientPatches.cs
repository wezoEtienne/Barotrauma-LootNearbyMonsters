using System;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace LootNearbyMonsters;

[HarmonyPatch]
public static class ClientPatches
{
    private static Keys _cachedHotkey = Keys.F8;
    private static string _cachedHotkeyName = "";

    private static Keys GetConfiguredHotkey()
    {
        var name = ModConfig.Instance.ConfigHotkey;
        if (!string.Equals(name, _cachedHotkeyName, StringComparison.OrdinalIgnoreCase))
        {
            _cachedHotkeyName = name;
            if (!Enum.TryParse<Keys>(name, ignoreCase: true, out _cachedHotkey))
            {
                _cachedHotkey = Keys.F8;
            }
        }
        return _cachedHotkey;
    }

    [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.AddToGUIUpdateList))]
    [HarmonyPostfix]
    public static void GameScreenAddToGUIUpdateListPostfix()
    {
        StatusOverlay.AddToGUIUpdateList();
        ConfigWindow.AddToGUIUpdateList();
    }

    [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.Update))]
    [HarmonyPostfix]
    public static void GameScreenUpdatePostfix(float deltaTime)
    {
        if (PlayerInput.KeyHit(GetConfiguredHotkey()) && !IsDebugConsoleOpen() && GUI.KeyboardDispatcher.Subscriber == null)
        {
            ConfigWindow.Toggle();
        }
        ConfigWindow.Update(deltaTime);
    }

    private static bool IsDebugConsoleOpen()
    {
        try
        {
            var t = AccessTools.TypeByName("Barotrauma.DebugConsole");
            var prop = t?.GetProperty("IsOpen", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return prop?.GetValue(null) is bool b && b;
        }
        catch
        {
            return false;
        }
    }

    [HarmonyPatch(typeof(GUI), nameof(GUI.TogglePauseMenu), new Type[0])]
    [HarmonyPostfix]
    public static void TogglePauseMenuPostfix()
    {
        if (!GUI.PauseMenuOpen || GUI.PauseMenu == null) return;

        try
        {
            // Find the inner layout group inside the pause menu
            var layout = GUI.PauseMenu.FindChild(c => c is GUILayoutGroup, recursive: true) as GUILayoutGroup;
            if (layout == null) return;

            const string buttonTag = "LootNearbyMonsters_ConfigButton";
            if (layout.FindChild(buttonTag) != null) return;

            var btn = new GUIButton(
                new RectTransform(new Vector2(1f, 0.1f), layout.RectTransform, Anchor.Center),
                "Loot Monsters Config")
            {
                UserData = buttonTag,
                OnClicked = (_, _) =>
                {
                    GUI.TogglePauseMenu();
                    ConfigWindow.Open();
                    return true;
                }
            };
            layout.Recalculate();
            _ = btn;
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Pause menu button error: {ex.Message}", Color.Orange);
        }
    }
}
