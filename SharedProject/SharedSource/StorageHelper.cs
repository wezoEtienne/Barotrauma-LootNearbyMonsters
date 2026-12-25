using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

public static class StorageHelper
{
    public sealed record StorageLocation(string ContainerName, string RoomName)
    {
        public string Format() => string.IsNullOrEmpty(RoomName) ? ContainerName : $"{ContainerName} ({RoomName})";
    }

    private static readonly Identifier DivingSuitContainerTag = new("divingsuitcontainer");
    private static readonly Identifier OxygenRefillerTag = new("oxygentankrefiller");
    private static readonly Identifier RefillableTag = new("refillableoxygensource");
    private static readonly Identifier OxygenContainerTag = new("oxygentankcontainer");
    private static readonly Identifier BatteryChargerTag = new("batterycellrecharger");
    private static readonly Identifier SuppliesContainerTag = new("suppliescontainer");
    private static readonly Identifier LockerTag = new("locker");
    private static readonly Identifier ContainerTag = new("container");
    private static readonly Identifier DivingTag = new("diving");
    private static readonly Identifier ScooterTag = new("scooter");
    private static readonly Identifier MedContainerTag = new("medcontainer");
    private static readonly Identifier MedicalTag = new("medical");
    private static readonly Identifier BloodPackTag = new("bloodpack");

