using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class EquipmentHelper
{
    public static readonly Identifier DivingSuitTag = new("deepdiving");
    public static readonly Identifier OxygenSourceTag = new("oxygensource");
    public static readonly Identifier ScooterTag = new("scooter");
    public static readonly Identifier BatteryTag = new("mobilebattery");
    public static readonly Identifier BatteryChargerTag = new("batterycellrecharger");

    public static float GetRequiredDepthForTarget(Character bot, Submarine? mainSub, float lootRangeMeters, IEnumerable<Entity> targets)
    {
        float required = 0f;
        if (Level.Loaded != null)
        {
            required = Math.Max(required, Level.Loaded.GetRealWorldDepth(bot.WorldPosition.Y));
            if (mainSub != null)
            {
                required = Math.Max(required, Level.Loaded.GetRealWorldDepth(mainSub.WorldPosition.Y));
            }
            // Add margin for going below the sub to loot monsters
            required += Math.Min(lootRangeMeters * 0.5f, 200f);

            foreach (var target in targets)
            {
                required = Math.Max(required, Level.Loaded.GetRealWorldDepth(target.WorldPosition.Y) + 50f);
            }
        }
        return Math.Max(1000f, required);
    }

    public static float GetSuitPressureProtection(Item? suit)
    {
        if (suit == null || suit.Removed || suit.Condition <= 0f) return 0f;
        float best = 0f;

        var wearable = suit.GetComponent<Wearable>();
        if (wearable != null && wearable.PressureProtection > best)
        {
            best = wearable.PressureProtection;
        }

        // Check OnWearing status effects (vanilla diving suits define PressureProtection here!)
        foreach (var effect in suit.GetStatusEffectsOfType(ActionType.OnWearing))
        {
            if (effect.PropertyEffects == null) continue;
            foreach (var pe in effect.PropertyEffects)
            {
                if (string.Equals(pe.propertyName.Value, "PressureProtection", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(pe.value?.ToString(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float val))
                    {
                        if (val > best) best = val;
                    }
                }
            }
        }

        return best;
    }

    public static bool IsSuitSuitableForDepth(Item? suit, float requiredDepth, Character bot)
    {
        if (suit == null || suit.Removed || suit.Condition <= 15f) return false;
        if (!suit.HasTag(DivingSuitTag)) return false;

        // First rely on Barotrauma's built-in depth check if it passes
        if (AIObjectiveFindDivingGear.IsSuitablePressureProtection(suit, DivingSuitTag, bot))
        {
            float protection = GetSuitPressureProtection(suit);
            // If we could read explicit pressure protection, verify against target monster depth too
            if (protection <= 0f || protection >= requiredDepth)
            {
                return true;
            }
        }

        return GetSuitPressureProtection(suit) >= requiredDepth;
    }

    public static Item? GetEquippedDivingSuit(Character bot)
    {
        var item = bot.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (item != null && !item.Removed && item.HasTag(DivingSuitTag))
        {
            return item;
        }
        return null;
    }

    public static Item? FindBestDivingSuit(Character bot, Submarine? sub, float requiredDepth, ISet<Item>? exclude = null)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        Item? bestSuitable = null;
        float bestSuitableScore = float.MinValue;
        Item? bestFallback = null;
        float bestFallbackScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Condition <= 15f) continue;
            if (exclude != null && exclude.Contains(item)) continue;
            if (!item.HasTag(DivingSuitTag)) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (item.ParentInventory is CharacterInventory ci && ci.Owner != bot) continue;
            if (item.Submarine != null && !MonsterLootHelper.IsSubInventoryFriendly(item, bot)) continue;
            if (item.Submarine == null && item.ParentInventory?.Owner != bot) continue;

            float prot = GetSuitPressureProtection(item);
            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = prot * 0.5f + item.ConditionPercentage * 2f - dist * 0.05f;
            if (item.ParentInventory?.Owner == bot) score += 10000f;

            if (prot >= requiredDepth || AIObjectiveFindDivingGear.IsSuitablePressureProtection(item, DivingSuitTag, bot))
            {
                if (prot >= requiredDepth) score += 5000f;
                if (score > bestSuitableScore)
                {
                    bestSuitableScore = score;
                    bestSuitable = item;
                }
            }
            else if (score > bestFallbackScore)
            {
                bestFallbackScore = score;
                bestFallback = item;
            }
        }

        return bestSuitable ?? bestFallback;
    }

    public static Item? GetOxygenTankInSuit(Item? suit)
    {
        if (suit?.OwnInventory == null) return null;
        foreach (var item in suit.OwnInventory.GetAllItems(checkForDuplicates: false))
        {
            if (item != null && !item.Removed && item.HasTag(OxygenSourceTag))
            {
                return item;
            }
        }
        return null;
    }

    public static List<Item> GetSpareOxygenTanks(Character bot, Item? equippedSuit, bool includeEmpty = false)
    {
        var tanks = new List<Item>();
        if (bot?.Inventory == null) return tanks;

        foreach (var item in bot.Inventory.GetAllItems(checkForDuplicates: false))
        {
            if (item == null || item.Removed || item == equippedSuit) continue;
            if (item.HasTag(OxygenSourceTag) && (includeEmpty || item.ConditionPercentage > 1f))
            {
                tanks.Add(item);
            }
        }
        return tanks;
    }

    public static float GetBestAvailableOxygenPercent(Character bot, Item? equippedSuit)
    {
        float best = 0f;
        var inSuit = GetOxygenTankInSuit(equippedSuit);
        if (inSuit != null)
        {
            best = Math.Max(best, inSuit.ConditionPercentage);
        }
        foreach (var tank in GetSpareOxygenTanks(bot, equippedSuit))
        {
            best = Math.Max(best, tank.ConditionPercentage);
        }
        return best;
    }

    private static readonly Identifier[] UsefulOutsideTags =
    {
        new("weapon"), new("gun"), new("handheldammo"), new("medical"), new("diving"), new("mobileradio"),
        new("handlocker"), DivingSuitTag, OxygenSourceTag, ScooterTag, BatteryTag
    };

    /// <summary>
    /// Things like tools, in the hands or the general slots, that only take up space outside. Worn items and bag contents stay.
    /// </summary>
    public static List<Item> GetUnnecessaryItems(Character bot)
    {
        var result = new List<Item>();
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.SlotTypes[i] is not (InvSlotType.Any or InvSlotType.LeftHand or InvSlotType.RightHand)) continue;
            foreach (var item in bot.Inventory.GetItemsAt(i))
            {
                if (item.Removed || item.IsStuckInHandSlot || result.Contains(item)) continue;
                if (UsefulOutsideTags.Any(tag => item.HasTag(tag))) continue;
                if (!item.IsInteractable(bot) || MonsterLootHelper.IsItemIgnored(item, bot)) continue;
                result.Add(item);
            }
        }
        return result;
    }

    private static readonly Identifier[] StorageTags =
    {
        new("container"), new("locker"), new("crate"), new("suppliescontainer"),
        new("oxygentankcontainer"), new("oxygentankrefiller"), BatteryChargerTag
    };

    /// <summary>
    /// Only take tanks and batteries out of storage or the bot's own bag, not out of devices, tools, suits or someone else's bag.
    /// </summary>
    private static bool CanTakeFromContainer(Item item, Character bot)
    {
        var container = item.Container;
        if (container == null) return true;
        if (item.GetRootInventoryOwner() is Character owner)
        {
            return owner == bot && container.HasTag(new Identifier("mobilecontainer"));
        }
        return StorageTags.Any(tag => container.HasTag(tag));
    }

    /// <summary>
    /// The fullest of the nearby items that is clearly better than the current one. "find" gets the minimum condition.
    /// </summary>
    public static Item? FindFresher(Item? current, Func<float, Item?> find)
    {
        float currentPercent = current?.ConditionPercentage ?? 0f;
        foreach (float minPercent in new[] { 95f, 75f, 50f, 25f })
        {
            if (minPercent < currentPercent + 5f) break;
            if (find(minPercent) is { } fresher) return fresher;
        }
        return null;
    }

    public static Item? FindBestOxygenTank(Character bot, float minConditionPercent, ISet<Item>? exclude = null)
    {
        Item? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed) continue;
            if (exclude != null && exclude.Contains(item)) continue;
            if (!item.HasTag(OxygenSourceTag)) continue;
            if (item.ConditionPercentage < minConditionPercent) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (item.ParentInventory is CharacterInventory ci && ci.Owner != bot) continue;
            if (item.Submarine == null && item.ParentInventory?.Owner != bot) continue;
            if (item.Submarine != null && !MonsterLootHelper.IsSubInventoryFriendly(item, bot)) continue;

            if (!CanTakeFromContainer(item, bot)) continue;

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = item.ConditionPercentage * 5f - dist * 0.05f;
            if (item.ParentInventory?.Owner == bot) score += 1000f;
            if (score > bestScore)
            {
                bestScore = score;
                best = item;
            }
        }

        return best;
    }

    public static Item? GetOwnedScooter(Character bot)
    {
        if (bot?.Inventory == null) return null;
        return bot.Inventory.GetAllItems(checkForDuplicates: false)
            .FirstOrDefault(i => i != null && !i.Removed && i.HasTag(ScooterTag));
    }

    public static Item? FindBestScooter(Character bot, ISet<Item>? exclude = null)
    {
        Item? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || !item.HasTag(ScooterTag)) continue;
            if (exclude != null && exclude.Contains(item)) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (item.ParentInventory is CharacterInventory ci && ci.Owner != bot) continue;
            if (item.Submarine == null && item.ParentInventory?.Owner != bot) continue;
            if (item.Submarine != null && !MonsterLootHelper.IsSubInventoryFriendly(item, bot)) continue;

            float batteryPct = GetBatteryInItem(item)?.ConditionPercentage ?? 0f;
            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = batteryPct * 2f - dist * 0.05f;
            if (item.ParentInventory?.Owner == bot) score += 10000f;

            if (score > bestScore)
            {
                bestScore = score;
                best = item;
            }
        }
        return best;
    }

    public static Item? GetBatteryInItem(Item? containerItem)
    {
        if (containerItem?.OwnInventory == null) return null;
        foreach (var item in containerItem.OwnInventory.GetAllItems(checkForDuplicates: false))
        {
            if (item != null && !item.Removed && item.HasTag(BatteryTag))
            {
                return item;
            }
        }
        return null;
    }

    public static List<Item> GetSpareBatteries(Character bot, Item? scooter)
    {
        var list = new List<Item>();
        if (bot?.Inventory == null) return list;

        foreach (var item in bot.Inventory.GetAllItems(checkForDuplicates: false))
        {
            if (item == null || item.Removed) continue;
            if (item.Container == scooter) continue;
            if (item.HasTag(BatteryTag))
            {
                list.Add(item);
            }
        }
        return list;
    }

    /// <summary>
    /// The spares to put away. Between two trips the best one stays with the bot if it's still good enough to take along.
    /// The most used ones come first, so that they get the free refiller and charger slots.
    /// </summary>
    public static List<Item> GetSparesToStore(List<Item> spares, bool goingBackOut, float minConditionPercentToKeep)
    {
        var sorted = spares.OrderBy(i => i.ConditionPercentage).ToList();
        if (goingBackOut && sorted.Count > 0 && sorted[^1].ConditionPercentage >= minConditionPercentToKeep)
        {
            sorted.RemoveAt(sorted.Count - 1);
        }
        return sorted;
    }

    public static Item? FindBestBattery(Character bot, float minConditionPercent, ISet<Item>? exclude = null)
    {
        Item? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || !item.HasTag(BatteryTag)) continue;
            if (exclude != null && exclude.Contains(item)) continue;
            if (item.ConditionPercentage < minConditionPercent) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (item.ParentInventory is CharacterInventory ci && ci.Owner != bot) continue;
            if (item.Submarine == null && item.ParentInventory?.Owner != bot) continue;
            if (item.Submarine != null && !MonsterLootHelper.IsSubInventoryFriendly(item, bot)) continue;

            if (!CanTakeFromContainer(item, bot)) continue;

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = item.ConditionPercentage * 5f - dist * 0.05f;
            if (item.ParentInventory?.Owner == bot) score += 1000f;
            if (score > bestScore)
            {
                bestScore = score;
                best = item;
            }
        }

        return best;
    }

    public static bool TryAutoSwapOxygenTank(Character bot, Item suit)
    {
        if (suit?.OwnInventory == null || bot?.Inventory == null) return false;
        var currentTank = GetOxygenTankInSuit(suit);
        var spareTanks = GetSpareOxygenTanks(bot, suit)
            .OrderByDescending(t => t.ConditionPercentage)
            .ToList();

        var bestSpare = spareTanks.FirstOrDefault(t => t.ConditionPercentage > (currentTank?.ConditionPercentage ?? 0f) + 15f && t.ConditionPercentage >= 25f);
        if (bestSpare == null) return false;

        if (currentTank != null)
        {
            suit.OwnInventory.RemoveItem(currentTank);
            bestSpare.ParentInventory?.RemoveItem(bestSpare);
            if (!suit.OwnInventory.TryPutItem(bestSpare, bot, createNetworkEvent: false))
            {
                // Restore on failure
                suit.OwnInventory.TryPutItem(currentTank, bot, createNetworkEvent: false);
                bot.Inventory.TryPutItem(bestSpare, bot, CharacterInventory.AnySlot, createNetworkEvent: false);
                return false;
            }
            bot.Inventory.TryPutItem(currentTank, bot, CharacterInventory.AnySlot, createNetworkEvent: false);
            return true;
        }
        else
        {
            bestSpare.ParentInventory?.RemoveItem(bestSpare);
            if (suit.OwnInventory.TryPutItem(bestSpare, bot, createNetworkEvent: false))
            {
                return true;
            }
            bot.Inventory.TryPutItem(bestSpare, bot, CharacterInventory.AnySlot, createNetworkEvent: false);
            return false;
        }
    }

    public static void UnequipScooter(Character bot, Item? scooter)
    {
        if (bot?.Inventory == null || scooter == null || scooter.Removed) return;
        if (bot.HasEquippedItem(scooter, InvSlotType.RightHand | InvSlotType.LeftHand))
        {
            // Move scooter to inventory bag/general slot
            bot.Inventory.TryPutItem(scooter, bot, new List<InvSlotType> { InvSlotType.Any }, createNetworkEvent: false);
        }
    }
}
