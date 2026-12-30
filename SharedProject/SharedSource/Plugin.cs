using System;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// The entry point of the mod.
/// </summary>
public partial class Plugin : IBarotraumaPlugin
{
    public const string OrderIdentifierString = "lootnearbymonsters";
    public static readonly Identifier OrderIdentifier = new(OrderIdentifierString);
    public static readonly Identifier WreckOrderIdentifier = new("lootwrecks");
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();

    private Harmony? _harmony;

    public static bool IsLootOrder(Identifier? identifier) => identifier == OrderIdentifier || identifier == WreckOrderIdentifier;

    public static void Log(string message, Color color) => DebugConsole.NewMessage($"[LootNearbyMonsters] {message}", color);

    public void Init()
    {
        ModConfig.Initialize(GetSettingsService());

        PluginServiceProvider.GetService<IAIObjectiveRegistrar>().RegisterObjectiveFactory(new LootObjectiveFactory());

        _harmony = new Harmony("com.wezoetienne.lootnearbymonsters");
        _harmony.PatchAll(typeof(Plugin).Assembly);

        Log($"Plugin loaded. Range: {ModConfig.Instance.LootRangeMeters:0.#}m. Hotkey: {ModConfig.Instance.ConfigHotkey}", Color.Lime);

        InitProjectSpecific();
    }

    private static ISettingsService? GetSettingsService()
    {
        try
        {
            return PluginServiceProvider.GetService<ISettingsService>();
        }
        catch (Exception ex)
        {
            Log($"ISettingsService unavailable: {ex.Message}", Color.Orange);
            return null;
        }
    }

    public partial void InitProjectSpecific();

    public void OnContentLoaded()
    {
        foreach (var identifier in new[] { OrderIdentifier, WreckOrderIdentifier })
        {
            if (OrderPrefab.Prefabs.ContainsKey(identifier))
            {
                Log($"Order '{identifier}' registered.", Color.LimeGreen);
            }
            else
            {
                Log($"WARNING: order '{identifier}' not found!", Color.Orange);
            }
        }
    }

    public void Dispose()
    {
        DisposeProjectSpecific();
        _harmony?.UnpatchSelf();
        _harmony = null;
        BotStatusTracker.Clear();
        ModConfig.ResetServiceReferences();
        Log("Plugin unloaded", Color.Red);
    }

    public partial void DisposeProjectSpecific();
}
