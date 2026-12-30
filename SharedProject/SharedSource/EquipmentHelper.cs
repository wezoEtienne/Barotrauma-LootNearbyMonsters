using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// Finds and handles the gear for a trip: the diving suit, oxygen tanks, the scooter and batteries.
/// </summary>
public static class EquipmentHelper
{
    private static readonly Identifier DivingSuitTag = new("deepdiving");
    private static readonly Identifier OxygenSourceTag = new("oxygensource");
    private static readonly Identifier ScooterTag = new("scooter");
    private static readonly Identifier BatteryTag = new("mobilebattery");
    private static readonly Identifier MobileContainerTag = new("mobilecontainer");

    private static readonly Identifier[] UsefulOutsideTags =
    {
        new("weapon"), new("gun"), new("handheldammo"), new("medical"), new("diving"), new("mobileradio"),
        new("handlocker"), DivingSuitTag, OxygenSourceTag, ScooterTag, BatteryTag
    };

    private static readonly Identifier[] StorageTags =
    {
        new("container"), new("locker"), new("crate"), new("suppliescontainer"),
        new("oxygentankcontainer"), new("oxygentankrefiller"), new("batterycellrecharger")
    };

    private const float MinRequiredDepth = 1000f;
    private const float TargetDepthMargin = 50f;
    private const float MaxDepthMarginBelowSub = 200f;
    private const float MinSuitCondition = 15f;
    // How much a gear item loses in the ranking for every unit of distance to the bot
    private const float DistancePenalty = 0.05f;

    // ------------------------------------------------------------------
    // SEARCHING FOR GEAR
    // ------------------------------------------------------------------

    /// <summary>
    /// All items with the tag that the bot carries itself or may take from a friendly sub.
    /// </summary>
    private static IEnumerable<Item> FindAvailableGear(Character bot, Identifier tag, ISet<Item> exclude)
    {
        return Item.ItemList.Where(item =>
            item != null && !item.Removed && item.HasTag(tag) &&
            !exclude.Contains(item) &&
            !IsInInventoryOfSomeoneElse(item, bot) &&
            (item.Submarine == null ? IsInOwnSlots(item, bot) : IsInFriendlySub(item.Submarine, bot)) &&
            !MonsterLootHelper.IsItemIgnored(item, bot));
    }

    private static bool IsInOwnSlots(Item item, Character bot) => item.ParentInventory?.Owner == bot;

    private static bool IsInInventoryOfSomeoneElse(Item item, Character bot) =>
        item.ParentInventory is CharacterInventory inventory && inventory.Owner != bot;

    private static bool IsInFriendlySub(Submarine sub, Character bot)
    {
        if (sub == Submarine.MainSub) return true;
        return sub.TeamID == bot.TeamID && sub.Info != null && !sub.Info.IsOutpost;
    }

    /// <summary>
    /// Only take tanks and batteries out of storage or the bot's own bag, not out of devices, tools, suits or someone else's bag.
    /// </summary>
    private static bool CanTakeFromContainer(Item item, Character bot)
    {
        var container = item.Container;
        if (container == null) return true;
        if (item.GetRootInventoryOwner() is Character owner)
        {
            return owner == bot && container.HasTag(MobileContainerTag);
        }
        return StorageTags.Any(tag => container.HasTag(tag));
    }

    /// <summary>
    /// Better items score higher, closer ones a bit higher, and those the bot already carries get a bonus.
    /// </summary>
    private static float ScoreGear(Item item, Character bot, float quality, float carriedBonus)
    {
        float distance = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
        return quality - distance * DistancePenalty + (IsInOwnSlots(item, bot) ? carriedBonus : 0f);
    }

    public static Item? FindBestOxygenTank(Character bot, float minConditionPercent, ISet<Item> exclude) =>
        FindFullest(bot, OxygenSourceTag, minConditionPercent, exclude);

    public static Item? FindBestBattery(Character bot, float minConditionPercent, ISet<Item> exclude) =>
        FindFullest(bot, BatteryTag, minConditionPercent, exclude);

