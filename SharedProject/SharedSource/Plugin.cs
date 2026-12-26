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
    public static readonly Identifier WreckOrderIdentifier = new("lootwrecks");
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();

    private Harmony? _harmony;

    public static bool IsLootOrder(Identifier? identifier) => identifier == OrderIdentifier || identifier == WreckOrderIdentifier;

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

        PluginServiceProvider.GetService<IAIObjectiveRegistrar>().RegisterObjectiveFactory(new LootObjectiveFactory());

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
        foreach (var identifier in new[] { OrderIdentifier, WreckOrderIdentifier })
        {
            bool found = OrderPrefab.Prefabs.ContainsKey(identifier);
            DebugConsole.NewMessage(
                found ? $"[LootNearbyMonsters] Order '{identifier}' registered." : $"[LootNearbyMonsters] WARNING: order '{identifier}' not found!",
                found ? Color.LimeGreen : Color.Orange);
        }
    }
}
