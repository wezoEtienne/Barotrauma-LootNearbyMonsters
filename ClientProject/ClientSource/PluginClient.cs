using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public partial class Plugin
{
    private const BindingFlags AnyVisibility = BindingFlags.Public | BindingFlags.NonPublic;

    public partial void InitProjectSpecific()
    {
        TryRegisterDebugCommand();
    }

    public partial void DisposeProjectSpecific()
    {
        StatusOverlay.Dispose();
    }

    /// <summary>
    /// Adds the "lootconfig" console command. The game's console isn't public, hence the reflection.
    /// </summary>
    private static void TryRegisterDebugCommand()
    {
        try
        {
            var consoleType = AccessTools.TypeByName("Barotrauma.DebugConsole");
            var commandType = consoleType?.GetNestedType("Command", AnyVisibility);
            if (consoleType == null || commandType == null) return;
            if (GetConsoleCommands(consoleType) is not { } commands) return;

            var command = CreateCommand(
                commandType,
                name: "lootconfig",
                help: "Opens the Loot Nearby Monsters configuration window.",
                onExecute: _ => ModSettingsLauncher.OpenModSettings());
            if (command != null) commands.Add(command);
        }
        catch (Exception ex)
        {
            Log($"Note: console command registration skipped ({ex.Message}). Use {ModConfig.Instance.ConfigHotkey} or Pause Menu.", Color.Yellow);
        }
    }

    private static IList? GetConsoleCommands(Type consoleType)
    {
        var property = consoleType.GetProperty("Commands", AnyVisibility | BindingFlags.Static);
        var field = consoleType.GetField("commands", BindingFlags.NonPublic | BindingFlags.Static);
        return (property?.GetValue(null) ?? field?.GetValue(null)) as IList;
    }

    private static object? CreateCommand(Type commandType, string name, string help, Action<string[]> onExecute)
    {
        var constructor = commandType.GetConstructors().FirstOrDefault(c =>
        {
            var p = c.GetParameters();
            return p.Length >= 3 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string);
        });
        if (constructor == null) return null;

        // Leave the parameters after the first three at their defaults
        var optionalArgs = constructor.GetParameters().Skip(3).Select(p => p.HasDefaultValue ? p.DefaultValue : null);
        var args = new object?[] { name, help, onExecute }.Concat(optionalArgs).ToArray();
        return constructor.Invoke(args);
    }
}