    private static Item? FindFullest(Character bot, Identifier tag, float minConditionPercent, ISet<Item> exclude)
    {
        return FindAvailableGear(bot, tag, exclude)
            .Where(item => item.ConditionPercentage >= minConditionPercent && CanTakeFromContainer(item, bot))
            .MaxBy(item => ScoreGear(item, bot, quality: item.ConditionPercentage * 5f, carriedBonus: 1000f));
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

    // ------------------------------------------------------------------
    // DIVING SUIT
    // ------------------------------------------------------------------

    /// <summary>
    /// The depth the suit has to withstand, with a margin for swimming below the sub and the targets.
    /// </summary>
    public static float GetRequiredDepth(Character bot, Submarine mainSub, float lootRangeMeters, IEnumerable<Entity> targets)
    {
        var level = Level.Loaded;
        if (level == null) return MinRequiredDepth;

        float startDepth = Math.Max(0f, Math.Max(
            level.GetRealWorldDepth(bot.WorldPosition.Y),
            level.GetRealWorldDepth(mainSub.WorldPosition.Y)));
        float required = startDepth + Math.Min(lootRangeMeters * 0.5f, MaxDepthMarginBelowSub);

        foreach (var target in targets)
        {
            required = Math.Max(required, level.GetRealWorldDepth(target.WorldPosition.Y) + TargetDepthMargin);
        }
        return Math.Max(MinRequiredDepth, required);
    }

    private static float GetSuitPressureProtection(Item suit)
    {
        float best = Math.Max(0f, suit.GetComponent<Wearable>()?.PressureProtection ?? 0f);

        // Vanilla diving suits define the protection in their OnWearing status effects
        foreach (var effect in suit.GetStatusEffectsOfType(ActionType.OnWearing))
        {
            if (effect.PropertyEffects == null) continue;
            foreach (var (propertyName, value) in effect.PropertyEffects)
            {
                if (!string.Equals(propertyName.Value, "PressureProtection", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float protection))
                {
                    best = Math.Max(best, protection);
                }
            }
        }

        return best;
    }

    public static bool IsSuitSuitableForDepth(Item? suit, float requiredDepth, Character bot)
    {
        if (suit == null || suit.Removed || suit.Condition <= MinSuitCondition || !suit.HasTag(DivingSuitTag)) return false;

        float protection = GetSuitPressureProtection(suit);
        if (protection >= requiredDepth) return true;

        // Only trust the game's own check, which doesn't know the depth of the targets, if the protection is unknown
        return protection <= 0f && AIObjectiveFindDivingGear.IsSuitablePressureProtection(suit, DivingSuitTag, bot);
    }

    public static Item? GetEquippedDivingSuit(Character bot)
    {
        var item = bot.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
        return item != null && !item.Removed && item.HasTag(DivingSuitTag) ? item : null;
    }

    /// <summary>
    /// The best suit for the depth, or the best of the others if none is suitable.
    /// </summary>
    public static Item? FindBestDivingSuit(Character bot, float requiredDepth, ISet<Item> exclude)
    {
        Item? bestSuitable = null;
        float bestSuitableScore = float.MinValue;
        Item? bestFallback = null;
        float bestFallbackScore = float.MinValue;

        foreach (var suit in FindAvailableGear(bot, DivingSuitTag, exclude))
        {
            if (suit.Condition <= MinSuitCondition) continue;

            float protection = GetSuitPressureProtection(suit);
            float score = ScoreGear(suit, bot, quality: protection * 0.5f + suit.ConditionPercentage * 2f, carriedBonus: 10000f);
            bool withstandsDepth = protection >= requiredDepth;

            if (withstandsDepth || AIObjectiveFindDivingGear.IsSuitablePressureProtection(suit, DivingSuitTag, bot))
            {
                if (withstandsDepth) score += 5000f;
                if (score > bestSuitableScore)
                {
                    bestSuitableScore = score;
                    bestSuitable = suit;
                }
            }
            else if (score > bestFallbackScore)
            {
                bestFallbackScore = score;
                bestFallback = suit;
            }
        }

        return bestSuitable ?? bestFallback;
    }

    // ------------------------------------------------------------------
    // SCOOTER
    // ------------------------------------------------------------------
    public static Item? GetOwnedScooter(Character bot) => GetCarriedItems(bot).FirstOrDefault(item => item.HasTag(ScooterTag));

    public static Item? FindBestScooter(Character bot, ISet<Item> exclude)
    {
        return FindAvailableGear(bot, ScooterTag, exclude)
            .MaxBy(scooter =>
            {
                float batteryPercent = GetBatteryInItem(scooter)?.ConditionPercentage ?? 0f;
                return ScoreGear(scooter, bot, quality: batteryPercent * 2f, carriedBonus: 10000f);
            });
    }

    public static bool IsHoldingScooter(Character bot)
    {
        return GetOwnedScooter(bot) is { } scooter && bot.HasEquippedItem(scooter, InvSlotType.RightHand | InvSlotType.LeftHand);
    }

    /// <summary>
    /// Moves the scooter from the bot's hands to its general slots.
    /// </summary>
    public static void UnequipScooter(Character bot)
    {
        if (IsHoldingScooter(bot))
        {
            InventoryHelper.TryPutInOwnSlots(bot, GetOwnedScooter(bot)!);
        }
    }

    // ------------------------------------------------------------------
    // TANKS AND BATTERIES THE BOT HAS
    // ------------------------------------------------------------------
    private static IEnumerable<Item> GetCarriedItems(Character bot) => GetItems(bot.Inventory);

    private static IEnumerable<Item> GetItems(Inventory? inventory)
    {
        return inventory?.GetAllItems(checkForDuplicates: false).Where(item => item != null && !item.Removed)
               ?? Enumerable.Empty<Item>();
    }

    public static Item? GetOxygenTankInSuit(Item? suit) =>
        GetItems(suit?.OwnInventory).FirstOrDefault(item => item.HasTag(OxygenSourceTag));

    public static Item? GetBatteryInItem(Item? holder) =>
        GetItems(holder?.OwnInventory).FirstOrDefault(item => item.HasTag(BatteryTag));

    public static List<Item> GetSpareOxygenTanks(Character bot, Item? equippedSuit, bool includeEmpty = false)
    {
        return GetCarriedItems(bot)
            .Where(item => item != equippedSuit && item.HasTag(OxygenSourceTag) && (includeEmpty || item.ConditionPercentage > 1f))
            .ToList();
    }

    public static List<Item> GetSpareBatteries(Character bot, Item? scooter)
    {
        return GetCarriedItems(bot)
            .Where(item => item.Container != scooter && item.HasTag(BatteryTag))
            .ToList();
    }

    public static float GetBestAvailableOxygenPercent(Character bot, Item? equippedSuit)
    {
        float inSuit = GetOxygenTankInSuit(equippedSuit)?.ConditionPercentage ?? 0f;
        return GetSpareOxygenTanks(bot, equippedSuit)
            .Select(tank => tank.ConditionPercentage)
            .Append(inSuit)
            .Max();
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

    // ------------------------------------------------------------------
    // SWAPPING TANKS AND BATTERIES
    // ------------------------------------------------------------------

    /// <summary>
    /// Replaces the tank in the suit with the fullest spare, if that is clearly fuller.
    /// </summary>
    public static bool TryAutoSwapOxygenTank(Character bot, Item suit)
    {
        var currentTank = GetOxygenTankInSuit(suit);
        float currentPercent = currentTank?.ConditionPercentage ?? 0f;

        var bestSpare = GetSpareOxygenTanks(bot, suit).MaxBy(tank => tank.ConditionPercentage);
        if (bestSpare == null || bestSpare.ConditionPercentage < 25f || bestSpare.ConditionPercentage <= currentPercent + 15f) return false;

        return SwapContained(bot, bestSpare, suit, currentTank);
    }

    /// <summary>
    /// Puts the new item in the holder. The old one goes to the bot's inventory, or where the new one was if there is no room.
    /// </summary>
    public static bool SwapContained(Character bot, Item newItem, Item holder, Item? oldItem)
    {
        if (holder.OwnInventory == null) return false;

        var source = newItem.ParentInventory;
        bool dropped = false;
        if (oldItem != null && !InventoryHelper.TryPutInOwnSlots(bot, oldItem))
        {
            oldItem.Drop(bot);
            dropped = true;
        }
        if (!holder.OwnInventory.TryPutItem(newItem, bot))
        {
            if (oldItem != null) holder.OwnInventory.TryPutItem(oldItem, bot);
            return false;
        }
        if (dropped)
        {
            // The slots are needed when the new item came from the bot's own inventory
            source?.TryPutItem(oldItem, bot, CharacterInventory.AnySlot);
        }
        return true;
    }
}
