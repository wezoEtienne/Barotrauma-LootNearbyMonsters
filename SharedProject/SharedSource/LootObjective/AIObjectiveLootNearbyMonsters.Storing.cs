using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace LootNearbyMonsters;

// Storing: put away the loot and the used gear, then head out again or put away the rest and finish the order.
public sealed partial class AIObjectiveLootNearbyMonsters
{
    private const float StoreDistanceDisplay = 150f;
    private const float MaxStoreTravelSeconds = 20f;
    private const int MaxTripsWithoutLoot = 2;
    private const string KeptInInventory = "my inventory (couldn't store it)";

    private enum StoreStep
    {
        Loot,
        SuitTank,
        ScooterBattery,
        SpareBatteries,
        SpareOxygen,
        Scooter,
        Belongings,
        Done
    }

    private void StartStoring()
    {
        SetState(BotLootState.Storing);
        _storeStep = StoreStep.Loot;
    }

    private void SetStoreStep(StoreStep step)
    {
        _storeStep = step;
        _currentGearTarget = null;
        ClearActiveStoreTarget();
    }

    private void UpdateStoring(float deltaTime, Submarine? mainSub)
    {
        if (mainSub == null)
        {
            FinishAndDismiss("Cannot locate submarine for storage.");
            return;
        }

        var suit = EquipmentHelper.GetEquippedDivingSuit(character);
        var scooter = EquipmentHelper.GetOwnedScooter(character);

        switch (_storeStep)
        {
            case StoreStep.Loot:
                StoreNextLoot(deltaTime, mainSub);
                break;

            // Leave the suit and the scooter ready for the next trip. The used tank and battery are
            // then among the spares, which go to a refiller and a charger.
            case StoreStep.SuitTank:
                var tank = EquipmentHelper.GetOxygenTankInSuit(suit);
                if (IsReplacementDone(suit, tank, "oxygen tank", EquipmentHelper.FindBestOxygenTank, deltaTime))
                {
                    SetStoreStep(StoreStep.ScooterBattery);
                }
                break;
            case StoreStep.ScooterBattery:
                var battery = EquipmentHelper.GetBatteryInItem(scooter);
                if (IsReplacementDone(scooter, battery, "battery", EquipmentHelper.FindBestBattery, deltaTime))
                {
                    SetStoreStep(StoreStep.SpareBatteries);
                }
                break;

            case StoreStep.SpareBatteries:
                var spareBatteries = EquipmentHelper.GetSpareBatteries(character, scooter);
                bool keepBattery = scooter != null && _returningBecauseInventoryFull;
                var spareBattery = GetNextToStore(EquipmentHelper.GetSparesToStore(spareBatteries, keepBattery, GoodSpareBatteryPercent));
                if (IsStoringDone(spareBattery, item => StorageHelper.FindBatteryContainer(character, item, mainSub), deltaTime))
                {
                    SetStoreStep(StoreStep.SpareOxygen);
                }
                break;
            case StoreStep.SpareOxygen:
                var spareTanks = EquipmentHelper.GetSpareOxygenTanks(character, suit, includeEmpty: true);
                var spareTank = GetNextToStore(EquipmentHelper.GetSparesToStore(spareTanks, _returningBecauseInventoryFull, GoodSpareOxygenPercent));
                if (IsStoringDone(spareTank, item => StorageHelper.FindOxygenTankContainer(character, item, mainSub), deltaTime))
                {
                    FinishStoringSpares();
                }
                break;

            case StoreStep.Scooter:
                var scooterToStore = _failedToStoreItems.Contains(scooter!) ? null : scooter;
                if (scooterToStore != null) EquipmentHelper.UnequipScooter(character);
                if (IsStoringDone(scooterToStore, item => StorageHelper.FindScooterContainer(character, item, mainSub), deltaTime))
                {
                    SetStoreStep(StoreStep.Belongings);
                }
                break;
            case StoreStep.Belongings:
                TakeBackNextBelonging(deltaTime);
                break;
            case StoreStep.Done:
                FinishAndDismiss(DescribeResult());
                break;
        }
    }

