using System;
using System.Reflection;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class ModSettingsLauncher
{
    public static void OpenModSettings()
    {
        try
        {
            GUI.SettingsMenuOpen = true;

            var settingsMenuType = AccessTools.TypeByName("Barotrauma.SettingsMenu");
            if (settingsMenuType == null) return;

            var instanceProp = settingsMenuType.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var instance = instanceProp?.GetValue(null);
            if (instance == null)
            {
                var createMethod = settingsMenuType.GetMethod("Create", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                instance = createMethod?.Invoke(null, new object?[] { GUI.Canvas });
            }

            var tabEnum = settingsMenuType.GetNestedType("Tab", BindingFlags.Public | BindingFlags.NonPublic);
            if (instance != null && tabEnum != null && Enum.TryParse(tabEnum, "ModSettings", out var modSettingsTab))
            {
                var recreate = settingsMenuType.GetMethod("RecreateModSettingsTab", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                recreate?.Invoke(instance, new object?[] { false, false });

                var selectTab = settingsMenuType.GetMethod("SelectTab", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                selectTab?.Invoke(instance, new[] { modSettingsTab });
            }
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[LootNearbyMonsters] Could not open Mod Settings tab ({ex.Message}). Open Settings -> Mods -> Mod settings.", Color.Orange);
        }
    }
}
