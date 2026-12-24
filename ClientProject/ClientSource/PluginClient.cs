using System;
using System.Collections;
using System.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public partial class Plugin
{
    public partial void InitProjectSpecific()
    {
        TryRegisterDebugCommand();
    }

    private static void TryRegisterDebugCommand()
    {
        try
        {
            var dcType = AccessTools.TypeByName("Barotrauma.DebugConsole");
            var cmdType = dcType?.GetNestedType("Command", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var commandsProp = dcType?.GetProperty("Commands", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var commandsField = dcType?.GetField("commands", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var listObj = (commandsProp?.GetValue(null) ?? commandsField?.GetValue(null)) as IList;
            if (cmdType == null || listObj == null) return;

            var ctor = cmdType.GetConstructors().FirstOrDefault(c =>
            {
                var p = c.GetParameters();
                return p.Length >= 3 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string);
            });
            if (ctor == null) return;

            Action<string[]> action = _ => ConfigWindow.Toggle();
            var parms = ctor.GetParameters();
            var args = new object?[parms.Length];
            args[0] = "lootconfig";
            args[1] = "Opens the Loot Nearby Monsters configuration window.";
            args[2] = action;
            for (int i = 3; i < args.Length; i++)
            {
                args[i] = parms[i].HasDefaultValue ? parms[i].DefaultValue : null;
            }
            var cmd = ctor.Invoke(args);
            listObj.Add(cmd);
        }
        catch (Exception ex)
        {
            DebugConsole.NewMessage($"[LootNearbyMonsters] Note: console command registration skipped ({ex.Message}). Use {ModConfig.Instance.ConfigHotkey} or Pause Menu.", Color.Yellow);
        }
    }

    public partial void DisposeProjectSpecific()
    {
        ConfigWindow.Dispose();
        StatusOverlay.Dispose();
    }
}