    private static readonly HashSet<string> GeneralStorageTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "container", "locker", "crate", "cabinet", "suppliescontainer", "medcontainer", "toxcontainer", "securecontainer"
    };

    private static readonly HashSet<string> ExcludedContainerTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "reactor", "junctionbox", "fabricator", "deconstructor", "medicalfabricator",
        "railgunammocontainer", "ammoboxcontainer", "depthchargeloader", "turret",
        "divingsuitcontainer", "oxygentankrefiller", "batterycellrecharger"
    };

    public static bool IsSafeToRemoveSuit(Character bot)
    {
        var hull = bot.CurrentHull;
        if (hull == null) return false;
        if (hull.Submarine == null) return false;
        if (bot.InPressure) return false;
        if (hull.WaterPercentage > 40f) return false;
        if (hull.OxygenPercentage < 25f) return false;
        return true;
    }

    public static ItemContainer? FindDivingSuitLocker(Character bot, Item suit, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        ItemContainer? best = null;
        float bestDist = float.MaxValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (!item.HasTag(DivingSuitContainerTag)) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;

            var ic = item.GetComponent<ItemContainer>();
            if (ic == null || ic.Locked || ic.Inventory == null) continue;
            if (!ic.CanBeContained(suit)) continue;
            if (ic.IsFull) continue;

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = ic;
            }
        }

        return best;
    }

    public static ItemContainer? FindOxygenTankContainer(Character bot, Item tank, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        ItemContainer? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            var ic = item.GetComponent<ItemContainer>();
            if (ic == null || ic.Locked || ic.Inventory == null || ic.IsFull) continue;
            if (!ic.CanBeContained(tank)) continue;

            bool isRefiller = item.HasTag(OxygenRefillerTag) && tank.HasTag(RefillableTag);
            bool isTankShelf = item.HasTag(OxygenContainerTag);
            bool isLocker = item.HasTag(SuppliesContainerTag) || item.HasTag(LockerTag) || item.HasTag(ContainerTag);
            if (!isRefiller && !isTankShelf && !isLocker) continue;
            if (item.HasTag(DivingSuitContainerTag)) continue; // Prefer dedicated shelves over empty suit slots

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = (isRefiller ? 100000f : isTankShelf ? 5000f : 0f) - dist;
            if (score > bestScore)
            {
                bestScore = score;
                best = ic;
            }
        }

        return best ?? FindGeneralStorageContainer(bot, tank, sub);
    }

    public static ItemContainer? FindBatteryContainer(Character bot, Item battery, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        ItemContainer? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            var ic = item.GetComponent<ItemContainer>();
            if (ic == null || ic.Locked || ic.Inventory == null || ic.IsFull) continue;
            if (!ic.CanBeContained(battery)) continue;

            bool isCharger = item.HasTag(BatteryChargerTag);
            bool isStorage = item.HasTag(SuppliesContainerTag) || item.HasTag(LockerTag) || item.HasTag(ContainerTag);
            if (!isCharger && !isStorage) continue;

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = (isCharger ? 100000f : 0f) - dist;
            if (score > bestScore)
            {
                bestScore = score;
                best = ic;
            }
        }

        return best ?? FindGeneralStorageContainer(bot, battery, sub);
    }

    public static ItemContainer? FindScooterContainer(Character bot, Item scooter, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        // First check containers that already hold diving gear or scooters
        ItemContainer? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (IsExcludedContainer(item)) continue;

            var ic = item.GetComponent<ItemContainer>();
            if (ic == null || ic.Locked || ic.Inventory == null || ic.IsFull) continue;
            if (!ic.CanBeContained(scooter)) continue;

            bool isPreferred = item.IsContainerPreferred(ic, out _, out _, requireConditionRestriction: false) ||
                               scooter.IsContainerPreferred(ic, out _, out _, requireConditionRestriction: false);
            bool hasDivingGear = ic.Inventory.GetAllItems(false).Any(i => i != null && (i.HasTag(DivingTag) || i.HasTag(ScooterTag)));
            bool isDivingCabinet = item.Prefab.Identifier == "mediumwindowedsteelcabinet" || item.Prefab.Identifier == "suppliescabinet";
            bool isGeneral = GeneralStorageTags.Any(t => item.HasTag(new Identifier(t)));
            if (!isGeneral) continue;

            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            float score = (isPreferred ? 4000f : 0f) + (hasDivingGear ? 2000f : 0f) + (isDivingCabinet ? 1000f : 0f) - dist;
            if (score > bestScore)
            {
                bestScore = score;
                best = ic;
            }
        }

        return best ?? FindGeneralStorageContainer(bot, scooter, sub);
    }

    public static ItemContainer? FindLootContainer(Character bot, Item lootItem, Submarine? sub)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        // First ask Barotrauma's built-in container finder!
        try
        {
            if (bot.AIController is HumanAIController humanAI &&
                humanAI.FindSuitableContainer(lootItem, out var suitableItem) &&
                suitableItem != null)
            {
                var vanillaContainer = suitableItem.GetComponent<ItemContainer>();
                if (vanillaContainer != null && !vanillaContainer.Locked && !vanillaContainer.IsFull &&
                    !MonsterLootHelper.IsItemIgnored(vanillaContainer.Item, bot) &&
                    vanillaContainer.Item.Submarine == sub && !IsExcludedContainer(vanillaContainer.Item) &&
                    vanillaContainer.CanBeContained(lootItem))
                {
                    return vanillaContainer;
                }
            }
        }
        catch
        {
            // Fall through to manual search
        }

        return FindGeneralStorageContainer(bot, lootItem, sub);
    }

    public static ItemContainer? FindGeneralStorageContainer(Character bot, Item itemToStore, Submarine? sub, bool nearest = false)
    {
        sub ??= Submarine.MainSub;
        if (sub == null) return null;

        ItemContainer? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (IsExcludedContainer(item)) continue;

            var ic = item.GetComponent<ItemContainer>();
            if (ic == null || ic.Locked || ic.Inventory == null || ic.IsFull) continue;
            if (!ic.CanBeContained(itemToStore)) continue;

            bool isGeneral = GeneralStorageTags.Any(t => item.HasTag(new Identifier(t)));
            if (!isGeneral) continue;

            bool isMed = item.HasTag(MedContainerTag);
            bool isMedItem = itemToStore.HasTag(MedicalTag) || itemToStore.HasTag(BloodPackTag);
            bool sameItemInside = ic.Inventory.GetAllItems(false).Any(i => i != null && i.Prefab.Identifier == itemToStore.Prefab.Identifier);
            float dist = Vector2.Distance(bot.WorldPosition, item.WorldPosition);

            float score = (sameItemInside ? 3000f : 0f) + (isMed && isMedItem ? 2500f : 0f) - dist;
            if (item.HasTag(LockerTag) || item.HasTag(ContainerTag)) score += 500f;
            if (nearest) score = -dist;

            if (score > bestScore)
            {
                bestScore = score;
                best = ic;
            }
        }

        return best;
    }

    private static bool IsExcludedContainer(Item containerItem)
    {
        // Never "store" things in a bag or belt someone is carrying
        if (containerItem.GetRootInventoryOwner() is Character) return true;
        if (ExcludedContainerTags.Any(t => containerItem.HasTag(new Identifier(t)))) return true;
        var id = containerItem.Prefab.Identifier.Value;
        if (id.Contains("fabricator") || id.Contains("deconstructor") || id.Contains("reactor") ||
            id.Contains("junction") || id.Contains("divingsuit") || id.Contains("oxygentankshelf") ||
            id.Contains("chargingdock") || id.Contains("battery"))
        {
            return true;
        }
        return false;
    }

    public static StorageLocation GetStorageLocation(ItemContainer container)
    {
        var item = container.Item;
        var containerName = !string.IsNullOrWhiteSpace(item.Name) ? item.Name : item.Prefab.Identifier.ToString();
        var roomName = "";
        if (item.CurrentHull != null)
        {
            var displayName = item.CurrentHull.DisplayName?.Value;
            roomName = !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : item.CurrentHull.RoomName ?? "";
        }
        return new StorageLocation(containerName, roomName);
    }

    public static bool TryTransferItemToContainer(Character bot, Item item, ItemContainer container)
    {
        if (item == null || item.Removed || container?.Inventory == null || container.Locked) return false;
        if (!container.CanBeContained(item)) return false;

        var prevInv = item.ParentInventory;
        prevInv?.RemoveItem(item);

        if (container.Inventory.TryPutItem(item, bot, createNetworkEvent: false))
        {
            return true;
        }

        // Restore if failed
        if (prevInv is CharacterInventory ci)
        {
            ci.TryPutItem(item, bot, CharacterInventory.AnySlot, createNetworkEvent: false);
        }
        else
        {
            prevInv?.TryPutItem(item, bot, createNetworkEvent: false);
        }
        return false;
    }
}
