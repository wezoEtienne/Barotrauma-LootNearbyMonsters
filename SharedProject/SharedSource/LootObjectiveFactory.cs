using Barotrauma;
using Barotrauma.Plugins;

namespace LootNearbyMonsters;

/// <summary>
/// Creates the loot objective when a bot receives one of the mod's orders.
/// </summary>
public sealed class LootObjectiveFactory : IOrderObjectiveFactory
{
    public AIObjective? CreateObjectiveFromOrder(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier)
    {
        // Null lets the game handle the order
        if (order == null || !Plugin.IsLootOrder(order.Identifier)) return null;
        if (character == null || character.Removed) return null;

        return new AIObjectiveLootNearbyMonsters(character, objectiveManager, priorityModifier, order.Option, order.Identifier);
    }
}