    // ------------------------------------------------------------------
    // STEPS
    // ------------------------------------------------------------------
    private void StoreNextLoot(float deltaTime, Submarine mainSub)
    {
        _lootedItems.RemoveWhere(i => !InventoryHelper.IsCarryingLoot(character, i));
        var loot = _lootedItems.FirstOrDefault();
        if (loot == null)
        {
            SetStoreStep(StoreStep.SuitTank);
            return;
        }

        var container = StoreTargetOr(loot, () => StorageHelper.FindLootContainer(character, loot, mainSub));
        if (container != null && !WalkAndStore(loot, container, deltaTime)) return;

        // Only the loot goes in the final summary, not the borrowed gear
        _lootedItems.Remove(loot);
        if (container != null && loot.ParentInventory == container.Inventory)
        {
            RecordStoredLoot(container, loot);
        }
        else
        {
            AddToSummary(KeptInInventory, loot);
        }
    }

    /// <summary>
    /// Fetches a fresher tank or battery and puts it in the holder. Returns true when there is nothing (more) to do.
    /// </summary>
    private bool IsReplacementDone(Item? holder, Item? current, string label, Func<Character, float, ISet<Item>, Item?> findBest, float deltaTime)
    {
        if (holder == null) return true;

        var exclude = UnreachableGearAnd(current);
        var fresh = CurrentGearTargetOr(() => EquipmentHelper.FindFresher(current, minPercent => findBest(character, minPercent, exclude)));
        if (fresh == null) return true;

        ReportStatus($"Getting a fresh {label} for {holder.Name}");
        bool carried = fresh.GetRootInventoryOwner() == character;
        if (!carried && !WalkToItem(fresh, deltaTime)) return false;

        EquipmentHelper.SwapContained(character, fresh, holder, current);
        return true;
    }

    private Item? GetNextToStore(List<Item> items) => items.FirstOrDefault(i => !_failedToStoreItems.Contains(i));

    /// <summary>
    /// Brings the item to a container. Returns true when there is no item (left), or no container for it.
    /// </summary>
    private bool IsStoringDone(Item? item, Func<Item, ItemContainer?> findContainer, float deltaTime)
    {
        if (item == null) return true;

        var container = StoreTargetOr(item, () => findContainer(item));
        if (container == null)
        {
            _failedToStoreItems.Add(item);
            return true;
        }

        WalkAndStore(item, container, deltaTime);
        return false;
    }

    /// <summary>
    /// After a drop-off, head out again for the rest of the loot. Otherwise put away the scooter too.
    /// </summary>
    private void FinishStoringSpares()
    {
        ClearActiveStoreTarget();
        bool wantsToGoBackOut = _returningBecauseInventoryFull && !_returningDueToDanger;
        if (!wantsToGoBackOut)
        {
            SetStoreStep(StoreStep.Scooter);
            return;
        }

        _returningBecauseInventoryFull = false;
        _tripsWithoutLoot = _lootStoredThisTrip > 0 ? 0 : _tripsWithoutLoot + 1;
        _lootStoredThisTrip = 0;

        // Don't go back and forth forever if something else fills the inventory
        if (InventoryHelper.HasRoomForLoot(character) && _tripsWithoutLoot < MaxTripsWithoutLoot)
        {
            BotStatusTracker.Speak(character, "Loot stored! Heading back out for the rest.");
            SetState(BotLootState.Preparing);
            SetGearStep(GearStep.SuitOxygen);
            return;
        }

        bool couldNotStore = _storedSummary.ContainsKey(KeptInInventory) ||
                             _failedToStoreItems.Any(i => InventoryHelper.IsCarryingLoot(character, i));
        _abortReason = couldNotStore
            ? "Stopped early: no storage space left on the sub for what I'm carrying."
            : "Stopped early: my own gear leaves no room for loot.";
        // Not going out again after all: also put away the spares that were kept for the next trip
        SetStoreStep(StoreStep.SpareBatteries);
    }

