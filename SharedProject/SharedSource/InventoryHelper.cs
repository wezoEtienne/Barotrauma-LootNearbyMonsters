using Barotrauma;
using Barotrauma.Items.Components;

namespace LootNearbyMonsters;

/// <summary>
/// The space the bot has for loot: its general-purpose slots and the bag it's wearing.
/// </summary>
public static class InventoryHelper
{
    /// <summary>
    /// The inside of the backpack or belt the bot is wearing, if any.
    /// </summary>
    private static ItemInventory? GetWornBagInventory(Character bot)
    {
        return bot.Inventory?.GetItemInLimbSlot(InvSlotType.Bag)?.GetComponent<ItemContainer>()?.Inventory;
    }

    /// <summary>
    /// Free general-purpose slots. Empty clothing and hand slots don't count, loot can't go there.
    /// </summary>
    public static int CountFreeSlots(Character bot)
    {
        if (bot.Inventory == null) return 0;
        int count = 0;
        for (int i = 0; i < bot.Inventory.Capacity; i++)
        {
            if (bot.Inventory.SlotTypes[i] == InvSlotType.Any && bot.Inventory.GetItemAt(i) == null) count++;
        }
        return count;
    }

    public static bool HasRoomForLoot(Character bot)
    {
        if (CountFreeSlots(bot) > 0) return true;
        return GetWornBagInventory(bot) is { } bag && !bag.IsFull();
    }

    /// <summary>
    /// Puts the item in the worn backpack or belt, or in the bot's own slots if it doesn't fit there.
    /// </summary>
    public static bool TryTakeLoot(Character bot, Item item)
    {
        if (GetWornBagInventory(bot) is { } bag && bag.CanBePut(item) && bag.TryPutItem(item, bot)) return true;
        return bot.Inventory.IsAnySlotAvailable(item) && TryPutInOwnSlots(bot, item);
    }

    public static bool TryPutInOwnSlots(Character bot, Item item) =>
        bot.Inventory.TryPutItem(item, bot, CharacterInventory.AnySlot);

    /// <summary>
    /// False if the item is gone or in use, e.g. a looted oxygen tank that is now in the suit.
    /// </summary>
    public static bool IsCarryingLoot(Character bot, Item item)
    {
        return !item.Removed && item.ParentInventory != null &&
               (item.ParentInventory == bot.Inventory || item.ParentInventory == GetWornBagInventory(bot));
    }
}
