using System;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public partial class Plugin : IBarotraumaPlugin
{
    public const string OrderIdentifierString = "lootnearbymonsters";
    public static readonly Identifier OrderIdentifier = new(OrderIdentifierString);
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();

    private Harmony? _harmony;

    public void Init()
    {
        ISettingsService? settingsService = null;
        try
        {
            settingsService = PluginServiceProvider.GetService<ISettingsService>();
        }
        catch (Exception ex)
        {
            DebugConsole.NewMessage($"[LootNearbyMonsters] ISettingsService unavailable: {ex.Message}", Color.Orange);
        }
        ModConfig.Initialize(settingsService);

        _harmony = new Harmony("com.wezoetienne.lootnearbymonsters");
        _harmony.PatchAll(typeof(Plugin).Assembly);

        DebugConsole.NewMessage($"[LootNearbyMonsters] Plugin loaded. Range: {ModConfig.Instance.LootRangeMeters:0.#}m. Hotkey: {ModConfig.Instance.ConfigHotkey}", Color.Lime);

        InitProjectSpecific();
    }

    public partial void InitProjectSpecific();

    public void Dispose()
    {
        DisposeProjectSpecific();
        _harmony?.UnpatchSelf();
        _harmony = null;
        BotStatusTracker.Clear();
        ModConfig.ResetServiceReferences();
        DebugConsole.NewMessage("[LootNearbyMonsters] Plugin unloaded", Color.Red);
    }

    public partial void DisposeProjectSpecific();

    public void OnContentLoaded()
    {
        if (OrderPrefab.Prefabs.ContainsKey(OrderIdentifier))
        {
            DebugConsole.NewMessage("[LootNearbyMonsters] Order 'Loot Nearby Monsters' registered in movement category.", Color.LimeGreen);
        }
        else
        {
            DebugConsole.NewMessage("[LootNearbyMonsters] WARNING: Order prefab 'lootnearbymonsters' not found in OrderPrefab.Prefabs!", Color.Orange);
        }
    }
}
