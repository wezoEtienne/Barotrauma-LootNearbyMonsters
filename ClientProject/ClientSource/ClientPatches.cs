using System;
using Barotrauma;
using HarmonyLib;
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
    }

    [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.Update))]
    [HarmonyPostfix]
    public static void GameScreenUpdatePostfix(float deltaTime)
    {
        if (PlayerInput.KeyHit(GetConfiguredHotkey()) && !IsDebugConsoleOpen() && GUI.KeyboardDispatcher.Subscriber == null)
        {
            ModSettingsLauncher.OpenModSettings();
        }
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
}