    private void TakeBackNextBelonging(float deltaTime)
    {
        // Someone else may have taken them in the meantime
        Stowed.RemoveAll(i => i.Removed || i.GetRootInventoryOwner() is Character);

        var item = _currentGearTarget != null && Stowed.Contains(_currentGearTarget)
            ? _currentGearTarget
            : Stowed.MinBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition));
        if (item == null)
        {
            SetStoreStep(StoreStep.Done);
            return;
        }

        ReportStatus($"Taking back {item.Name}");
        bool reached = WalkToItem(item, deltaTime);
        bool stillOnTheWay = !reached && !_unreachableGear.Contains(item);
        if (stillOnTheWay) return;

        if (!reached || !InventoryHelper.TryPutInOwnSlots(character, item))
        {
            BotStatusTracker.SpeakResult(character, $"I couldn't take back my {item.Name}.");
        }
        Stowed.Remove(item);
        _currentGearTarget = null;
    }

    // ------------------------------------------------------------------
    // BRINGING AN ITEM TO A CONTAINER
    // ------------------------------------------------------------------

    /// <summary>
    /// Stick to the container the bot is already heading for, for the same reason as <see cref="CurrentGearTargetOr"/>.
    /// </summary>
    private ItemContainer? StoreTargetOr(Item item, Func<ItemContainer?> find)
    {
        var current = _containerToStoreIn;
        bool usable = _itemToStore == item && current != null && !current.Item.Removed && StorageHelper.HasRoomFor(current, item);
        return usable ? current : find();
    }

    private void ClearActiveStoreTarget()
    {
        _itemToStore = null;
        _containerToStoreIn = null;
        ClearGoTo();
    }

    /// <summary>
    /// Returns true once the bot has tried to store the item, whether it worked or not.
    /// </summary>
    private bool WalkAndStore(Item item, ItemContainer container, float deltaTime)
    {
        if (_itemToStore != item || _containerToStoreIn != container)
        {
            _itemToStore = item;
            _containerToStoreIn = container;
            _targetElapsedTimer = 0f;
            ClearGoTo();
        }

        _targetElapsedTimer += deltaTime;
        ReportStatus($"Storing {item.Name} in {StorageHelper.GetStorageLocation(container).Format()}");

        float distance = Vector2.Distance(character.WorldPosition, container.Item.WorldPosition);
        if (distance > StoreDistanceDisplay && _targetElapsedTimer <= MaxStoreTravelSeconds)
        {
            EnsureGoTo(container.Item, allowOutside: false);
            return false;
        }

        if (!StorageHelper.TryTransferItemToContainer(character, item, container))
        {
            _failedToStoreItems.Add(item);
        }
        ClearActiveStoreTarget();
        return true;
    }

    // ------------------------------------------------------------------
    // SUMMARY
    // ------------------------------------------------------------------
    private void RecordStoredLoot(ItemContainer container, Item item)
    {
        _lootStoredThisTrip++;
        AddToSummary(StorageHelper.GetStorageLocation(container).Format(), item);
    }

    private void AddToSummary(string location, Item item)
    {
        if (!_storedSummary.TryGetValue(location, out var itemNames))
        {
            itemNames = new List<string>();
            _storedSummary[location] = itemNames;
        }
        itemNames.Add(item.Name);
    }

    private string DescribeResult()
    {
        string prefix = "Done!";
        if (_returningDueToDanger)
        {
            prefix = $"Retreated safely ({_retreatReason}).";
        }
        else if (_abortReason != "")
        {
            prefix = _abortReason;
        }

        if (_storedSummary.Count == 0) return $"{prefix} Nothing was looted.";

        var parts = _storedSummary.Select(entry => $"{MonsterLootHelper.FormatCounts(entry.Value)} in {entry.Key}");
        return $"{prefix} Looted {string.Join("; ", parts)}.";
    }
}
