using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

/// <summary>
/// Chooses the containers on the sub in which the bot puts away its loot and gear.
/// </summary>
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

    private static readonly Identifier[] GeneralStorageTags =
    {
        ContainerTag, LockerTag, new("crate"), new("cabinet"), SuppliesContainerTag, MedContainerTag,
        new("toxcontainer"), new("securecontainer")
    };

    private static readonly Identifier[] ExcludedContainerTags =
    {
        new("reactor"), new("junctionbox"), new("fabricator"), new("deconstructor"), new("medicalfabricator"),
        new("railgunammocontainer"), new("ammoboxcontainer"), new("depthchargeloader"), new("turret"),
        DivingSuitContainerTag, OxygenRefillerTag, BatteryChargerTag
    };

    private static readonly string[] ExcludedIdentifierParts =
    {
        "fabricator", "deconstructor", "reactor", "junction", "divingsuit", "oxygentankshelf", "chargingdock", "battery"
    };

    public static bool IsSafeToRemoveSuit(Character bot)
    {
        var hull = bot.CurrentHull;
        return hull?.Submarine != null &&
               !bot.InPressure &&
               hull.WaterPercentage <= 40f &&
               hull.OxygenPercentage >= 25f;
    }

    // ------------------------------------------------------------------
    // FINDING A CONTAINER
    // ------------------------------------------------------------------

    /// <summary>
    /// The container with the highest preference that has room for the item. Of similar ones, the closest wins:
    /// one point of preference makes up for one unit of distance.
    /// </summary>
    /// <param name="getPreference">The preference for a container, or null if the item doesn't belong there</param>
    private static ItemContainer? FindBestContainer(Character bot, Item itemToStore, Submarine sub, Func<ItemContainer, float?> getPreference)
    {
        ItemContainer? best = null;
        float bestScore = float.MinValue;

        foreach (var item in Item.ItemList)
        {
            if (item == null || item.Removed || item.Submarine != sub) continue;
            if (item.GetComponent<ItemContainer>() is not { } container || !HasRoomFor(container, itemToStore)) continue;
            if (MonsterLootHelper.IsItemIgnored(item, bot)) continue;
            if (getPreference(container) is not { } preference) continue;

            float score = preference - Vector2.Distance(bot.WorldPosition, item.WorldPosition);
            if (score > bestScore)
            {
                bestScore = score;
                best = container;
            }
        }

        return best;
    }

    public static bool HasRoomFor(ItemContainer container, Item item) =>
        !container.Locked && container.Inventory != null && !container.IsFull && container.CanBeContained(item);

    /// <summary>
    /// Preferably a refiller, otherwise a tank shelf, otherwise a locker.
    /// </summary>
    public static ItemContainer? FindOxygenTankContainer(Character bot, Item tank, Submarine sub)
    {
        return FindBestContainer(bot, tank, sub, container =>
        {
            var item = container.Item;
            if (item.HasTag(DivingSuitContainerTag)) return null; // Prefer dedicated shelves over empty suit slots
            if (item.HasTag(OxygenRefillerTag) && tank.HasTag(RefillableTag)) return 100000f;
            if (item.HasTag(OxygenContainerTag)) return 5000f;
            return IsLocker(item) ? 0f : null;
        }) ?? FindGeneralStorageContainer(bot, tank, sub);
    }

    /// <summary>
    /// Preferably a charger, otherwise a locker.
    /// </summary>
    public static ItemContainer? FindBatteryContainer(Character bot, Item battery, Submarine sub)
    {
        return FindBestContainer(bot, battery, sub, container =>
        {
            if (container.Item.HasTag(BatteryChargerTag)) return 100000f;
            return IsLocker(container.Item) ? 0f : null;
        }) ?? FindGeneralStorageContainer(bot, battery, sub);
    }

    /// <summary>
    /// Preferably where the game wants scooters, or with other diving gear.
    /// </summary>
    public static ItemContainer? FindScooterContainer(Character bot, Item scooter, Submarine sub)
    {
        return FindBestContainer(bot, scooter, sub, container =>
        {
            var item = container.Item;
            if (!IsGeneralStorage(item)) return null;

            bool isPreferred = item.IsContainerPreferred(container, out _, out _, requireConditionRestriction: false) ||
                               scooter.IsContainerPreferred(container, out _, out _, requireConditionRestriction: false);
            bool hasDivingGear = Contains(container, i => i.HasTag(DivingTag) || i.HasTag(ScooterTag));
            bool isDivingCabinet = item.Prefab.Identifier == "mediumwindowedsteelcabinet" || item.Prefab.Identifier == "suppliescabinet";

            return (isPreferred ? 4000f : 0f) + (hasDivingGear ? 2000f : 0f) + (isDivingCabinet ? 1000f : 0f);
        });
    }

    /// <summary>
    /// The container the game itself would choose, otherwise any general storage.
    /// </summary>
    public static ItemContainer? FindLootContainer(Character bot, Item lootItem, Submarine sub)
    {
        return FindVanillaContainer(bot, lootItem, sub) ?? FindGeneralStorageContainer(bot, lootItem, sub);
    }

    private static ItemContainer? FindVanillaContainer(Character bot, Item lootItem, Submarine sub)
    {
        try
        {
            if (bot.AIController is not HumanAIController humanAI || !humanAI.FindSuitableContainer(lootItem, out var suitableItem)) return null;

            var container = suitableItem?.GetComponent<ItemContainer>();
            bool usable = container != null && container.Item.Submarine == sub &&
                          HasRoomFor(container, lootItem) && !IsExcludedContainer(container.Item);
            return usable ? container : null;
        }
        catch
        {
            // Fall back to the manual search
            return null;
        }
    }

    /// <summary>
    /// Preferably with items of the same kind. With "nearest", simply the closest one.
    /// </summary>
    public static ItemContainer? FindGeneralStorageContainer(Character bot, Item itemToStore, Submarine sub, bool nearest = false)
    {
        bool isMedicalItem = itemToStore.HasTag(MedicalTag) || itemToStore.HasTag(BloodPackTag);

        return FindBestContainer(bot, itemToStore, sub, container =>
        {
            var item = container.Item;
            if (!IsGeneralStorage(item)) return null;
            if (nearest) return 0f;

            bool hasSameItem = Contains(container, i => i.Prefab.Identifier == itemToStore.Prefab.Identifier);
            bool isMedicalMatch = isMedicalItem && item.HasTag(MedContainerTag);
            bool isOrdinaryStorage = item.HasTag(LockerTag) || item.HasTag(ContainerTag);

            return (hasSameItem ? 3000f : 0f) + (isMedicalMatch ? 2500f : 0f) + (isOrdinaryStorage ? 500f : 0f);
        });
    }

    private static bool Contains(ItemContainer container, Func<Item, bool> predicate) =>
        container.Inventory.GetAllItems(checkForDuplicates: false).Any(i => i != null && predicate(i));

    private static bool IsLocker(Item item) =>
        item.HasTag(SuppliesContainerTag) || item.HasTag(LockerTag) || item.HasTag(ContainerTag);

    private static bool IsGeneralStorage(Item item) =>
        GeneralStorageTags.Any(tag => item.HasTag(tag)) && !IsExcludedContainer(item);

    private static bool IsExcludedContainer(Item item)
    {
        // Never "store" things in a bag or belt someone is carrying
        if (item.GetRootInventoryOwner() is Character) return true;
        if (ExcludedContainerTags.Any(tag => item.HasTag(tag))) return true;
        return ExcludedIdentifierParts.Any(part => item.Prefab.Identifier.Value.Contains(part));
    }

    // ------------------------------------------------------------------
    // USING A CONTAINER
    // ------------------------------------------------------------------
    public static StorageLocation GetStorageLocation(ItemContainer container)
    {
        var item = container.Item;
        var containerName = string.IsNullOrWhiteSpace(item.Name) ? item.Prefab.Identifier.ToString() : item.Name;
        return new StorageLocation(containerName, GetRoomName(item.CurrentHull));
    }

    private static string GetRoomName(Hull? hull)
    {
        var displayName = hull?.DisplayName?.Value;
        return string.IsNullOrWhiteSpace(displayName) ? hull?.RoomName ?? "" : displayName;
    }

    public static bool TryTransferItemToContainer(Character bot, Item item, ItemContainer container)
    {
        if (item.Removed || container.Inventory == null || container.Locked || !container.CanBeContained(item)) return false;

        // Takes the item out of the previous inventory by itself, and only if it fits. Don't remove it beforehand:
        // in multiplayer the other players would not be told that it left that inventory.
        return container.Inventory.TryPutItem(item, bot);
    }
}
