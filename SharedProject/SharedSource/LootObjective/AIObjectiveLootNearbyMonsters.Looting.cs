using System.Collections.Generic;
using Barotrauma;

namespace LootNearbyMonsters;

// Looting: take everything that fits from the target within reach.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float LootDelaySeconds = 0.45f;

    private void UpdateLooting(float deltaTime, Submarine? mainSub)
    {
        var target = _currentTarget;
        if (target == null || target.Removed)
        {
            SetState(BotLootState.Scanning);
            return;
        }

        EquipmentHelper.UnequipScooter(character);

        _lootTimer += deltaTime;
        if (_lootTimer < LootDelaySeconds)
        {
            SteeringManager.Reset();
            return;
        }

        string name = MonsterLootHelper.GetTargetDisplayName(target);
        var items = MonsterLootHelper.GetLootableItems(target, character, LootDistanceDisplay);
        var takenNames = TakeItems(items);
        bool leftSomething = takenNames.Count < items.Count;
        _wreckFailures = 0;

        bool isLooseItem = target is Item targetItem && items.Contains(targetItem);
        string source = isLooseItem ? "" : $" from {name}";
        string result = takenNames.Count > 0
            ? $"Looted {MonsterLootHelper.FormatCounts(takenNames)}{source}."
            : ""; // Nothing worth saying

        if (leftSomething)
        {
            // Going back makes room by dropping off loot and used tanks and batteries
            bool canMakeRoom = _lootedItems.Count > 0 || !InventoryHelper.HasRoomForLoot(character);
            if (canMakeRoom)
            {
                string prefix = result == "" ? "" : $"{result} ";
                BotStatusTracker.SpeakResult(character, $"{prefix}Inventory full! Returning to sub to drop off.");
                _returningBecauseInventoryFull = true;
                SetState(BotLootState.Returning);
                return;
            }
            _ignoredTargets.Add(target);
            result = $"No room in my inventory for the loot, skipping {name}.";
        }
        else if (target is Character monster)
        {
            MarkAsLooted(monster);
        }

        _currentTarget = null;
        if (!SubmarineHelper.IsInsideFriendlySub(character, mainSub) && FindTargets(mainSub).Count == 0)
        {
            FinishLooting(mainSub, result);
            return;
        }

        if (result != "") BotStatusTracker.SpeakResult(character, result);
        SetState(BotLootState.Scanning);
    }

    /// <summary>
    /// Takes the items that fit, and returns their names.
    /// </summary>
    private List<string> TakeItems(List<Item> items)
    {
        var takenNames = new List<string>();
        foreach (var item in items)
        {
            if (!InventoryHelper.TryTakeLoot(character, item)) continue;
            _lootedItems.Add(item);
            takenNames.Add(item.Name);
        }
        return takenNames;
    }

    private void MarkAsLooted(Character monster)
    {
        monster.MarkedAsLooted ??= new HashSet<Identifier>();
        monster.MarkedAsLooted.Add(Plugin.OrderIdentifier);
        BotStatusTracker.GetOrCreate(character).MonstersLooted++;
    }
}
